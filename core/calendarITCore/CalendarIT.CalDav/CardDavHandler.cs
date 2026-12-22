using System.Globalization;
using System.Xml.Linq;
using CalendarIT.Domain;
using CalendarIT.Infrastructure;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Contacts;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using static CalendarIT.CalDav.CalDavHandler;

namespace CalendarIT.CalDav;

/// <summary>
/// CardDAV server (RFC 6352) next to the CalDAV one, on the same principal and login: address
/// books, PROPFIND listings with ETags/CTag, addressbook-multiget / addressbook-query REPORTs,
/// incremental sync (RFC 6578), and GET/PUT/DELETE of single vCards.
///
/// Layout (hrefs are absolute paths):
///   /dav/addressbooks/              → home; children are the user's address books
///   /dav/addressbooks/{id}/         → one address book; children are its contacts
///   /dav/addressbooks/{id}/{name}   → one contact, under the name its client gave it
///                                     (usually "{UID}.vcf"; <see cref="Contact.ResourceName"/>)
/// </summary>
public sealed class CardDavHandler(AppDbContext db, TimeProvider timeProvider, QuotaOptions? quotaOptions = null)
{
    private readonly QuotaOptions quotas = quotaOptions ?? QuotaOptions.Default;

    public const string HomeHref = "/dav/addressbooks/";
    private const string VCardContentType = "text/vcard; charset=utf-8";

    /// <summary>Largest PUT body read: a card with a large picture, which is then dropped to fit.</summary>
    private const int MaxPutBytes = 4 * 1024 * 1024;

    // ---------------------------------------------------------------- PROPFIND

    public async Task<IResult> PropfindHome(HttpContext ctx)
    {
        var userId = GetUserId(ctx.User);
        var requested = await ReadRequestedPropsAsync(ctx);
        var responses = new List<XElement>
        {
            BuildResponse(HomeHref, requested, new Dictionary<XName, object?>
            {
                [D + "resourcetype"] = new XElement(D + "collection"),
                [D + "current-user-principal"] = new XElement(D + "href", PrincipalHref),
                [D + "displayname"] = "Address books",
            }),
        };
        if (Depth(ctx) >= 1)
        {
            // A fresh account has none yet: the first is made here, so a phone's first setup finds one.
            await DefaultAddressBook.GetOrCreateAsync(db, timeProvider, userId, ctx.RequestAborted);
            var books = await db.AddressBooks.AsNoTracking()
                .Where(b => b.OwnerUserId == userId)
                .OrderBy(b => b.CreatedAt)
                .ToListAsync(ctx.RequestAborted);
            foreach (var book in books)
            {
                responses.Add(BuildResponse(BookHref(book.Id), requested, await BookPropsAsync(book, ctx.RequestAborted)));
            }
        }
        return MultiStatus([.. responses]);
    }

    public async Task<IResult> PropfindBook(Guid addressBookId, HttpContext ctx)
    {
        var book = await OwnedBookAsync(ctx, addressBookId);
        if (book is null)
        {
            return Results.NotFound();
        }
        var requested = await ReadRequestedPropsAsync(ctx);
        var responses = new List<XElement> { BuildResponse(BookHref(book.Id), requested, await BookPropsAsync(book, ctx.RequestAborted)) };
        if (Depth(ctx) >= 1)
        {
            var contacts = await db.Contacts.AsNoTracking()
                .Where(c => c.AddressBookId == book.Id)
                .Select(c => new { c.ResourceName, c.UpdatedAt })
                .ToListAsync(ctx.RequestAborted);
            foreach (var c in contacts)
            {
                responses.Add(BuildResponse(ContactHref(book.Id, c.ResourceName), requested, ContactProps(c.UpdatedAt)));
            }
        }
        return MultiStatus([.. responses]);
    }

    public async Task<IResult> PropfindContact(Guid addressBookId, string resource, HttpContext ctx)
    {
        var contact = await FindContactAsync(ctx, addressBookId, resource, track: false);
        if (contact is null)
        {
            return Results.NotFound();
        }
        var requested = await ReadRequestedPropsAsync(ctx);
        return MultiStatus(BuildResponse(ContactHref(addressBookId, contact.ResourceName), requested, ContactProps(contact.UpdatedAt)));
    }

