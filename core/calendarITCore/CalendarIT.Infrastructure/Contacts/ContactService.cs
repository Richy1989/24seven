using System.Text;
using CalendarIT.Application;
using CalendarIT.Application.Contacts;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Persistence;
using CalendarIT.Infrastructure.Sync;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Infrastructure.Contacts;

/// <summary>
/// EF Core-backed <see cref="IContactService"/>. A contact is its vCard: every write parses the
/// stored card, changes what the request changed, and writes it back (<see cref="ContactCard"/>),
/// so what phones and other clients put in it survives an edit on the web.
/// </summary>
public sealed class ContactService(AppDbContext db, TimeProvider timeProvider, QuotaOptions? quotaOptions = null) : IContactService
{
    private readonly QuotaOptions quotas = quotaOptions ?? QuotaOptions.Default;

    /// <summary>Largest picture taken from the web (it shrinks pictures before uploading).</summary>
    public const int MaxPhotoBytes = 160 * 1024;

    /// <summary>Cards read from one file at most.</summary>
    public const int MaxImportCards = 20_000;

    // --- Address books -----------------------------------------------------------------------

    public async Task<IReadOnlyList<AddressBookDto>> ListAddressBooksAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        await DefaultAddressBook.GetOrCreateAsync(db, timeProvider, userId, cancellationToken);
        var books = await db.AddressBooks.AsNoTracking()
            .Where(b => b.OwnerUserId == userId)
            .OrderBy(b => b.CreatedAt)
            .Select(b => new { Book = b, Count = b.Contacts.Count(c => !c.IsGroup) })
            .ToListAsync(cancellationToken);
        return books.Select(b => ToDto(b.Book, b.Count)).ToList();
    }

    public async Task<AddressBookDto> CreateAddressBookAsync(Guid userId, SaveAddressBookRequest request, CancellationToken cancellationToken = default)
    {
        var book = await NewAddressBookAsync(userId, request.Name, request.Color, cancellationToken,
            await ClientIds.ResolveAsync(db.AddressBooks, id => b => b.Id == id, request.Id, cancellationToken));
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(book, 0);
    }

    public async Task<AddressBookDto?> UpdateAddressBookAsync(Guid userId, Guid addressBookId, SaveAddressBookRequest request, CancellationToken cancellationToken = default)
    {
        var book = await db.AddressBooks.SingleOrDefaultAsync(b => b.Id == addressBookId && b.OwnerUserId == userId, cancellationToken);
        if (book is null)
        {
            return null;
        }
        book.Name = CheckName(request.Name);
        book.Color = CheckColor(request.Color);
        book.UpdatedAt = Now();
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(book, await db.Contacts.CountAsync(c => c.AddressBookId == book.Id && !c.IsGroup, cancellationToken));
    }

    public async Task<bool> DeleteAddressBookAsync(Guid userId, Guid addressBookId, CancellationToken cancellationToken = default)
    {
        var book = await db.AddressBooks.SingleOrDefaultAsync(b => b.Id == addressBookId && b.OwnerUserId == userId, cancellationToken);
        if (book is null)
        {
            return false;
        }
        db.AddressBooks.Remove(book); // its contacts go with it (cascade)
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    private async Task<AddressBook> NewAddressBookAsync(Guid userId, string name, string? color, CancellationToken cancellationToken, Guid? id = null)
    {
        await Quotas.EnsureAddressBooksAsync(db, quotas, userId, cancellationToken);
        var now = Now();
        var book = new AddressBook
        {
            Id = id ?? Guid.NewGuid(),
            OwnerUserId = userId,
            Name = CheckName(name),
            Color = CheckColor(color),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.AddressBooks.Add(book);
        return book;
    }

    private static string CheckName(string name) =>
        string.IsNullOrWhiteSpace(name) ? throw new InvalidInputException("An address book needs a name.") : Clip(name.Trim(), 200)!;

    private static string? CheckColor(string? color)
    {
        if (string.IsNullOrWhiteSpace(color))
        {
            return null;
        }
        var c = color.Trim();
        return c.Length == 7 && c[0] == '#' && c[1..].All(Uri.IsHexDigit)
            ? c.ToLowerInvariant()
            : throw new InvalidInputException("A color is written #rrggbb.");
    }

    private static AddressBookDto ToDto(AddressBook book, int count) =>
        new(book.Id, book.Name, book.Color, count, Utc(book.UpdatedAt));

    // --- Contacts ----------------------------------------------------------------------------

    public async Task<IReadOnlyList<ContactSummaryDto>> ListAsync(Guid userId, Guid? addressBookId, CancellationToken cancellationToken = default)
    {
        // Groups (a phone's "Family") are kept for the clients that made them, but are nobody.
        var query = db.Contacts.AsNoTracking().Where(c => c.AddressBook!.OwnerUserId == userId && !c.IsGroup);
        if (addressBookId is { } bookId)
        {
            query = query.Where(c => c.AddressBookId == bookId);
        }
        var rows = await query
            .Select(c => new { c.Id, c.AddressBookId, c.FullName, c.GivenName, c.FamilyName, c.Organization, c.Email, c.Phone, c.HasPhoto, c.UpdatedAt })
            .ToListAsync(cancellationToken);
        return rows
            .Select(c => new ContactSummaryDto(c.Id, c.AddressBookId, c.FullName, c.GivenName, c.FamilyName,
                c.Organization, c.Email, c.Phone, c.HasPhoto, Utc(c.UpdatedAt)))
            .OrderBy(r => r.FullName, StringComparer.CurrentCultureIgnoreCase)
            .ToList();
    }

    public async Task<ContactDto?> GetAsync(Guid userId, Guid contactId, CancellationToken cancellationToken = default)
    {
        var contact = await db.Contacts.AsNoTracking()
            .SingleOrDefaultAsync(c => c.Id == contactId && c.AddressBook!.OwnerUserId == userId, cancellationToken);
        return contact is null ? null : ToDto(contact);
    }

    public async Task<ContactDto> CreateAsync(Guid userId, SaveContactRequest request, CancellationToken cancellationToken = default)
    {
        await Quotas.EnsureContactsAsync(db, quotas, userId, 1, cancellationToken);
        var bookId = request.AddressBookId is { } requested
            ? await OwnBookAsync(userId, requested, cancellationToken)
            : (await DefaultAddressBook.GetOrCreateAsync(db, timeProvider, userId, cancellationToken)).Id;
        var now = Now();
        var contact = new Contact
        {
            Id = await ClientIds.ResolveAsync(db.Contacts, id => c => c.Id == id, request.Id, cancellationToken),
            AddressBookId = bookId,
            Uid = Guid.NewGuid().ToString(),
            CreatedAt = now,
        };
        contact.ResourceName = ContactRows.ResourceNameFor(contact.Uid, await TakenNamesAsync(bookId, cancellationToken));
        var card = new VCardDocument();
        card.Version = "3.0";
        card.Properties.Add(new VCardProperty("PRODID", ContactCard.ProdId));
        card.Properties.Add(new VCardProperty("UID", contact.Uid));
        ContactCard.Apply(card, Wanted(request));
        Store(contact, card, now);
        db.Contacts.Add(contact);
        await Quotas.EnsureContactStorageAsync(db, quotas, userId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(contact);
    }

    public async Task<ContactDto?> UpdateAsync(Guid userId, Guid contactId, SaveContactRequest request, CancellationToken cancellationToken = default)
    {
        var contact = await OwnContactAsync(userId, contactId, cancellationToken);
        if (contact is null)
        {
            return null;
        }
        StaleVersionException.ThrowIfStale(request.BaseVersion, SyncService.VersionOf(contact.UpdatedAt));
        var moved = await MoveAsync(userId, contact, request.AddressBookId, cancellationToken);
        var card = Parse(contact);
        ContactCard.Apply(card, Wanted(request));
        var now = Now();
        Store(contact, card, now);
        if (moved)
        {
            contact.UpdatedAt = now; // a move is a change to sync, even with the card as it was
        }
        await Quotas.EnsureContactStorageAsync(db, quotas, userId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(contact);
    }

    public async Task<ContactDto> CreateFromVCardAsync(
        Guid userId, Guid? id, Guid? addressBookId, string vcard, CancellationToken cancellationToken = default)
    {
        var card = OneCard(vcard);
        await Quotas.EnsureContactsAsync(db, quotas, userId, 1, cancellationToken);
        var bookId = addressBookId is { } requested
            ? await OwnBookAsync(userId, requested, cancellationToken)
            : (await DefaultAddressBook.GetOrCreateAsync(db, timeProvider, userId, cancellationToken)).Id;
        var uid = card.Uid;
        if (uid is null || uid.Length > 255)
        {
            uid = Guid.NewGuid().ToString();
            card.Set("UID", VCardValue.Escape(uid));
        }
        if (await db.Contacts.AnyAsync(c => c.AddressBookId == bookId && c.Uid == uid, cancellationToken))
        {
            throw new InvalidInputException("That address book already has a contact with this UID.");
        }
        var now = Now();
        var contact = new Contact
        {
            Id = await ClientIds.ResolveAsync(db.Contacts, cid => c => c.Id == cid, id, cancellationToken),
            AddressBookId = bookId,
            Uid = uid,
            ResourceName = ContactRows.ResourceNameFor(uid, await TakenNamesAsync(bookId, cancellationToken)),
            CreatedAt = now,
        };
        ContactRows.Store(contact, card, now, stampRevision: false);
        db.Contacts.Add(contact);
        await Quotas.EnsureContactStorageAsync(db, quotas, userId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(contact);
    }

    public async Task<ContactDto?> ReplaceVCardAsync(
        Guid userId, Guid contactId, Guid? addressBookId, string vcard, CancellationToken cancellationToken = default)
    {
        var card = OneCard(vcard);
        var contact = await OwnContactAsync(userId, contactId, cancellationToken);
        if (contact is null)
        {
            return null;
        }
        card.Set("UID", VCardValue.Escape(contact.Uid)); // a contact keeps its UID: other clients know it by it
        var moved = await MoveAsync(userId, contact, addressBookId, cancellationToken);
        var now = Now();
        ContactRows.Store(contact, card, now, stampRevision: false);
        if (moved)
        {
            contact.UpdatedAt = now;
        }
        await Quotas.EnsureContactStorageAsync(db, quotas, userId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(contact);
    }

    /// <summary>One vCard from a device, ready to store; throws <see cref="InvalidInputException"/> otherwise.</summary>
    private static VCardDocument OneCard(string vcard)
    {
        var cards = VCardReader.Parse(vcard ?? string.Empty, 2);
        if (cards.Count != 1)
        {
            throw new InvalidInputException("A contact is exactly one vCard.");
        }
        return ContactRows.Prepare(cards[0], out _)
            ? cards[0]
            : throw new InvalidInputException("This contact has nothing to call it by, or is too large to keep.");
    }

    /// <summary>Moves the contact to <paramref name="target"/> when that is another address book of
    /// the user's (keeping its resource name unless the target has one like it). True when it moved.</summary>
    private async Task<bool> MoveAsync(Guid userId, Contact contact, Guid? target, CancellationToken cancellationToken)
    {
        if (target is not { } bookId || bookId == contact.AddressBookId)
        {
            return false;
        }
        await OwnBookAsync(userId, bookId, cancellationToken);
        if (await db.Contacts.AnyAsync(c => c.AddressBookId == bookId && c.Uid == contact.Uid, cancellationToken))
        {
            throw new InvalidInputException("That address book already has this contact.");
        }
        var taken = await TakenNamesAsync(bookId, cancellationToken);
        if (taken.Contains(contact.ResourceName))
        {
            contact.ResourceName = ContactRows.ResourceNameFor(contact.Uid, taken);
        }
        contact.AddressBookId = bookId;
        return true;
    }

    public async Task<bool> DeleteAsync(Guid userId, Guid contactId, CancellationToken cancellationToken = default)
    {
        var contact = await OwnContactAsync(userId, contactId, cancellationToken);
        if (contact is null)
        {
            return false;
        }
        db.Contacts.Remove(contact);
        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    public async Task<ContactPhoto?> GetPhotoAsync(Guid userId, Guid contactId, CancellationToken cancellationToken = default)
    {
        var vcard = await db.Contacts.AsNoTracking()
            .Where(c => c.Id == contactId && c.AddressBook!.OwnerUserId == userId)
            .Select(c => c.VCard)
            .SingleOrDefaultAsync(cancellationToken);
        return vcard is null || VCardReader.Parse(vcard, 1).FirstOrDefault() is not { } card ? null : ContactCard.ReadPhoto(card);
    }

    public async Task<ContactDto?> SetPhotoAsync(Guid userId, Guid contactId, byte[] data, CancellationToken cancellationToken = default)
    {
        if (data.Length > MaxPhotoBytes)
        {
            throw new InvalidInputException($"A contact picture can be up to {MaxPhotoBytes / 1024} KB.");
        }
        var contentType = ImageSignatures.Detect(data)
            ?? throw new InvalidInputException("That file isn't a PNG, JPEG, WebP, or GIF image.");
        var contact = await OwnContactAsync(userId, contactId, cancellationToken);
        if (contact is null)
        {
            return null;
        }
        var card = Parse(contact);
        ContactCard.SetPhoto(card, new ContactPhoto(data, contentType));
        Store(contact, card, Now());
        await Quotas.EnsureContactStorageAsync(db, quotas, userId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(contact);
    }

    public async Task<ContactDto?> ClearPhotoAsync(Guid userId, Guid contactId, CancellationToken cancellationToken = default)
    {
        var contact = await OwnContactAsync(userId, contactId, cancellationToken);
        if (contact is null)
        {
            return null;
        }
        var card = Parse(contact);
        ContactCard.SetPhoto(card, null);
        Store(contact, card, Now());
        await Quotas.EnsureContactStorageAsync(db, quotas, userId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return ToDto(contact);
    }

    // --- Import / export ---------------------------------------------------------------------

    public async Task<string?> ExportAsync(Guid userId, Guid? addressBookId, CancellationToken cancellationToken = default)
    {
        if (addressBookId is { } id && !await db.AddressBooks.AnyAsync(b => b.Id == id && b.OwnerUserId == userId, cancellationToken))
        {
            return null;
        }
        var query = db.Contacts.AsNoTracking().Where(c => c.AddressBook!.OwnerUserId == userId);
        if (addressBookId is { } bookId)
        {
            query = query.Where(c => c.AddressBookId == bookId);
        }
        var cards = await query.OrderBy(c => c.FullName).Select(c => c.VCard).ToListAsync(cancellationToken);
        return string.Concat(cards);
    }

    public async Task<string?> ExportContactAsync(Guid userId, Guid contactId, CancellationToken cancellationToken = default) =>
        await db.Contacts.AsNoTracking()
            .Where(c => c.Id == contactId && c.AddressBook!.OwnerUserId == userId)
            .Select(c => c.VCard)
            .SingleOrDefaultAsync(cancellationToken);

    public async Task<ContactImportResult> ImportAsync(
        Guid userId, byte[] file, Guid? addressBookId = null, string? newAddressBookName = null, CancellationToken cancellationToken = default)
    {
        var cards = VCardReader.Parse(VCardReader.Decode(file), MaxImportCards);
        if (cards.Count == 0)
        {
            throw new InvalidInputException("There are no contacts in that file.");
        }

        Guid bookId;
        if (!string.IsNullOrWhiteSpace(newAddressBookName))
        {
            bookId = (await NewAddressBookAsync(userId, newAddressBookName, null, cancellationToken)).Id;
        }
        else if (addressBookId is { } requested)
        {
            bookId = await OwnBookAsync(userId, requested, cancellationToken);
        }
        else
        {
            bookId = (await DefaultAddressBook.GetOrCreateAsync(db, timeProvider, userId, cancellationToken)).Id;
        }

        var existing = await db.Contacts.Where(c => c.AddressBookId == bookId).ToListAsync(cancellationToken);
        var byUid = existing.ToDictionary(c => c.Uid, StringComparer.Ordinal);
        var hashes = existing.Select(c => c.ContentHash).ToHashSet(StringComparer.Ordinal);
        var names = existing.Select(c => c.ResourceName).ToHashSet(StringComparer.Ordinal);

        // First decide what each card is, so the quota is checked once for all new ones.
        var now = Now();
        var plan = new List<(VCardDocument Card, Contact? Target)>();
        var skipped = 0;
        var photosDropped = 0;
        var newUids = new HashSet<string>(StringComparer.Ordinal);
        foreach (var card in cards)
        {
            if (!ContactRows.Prepare(card, out var photoDropped))
            {
                skipped++;
                continue;
            }
            if (photoDropped)
            {
                photosDropped++;
            }
            var uid = card.Uid;
            if (uid is null || uid.Length > 255)
            {
                // No UID of its own (or one too long to keep): a new contact, unless the same card is already there.
                if (hashes.Contains(ContactCard.ContentHash(card)))
                {
                    skipped++;
                    continue;
                }
                card.Set("UID", VCardValue.Escape(Guid.NewGuid().ToString()));
                uid = card.Uid!;
            }
            hashes.Add(ContactCard.ContentHash(card));
            if (byUid.TryGetValue(uid, out var target))
            {
                plan.Add((card, target));
            }
            else
            {
                plan.Add((card, null));
                newUids.Add(uid);
            }
        }
        await Quotas.EnsureContactsAsync(db, quotas, userId, newUids.Count, cancellationToken);

        int imported = 0, updated = 0;
        foreach (var (card, known) in plan)
        {
            var target = known ?? (byUid.TryGetValue(card.Uid!, out var added) ? added : null);
            if (target is null)
            {
                target = new Contact
                {
                    Id = Guid.NewGuid(), AddressBookId = bookId, Uid = card.Uid!, CreatedAt = now,
                    ResourceName = ContactRows.ResourceNameFor(card.Uid!, names),
                };
                Store(target, card, now);
                db.Contacts.Add(target);
                byUid[target.Uid] = target;
                imported++;
                continue;
            }
            var before = target.ContentHash;
            Store(target, card, now);
            if (target.ContentHash == before)
            {
                skipped++;
            }
            else if (known is not null)
            {
                updated++;
            }
            else
            {
                skipped++; // the same UID twice in the file: the later card wins
            }
        }
        await Quotas.EnsureContactStorageAsync(db, quotas, userId, cancellationToken);
        await db.SaveChangesAsync(cancellationToken);
        return new ContactImportResult(imported, updated, skipped, photosDropped);
    }

    public async Task<(int Added, int Skipped)> RestoreAsync(
        Guid userId, byte[] file, Guid addressBookId, CancellationToken cancellationToken = default)
    {
        // A card that is there already stays as it is: an import would bring back its old content.
        var cards = VCardReader.Parse(VCardReader.Decode(file), MaxImportCards);
        var known = (await db.Contacts.Where(c => c.AddressBookId == addressBookId).Select(c => c.Uid).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);
        var missing = cards.Where(c => c.Uid is null || !known.Contains(c.Uid)).ToList();
        if (missing.Count == 0)
        {
            return (0, cards.Count);
        }
        var result = await ImportAsync(
            userId, Encoding.UTF8.GetBytes(string.Concat(missing.Select(VCardWriter.Write))), addressBookId, null, cancellationToken);
        return (result.Imported, cards.Count - result.Imported);
    }

    // --- Shared ------------------------------------------------------------------------------

    /// <summary>The request's fields as the card should hold them: trimmed, blank lists dropped,
    /// the birthday checked, the full name decided.</summary>
    private static ContactFields Wanted(ContactFields request)
    {
        var fields = new ContactFields
        {
            Prefix = Trim(request.Prefix),
            GivenName = Trim(request.GivenName),
            MiddleName = Trim(request.MiddleName),
            FamilyName = Trim(request.FamilyName),
            Suffix = Trim(request.Suffix),
            Nickname = Trim(request.Nickname),
            Organization = Trim(request.Organization),
            Department = Trim(request.Department),
            JobTitle = Trim(request.JobTitle),
            Birthday = ContactCard.CheckBirthday(request.Birthday),
            Note = string.IsNullOrWhiteSpace(request.Note) ? null : request.Note.Trim(),
            Emails = ContactCard.Clean(request.Emails),
            Phones = ContactCard.Clean(request.Phones),
            Urls = ContactCard.Clean(request.Urls),
            Addresses = ContactCard.Clean(request.Addresses),
            FullName = Trim(request.FullName),
        };
        var fullName = ContactCard.DeriveFullName(fields)
            ?? throw new InvalidInputException("A contact needs a name, an organization, an email address or a phone number.");
        return new ContactFields
        {
            FullName = fullName,
            Prefix = fields.Prefix, GivenName = fields.GivenName, MiddleName = fields.MiddleName, FamilyName = fields.FamilyName,
            Suffix = fields.Suffix, Nickname = fields.Nickname, Organization = fields.Organization, Department = fields.Department,
            JobTitle = fields.JobTitle, Birthday = fields.Birthday, Note = fields.Note,
            Emails = fields.Emails, Phones = fields.Phones, Urls = fields.Urls, Addresses = fields.Addresses,
        };
    }

    private static string? Trim(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    private ContactDto ToDto(Contact contact)
    {
        var fields = ContactCard.Read(Parse(contact));
        return new ContactDto
        {
            Id = contact.Id,
            AddressBookId = contact.AddressBookId,
            HasPhoto = contact.HasPhoto,
            UpdatedAt = Utc(contact.UpdatedAt),
            Version = SyncService.VersionOf(contact.UpdatedAt),
            FullName = fields.FullName ?? contact.FullName,
            Prefix = fields.Prefix, GivenName = fields.GivenName, MiddleName = fields.MiddleName, FamilyName = fields.FamilyName,
            Suffix = fields.Suffix, Nickname = fields.Nickname, Organization = fields.Organization, Department = fields.Department,
            JobTitle = fields.JobTitle, Birthday = fields.Birthday, Note = fields.Note,
            Emails = fields.Emails, Phones = fields.Phones, Urls = fields.Urls, Addresses = fields.Addresses,
        };
    }

    private async Task<HashSet<string>> TakenNamesAsync(Guid bookId, CancellationToken cancellationToken) =>
        (await db.Contacts.Where(c => c.AddressBookId == bookId).Select(c => c.ResourceName).ToListAsync(cancellationToken))
            .ToHashSet(StringComparer.Ordinal);

    private Task<Contact?> OwnContactAsync(Guid userId, Guid contactId, CancellationToken cancellationToken) =>
        db.Contacts.SingleOrDefaultAsync(c => c.Id == contactId && c.AddressBook!.OwnerUserId == userId, cancellationToken);

    private async Task<Guid> OwnBookAsync(Guid userId, Guid addressBookId, CancellationToken cancellationToken) =>
        await db.AddressBooks.AnyAsync(b => b.Id == addressBookId && b.OwnerUserId == userId, cancellationToken)
            ? addressBookId
            : throw new InvalidInputException("That address book doesn't exist.");

    private DateTime Now() => ContactRows.TruncateToMicroseconds(timeProvider.GetUtcNow().UtcDateTime);

    private static string? Clip(string? s, int max) => ContactRows.Clip(s, max);

    private static VCardDocument Parse(Contact contact) => ContactRows.Parse(contact);

    private static void Store(Contact contact, VCardDocument card, DateTime now) => ContactRows.Store(contact, card, now);

    private static DateTimeOffset Utc(DateTime t) => new(DateTime.SpecifyKind(t, DateTimeKind.Utc));
}

/// <summary>The address book a contact lands in when nobody said: the user's first, created on demand.</summary>
public static class DefaultAddressBook
{
    public const string Name = "Contacts";

    /// <summary>Made once however many requests ask at the same time, as the first calendar is
    /// (<see cref="DefaultCalendar"/>).</summary>
    public static async Task<AddressBook> GetOrCreateAsync(AppDbContext db, TimeProvider timeProvider, Guid userId, CancellationToken cancellationToken = default)
    {
        if (await FirstAsync(db, userId, cancellationToken) is { } first)
        {
            return first;
        }
        await DefaultCalendar.Creating.WaitAsync(cancellationToken);
        try
        {
            return await FirstAsync(db, userId, cancellationToken) ?? await CreateAsync(db, timeProvider, userId, cancellationToken);
        }
        finally
        {
            DefaultCalendar.Creating.Release();
        }
    }

    private static Task<AddressBook?> FirstAsync(AppDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.AddressBooks.Where(b => b.OwnerUserId == userId).OrderBy(b => b.CreatedAt).FirstOrDefaultAsync(cancellationToken);

    private static async Task<AddressBook> CreateAsync(AppDbContext db, TimeProvider timeProvider, Guid userId, CancellationToken cancellationToken)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var book = new AddressBook { Id = DefaultCalendar.IdFor(userId), OwnerUserId = userId, Name = Name, CreatedAt = now, UpdatedAt = now };
        db.AddressBooks.Add(book);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return book;
        }
        catch (DbUpdateException ex)
        {
            db.Entry(book).State = EntityState.Detached;
            return await FirstAsync(db, userId, cancellationToken)
                ?? throw new InvalidOperationException("The default address book could not be created.", ex);
        }
    }
}
