using System.Globalization;
using System.Text;
using CalendarIT.Application;
using CalendarIT.Domain;

namespace CalendarIT.Infrastructure.Contacts;

/// <summary>
/// Writing a vCard into a <see cref="Contact"/> row — shared by the API (<see cref="ContactService"/>)
/// and CardDAV, so a card is checked, sized and copied into the columns the same way whichever
/// way it came in.
/// </summary>
public static class ContactRows
{
    /// <summary>Largest vCard kept, as written (picture included). Phones send their contact
    /// pictures inside the card, a few hundred KB at most.</summary>
    public const int MaxVCardBytes = 512 * 1024;

    /// <summary>Longest resource name (the last part of a contact's CardDAV href).</summary>
    public const int MaxResourceNameLength = 1000;

    /// <summary>Gets a card from outside ready to store: a version we write, a name, and a size
    /// we keep — dropping its picture when that is what makes it too large
    /// (<paramref name="photoDropped"/>). False = not to be kept (an empty or oversized card).</summary>
    public static bool Prepare(VCardDocument card, out bool photoDropped)
    {
        photoDropped = false;
        card.Version = card.IsV4 ? "4.0" : "3.0";
        var fields = ContactCard.Read(card);
        if (fields.FullName is null)
        {
            if (ContactCard.DeriveFullName(fields) is not { } name)
            {
                return false; // nothing to call it by
            }
            card.Set("FN", VCardValue.Escape(name));
        }
        if (Size(card) > MaxVCardBytes)
        {
            if (!ContactCard.DropBinaries(card) || Size(card) > MaxVCardBytes)
            {
                return false;
            }
            photoDropped = true;
        }
        return true;
    }

    private static int Size(VCardDocument card) => Encoding.UTF8.GetByteCount(VCardWriter.Write(card));

    /// <summary>Writes the card into the row and refreshes the columns copied from it. A card
    /// whose content didn't change leaves the row — and its version — as it was. With
    /// <paramref name="stampRevision"/> REV is set to now (our edits); a client's card keeps its own.</summary>
    public static void Store(Contact contact, VCardDocument card, DateTime now, bool stampRevision = true)
    {
        if (stampRevision)
        {
            card.Set("REV", now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture));
        }
        var text = VCardWriter.Write(card);
        if (Encoding.UTF8.GetByteCount(text) > MaxVCardBytes)
        {
            throw new InvalidInputException("This contact is too large to keep. Remove its picture or some of its details.");
        }
        var hash = ContactCard.ContentHash(card);
        if (hash == contact.ContentHash && contact.VCard.Length > 0)
        {
            return; // nothing changed: the version (ETag) stays
        }
        var fields = ContactCard.Read(card);
        contact.VCard = text;
        contact.Version = card.IsV4 ? "4.0" : "3.0";
        contact.FullName = Clip(fields.FullName ?? ContactCard.DeriveFullName(fields) ?? string.Empty, 500)!;
        contact.GivenName = Clip(fields.GivenName, 200);
        contact.FamilyName = Clip(fields.FamilyName, 200);
        contact.Organization = Clip(fields.Organization, 300);
        contact.Email = Clip(fields.Emails.FirstOrDefault()?.Value, 320);
        contact.Phone = Clip(fields.Phones.FirstOrDefault()?.Value, 64);
        contact.VCardLength = text.Length;
        contact.IsGroup = IsGroup(card);
        contact.HasPhoto = ContactCard.ReadPhoto(card) is not null;
        contact.ContentHash = hash;
        contact.UpdatedAt = now;
    }

    /// <summary>A group card: vCard 4.0's KIND, or the X- property Apple's clients write in 3.0.</summary>
    public static bool IsGroup(VCardDocument card) =>
        card.All("KIND").Concat(card.All("X-ADDRESSBOOKSERVER-KIND"))
            .Any(p => p.Value.Trim().Equals("group", StringComparison.OrdinalIgnoreCase));

    public static VCardDocument Parse(Contact contact) =>
        VCardReader.Parse(contact.VCard, 1).FirstOrDefault() ?? new VCardDocument();

    /// <summary>The resource name a contact gets when no client chose one: its UID with .vcf
    /// (stored as the name itself; hrefs escape it) — unless that is taken in the address book,
    /// too long, or no single path segment, then a fresh one.</summary>
    public static string ResourceNameFor(string uid, ISet<string> taken)
    {
        var name = uid + ".vcf";
        if (name.Length > MaxResourceNameLength || name.Contains('/') || name.Contains('\\') || taken.Contains(name))
        {
            name = $"{Guid.NewGuid()}.vcf";
        }
        taken.Add(name);
        return name;
    }

    /// <summary>Microseconds: Postgres keeps no finer, and a version handed out must be the one stored.</summary>
    public static DateTime TruncateToMicroseconds(DateTime t) => new(t.Ticks - t.Ticks % 10, DateTimeKind.Utc);

    public static string? Clip(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];
}