    private async Task<Dictionary<XName, object?>> BookPropsAsync(AddressBook book, CancellationToken ct)
    {
        // The CTag changes with anything in the collection: a newer change, a contact more or
        // less, or one more deletion.
        var agg = await db.Contacts.AsNoTracking()
            .Where(c => c.AddressBookId == book.Id)
            .GroupBy(_ => 1)
            .Select(g => new { Count = g.Count(), Max = g.Max(c => (DateTime?)c.UpdatedAt) })
            .FirstOrDefaultAsync(ct);
        var lastGone = await db.DeletedContacts.AsNoTracking()
            .Where(d => d.AddressBookId == book.Id)
            .MaxAsync(d => (DateTime?)d.DeletedAtUtc, ct);
        var ctag = $"{(agg?.Max?.Ticks ?? 0) / 10:x}-{agg?.Count ?? 0}-{(lastGone?.Ticks ?? 0) / 10:x}";

        return new Dictionary<XName, object?>
        {
            [D + "resourcetype"] = new object[] { new XElement(D + "collection"), new XElement(CR + "addressbook") },
            [D + "displayname"] = book.Name,
            [D + "current-user-principal"] = new XElement(D + "href", PrincipalHref),
            [D + "owner"] = new XElement(D + "href", PrincipalHref),
            [CS + "getctag"] = ctag,
            [D + "sync-token"] = SyncToken(DateTime.UtcNow),
            [D + "supported-report-set"] = new object[]
            {
                SupportedReport(CR + "addressbook-multiget"),
                SupportedReport(CR + "addressbook-query"),
                SupportedReport(D + "sync-collection"),
            },
            [CR + "supported-address-data"] = new object[]
            {
                new XElement(CR + "address-data-type", new XAttribute("content-type", "text/vcard"), new XAttribute("version", "3.0")),
                new XElement(CR + "address-data-type", new XAttribute("content-type", "text/vcard"), new XAttribute("version", "4.0")),
            },
            [CR + "max-resource-size"] = ContactRows.MaxVCardBytes.ToString(CultureInfo.InvariantCulture),
            [D + "current-user-privilege-set"] = new object[]
            {
                Privilege("read"), Privilege("write"), Privilege("write-content"), Privilege("bind"), Privilege("unbind"),
            },
        };
    }

    private static Dictionary<XName, object?> ContactProps(DateTime updatedAt) => new()
    {
        [D + "resourcetype"] = null, // a plain resource
        [D + "getetag"] = ETagOf(updatedAt),
        [D + "getcontenttype"] = VCardContentType,
    };

    // ---------------------------------------------------------------- REPORT

    public async Task<IResult> Report(Guid addressBookId, HttpContext ctx)
    {
        var book = await OwnedBookAsync(ctx, addressBookId);
        if (book is null)
        {
            return Results.NotFound();
        }
        XDocument body;
        try
        {
            body = await XDocument.LoadAsync(ctx.Request.Body, LoadOptions.None, ctx.RequestAborted);
        }
        catch (System.Xml.XmlException)
        {
            return Results.BadRequest();
        }
        var root = body.Root!;
        // A client that only asks for ETags (and fetches the cards with a multiget) gets no data here.
        var wanted = root.Element(D + "prop")?.Elements().Select(e => e.Name).ToHashSet();
        var withData = wanted is null || wanted.Contains(CR + "address-data");

        if (root.Name == CR + "addressbook-multiget")
        {
            var names = root.Elements(D + "href").Select(h => NameFromHref(h.Value)).OfType<string>().Distinct().ToList();
            var found = await db.Contacts.AsNoTracking()
                .Where(c => c.AddressBookId == book.Id && names.Contains(c.ResourceName))
                .ToListAsync(ctx.RequestAborted);
            var responses = found.Select(c => ContactResponse(book.Id, c, withData)).ToList();
            var foundNames = found.Select(c => c.ResourceName).ToHashSet(StringComparer.Ordinal);
            responses.AddRange(names.Where(n => !foundNames.Contains(n)).Select(n => NotFoundResponse(ContactHref(book.Id, n))));
            return MultiStatus([.. responses]);
        }

        if (root.Name == D + "sync-collection")
        {
            return await SyncCollectionAsync(book, root, withData && wanted is not null, ctx.RequestAborted);
        }

        if (root.Name == CR + "addressbook-query")
        {
            var contacts = await db.Contacts.AsNoTracking().Where(c => c.AddressBookId == book.Id).ToListAsync(ctx.RequestAborted);
            var filter = root.Element(CR + "filter");
            var matching = filter is null || !filter.Elements(CR + "prop-filter").Any()
                ? contacts
                : contacts.Where(c => CardFilter.Matches(filter, ContactRows.Parse(c))).ToList();
            var limit = int.TryParse(root.Element(CR + "limit")?.Element(CR + "nresults")?.Value, out var n) && n > 0 ? n : int.MaxValue;
            return MultiStatus([.. matching.OrderBy(c => c.FullName).Take(limit).Select(c => ContactResponse(book.Id, c, withData))]);
        }

        return Results.StatusCode(StatusCodes.Status403Forbidden); // a report we don't offer
    }

