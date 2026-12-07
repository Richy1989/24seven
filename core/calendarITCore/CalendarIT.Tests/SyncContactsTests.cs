using System.Text;
using System.Text.Json;
using CalendarIT.Application.Contacts;
using CalendarIT.Application.Sync;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Contacts;
using CalendarIT.Infrastructure.Identity;
using CalendarIT.Infrastructure.Persistence;
using CalendarIT.Infrastructure.Sync;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;

namespace CalendarIT.Tests;

/// <summary>Contacts in the app's sync: only when asked for, complete the first time, then by
/// change; pages kept small; pushes of whole vCards guarded by versions.</summary>
public sealed class SyncContactsTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly Guid _userId = Guid.NewGuid();
    private readonly MutableClock _clock = new(DateTimeOffset.UtcNow.AddHours(-2));
    private readonly ContactService _contacts;
    private readonly SyncService _sync;

    public SyncContactsTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_connection).Options);
        _db.Database.EnsureCreated();
        _db.Users.Add(new ApplicationUser { Id = _userId, UserName = "c@test", NormalizedUserName = "C@TEST" });
        _db.SaveChanges();
        _contacts = new ContactService(_db, _clock);
        _sync = new SyncService(_db, _clock,
            new EventService(_db, _clock, new FakeInvitationMailer(), new InternalInvitationDelivery(_db, _clock)),
            new TaskService(_db, _clock), new CalendarService(_db, _clock), new CategoryService(_db, _clock), _contacts,
            NullLogger<SyncService>.Instance);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private sealed class MutableClock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    private Task<ContactDto> Add(string name, string? note = null) =>
        _contacts.CreateAsync(_userId, new SaveContactRequest { FullName = name, Note = note });

    /// <summary>Pulls every page from the cursor; returns them and the cursor to go on with.</summary>
    private async Task<(List<SyncPullResponse> Pages, string Cursor)> PullAll(string? cursor, bool contacts)
    {
        var pages = new List<SyncPullResponse>();
        do
        {
            var page = await _sync.PullAsync(_userId, cursor, SyncService.MaxLimit, includeContacts: contacts);
            pages.Add(page);
            cursor = page.Cursor;
        }
        while (pages[^1].HasMore && pages.Count < 50);
        return (pages, cursor!);
    }

    private static string Card(string uid, string name) =>
        $"BEGIN:VCARD\r\nVERSION:3.0\r\nUID:{uid}\r\nFN:{name}\r\nX-PHONE-ONLY:yes\r\nEND:VCARD\r\n";

    private static SyncOp Op(string op, Guid id, object? data = null, string? baseVersion = null) => new()
    {
        OpId = Guid.NewGuid().ToString("N"),
        Op = op,
        Id = id,
        BaseVersion = baseVersion,
        Data = data is null ? null : JsonSerializer.SerializeToElement(data, new JsonSerializerOptions(JsonSerializerDefaults.Web)),
    };

    private async Task<SyncOpResult> Push(SyncOp op) =>
        Assert.Single((await _sync.PushAsync(_userId, new SyncPushRequest { Ops = [op] })).Results);

    [Fact]
    public async Task APullWithoutContacts_CarriesNone()
    {
        await Add("Ada");

        var (pages, _) = await PullAll(null, contacts: false);

        Assert.All(pages, p => Assert.Empty(p.Contacts!));
        Assert.All(pages, p => Assert.Empty(p.AddressBooks!));
    }

    [Fact]
    public async Task TheFirstPullWithContacts_IsComplete_ThenOnlyChangesCome()
    {
        var ada = await Add("Ada");
        var bob = await Add("Bob");
        _clock.Now = _clock.Now.AddMinutes(30);

        var (first, cursor) = await PullAll(null, contacts: true);
        Assert.All(first, p => Assert.True(p.ContactsReset));
        Assert.Equal(new[] { ada.Id, bob.Id }.Order(), first.SelectMany(p => p.Contacts!).Select(c => c.Id).Order());
        Assert.Equal("Contacts", Assert.Single(first[^1].AddressBooks!).Name);
        Assert.Contains("FN:Ada", first.SelectMany(p => p.Contacts!).Single(c => c.Id == ada.Id).VCard);

        _clock.Now = _clock.Now.AddMinutes(30);
        await _contacts.UpdateAsync(_userId, ada.Id, new SaveContactRequest { FullName = "Ada L." });
        await _contacts.DeleteAsync(_userId, bob.Id);
        _clock.Now = _clock.Now.AddMinutes(30);

        var (next, _) = await PullAll(cursor, contacts: true);
        Assert.All(next, p => Assert.False(p.ContactsReset));
        Assert.Equal([ada.Id], next.SelectMany(p => p.Contacts!).Select(c => c.Id));
        Assert.Equal([bob.Id], next[^1].Deleted.Contacts!);
    }

    [Fact]
    public async Task TurningContactsOnLater_ListsThemAll_WithoutResendingEvents()
    {
        await Add("Ada");
        await new EventService(_db, _clock, new FakeInvitationMailer(), new InternalInvitationDelivery(_db, _clock))
            .CreateAsync(_userId, new Application.Calendars.SaveEventRequest { Title = "Old", Start = _clock.Now, End = _clock.Now.AddHours(1) });
        _clock.Now = _clock.Now.AddMinutes(30);
        var (_, cursor) = await PullAll(null, contacts: false);
        _clock.Now = _clock.Now.AddMinutes(30);

        var (pages, _) = await PullAll(cursor, contacts: true);

        Assert.True(pages[0].ContactsReset);
        Assert.Single(pages.SelectMany(p => p.Contacts!));
        Assert.Empty(pages.SelectMany(p => p.Events));
    }

    [Fact]
    public async Task ContactPages_StopAtTheirSize_AndMissNothing()
    {
        var note = new string('x', 400 * 1024);
        var ids = new List<Guid>();
        for (var i = 0; i < 14; i++)
        {
            ids.Add((await Add($"Big {i:00}", note)).Id);
        }
        _clock.Now = _clock.Now.AddMinutes(30);

        var (pages, _) = await PullAll(null, contacts: true);

        var contactPages = pages.Where(p => p.Contacts!.Count > 0).ToList();
        Assert.True(contactPages.Count > 1);
        Assert.All(contactPages, p => Assert.True(p.Contacts!.Sum(c => c.VCard.Length) <= SyncService.MaxContactBytesPerPage));
        Assert.Equal(ids.Order(), pages.SelectMany(p => p.Contacts!).Select(c => c.Id).Order());
    }

    [Fact]
    public async Task PushedCards_AreGuardedByVersions_AndKeepTheirUid()
    {
        var id = Guid.NewGuid();
        var created = await Push(Op(SyncOps.ContactCreate, id, new SyncContactData { VCard = Card("phone-uid", "From phone") }));
        Assert.Equal(SyncOpStatus.Ok, created.Status);
        var version = created.Versions![id];
        Assert.Equal(SyncOpStatus.Conflict, (await Push(Op(SyncOps.ContactCreate, id, new SyncContactData { VCard = Card("x", "X") }))).Status);

        _clock.Now = _clock.Now.AddMinutes(1);
        var stale = await Push(Op(SyncOps.ContactUpdate, id, new SyncContactData { VCard = Card("other-uid", "Renamed") }, baseVersion: "1"));
        Assert.Equal(SyncOpStatus.Conflict, stale.Status);
        var updated = await Push(Op(SyncOps.ContactUpdate, id, new SyncContactData { VCard = Card("other-uid", "Renamed") }, baseVersion: version));
        Assert.Equal(SyncOpStatus.Ok, updated.Status);
        Assert.NotEqual(version, updated.Versions![id]);

        var row = await _db.Contacts.AsNoTracking().SingleAsync();
        Assert.Equal(("phone-uid", "Renamed"), (row.Uid, row.FullName));
        Assert.Contains("X-PHONE-ONLY:yes", row.VCard);

        Assert.Equal(SyncOpStatus.Invalid, (await Push(Op(SyncOps.ContactUpdate, id, new SyncContactData { VCard = "nope" }, baseVersion: updated.Versions[id]))).Status);
        Assert.Equal(SyncOpStatus.Ok, (await Push(Op(SyncOps.ContactDelete, id, baseVersion: updated.Versions[id]))).Status);
        Assert.Equal(SyncOpStatus.NotFound, (await Push(Op(SyncOps.ContactDelete, id, baseVersion: "1"))).Status);
    }

    [Fact]
    public async Task AddressBooks_AreMadeRenamedAndDeleted_ByOps()
    {
        var bookId = Guid.NewGuid();

        Assert.Equal(SyncOpStatus.Ok, (await Push(Op(SyncOps.AddressBookCreate, bookId, new SaveAddressBookRequest { Name = "Work" }))).Status);
        var contactId = Guid.NewGuid();
        Assert.Equal(SyncOpStatus.Ok, (await Push(Op(SyncOps.ContactCreate, contactId,
            new SyncContactData { AddressBookId = bookId, VCard = Card("w", "Colleague") }))).Status);
        Assert.Equal(SyncOpStatus.Ok, (await Push(Op(SyncOps.AddressBookUpdate, bookId, new SaveAddressBookRequest { Name = "Office" }))).Status);

        Assert.Equal("Office", (await _db.AddressBooks.AsNoTracking().SingleAsync(b => b.Id == bookId)).Name);
        Assert.Equal(bookId, (await _db.Contacts.AsNoTracking().SingleAsync()).AddressBookId);
        Assert.Equal(SyncOpStatus.Ok, (await Push(Op(SyncOps.AddressBookDelete, bookId))).Status);
        Assert.Empty(_db.Contacts.AsNoTracking());
    }

    [Fact]
    public async Task ACursorFromBeforeContacts_IsStillTaken()
    {
        var since = _clock.Now.UtcDateTime.AddMinutes(-5);
        var v1 = Convert.ToBase64String(Encoding.ASCII.GetBytes($"1:{since.Ticks}:-:e:-")).TrimEnd('=').Replace('+', '-').Replace('/', '_');

        var page = await _sync.PullAsync(_userId, v1, SyncService.MaxLimit, includeContacts: true);

        Assert.False(page.Reset);
        Assert.True(page.ContactsReset); // it never carried contacts: they come whole
    }
}
