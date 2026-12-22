using System.ComponentModel.DataAnnotations;

namespace CalendarIT.Application.Contacts;

/// <summary>An address book as the client sees it.</summary>
public sealed record AddressBookDto(Guid Id, string Name, string? Color, int ContactCount, DateTimeOffset UpdatedAt);

/// <summary>Create/rename payload for an address book.</summary>
public sealed class SaveAddressBookRequest
{
    /// <summary>Create only: the id an offline client chose. Null = the server picks one.</summary>
    public Guid? Id { get; init; }

    [Required, MaxLength(200)]
    public string Name { get; init; } = string.Empty;

    /// <summary>Hex color (#rrggbb); null = none.</summary>
    [MaxLength(32)]
    public string? Color { get; init; }
}

/// <summary>A contact in a list: what is needed to show, sort and search it.</summary>
public sealed record ContactSummaryDto(
    Guid Id,
    Guid AddressBookId,
    string FullName,
    string? GivenName,
    string? FamilyName,
    string? Organization,
    string? Email,
    string? Phone,
    bool HasPhoto,
    DateTimeOffset UpdatedAt);

/// <summary>An email address, phone number or web address, with its label.</summary>
public sealed class ContactValue
{
    [Required, MaxLength(1000)]
    public string Value { get; init; } = string.Empty;

    /// <summary>"home", "work", "mobile", "fax", "home fax", "work fax", "pager", "main", any
    /// other text for a custom label, or null for none.</summary>
    [MaxLength(64)]
    public string? Label { get; init; }
}

/// <summary>A postal address (vCard ADR), with its label ("home", "work", custom, or null).</summary>
public sealed class ContactAddress
{
    [MaxLength(64)]
    public string? Label { get; init; }

    [MaxLength(200)]
    public string? PoBox { get; init; }

    /// <summary>Extended address: apartment, suite, floor.</summary>
    [MaxLength(200)]
    public string? Extended { get; init; }

    [MaxLength(500)]
    public string? Street { get; init; }

    [MaxLength(200)]
    public string? City { get; init; }

    [MaxLength(200)]
    public string? Region { get; init; }

    [MaxLength(64)]
    public string? PostalCode { get; init; }

    [MaxLength(200)]
    public string? Country { get; init; }
}

/// <summary>The fields of a contact the web edits. Everything else in the vCard (photos aside,
/// which have their own endpoints) is kept as it is.</summary>
public class ContactFields
{
    public const int MaxValues = 50;

    /// <summary>The name as shown (vCard FN). Empty = made from the name parts, else the
    /// organization, else the first email address or phone number.</summary>
    [MaxLength(500)]
    public string? FullName { get; init; }

    [MaxLength(100)]
    public string? Prefix { get; init; }

    [MaxLength(200)]
    public string? GivenName { get; init; }

    [MaxLength(200)]
    public string? MiddleName { get; init; }

    [MaxLength(200)]
    public string? FamilyName { get; init; }

    [MaxLength(100)]
    public string? Suffix { get; init; }

    [MaxLength(200)]
    public string? Nickname { get; init; }

    [MaxLength(300)]
    public string? Organization { get; init; }

    [MaxLength(300)]
    public string? Department { get; init; }

    [MaxLength(300)]
    public string? JobTitle { get; init; }

    /// <summary>"YYYY-MM-DD", or "--MM-DD" for a birthday without a year.</summary>
    [MaxLength(10)]
    public string? Birthday { get; init; }

    [MaxLength(8000)]
    public string? Note { get; init; }

    [MaxLength(MaxValues)]
    public IReadOnlyList<ContactValue> Emails { get; init; } = [];

    [MaxLength(MaxValues)]
    public IReadOnlyList<ContactValue> Phones { get; init; } = [];

    [MaxLength(MaxValues)]
    public IReadOnlyList<ContactAddress> Addresses { get; init; } = [];

    [MaxLength(MaxValues)]
    public IReadOnlyList<ContactValue> Urls { get; init; } = [];
}

/// <summary>A whole contact as the client sees it.</summary>
public sealed class ContactDto : ContactFields
{
    public Guid Id { get; init; }

    public Guid AddressBookId { get; init; }

    public bool HasPhoto { get; init; }

    public DateTimeOffset UpdatedAt { get; init; }

    /// <summary>Send it back as <see cref="SaveContactRequest.BaseVersion"/> on an edit.</summary>
    public string? Version { get; init; }
}

/// <summary>Create/edit payload for a contact.</summary>
public sealed class SaveContactRequest : ContactFields
{
    /// <summary>Create only: the id the new contact gets, chosen by an offline client. Null = the
    /// server picks one. Ignored on edit.</summary>
    public Guid? Id { get; init; }

    /// <summary>Edit only: the <see cref="ContactDto.Version"/> the edit was made on. When the contact
    /// has changed since, the edit is refused (409). Null = not checked.</summary>
    [MaxLength(32)]
    public string? BaseVersion { get; init; }