    private async Task<IResult> SyncCollectionAsync(AddressBook book, XElement root, bool withData, CancellationToken ct)
    {
        var now = DateTime.UtcNow;
        var token = root.Element(D + "sync-token")?.Value.Trim() ?? string.Empty;
        DateTime? since = null;
        if (token.Length > 0 && (since = ReadSyncToken(token, now)) is null)
        {
            return InvalidSyncToken();
        }

        var query = db.Contacts.AsNoTracking().Where(c => c.AddressBookId == book.Id);
        if (since is { } from)
        {
            var changedFrom = from - SyncOverlap;
            query = query.Where(c => c.UpdatedAt >= changedFrom);
        }
        var responses = (await query.ToListAsync(ct)).Select(c => ContactResponse(book.Id, c, withData)).ToList();

        if (since is { } deletedFrom)
        {
            var cutoff = deletedFrom - SyncOverlap;
            var gone = await db.DeletedContacts.AsNoTracking()
                .Where(d => d.AddressBookId == book.Id && d.DeletedAtUtc >= cutoff)
                .Select(d => d.ResourceName)
                .Distinct()
                .ToListAsync(ct);
            if (gone.Count > 0)
            {
                // A name deleted and written again since is a change, not a removal.
                var present = await db.Contacts.AsNoTracking()
                    .Where(c => c.AddressBookId == book.Id && gone.Contains(c.ResourceName))
                    .Select(c => c.ResourceName)
                    .ToListAsync(ct);
                responses.AddRange(gone.Except(present, StringComparer.Ordinal).Select(name => NotFoundResponse(ContactHref(book.Id, name))));
            }
        }

        var doc = new XElement(D + "multistatus",
            new XAttribute(XNamespace.Xmlns + "d", D.NamespaceName),
            new XAttribute(XNamespace.Xmlns + "card", CR.NamespaceName),
            responses,
            new XElement(D + "sync-token", SyncToken(now)));
        return XmlResult(doc, StatusCodes.Status207MultiStatus);
    }

    private static XElement ContactResponse(Guid bookId, Contact c, bool withData)
    {
        var prop = new XElement(D + "prop",
            new XElement(D + "getetag", ETagOf(c.UpdatedAt)),
            new XElement(D + "getcontenttype", VCardContentType));
        if (withData)
        {
            prop.Add(new XElement(CR + "address-data", c.VCard));
        }
        return new XElement(D + "response",
            new XElement(D + "href", ContactHref(bookId, c.ResourceName)),
            new XElement(D + "propstat", prop, new XElement(D + "status", "HTTP/1.1 200 OK")));
    }

    private static XElement NotFoundResponse(string href) =>
        new(D + "response", new XElement(D + "href", href), new XElement(D + "status", "HTTP/1.1 404 Not Found"));

    // ---------------------------------------------------------------- resources

    public async Task<IResult> GetContact(Guid addressBookId, string resource, HttpContext ctx)
    {
        var contact = await FindContactAsync(ctx, addressBookId, resource, track: false);
        if (contact is null)
        {
            return Results.NotFound();
        }
        ctx.Response.Headers.ETag = ETagOf(contact.UpdatedAt);
        return Results.Text(contact.VCard, VCardContentType);
    }

