using System.Text;

namespace CalendarIT.Infrastructure.Contacts;

/// <summary>
/// Reads vCard files (2.1, 3.0, 4.0; one or many cards). Lenient the way exports need — bare
/// 2.1 parameters, quoted-printable with soft breaks, other character sets, blank lines — and
/// never throws: a line it can't read is skipped. A 2.1 card comes out as 3.0, decoded and
/// re-escaped, since no CardDAV client reads 2.1. Cards nested inside a card (2.1 AGENT) are
/// dropped.
/// </summary>
public static class VCardReader
{
    /// <summary>Properties kept per card at most — a real card has a few dozen.</summary>
    public const int MaxProperties = 1000;

    static VCardReader() => Encoding.RegisterProvider(CodePagesEncodingProvider.Instance);

    /// <summary>The text of a file: by its byte-order mark, else UTF-8 when it is valid UTF-8,
    /// else Windows-1252 (what Outlook and older Windows exports are written in).</summary>
    public static string Decode(byte[] bytes)
    {
        if (bytes.AsSpan().StartsWith((byte[])[0xEF, 0xBB, 0xBF]))
        {
            return Encoding.UTF8.GetString(bytes, 3, bytes.Length - 3);
        }
        if (bytes.AsSpan().StartsWith((byte[])[0xFF, 0xFE]))
        {
            return Encoding.Unicode.GetString(bytes, 2, bytes.Length - 2);
        }
        if (bytes.AsSpan().StartsWith((byte[])[0xFE, 0xFF]))
        {
            return Encoding.BigEndianUnicode.GetString(bytes, 2, bytes.Length - 2);
        }
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(bytes);
        }
        catch (DecoderFallbackException)
        {
            return Encoding.GetEncoding(1252).GetString(bytes);
        }
    }

    /// <summary>Every card in <paramref name="text"/>, up to <paramref name="maxCards"/>.</summary>
    public static List<VCardDocument> Parse(string text, int maxCards = int.MaxValue)
    {
        var cards = new List<VCardDocument>();
        VCardDocument? card = null;
        var depth = 0;
        foreach (var line in LogicalLines(SafeText.Clean(text)))
        {
            if (ParseLine(line) is not { } property)
            {
                continue;
            }
            var isCardMarker = property.Value.Trim().Equals("VCARD", StringComparison.OrdinalIgnoreCase);
            if (property.Name == "BEGIN" && isCardMarker)
            {
                if (++depth == 1)
                {
                    card = new VCardDocument();
                }
                continue;
            }
            if (property.Name == "END" && isCardMarker)
            {
                if (depth == 1 && card is not null)
                {
                    cards.Add(Normalize(card));
                    card = null;
                    if (cards.Count >= maxCards)
                    {
                        break;
                    }
                }
                depth = Math.Max(0, depth - 1);
                continue;
            }
            if (depth == 1 && card is not null && card.Properties.Count < MaxProperties)
            {
                card.Properties.Add(property);
            }
        }
        return cards;
    }

    /// <summary>Unfolds the text into content lines: a line starting with a space or tab
    /// continues the one before, and so does any line after a quoted-printable line ending in
    /// '=' (a soft break).</summary>
    private static IEnumerable<string> LogicalLines(string text)
    {
        StringBuilder? current = null;
        var currentQp = false;
        foreach (var line in text.Replace("\r\n", "\n").Replace('\r', '\n').Split('\n'))
        {
            if (current is not null)
            {
                var softBreak = currentQp && current.Length > 0 && current[^1] == '=';
                if (line.Length > 0 && (line[0] == ' ' || line[0] == '\t'))
                {
                    if (softBreak)
                    {
                        current.Length--;
                    }
                    current.Append(line, 1, line.Length - 1);
                    continue;
                }
                if (softBreak)
                {
                    current.Length--;
                    current.Append(line);
                    continue;
                }
                yield return current.ToString();
            }
            current = new StringBuilder(line);
            var colon = line.IndexOf(':');
            currentQp = colon > 0 && line.AsSpan(0, colon).Contains("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase);
        }
        if (current is not null)
        {
            yield return current.ToString();
        }
    }

    /// <summary>One content line, or null when it isn't one.</summary>
    internal static VCardProperty? ParseLine(string line)
    {
        if (string.IsNullOrWhiteSpace(line))
        {
            return null;
        }
        var colon = -1;
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                quoted = !quoted;
            }
            else if (line[i] == ':' && !quoted)
            {
                colon = i;
                break;
            }
        }
        if (colon <= 0)
        {
            return null;
        }
        var segments = SplitOutsideQuotes(line[..colon], ';');
        var nameSegment = segments[0].Trim();
        string? group = null;
        var dot = nameSegment.IndexOf('.');
        if (dot >= 0)
        {
            group = nameSegment[..dot];
            nameSegment = nameSegment[(dot + 1)..];
        }
        if (nameSegment.Length == 0 || !nameSegment.All(IsNameChar) || (group is not null && !group.All(IsNameChar)))
        {
            return null;
        }
        var parameters = new List<VCardParameter>();
        foreach (var segment in segments.Skip(1))
        {
            var eq = segment.IndexOf('=');
            if (eq < 0)
            {
                // vCard 2.1 writes bare values: TEL;HOME;VOICE: — they are TYPEs, or an ENCODING.
                var bare = segment.Trim();
                if (bare.Length == 0)
                {
                    continue;
                }
                var key = bare.ToUpperInvariant() is "QUOTED-PRINTABLE" or "BASE64" or "8BIT" or "7BIT" or "B" ? "ENCODING" : "TYPE";
                Add(parameters, key, [bare]);
                continue;
            }
            var paramName = segment[..eq].Trim();
            if (paramName.Length == 0 || !paramName.All(IsNameChar))
            {
                continue;
            }
            var values = SplitOutsideQuotes(segment[(eq + 1)..], ',')
                .Select(v => CaretDecode(Unquote(v.Trim())))
                .Where(v => v.Length > 0)
                .ToList();
            Add(parameters, paramName.ToUpperInvariant(), values);
        }
        return new VCardProperty(nameSegment, line[(colon + 1)..], group, parameters);
    }

    private static void Add(List<VCardParameter> parameters, string name, List<string> values)
    {
        // TYPE=HOME;TYPE=VOICE and TYPE=HOME,VOICE mean the same: kept as one parameter.
        if (parameters.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)) is { } existing)
        {
            existing.Values.AddRange(values);
        }
        else
        {
            parameters.Add(new VCardParameter(name.ToUpperInvariant(), values));
        }
    }

    private static bool IsNameChar(char c) => char.IsAsciiLetterOrDigit(c) || c == '-' || c == '_';

    private static List<string> SplitOutsideQuotes(string s, char separator)
    {
        var parts = new List<string>();
        var quoted = false;
        var start = 0;
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '"')
            {
                quoted = !quoted;
            }
            else if (s[i] == separator && !quoted)
            {
                parts.Add(s[start..i]);
                start = i + 1;
            }
        }
        parts.Add(s[start..]);
        return parts;
    }

    private static string Unquote(string s) =>
        s.Length >= 2 && s[0] == '"' && s[^1] == '"' ? s[1..^1] : s;

    /// <summary>RFC 6868: ^n is a newline, ^' a double quote, ^^ a caret.</summary>
    private static string CaretDecode(string s)
    {
        if (!s.Contains('^'))
        {
            return s;
        }
        var sb = new StringBuilder(s.Length);
        for (var i = 0; i < s.Length; i++)
        {
            if (s[i] == '^' && i + 1 < s.Length && s[i + 1] is 'n' or 'N' or '\'' or '^')
            {
                sb.Append(s[++i] switch { 'n' or 'N' => '\n', '\'' => '"', _ => '^' });
            }
            else
            {
                sb.Append(s[i]);
            }
        }
        return sb.ToString();
    }

    /// <summary>Properties whose 2.1 value is text that 3.0 escapes.</summary>
    private static readonly HashSet<string> TextProperties =
        ["FN", "N", "NICKNAME", "ORG", "TITLE", "ROLE", "NOTE", "ADR", "LABEL", "EMAIL"];

    private static readonly HashSet<string> StructuredProperties = ["N", "ADR", "ORG"];

    private static readonly HashSet<string> BinaryProperties = ["PHOTO", "LOGO", "SOUND", "KEY"];

    /// <summary>Decodes quoted-printable values (wherever they appear) and turns a 2.1 card into 3.0.</summary>
    private static VCardDocument Normalize(VCardDocument card)
    {
        var is21 = card.Version.StartsWith("2", StringComparison.Ordinal);
        foreach (var property in card.Properties)
        {
            var wasQp = property.HasParam("ENCODING", "QUOTED-PRINTABLE");
            if (wasQp)
            {
                property.Value = DecodeQuotedPrintable(property.Value, property.Param("CHARSET").FirstOrDefault());
                property.RemoveParam("ENCODING");
            }
            if (is21 || wasQp)
            {
                property.RemoveParam("CHARSET");
            }
            if (BinaryProperties.Contains(property.Name) && property.HasParam("ENCODING", "BASE64"))
            {
                property.SetParam("ENCODING", "b");
            }
            if (property.HasParam("ENCODING", "b") || property.HasParam("ENCODING", "BASE64"))
            {
                property.Value = string.Concat(property.Value.Where(c => !char.IsWhiteSpace(c)));
            }
            else if ((is21 || wasQp) && TextProperties.Contains(property.Name))
            {
                // 2.1 escapes only ';' — and quoted-printable carries real line breaks.
                property.Value = StructuredProperties.Contains(property.Name)
                    ? VCardValue.JoinComponents(VCardValue.SplitRaw(property.Value, ';').Select(Unescape21))
                    : VCardValue.Escape(Unescape21(property.Value));
            }
            else if (wasQp)
            {
                property.Value = property.Value.Replace("\r\n", "\\n").Replace("\n", "\\n");
            }
        }
        if (is21)
        {
            card.Version = "3.0";
        }
        return card;
    }

    private static string Unescape21(string value) => VCardValue.Unescape(value);

    internal static string DecodeQuotedPrintable(string value, string? charset)
    {
        var bytes = new List<byte>(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '=' && i + 2 < value.Length && Uri.IsHexDigit(value[i + 1]) && Uri.IsHexDigit(value[i + 2]))
            {
                bytes.Add(Convert.ToByte(value.Substring(i + 1, 2), 16));
                i += 2;
            }
            else if (c < 0x80)
            {
                bytes.Add((byte)c);
            }
            else
            {
                // Not allowed in quoted-printable, but written by some exporters: kept as UTF-8.
                var length = char.IsHighSurrogate(c) && i + 1 < value.Length ? 2 : 1;
                bytes.AddRange(Encoding.UTF8.GetBytes(value.Substring(i, length)));
                i += length - 1;
            }
        }
        Encoding encoding;
        try
        {
            encoding = string.IsNullOrWhiteSpace(charset) ? Encoding.UTF8 : Encoding.GetEncoding(charset.Trim());
        }
        catch (ArgumentException)
        {
            encoding = Encoding.UTF8;
        }
        return SafeText.Clean(encoding.GetString(bytes.ToArray()));
    }
}

