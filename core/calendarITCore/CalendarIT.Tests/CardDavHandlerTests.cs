using System.Security.Claims;
using System.Text;
using System.Xml.Linq;
using CalendarIT.Application.Contacts;
using CalendarIT.CalDav;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Contacts;
using CalendarIT.Infrastructure.Identity;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CalendarIT.Tests;

/// <summary>
/// Drives the CardDAV handler the way DAVx⁵, iOS and Thunderbird do: discovery from the
/// principal, PROPFIND listings, PUT/GET/DELETE of vCards, multiget, query and incremental sync.
/// </summary>
public sealed class CardDavHandlerTests : IDisposable
{
    private static readonly XNamespace D = "DAV:";
    private static readonly XNamespace CR = "urn:ietf:params:xml:ns:carddav";

    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly Guid _otherUserId = Guid.NewGuid();
    private readonly ServiceProvider _services;

    public CardDavHandlerTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _db.Users.Add(new ApplicationUser { Id = _userId, UserName = "card@test", NormalizedUserName = "CARD@TEST" });
        _db.Users.Add(new ApplicationUser { Id = _otherUserId, UserName = "other@test", NormalizedUserName = "OTHER@TEST" });
        _db.SaveChanges();
        _services = new ServiceCollection().AddLogging().BuildServiceProvider();
    }

    public void Dispose()
    {
        _services.Dispose();
        _db.Dispose();
        _connection.Dispose();
    }

    private CardDavHandler Handler(QuotaOptions? quotas = null) => new(_db, TimeProvider.System, quotas);

    private DefaultHttpContext Context(string? body = null, string depth = "1", Guid? user = null)
    {
        var ctx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, (user ?? _userId).ToString()), new Claim(ClaimTypes.Name, "card@test")], "Test")),
            RequestServices = _services,
        };
        ctx.Request.Headers["Depth"] = depth;
        if (body is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            ctx.Request.Body = new MemoryStream(bytes);
            ctx.Request.ContentLength = bytes.Length;
        }
        ctx.Response.Body = new MemoryStream();
        return ctx;
    }

    private static async Task<string> ExecuteAsync(IResult result, DefaultHttpContext ctx)
    {
        await result.ExecuteAsync(ctx);
        ctx.Response.Body.Position = 0;
        return await new StreamReader(ctx.Response.Body).ReadToEndAsync();
    }

    private async Task<Guid> DiscoverBookAsync()
    {
        var ctx = Context();
        var body = await ExecuteAsync(await Handler().PropfindHome(ctx), ctx);
        var href = XDocument.Parse(body).Descendants(D + "href").Select(h => h.Value)
            .First(h => h.StartsWith(CardDavHandler.HomeHref) && h.Length > CardDavHandler.HomeHref.Length);
        return Guid.ParseExact(href.TrimEnd('/').Split('/').Last(), "N");
    }

    private async Task<DefaultHttpContext> PutAsync(Guid book, string name, string vcard, string? ifMatch = null, string? ifNoneMatch = null)
    {
        var ctx = Context(vcard);
        if (ifMatch is not null)
        {
            ctx.Request.Headers.IfMatch = ifMatch;
        }
        if (ifNoneMatch is not null)
        {
            ctx.Request.Headers.IfNoneMatch = ifNoneMatch;
        }
        await ExecuteAsync(await Handler().PutContact(book, name, ctx), ctx);
        return ctx;
    }

    private async Task<string> ReportAsync(Guid book, string body)
    {
        var ctx = Context(body);
        var text = await ExecuteAsync(await Handler().Report(book, ctx), ctx);
        Assert.Equal(StatusCodes.Status207MultiStatus, ctx.Response.StatusCode);
        return text;
    }

    private static string Card(string uid, string name, string extra = "") =>
        $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:{uid}\r\nFN:{name}\r\nN:{name};;;;\r\n{extra}REV:2026-11-01T10:00:00Z\r\nEND:VCARD\r\n";

    [Fact]
    public async Task ThePrincipal_PointsToTheAddressBooks_AndAFreshAccountGetsOne()
    {
        var ctx = Context();
        var principal = await ExecuteAsync(await new CalDavHandler(_db, TimeProvider.System).PropfindPrincipal(ctx), ctx);
        Assert.Contains("addressbook-home-set", principal);
        Assert.Contains(CardDavHandler.HomeHref, principal);

        var book = await DiscoverBookAsync();

        Assert.Equal("Contacts", (await _db.AddressBooks.SingleAsync(b => b.Id == book)).Name);
        ctx = Context(depth: "0");
        var props = XDocument.Parse(await ExecuteAsync(await Handler().PropfindBook(book, ctx), ctx));
        Assert.NotNull(props.Descendants(CR + "addressbook").SingleOrDefault());
        Assert.Contains(props.Descendants(CR + "address-data-type"), e => e.Attribute("version")?.Value == "4.0");
    }

    [Fact]
    public async Task PutThenGet_KeepsTheCardAndItsName()
    {
        var book = await DiscoverBookAsync();

        // iOS-style: a resource name of its own, not the UID.
        var put = await PutAsync(book, "ABCD-1234.vcf", Card("uid-1", "Ada", "X-CUSTOM:kept\r\n"));
        Assert.Equal(StatusCodes.Status201Created, put.Response.StatusCode);
        var etag = put.Response.Headers.ETag.ToString();
        Assert.NotEmpty(etag);

        var get = Context();
        var vcard = await ExecuteAsync(await Handler().GetContact(book, "ABCD-1234.vcf", get), get);
        Assert.Equal(etag, get.Response.Headers.ETag.ToString());
        Assert.Contains("X-CUSTOM:kept", vcard);
        Assert.Contains("REV:2026-11-01T10:00:00Z", vcard); // the client's own REV stays
        var list = Context();
        Assert.Contains("/ABCD-1234.vcf", await ExecuteAsync(await Handler().PropfindBook(book, list), list));
        Assert.Equal("Ada", (await new ContactService(_db, TimeProvider.System).ListAsync(_userId, null)).Single().FullName);
    }

    [Fact]
    public async Task Writes_AreGuardedByTheirETags()
    {
        var book = await DiscoverBookAsync();
        var etag = (await PutAsync(book, "a.vcf", Card("a", "A"))).Response.Headers.ETag.ToString();

        Assert.Equal(StatusCodes.Status412PreconditionFailed, (await PutAsync(book, "a.vcf", Card("a", "A2"), ifNoneMatch: "*")).Response.StatusCode);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, (await PutAsync(book, "a.vcf", Card("a", "A2"), ifMatch: "\"stale\"")).Response.StatusCode);
        var ok = await PutAsync(book, "a.vcf", Card("a", "A2"), ifMatch: etag);
        Assert.Equal(StatusCodes.Status204NoContent, ok.Response.StatusCode);
        Assert.NotEqual(etag, ok.Response.Headers.ETag.ToString());

        // The same card again changes nothing: its ETag stays.
        var same = await PutAsync(book, "a.vcf", Card("a", "A2"));
        Assert.Equal(ok.Response.Headers.ETag.ToString(), same.Response.Headers.ETag.ToString());

        var del = Context();
        del.Request.Headers.IfMatch = etag;
        await ExecuteAsync(await Handler().DeleteContact(book, "a.vcf", del), del);
        Assert.Equal(StatusCodes.Status412PreconditionFailed, del.Response.StatusCode);
    }

    [Fact]
    public async Task AUidUnderAnotherName_IsAConflict_AndBadCardsAreRefused()
    {
        var book = await DiscoverBookAsync();
        await PutAsync(book, "one.vcf", Card("same", "One"));

        var conflict = await PutAsync(book, "two.vcf", Card("same", "Two"));
        Assert.Equal(StatusCodes.Status409Conflict, conflict.Response.StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await PutAsync(book, "x.vcf", "BEGIN:VCALENDAR\r\nEND:VCALENDAR\r\n")).Response.StatusCode);
        Assert.Equal(StatusCodes.Status400BadRequest, (await PutAsync(book, "y.vcf", Card("y", "Y") + Card("z", "Z"))).Response.StatusCode);
    }

    [Fact]
    public async Task ACardWithoutAUid_TakesItFromItsName()
    {
        var book = await DiscoverBookAsync();

        await PutAsync(book, "from-name.vcf", "BEGIN:VCARD\r\nVERSION:4.0\r\nFN:Bo\r\nEND:VCARD\r\n");

        Assert.Equal("from-name", (await _db.Contacts.SingleAsync()).Uid);
    }

    [Fact]
    public async Task ATooLargePicture_IsLeftOut_AndTheClientToldToFetchAgain()
    {
        var book = await DiscoverBookAsync();
        var photo = Convert.ToBase64String([0xFF, 0xD8, 0xFF, .. new byte[700 * 1024]]);

        var put = await PutAsync(book, "big.vcf", Card("big", "Big", $"PHOTO;ENCODING=b;TYPE=JPEG:{photo}\r\n"));

        Assert.Equal(StatusCodes.Status201Created, put.Response.StatusCode);
        Assert.Empty(put.Response.Headers.ETag.ToString()); // changed by the server: no ETag
        Assert.False((await _db.Contacts.SingleAsync()).HasPhoto);
    }

    [Fact]
    public async Task AFullAccount_Gets507()
    {
        var book = await DiscoverBookAsync();
        var ctx = Context(Card("q", "Q"));
        await ExecuteAsync(await Handler(new QuotaOptions { Contacts = 0 }).PutContact(book, "q.vcf", ctx), ctx);
        Assert.Equal(507, ctx.Response.StatusCode);
    }

    [Fact]
    public async Task Multiget_ReturnsTheCards_AndNotFoundForTheRest()
    {
        var book = await DiscoverBookAsync();
        await PutAsync(book, "urn:uuid:1.vcf", Card("urn:uuid:1", "One"));
        var href = $"/dav/addressbooks/{book:N}/{Uri.EscapeDataString("urn:uuid:1.vcf")}";

        var body = await ReportAsync(book,
            $"<card:addressbook-multiget xmlns:d=\"DAV:\" xmlns:card=\"urn:ietf:params:xml:ns:carddav\"><d:prop><d:getetag/><card:address-data/></d:prop>" +
            $"<d:href>{href}</d:href><d:href>/dav/addressbooks/{book:N}/missing.vcf</d:href></card:addressbook-multiget>");

        var doc = XDocument.Parse(body);
        var found = doc.Descendants(D + "response").Single(r => r.Element(D + "href")!.Value == href);
        Assert.Contains("FN:One", found.Descendants(CR + "address-data").Single().Value);
        Assert.Contains(doc.Descendants(D + "response"), r => r.Element(D + "href")!.Value.EndsWith("missing.vcf") && r.Element(D + "status")!.Value.Contains("404"));
    }

    [Fact]
    public async Task Query_FiltersByText()
    {
        var book = await DiscoverBookAsync();
        await PutAsync(book, "a.vcf", Card("a", "Anna", "EMAIL:anna@acme.example\r\n"));
        await PutAsync(book, "b.vcf", Card("b", "Bob", "EMAIL:bob@other.example\r\n"));

        var body = await ReportAsync(book,
            "<card:addressbook-query xmlns:d=\"DAV:\" xmlns:card=\"urn:ietf:params:xml:ns:carddav\"><d:prop><d:getetag/></d:prop>" +
            "<card:filter><card:prop-filter name=\"EMAIL\"><card:text-match match-type=\"contains\">ACME</card:text-match></card:prop-filter></card:filter>" +
            "</card:addressbook-query>");

        var hrefs = XDocument.Parse(body).Descendants(D + "href").Select(h => h.Value).ToList();
        Assert.Equal([$"/dav/addressbooks/{book:N}/a.vcf"], hrefs);
        Assert.DoesNotContain("address-data", body); // only the ETag was asked for
    }

    [Fact]
    public async Task SyncCollection_ReportsChangesAndDeletions_SinceTheToken()
    {
        var book = await DiscoverBookAsync();
        await PutAsync(book, "keep.vcf", Card("keep", "Keep"));
        await PutAsync(book, "gone.vcf", Card("gone", "Gone"));
        const string first = "<d:sync-collection xmlns:d=\"DAV:\"><d:sync-token/><d:sync-level>1</d:sync-level><d:prop><d:getetag/></d:prop></d:sync-collection>";
        var initial = XDocument.Parse(await ReportAsync(book, first));
        Assert.Equal(2, initial.Descendants(D + "response").Count());
        var token = initial.Descendants(D + "sync-token").Single().Value;

        var del = Context();
        await ExecuteAsync(await Handler().DeleteContact(book, "gone.vcf", del), del);
        Assert.Equal(StatusCodes.Status204NoContent, del.Response.StatusCode);
        // A change made on the web is a change here too.
        var keep = await _db.Contacts.AsNoTracking().SingleAsync(c => c.Uid == "keep");
        await new ContactService(_db, TimeProvider.System).UpdateAsync(_userId, keep.Id, new SaveContactRequest { FullName = "Kept" });

        var next = XDocument.Parse(await ReportAsync(book,
            $"<d:sync-collection xmlns:d=\"DAV:\"><d:sync-token>{token}</d:sync-token><d:sync-level>1</d:sync-level><d:prop><d:getetag/></d:prop></d:sync-collection>"));
        var responses = next.Descendants(D + "response").ToList();
        Assert.Contains(responses, r => r.Element(D + "href")!.Value.EndsWith("/gone.vcf") && r.Element(D + "status")?.Value.Contains("404") == true);
        Assert.Contains(responses, r => r.Element(D + "href")!.Value.EndsWith("/keep.vcf") && r.Descendants(D + "getetag").Any());

        var bad = Context("<d:sync-collection xmlns:d=\"DAV:\"><d:sync-token>http://other/1</d:sync-token><d:prop><d:getetag/></d:prop></d:sync-collection>");
        await ExecuteAsync(await Handler().Report(book, bad), bad);
        Assert.Equal(StatusCodes.Status403Forbidden, bad.Response.StatusCode);
    }

    [Fact]
    public async Task AnotherUsersAddressBook_IsNotThere()
    {
        var book = await DiscoverBookAsync();
        await PutAsync(book, "mine.vcf", Card("mine", "Mine"));

        var get = Context(user: _otherUserId);
        await ExecuteAsync(await Handler().GetContact(book, "mine.vcf", get), get);
        var put = Context(Card("x", "X"), user: _otherUserId);
        await ExecuteAsync(await Handler().PutContact(book, "x.vcf", put), put);
        var list = Context(user: _otherUserId);
        await ExecuteAsync(await Handler().PropfindBook(book, list), list);

        Assert.Equal(StatusCodes.Status404NotFound, get.Response.StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, put.Response.StatusCode);
        Assert.Equal(StatusCodes.Status404NotFound, list.Response.StatusCode);
    }

    [Fact]
    public async Task ContactsMadeOnTheWeb_AreServedUnderTheirUidName()
    {
        var created = await new ContactService(_db, TimeProvider.System).CreateAsync(_userId, new SaveContactRequest { FullName = "Web" });
        var book = await DiscoverBookAsync();
        var row = await _db.Contacts.AsNoTracking().SingleAsync();

        var get = Context();
        var vcard = await ExecuteAsync(await Handler().GetContact(book, row.Uid + ".vcf", get), get);

        Assert.Equal(created.AddressBookId, book);
        Assert.Contains("FN:Web", vcard);
    }

    [Fact]
    public async Task ACardWithCharactersNothingCanCarry_IsKeptWithoutThem_AndTheBookStillSyncs()
    {
        var book = await DiscoverBookAsync();
        var put = await PutAsync(book, "bad.vcf", "BEGIN:VCARD\r\nVERSION:3.0\r\nUID:b\0ad\r\nFN:A\0n\uFFFFna\r\nNOTE:x\uFFFFy\r\nEND:VCARD\r\n");
        Assert.Equal(StatusCodes.Status201Created, put.Response.StatusCode);
        var row = await _db.Contacts.AsNoTracking().SingleAsync();
        Assert.Equal(("bad", "Anna"), (row.Uid, row.FullName));
        Assert.Contains("NOTE:xy", row.VCard);

        // One stored before such characters were dropped doesn't take the address book down either.
        await _db.Contacts.ExecuteUpdateAsync(s => s.SetProperty(c => c.VCard, row.VCard.Replace("NOTE:xy", "NOTE:x\uFFFFy")));
        var xml = await ReportAsync(book,
            "<d:sync-collection xmlns:d=\"DAV:\" xmlns:card=\"urn:ietf:params:xml:ns:carddav\"><d:sync-token/><d:sync-level>1</d:sync-level>" +
            "<d:prop><d:getetag/><card:address-data/></d:prop></d:sync-collection>");
        Assert.Contains("NOTE:xy", XDocument.Parse(xml).Descendants(CR + "address-data").Single().Value);
    }

    [Fact]
    public async Task AnEmojiCutAtTheColumnsWidth_IsDroppedWhole()
    {
        var book = await DiscoverBookAsync();
        await PutAsync(book, "long.vcf", $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:long\r\nFN:{new string('x', 499)}😀\r\nEND:VCARD\r\n");
        var row = await _db.Contacts.AsNoTracking().SingleAsync();
        Assert.Equal(new string('x', 499), row.FullName); // half of it would be refused by Postgres
        Assert.Contains("😀", row.VCard.Replace("\r\n ", string.Empty));
    }
}
