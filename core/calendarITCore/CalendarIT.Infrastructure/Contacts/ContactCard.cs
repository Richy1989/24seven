using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using CalendarIT.Application;
using CalendarIT.Application.Contacts;

namespace CalendarIT.Infrastructure.Contacts;

/// <summary>
/// Between a vCard and the fields the web edits. <see cref="Read"/> takes the fields out;
/// <see cref="Apply"/> writes changed fields back, touching only the properties of a field whose
/// value changed — a list item that stayed keeps its property as it was (parameters, PREF,
/// Apple label group), and everything the server doesn't model stays put.
/// </summary>
public static class ContactCard
{
    public const string ProdId = "-//CalendarIT//24seven//EN";

    // --- Reading ---------------------------------------------------------------------------

    public static ContactFields Read(VCardDocument card)
    {
        var n = card.First("N")?.Components ?? [];
        var org = card.First("ORG")?.Components ?? [];
        return new ContactFields
        {
            FullName = NullIfBlank(card.First("FN")?.Text),
            FamilyName = NullIfBlank(At(n, 0)),
            GivenName = NullIfBlank(At(n, 1)),
            MiddleName = NullIfBlank(At(n, 2)),
            Prefix = NullIfBlank(At(n, 3)),
            Suffix = NullIfBlank(At(n, 4)),
            Nickname = NullIfBlank(card.First("NICKNAME")?.Text),
            Organization = NullIfBlank(At(org, 0)),
            Department = NullIfBlank(At(org, 1)),
            JobTitle = NullIfBlank(card.First("TITLE")?.Text),
            Birthday = card.First("BDAY") is { } bday ? ReadBirthday(bday) : null,
            Note = NullIfBlank(card.First("NOTE")?.Text),
            Emails = Values(card, "EMAIL").Select(u => u.Item).ToList(),
            Phones = Values(card, "TEL").Select(u => u.Item).ToList(),
            Urls = Values(card, "URL").Select(u => u.Item).ToList(),
            Addresses = Addresses(card).Select(u => u.Item).ToList(),
        };
    }

    private static string? At(IReadOnlyList<string> parts, int i) => i < parts.Count ? parts[i] : null;

    private static string? NullIfBlank(string? s) => string.IsNullOrWhiteSpace(s) ? null : s.Trim();

    /// <summary>A property and the Apple label lines of its group (itemN.X-ABLabel), which move with it.</summary>
    private sealed record Unit<T>(T Item, VCardProperty Property, List<VCardProperty> Siblings);

    private static List<Unit<ContactValue>> Values(VCardDocument card, string name)
    {
        var units = new List<Unit<ContactValue>>();
        foreach (var property in card.All(name))
        {
            var value = property.Text.Trim();
            if (name == "TEL" && value.StartsWith("tel:", StringComparison.OrdinalIgnoreCase))
            {
                value = value[4..];
            }
            if (value.Length == 0)
            {
                continue;
            }
            var siblings = Siblings(card, property);
            units.Add(new Unit<ContactValue>(new ContactValue { Value = value, Label = ReadLabel(name, property, siblings) }, property, siblings));
        }
        return PreferredFirst(units);
    }

    private static List<Unit<ContactAddress>> Addresses(VCardDocument card)
    {
        var units = new List<Unit<ContactAddress>>();
        foreach (var property in card.All("ADR"))
        {
            var c = property.Components;
            var address = new ContactAddress
            {
                Label = null,
                PoBox = NullIfBlank(At(c, 0)),
                Extended = NullIfBlank(At(c, 1)),
                Street = NullIfBlank(At(c, 2)),
                City = NullIfBlank(At(c, 3)),
                Region = NullIfBlank(At(c, 4)),
                PostalCode = NullIfBlank(At(c, 5)),
                Country = NullIfBlank(At(c, 6)),
            };
            if (address is { PoBox: null, Extended: null, Street: null, City: null, Region: null, PostalCode: null, Country: null })
            {
                continue;
            }
            var siblings = Siblings(card, property);
            units.Add(new Unit<ContactAddress>(
                new ContactAddress
                {
                    Label = ReadLabel("ADR", property, siblings),
                    PoBox = address.PoBox, Extended = address.Extended, Street = address.Street, City = address.City,
                    Region = address.Region, PostalCode = address.PostalCode, Country = address.Country,
                },
                property, siblings));
        }
        return PreferredFirst(units);
    }