/// <summary>Writes a <see cref="VCardDocument"/> as text: CRLF lines folded at 75 octets.</summary>
public static class VCardWriter
{
    public static string Write(VCardDocument card)
    {
        var sb = new StringBuilder();
        sb.Append("BEGIN:VCARD\r\n");
        WriteLine(sb, new VCardProperty("VERSION", card.Version));
        foreach (var property in card.Properties)
        {
            if (property.Name is "VERSION" or "BEGIN" or "END")
            {
                continue;
            }
            WriteLine(sb, property);
        }
        sb.Append("END:VCARD\r\n");
        return sb.ToString();
    }

    private static void WriteLine(StringBuilder sb, VCardProperty property)
    {
        var line = new StringBuilder();
        if (property.Group is not null)
        {
            line.Append(property.Group).Append('.');
        }
        line.Append(property.Name);
        foreach (var parameter in property.Parameters.Where(p => p.Values.Count > 0))
        {
            line.Append(';').Append(parameter.Name.ToUpperInvariant()).Append('=')
                .Append(string.Join(',', parameter.Values.Select(QuoteParam)));
        }
        line.Append(':').Append(Clean(property.Value));
        Fold(sb, line.ToString());
    }

    /// <summary>A value never breaks a line, and carries no other control characters: outside
    /// input can't add properties or reach a terminal through it.</summary>
    private static string Clean(string value)
    {
        if (!value.Any(char.IsControl))
        {
            return value;
        }
        var sb = new StringBuilder(value.Length);
        foreach (var c in value.Replace("\r\n", "\n"))
        {
            if (c is '\n' or '\r')
            {
                sb.Append("\\n");
            }
            else if (c == '\t' || !char.IsControl(c))
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    private static string QuoteParam(string value)
    {
        var encoded = Clean(value.Replace("^", "^^").Replace("\r\n", "^n").Replace("\n", "^n").Replace("\"", "^'"));
        return encoded.IndexOfAny([':', ';', ',']) >= 0 ? $"\"{encoded}\"" : encoded;
    }

    /// <summary>Lines of at most 75 octets, continuation lines starting with a space; a
    /// character is never split.</summary>
    private static void Fold(StringBuilder sb, string line)
    {
        var octets = 0;
        var limit = 75;
        for (var i = 0; i < line.Length; i++)
        {
            var length = char.IsHighSurrogate(line[i]) && i + 1 < line.Length ? 2 : 1;
            var size = Encoding.UTF8.GetByteCount(line.AsSpan(i, length));
            if (octets + size > limit)
            {
                sb.Append("\r\n ");
                octets = 1;
            }
            sb.Append(line, i, length);
            octets += size;
            i += length - 1;
        }
        sb.Append("\r\n");
    }
}