    public async Task<IResult> PutContact(Guid addressBookId, string resource, HttpContext ctx)
    {
        var book = await OwnedBookAsync(ctx, addressBookId);
        if (book is null || !ValidName(resource))
        {
            return Results.NotFound();
        }
        var text = await ReadBodyAsync(ctx, MaxPutBytes);
        if (text is null)
        {
            return Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }
        // A resource is exactly one vCard (RFC 6352 §5.1).
        var cards = VCardReader.Parse(text, 2);
        if (cards.Count != 1)
        {
            return Precondition(StatusCodes.Status400BadRequest, "valid-address-data");
        }
        var card = cards[0];

        var existing = await db.Contacts.FirstOrDefaultAsync(c => c.AddressBookId == book.Id && c.ResourceName == resource, ctx.RequestAborted);
        var ifMatch = ctx.Request.Headers.IfMatch.ToString();
        var ifNoneMatch = ctx.Request.Headers.IfNoneMatch.ToString();
        if ((existing is null && ifMatch.Length > 0)
            || (existing is not null && (ifNoneMatch == "*" || (ifMatch.Length > 0 && ifMatch != ETagOf(existing.UpdatedAt)))))
        {
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        }

        if (!ContactRows.Prepare(card, out var photoDropped))
        {
            return ContactCard.DeriveFullName(ContactCard.Read(card)) is null
                ? Precondition(StatusCodes.Status400BadRequest, "valid-address-data")
                : Results.StatusCode(StatusCodes.Status413PayloadTooLarge);
        }

        // The UID is the card's own; a card without one takes it from its name.
        var uid = card.Uid;
        if (uid is null)
        {
            uid = resource.EndsWith(".vcf", StringComparison.OrdinalIgnoreCase) ? resource[..^4] : resource;
            card.Set("UID", VCardValue.Escape(uid));
        }
        if (uid.Length > 255)
        {
            return Precondition(StatusCodes.Status400BadRequest, "valid-address-data");
        }
        if (await db.Contacts.AnyAsync(c => c.AddressBookId == book.Id && c.Uid == uid && c.Id != (existing == null ? Guid.Empty : existing.Id), ctx.RequestAborted))
        {
            return Precondition(StatusCodes.Status409Conflict, "no-uid-conflict"); // another resource has that UID
        }
        if (existing is null)
        {
            try
            {
                await Quotas.EnsureContactsAsync(db, quotas, book.OwnerUserId, 1, ctx.RequestAborted);
            }
            catch (QuotaExceededException)
            {
                return Results.StatusCode(InsufficientStorage);
            }
        }

        var now = ContactRows.TruncateToMicroseconds(timeProvider.GetUtcNow().UtcDateTime);
        var contact = existing ?? new Contact
        {
            Id = Guid.NewGuid(),
            AddressBookId = book.Id,
            ResourceName = resource,
            CreatedAt = now,
        };
        if (contact.Uid != uid)
        {
            contact.Uid = uid;
            contact.UpdatedAt = now;
        }
        // The card as the client wrote it (its REV kept), read back through our writer.
        ContactRows.Store(contact, card, now, stampRevision: false);
        if (existing is null)
        {
            db.Contacts.Add(contact);
        }
        try
        {
            await Quotas.EnsureContactStorageAsync(db, quotas, book.OwnerUserId, ctx.RequestAborted);
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (QuotaExceededException)
        {
            return Results.StatusCode(InsufficientStorage);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed); // changed since it was read above
        }
        catch (DbUpdateException) when (existing is null)
        {
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed); // created meanwhile
        }