    private static List<VCardProperty> Siblings(VCardDocument card, VCardProperty property) =>
        property.Group is null
            ? []
            : card.Properties.Where(p => p != property && p.Group == property.Group
                && p.Name.StartsWith("X-AB", StringComparison.OrdinalIgnoreCase)).ToList();

    /// <summary>The preferred item (TYPE=PREF, or the lowest PREF=n) first; the rest in file order.</summary>
    private static List<Unit<T>> PreferredFirst<T>(List<Unit<T>> units)
    {
        var preferred = units
            .Select((u, i) => (u, i, rank: Pref(u.Property)))
            .Where(x => x.rank < int.MaxValue)
            .OrderBy(x => x.rank).ThenBy(x => x.i)
            .Select(x => x.u)
            .FirstOrDefault();
        if (preferred is null || units[0] == preferred)
        {
            return units;
        }
        return [preferred, .. units.Where(u => u != preferred)];
    }

    private static int Pref(VCardProperty property)
    {
        if (property.HasParam("TYPE", "PREF"))
        {
            return 1;
        }
        return property.Param("PREF").Select(v => int.TryParse(v, out var n) ? n : int.MaxValue).DefaultIfEmpty(int.MaxValue).Min();
    }

    /// <summary>Types that say nothing a person would call a label.</summary>
    private static readonly HashSet<string> NoLabelTypes =
        ["pref", "voice", "internet", "x400", "msg", "text", "x-internet", "postal", "parcel", "dom", "intl"];