    /// <summary>Null on create = the default address book; on edit = stays where it is.</summary>
    public Guid? AddressBookId { get; init; }
}

/// <summary>Outcome of a .vcf import.</summary>
/// <param name="Imported">New contacts added.</param>
/// <param name="Updated">Contacts already there (same UID) that the file changed.</param>
/// <param name="Skipped">Cards already there unchanged, identical copies, and cards that
/// couldn't be read or were too large.</param>
/// <param name="PhotosDropped">Contacts imported without their picture, which was too large.</param>
public sealed record ContactImportResult(int Imported, int Updated, int Skipped, int PhotosDropped);

/// <summary>A contact's picture.</summary>
public sealed record ContactPhoto(byte[] Data, string ContentType);

/// <summary>The user's address books and contacts.</summary>
public interface IContactService
{
    /// <summary>Adds the contacts of a backup that aren't in the address book yet; those that are
    /// stay as they are.</summary>
    Task<(int Added, int Skipped)> RestoreAsync(
        Guid userId, byte[] file, Guid addressBookId, CancellationToken cancellationToken = default);

    /// <summary>The user's address books — creating the first ("Contacts") when there is none.</summary>
    Task<IReadOnlyList<AddressBookDto>> ListAddressBooksAsync(Guid userId, CancellationToken cancellationToken = default);

    Task<AddressBookDto> CreateAddressBookAsync(Guid userId, SaveAddressBookRequest request, CancellationToken cancellationToken = default);

    Task<AddressBookDto?> UpdateAddressBookAsync(Guid userId, Guid addressBookId, SaveAddressBookRequest request, CancellationToken cancellationToken = default);

    /// <summary>Deletes the address book and its contacts.</summary>
    Task<bool> DeleteAddressBookAsync(Guid userId, Guid addressBookId, CancellationToken cancellationToken = default);

    /// <summary>The user's contacts — of one address book, or of all of them.</summary>
    Task<IReadOnlyList<ContactSummaryDto>> ListAsync(Guid userId, Guid? addressBookId, CancellationToken cancellationToken = default);

    Task<ContactDto?> GetAsync(Guid userId, Guid contactId, CancellationToken cancellationToken = default);

    Task<ContactDto> CreateAsync(Guid userId, SaveContactRequest request, CancellationToken cancellationToken = default);

    /// <summary>Changes only the vCard properties whose value changed. Null when it isn't the user's.</summary>
    Task<ContactDto?> UpdateAsync(Guid userId, Guid contactId, SaveContactRequest request, CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(Guid userId, Guid contactId, CancellationToken cancellationToken = default);

    /// <summary>A contact from a whole vCard, as a device wrote it (the app's sync): one card,
    /// taken like a CardDAV PUT. <paramref name="id"/> is a client-chosen id (null: a new one).</summary>
    Task<ContactDto> CreateFromVCardAsync(Guid userId, Guid? id, Guid? addressBookId, string vcard, CancellationToken cancellationToken = default);

    /// <summary>Replaces a contact's vCard with one a device wrote (its UID is kept), moving it when
    /// <paramref name="addressBookId"/> names another address book. Null when it isn't the user's.</summary>
    Task<ContactDto?> ReplaceVCardAsync(Guid userId, Guid contactId, Guid? addressBookId, string vcard, CancellationToken cancellationToken = default);

    /// <summary>The embedded picture, when it is a PNG, JPEG, GIF or WebP image.</summary>
    Task<ContactPhoto?> GetPhotoAsync(Guid userId, Guid contactId, CancellationToken cancellationToken = default);

    /// <summary>Replaces the picture; throws <see cref="InvalidInputException"/> when the bytes
    /// aren't such an image or are too large.</summary>
    Task<ContactDto?> SetPhotoAsync(Guid userId, Guid contactId, byte[] data, CancellationToken cancellationToken = default);

    Task<ContactDto?> ClearPhotoAsync(Guid userId, Guid contactId, CancellationToken cancellationToken = default);

    /// <summary>One .vcf with the contacts of an address book, or of all of them. Null when the
    /// address book isn't the user's.</summary>
    Task<string?> ExportAsync(Guid userId, Guid? addressBookId, CancellationToken cancellationToken = default);

    Task<string?> ExportContactAsync(Guid userId, Guid contactId, CancellationToken cancellationToken = default);

    /// <summary>
    /// Adds the cards of a .vcf file to an address book: a new one when
    /// <paramref name="newAddressBookName"/> is given, else <paramref name="addressBookId"/>,
    /// else the default. A card whose UID is already there updates that contact; one without a
    /// UID is added, unless an identical copy is already there.
    /// </summary>
    Task<ContactImportResult> ImportAsync(
        Guid userId,
        byte[] file,
        Guid? addressBookId = null,
        string? newAddressBookName = null,
        CancellationToken cancellationToken = default);
}
