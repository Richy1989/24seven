namespace CalendarIT.Domain;

/// <summary>
/// A named collection of contacts owned by a user — a CardDAV address book. Like calendars, an
/// account may have several; the first one ("Contacts") is created on demand.
/// </summary>
public class AddressBook
{
    public Guid Id { get; set; }

    public Guid OwnerUserId { get; set; }

    public string Name { get; set; } = "Contacts";

    /// <summary>Hex color shown next to the address book; null = the theme's.</summary>
    public string? Color { get; set; }

    public DateTime CreatedAt { get; set; }

    public DateTime UpdatedAt { get; set; }

    public ICollection<Contact> Contacts { get; set; } = new List<Contact>();
}

/// <summary>
/// One contact: a vCard. The vCard text is the source of truth — it holds everything a phone or
/// another client wrote, including what this server doesn't model (photos, X- properties,
/// groups) — and edits replace only the properties whose value changed. The other columns are
/// copies of a few fields for listing, sorting and duplicate checks.
/// </summary>
public class Contact
{
    public Guid Id { get; set; }

    public Guid AddressBookId { get; set; }

    /// <summary>vCard UID — unique per address book (RFC 6352 no-uid-conflict).</summary>
    public string Uid { get; set; } = string.Empty;

    /// <summary>The last part of its CardDAV href, as the client that created it named it
    /// (most use "{UID}.vcf", some their own). Unique per address book.</summary>
    public string ResourceName { get; set; } = string.Empty;

    /// <summary>The whole vCard, as the server writes it (folded, CRLF). Version 3.0 or 4.0; a
    /// 2.1 card is upgraded to 3.0 when it arrives (no CardDAV client reads 2.1).</summary>
    public string VCard { get; set; } = string.Empty;

    /// <summary>"3.0" or "4.0" — the version <see cref="VCard"/> is written in.</summary>
    public string Version { get; set; } = "3.0";

    /// <summary>FN — the name as shown.</summary>
    public string FullName { get; set; } = string.Empty;

    public string? GivenName { get; set; }

    public string? FamilyName { get; set; }

    public string? Organization { get; set; }

    /// <summary>The first (or preferred) email address.</summary>
    public string? Email { get; set; }

    /// <summary>The first (or preferred) phone number.</summary>
    public string? Phone { get; set; }

    /// <summary>Whether the card carries an embedded picture.</summary>
    public bool HasPhoto { get; set; }

    /// <summary>A contact group (KIND:group, or Apple's X-ADDRESSBOOKSERVER-KIND) rather than
    /// someone: kept for the CardDAV clients that made it, not listed as a contact.</summary>
    public bool IsGroup { get; set; }

    /// <summary>Length of <see cref="VCard"/>, for the account's storage limit.</summary>
    public int VCardLength { get; set; }

    /// <summary>SHA-256 (hex) of the card without UID/REV/PRODID: two imports of the same card
    /// without a UID are recognised as the same contact by it.</summary>
    public string ContentHash { get; set; } = string.Empty;

    public DateTime CreatedAt { get; set; }

    /// <summary>Bumped on every change (to microseconds): the CardDAV ETag and the app's version.</summary>
    public DateTime UpdatedAt { get; set; }

    public AddressBook? AddressBook { get; set; }
}

/// <summary>
/// A contact that left an address book — deleted, or moved to another one. CardDAV incremental
/// sync and the app sync API report it as gone. Written automatically on save
/// (<c>AppDbContext</c>), pruned after 61 days like <see cref="DeletedResource"/>.
/// </summary>
public class DeletedContact
{
    public Guid Id { get; set; }

    public Guid AddressBookId { get; set; }

    public string Uid { get; set; } = string.Empty;

    public Guid ContactId { get; set; }

    /// <summary>The resource name it had there — what CardDAV reports as gone.</summary>
    public string ResourceName { get; set; } = string.Empty;

    public DateTime DeletedAtUtc { get; set; }
}