    private static string? ReadLabel(string name, VCardProperty property, List<VCardProperty> siblings)
    {
        var types = property.Param("TYPE")
            .SelectMany(t => t.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries))
            .Select(t => t.ToLowerInvariant())
            .ToHashSet();
        if (name == "TEL")
        {
            if (types.Contains("fax"))
            {
                return types.Contains("home") ? "home fax" : types.Contains("work") ? "work fax" : "fax";
            }
            if (types.Contains("cell") || types.Contains("iphone"))
            {
                return "mobile";
            }
            if (types.Contains("pager"))
            {
                return "pager";
            }
            if (types.Contains("main"))
            {
                return "main";
            }
        }
        if (types.Contains("home"))
        {
            return "home";
        }
        if (types.Contains("work"))
        {
            return "work";
        }
        if (siblings.FirstOrDefault(s => s.Name == "X-ABLABEL") is { } label)
        {
            return AppleLabel(label.Text);
        }
        return types.Except(NoLabelTypes).FirstOrDefault(t => !t.StartsWith("x-", StringComparison.Ordinal)) is { } other
            ? other
            : null;
    }

    /// <summary>Apple's built-in labels are written "_$!&lt;Mobile&gt;!$_".</summary>
    private static string? AppleLabel(string text)
    {
        var t = text.Trim();
        if (t.StartsWith("_$!<", StringComparison.Ordinal) && t.EndsWith(">!$_", StringComparison.Ordinal))
        {
            t = t[4..^4].ToLowerInvariant() switch
            {
                "mobile" => "mobile",
                "homefax" => "home fax",
                "workfax" => "work fax",
                "other" => "other",
                var x => x,
            };
        }
        return NullIfBlank(t);
    }

    private static string? ReadBirthday(VCardProperty property)
    {
        if (property.HasParam("VALUE", "text"))
        {
            return null;
        }
        var value = property.Value.Trim();
        var t = value.IndexOf('T');
        if (t >= 0)
        {
            value = value[..t];
        }
        if (value.StartsWith("--", StringComparison.Ordinal))
        {
            var md = value[2..].Replace("-", string.Empty);
            return md.Length == 4 && TryDate(2000, md[..2], md[2..], out _) ? $"--{md[..2]}-{md[2..]}" : null;
        }
        var digits = value.Replace("-", string.Empty);
        if (digits.Length != 8 || !int.TryParse(digits[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var year))
        {
            return null;
        }
        var omitYear = property.Param("X-APPLE-OMIT-YEAR").FirstOrDefault();
        if (omitYear is not null && omitYear == digits[..4])
        {
            return TryDate(2000, digits[4..6], digits[6..], out _) ? $"--{digits[4..6]}-{digits[6..]}" : null;
        }
        return TryDate(year, digits[4..6], digits[6..], out _) ? $"{digits[..4]}-{digits[4..6]}-{digits[6..]}" : null;
    }

    private static bool TryDate(int year, string month, string day, out DateOnly date)
    {
        date = default;
        return int.TryParse(month, NumberStyles.None, CultureInfo.InvariantCulture, out var m)
            && int.TryParse(day, NumberStyles.None, CultureInfo.InvariantCulture, out var d)
            && year is >= 1 and <= 9999 && m is >= 1 and <= 12 && d >= 1 && d <= DateTime.DaysInMonth(year, m)
            && (date = new DateOnly(year, m, d)) != default;
    }

    /// <summary>The birthday the caller sent, checked: "YYYY-MM-DD" or "--MM-DD". Throws
    /// <see cref="InvalidInputException"/> otherwise.</summary>
    public static string? CheckBirthday(string? birthday)
    {
        if (string.IsNullOrWhiteSpace(birthday))
        {
            return null;
        }
        var b = birthday.Trim();
        var ok = b.Length == 7 && b.StartsWith("--", StringComparison.Ordinal) && b[4] == '-' && TryDate(2000, b[2..4], b[5..], out _)
            || b.Length == 10 && b[4] == '-' && b[7] == '-'
                && int.TryParse(b[..4], NumberStyles.None, CultureInfo.InvariantCulture, out var y) && TryDate(y, b[5..7], b[8..], out _);
        return ok ? b : throw new InvalidInputException("A birthday is a date: YYYY-MM-DD, or --MM-DD without the year.");
    }

    // --- Writing ---------------------------------------------------------------------------

    /// <summary>Writes into <paramref name="card"/> each field of <paramref name="wanted"/> that
    /// differs from what the card holds. The full name must already be decided (never empty).</summary>
    public static void Apply(VCardDocument card, ContactFields wanted)
    {
        var have = Read(card);
        var v4 = card.IsV4;

        if (have.FullName != wanted.FullName)
        {
            card.Set("FN", wanted.FullName is null ? null : VCardValue.Escape(wanted.FullName));
        }
        if (have.FamilyName != wanted.FamilyName || have.GivenName != wanted.GivenName || have.MiddleName != wanted.MiddleName
            || have.Prefix != wanted.Prefix || have.Suffix != wanted.Suffix || card.First("N") is null)
        {
            card.Set("N", VCardValue.JoinComponents([wanted.FamilyName, wanted.GivenName, wanted.MiddleName, wanted.Prefix, wanted.Suffix]));
        }
        if (have.Nickname != wanted.Nickname)
        {
            card.Set("NICKNAME", Text(wanted.Nickname));
        }
        if (have.Organization != wanted.Organization || have.Department != wanted.Department)
        {
            // Units below the department (ORG:Company;Dept;Team) are kept.
            var parts = (card.First("ORG")?.Components ?? []).ToList();
            while (parts.Count < 2)
            {
                parts.Add(string.Empty);
            }
            parts[0] = wanted.Organization ?? string.Empty;
            parts[1] = wanted.Department ?? string.Empty;
            while (parts.Count > 1 && parts[^1].Length == 0)
            {
                parts.RemoveAt(parts.Count - 1);
            }
            card.Set("ORG", parts.All(p => p.Length == 0) ? null : VCardValue.JoinComponents(parts));
        }
        if (have.JobTitle != wanted.JobTitle)
        {
            card.Set("TITLE", Text(wanted.JobTitle));
        }
        if (have.Note != wanted.Note)
        {
            card.Set("NOTE", Text(wanted.Note));
        }
        if (have.Birthday != wanted.Birthday)
        {
            card.RemoveAll("BDAY");
            if (wanted.Birthday is { } b)
            {
                card.Properties.Add(WriteBirthday(b, v4));
            }
        }

        ApplyList(card, "EMAIL", Values(card, "EMAIL"), Clean(wanted.Emails),
            (a, b) => a.Value == b.Value && SameLabel(a.Label, b.Label),
            item => new VCardProperty("EMAIL", VCardValue.Escape(item.Value)), item => item.Label, v4);
        ApplyList(card, "TEL", Values(card, "TEL"), Clean(wanted.Phones),
            (a, b) => a.Value == b.Value && SameLabel(a.Label, b.Label),
            item => new VCardProperty("TEL", item.Value), item => item.Label, v4);
        ApplyList(card, "URL", Values(card, "URL"), Clean(wanted.Urls),
            (a, b) => a.Value == b.Value && SameLabel(a.Label, b.Label),
            item => new VCardProperty("URL", item.Value), item => item.Label, v4);
        ApplyList(card, "ADR", Addresses(card), Clean(wanted.Addresses), SameAddress,
            item => new VCardProperty("ADR", VCardValue.JoinComponents(
                [item.PoBox, item.Extended, item.Street, item.City, item.Region, item.PostalCode, item.Country])),
            item => item.Label, v4);
    }

    private static string? Text(string? value) => value is null ? null : VCardValue.Escape(value);

    private static bool SameLabel(string? a, string? b) => string.Equals(a, b, StringComparison.OrdinalIgnoreCase);

    private static bool SameAddress(ContactAddress a, ContactAddress b) =>
        SameLabel(a.Label, b.Label) && a.PoBox == b.PoBox && a.Extended == b.Extended && a.Street == b.Street
        && a.City == b.City && a.Region == b.Region && a.PostalCode == b.PostalCode && a.Country == b.Country;

    /// <summary>Trimmed values, blank ones dropped — what <see cref="Read"/> would give back.</summary>
    public static List<ContactValue> Clean(IEnumerable<ContactValue>? values) =>
        (values ?? [])
            .Select(v => new ContactValue { Value = v.Value?.Trim() ?? string.Empty, Label = NormalizeLabel(v.Label) })
            .Where(v => v.Value.Length > 0)
            .ToList();

    public static List<ContactAddress> Clean(IEnumerable<ContactAddress>? addresses) =>
        (addresses ?? [])
            .Select(a => new ContactAddress
            {
                Label = NormalizeLabel(a.Label),
                PoBox = NullIfBlank(a.PoBox), Extended = NullIfBlank(a.Extended), Street = NullIfBlank(a.Street),
                City = NullIfBlank(a.City), Region = NullIfBlank(a.Region), PostalCode = NullIfBlank(a.PostalCode),
                Country = NullIfBlank(a.Country),
            })
            .Where(a => a is not { PoBox: null, Extended: null, Street: null, City: null, Region: null, PostalCode: null, Country: null })
            .ToList();

    private static string? NormalizeLabel(string? label)
    {
        var l = NullIfBlank(label);
        return l is null ? null : KnownLabels.Contains(l.ToLowerInvariant()) ? l.ToLowerInvariant() : l;
    }

    private static readonly HashSet<string> KnownLabels = ["home", "work", "mobile", "fax", "home fax", "work fax", "pager", "main", "other"];

    /// <summary>Rewrites the properties of one list field when the list changed: items that
    /// stayed keep their property, new ones are written, and the list takes the place of the old one.</summary>
    private static void ApplyList<T>(
        VCardDocument card, string name, List<Unit<T>> have, List<T> wanted, Func<T, T, bool> same,
        Func<T, VCardProperty> create, Func<T, string?> label, bool v4)
    {
        if (have.Count == wanted.Count && have.Zip(wanted).All(p => same(p.First.Item, p.Second)))
        {
            return;
        }
        var at = card.Properties.FindIndex(p => p.Name == name);
        var removed = card.All(name).ToList();
        foreach (var property in removed)
        {
            var siblings = Siblings(card, property);
            card.Properties.Remove(property);
            card.Properties.RemoveAll(siblings.Contains);
        }
        at = at < 0 ? card.Properties.Count : Math.Min(at, card.Properties.Count);
        var pool = have.ToList();
        foreach (var item in wanted)
        {
            var kept = pool.FirstOrDefault(u => same(u.Item, item));
            List<VCardProperty> lines;
            if (kept is not null)
            {
                pool.Remove(kept);
                lines = [kept.Property, .. kept.Siblings];
            }
            else
            {
                lines = Labelled(card, create(item), name, label(item), v4);
            }
            card.Properties.InsertRange(at, lines);
            at += lines.Count;
        }
    }

    /// <summary>A new list property with its label: a known one as TYPE, any other text in an
    /// Apple label group (itemN.X-ABLabel), which iOS, macOS and DAVx⁵ read.</summary>
    private static List<VCardProperty> Labelled(VCardDocument card, VCardProperty property, string name, string? label, bool v4)
    {
        string[] types = (name, label) switch
        {
            (_, null) => [],
            ("TEL", "mobile") => ["CELL"],
            ("TEL", "fax") => ["FAX"],
            ("TEL", "home fax") => ["HOME", "FAX"],
            ("TEL", "work fax") => ["WORK", "FAX"],
            ("TEL", "pager") => ["PAGER"],
            ("TEL", "main") => ["MAIN"],
            (_, "home") => ["HOME"],
            (_, "work") => ["WORK"],
            _ => [],
        };
        if (name == "EMAIL" && !v4)
        {
            types = ["INTERNET", .. types];
        }
        if (types.Length > 0)
        {
            property.SetParam("TYPE", v4 ? types.Select(t => t.ToLowerInvariant()).ToArray() : types);
        }
        var known = label is null || types.Length > (name == "EMAIL" && !v4 ? 1 : 0);
        if (known)
        {
            return [property];
        }
        var group = NextGroup(card);
        property.Group = group;
        var text = label == "other" ? "_$!<Other>!$_" : label!;
        return [property, new VCardProperty("X-ABLABEL", VCardValue.Escape(text), group)];
    }

    private static string NextGroup(VCardDocument card)
    {
        var used = card.Properties.Select(p => p.Group).Where(g => g is not null).ToHashSet(StringComparer.OrdinalIgnoreCase);
        for (var i = 1; ; i++)
        {
            if (!used.Contains($"item{i}"))
            {
                return $"item{i}";
            }
        }
    }

    private static VCardProperty WriteBirthday(string birthday, bool v4)
    {
        if (birthday.StartsWith("--", StringComparison.Ordinal))
        {
            var md = birthday[2..].Replace("-", string.Empty);
            if (v4)
            {
                return new VCardProperty("BDAY", $"--{md}");
            }
            // 3.0 has no date without a year; Apple's marker year is what iOS, macOS and DAVx⁵ read.
            return new VCardProperty("BDAY", $"1604-{md[..2]}-{md[2..]}", null,
                [new VCardParameter("X-APPLE-OMIT-YEAR", ["1604"])]);
        }
        return new VCardProperty("BDAY", v4 ? birthday.Replace("-", string.Empty) : birthday);
    }

    // --- Photos ----------------------------------------------------------------------------

    /// <summary>The card's embedded picture, when it is one of the image types served; a picture
    /// given by URL isn't fetched.</summary>
    public static ContactPhoto? ReadPhoto(VCardDocument card)
    {
        foreach (var property in card.All("PHOTO"))
        {
            var value = property.Value.Trim();
            byte[]? data = null;
            if (value.StartsWith("data:", StringComparison.OrdinalIgnoreCase))
            {
                var comma = value.IndexOf(',');
                if (comma > 0 && value[..comma].EndsWith(";base64", StringComparison.OrdinalIgnoreCase))
                {
                    data = FromBase64(value[(comma + 1)..]);
                }
            }
            else if (property.HasParam("ENCODING", "b") || property.HasParam("ENCODING", "BASE64"))
            {
                data = FromBase64(value);
            }
            if (data is not null && ImageSignatures.Detect(data) is { } contentType)
            {
                return new ContactPhoto(data, contentType);
            }
        }
        return null;
    }

    private static byte[]? FromBase64(string value)
    {
        try
        {
            return Convert.FromBase64String(string.Concat(value.Where(c => !char.IsWhiteSpace(c))));
        }
        catch (FormatException)
        {
            return null;
        }
    }

    public static void SetPhoto(VCardDocument card, ContactPhoto? photo)
    {
        var at = card.Properties.FindIndex(p => p.Name == "PHOTO");
        card.RemoveAll("PHOTO");
        if (photo is null)
        {
            return;
        }
        var base64 = Convert.ToBase64String(photo.Data);
        var property = card.IsV4
            ? new VCardProperty("PHOTO", $"data:{photo.ContentType};base64,{base64}")
            : new VCardProperty("PHOTO", base64, null,
                [new VCardParameter("ENCODING", ["b"]), new VCardParameter("TYPE", [photo.ContentType["image/".Length..].ToUpperInvariant()])]);
        card.Properties.Insert(at < 0 ? card.Properties.Count : at, property);
    }

    /// <summary>Drops pictures, logos, sounds and keys — what makes a card too large to keep.</summary>
    public static bool DropBinaries(VCardDocument card) =>
        card.Properties.RemoveAll(p => p.Name is "PHOTO" or "LOGO" or "SOUND" or "KEY") > 0;

    // --- Whole cards -----------------------------------------------------------------------

    /// <summary>The name a card shows when its FN is empty: the name parts, else the
    /// organization, else the first email address or phone number.</summary>
    public static string? DeriveFullName(ContactFields fields)
    {
        var name = string.Join(' ', new[] { fields.Prefix, fields.GivenName, fields.MiddleName, fields.FamilyName, fields.Suffix }
            .Where(p => !string.IsNullOrWhiteSpace(p)).Select(p => p!.Trim()));
        return NullIfBlank(fields.FullName) ?? NullIfBlank(name) ?? NullIfBlank(fields.Nickname) ?? NullIfBlank(fields.Organization)
            ?? fields.Emails.FirstOrDefault()?.Value ?? fields.Phones.FirstOrDefault()?.Value;
    }

    /// <summary>SHA-256 of the card without what differs between two copies of one contact
    /// (UID, REV, PRODID, Apple's own id).</summary>
    public static string ContentHash(VCardDocument card)
    {
        var copy = new VCardDocument();
        copy.Properties.AddRange(card.Properties.Where(p => p.Name is not ("UID" or "REV" or "PRODID" or "X-ABUID")));
        return Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(VCardWriter.Write(copy))));
    }
}

/// <summary>Which image a byte string is, by its signature — the declared type of an image from
/// outside is only a claim.</summary>
public static class ImageSignatures
{
    public static string? Detect(ReadOnlySpan<byte> bytes)
    {
        if (bytes.StartsWith((byte[])[0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A]))
        {
            return "image/png";
        }
        if (bytes.StartsWith((byte[])[0xFF, 0xD8, 0xFF]))
        {
            return "image/jpeg";
        }
        if (bytes.StartsWith("GIF87a"u8) || bytes.StartsWith("GIF89a"u8))
        {
            return "image/gif";
        }
        if (bytes.Length >= 12 && bytes[..4].SequenceEqual("RIFF"u8) && bytes.Slice(8, 4).SequenceEqual("WEBP"u8))
        {
            return "image/webp";
        }
        return null;
    }
}