        // A card we had to change (its picture left out) gets no ETag: the client fetches it again.
        if (!photoDropped)
        {
            ctx.Response.Headers.ETag = ETagOf(contact.UpdatedAt);
        }
        return Results.StatusCode(existing is null ? StatusCodes.Status201Created : StatusCodes.Status204NoContent);
    }

    public async Task<IResult> DeleteContact(Guid addressBookId, string resource, HttpContext ctx)
    {
        var contact = await FindContactAsync(ctx, addressBookId, resource, track: true);
        if (contact is null)
        {
            return Results.NotFound();
        }
        var ifMatch = ctx.Request.Headers.IfMatch.ToString();
        if (ifMatch.Length > 0 && ifMatch != ETagOf(contact.UpdatedAt))
        {
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        }
        db.Contacts.Remove(contact);
        try
        {
            await db.SaveChangesAsync(ctx.RequestAborted);
        }
        catch (DbUpdateConcurrencyException)
        {
            return Results.StatusCode(StatusCodes.Status412PreconditionFailed);
        }
        return Results.StatusCode(StatusCodes.Status204NoContent);
    }

    // ---------------------------------------------------------------- helpers

    private Task<AddressBook?> OwnedBookAsync(HttpContext ctx, Guid addressBookId)
    {
        var userId = GetUserId(ctx.User);
        return db.AddressBooks.AsNoTracking().FirstOrDefaultAsync(b => b.Id == addressBookId && b.OwnerUserId == userId, ctx.RequestAborted);
    }

    private async Task<Contact?> FindContactAsync(HttpContext ctx, Guid addressBookId, string resource, bool track)
    {
        if (await OwnedBookAsync(ctx, addressBookId) is null || !ValidName(resource))
        {
            return null;
        }
        var query = track ? db.Contacts : db.Contacts.AsNoTracking();
        return await query.FirstOrDefaultAsync(c => c.AddressBookId == addressBookId && c.ResourceName == resource, ctx.RequestAborted);
    }

    /// <summary>A name a resource can have here: one path segment, not too long.</summary>
    private static bool ValidName(string name) =>
        name.Length is > 0 and <= ContactRows.MaxResourceNameLength && !name.Contains('/') && !name.Contains('\\') && name is not ("." or "..");

    private static string BookHref(Guid id) => $"{HomeHref}{id:N}/";

    private static string ContactHref(Guid bookId, string name) => BookHref(bookId) + Uri.EscapeDataString(name);

    /// <summary>The resource name an href from a multiget points at (its last segment, unescaped).</summary>
    private static string? NameFromHref(string href)
    {
        var name = href.Trim().TrimEnd('/').Split('/').LastOrDefault();
        return string.IsNullOrEmpty(name) ? null : SafeText.Clean(Uri.UnescapeDataString(name));
    }

    /// <summary>An RFC 6352 precondition failure, named in the body as the RFC asks.</summary>
    private static IResult Precondition(int status, string condition) =>
        XmlResult(
            new XElement(D + "error",
                new XAttribute(XNamespace.Xmlns + "d", D.NamespaceName),
                new XAttribute(XNamespace.Xmlns + "card", CR.NamespaceName),
                new XElement(CR + condition)),
            status);
}

/// <summary>
/// The &lt;CARDDAV:filter&gt; of an addressbook-query (RFC 6352 §10.5), on one card: prop-filters
/// with is-not-defined or text-matches, combined by "anyof" (the default) or "allof". A
/// param-filter isn't checked — it counts as a match: an unread condition widens the answer,
/// the client narrows it again, nothing it wants is ever left out.
/// </summary>
internal static class CardFilter
{
    private static readonly XNamespace CR = CalDavHandler.CR;

    public static bool Matches(XElement filter, VCardDocument card)
    {
        var tests = filter.Elements(CR + "prop-filter").Select(pf => PropMatches(pf, card));
        return AllOf(filter) ? tests.All(t => t) : tests.Any(t => t);
    }

    private static bool AllOf(XElement e) => string.Equals(e.Attribute("test")?.Value, "allof", StringComparison.OrdinalIgnoreCase);

    private static bool PropMatches(XElement propFilter, VCardDocument card)
    {
        var name = propFilter.Attribute("name")?.Value;
        if (string.IsNullOrEmpty(name))
        {
            return true;
        }
        var properties = card.All(name).ToList();
        if (propFilter.Element(CR + "is-not-defined") is not null)
        {
            return properties.Count == 0;
        }
        if (properties.Count == 0)
        {
            return false;
        }
        var conditions = propFilter.Elements(CR + "text-match").Select(tm => TextMatches(tm, properties))
            .Concat(propFilter.Elements(CR + "param-filter").Select(_ => true))
            .ToList();
        if (conditions.Count == 0)
        {
            return true; // only "is it there?"
        }
        return AllOf(propFilter) ? conditions.All(c => c) : conditions.Any(c => c);
    }

    private static bool TextMatches(XElement textMatch, List<VCardProperty> properties)
    {
        var needle = textMatch.Value;
        var comparison = textMatch.Attribute("collation")?.Value == "i;octet" ? StringComparison.Ordinal : StringComparison.OrdinalIgnoreCase;
        var negate = string.Equals(textMatch.Attribute("negate-condition")?.Value, "yes", StringComparison.OrdinalIgnoreCase);
        var type = textMatch.Attribute("match-type")?.Value ?? "contains";
        var hit = properties.Any(p =>
        {
            var text = p.Text;
            return type switch
            {
                "equals" => string.Equals(text, needle, comparison),
                "starts-with" => text.StartsWith(needle, comparison),
                "ends-with" => text.EndsWith(needle, comparison),
                _ => text.Contains(needle, comparison),
            };
        });
        return hit != negate;
    }
}
