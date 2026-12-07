using System.Text;

namespace CalendarIT.Infrastructure.Contacts;

/// <summary>A vCard parameter: its name (upper case) and its values (unquoted, RFC 6868 decoded).</summary>
public sealed class VCardParameter(string name, List<string> values)
{
    public string Name { get; } = name;

    public List<string> Values { get; } = values;
}

/// <summary>
/// One content line of a vCard: <c>[group.]NAME;PARAM=…:value</c>. <see cref="Value"/> is the
/// value as written in a 3.0/4.0 card (backslash escapes kept, components unsplit), so a property
/// the server doesn't understand is written back exactly as it came.
/// </summary>
public sealed class VCardProperty
{
    public VCardProperty(string name, string value, string? group = null, List<VCardParameter>? parameters = null)
    {
        Name = name.ToUpperInvariant();
        Value = value;
        Group = string.IsNullOrEmpty(group) ? null : group;
        Parameters = parameters ?? [];
    }

    public string? Group { get; set; }

    public string Name { get; }

    public List<VCardParameter> Parameters { get; }

    public string Value { get; set; }

    /// <summary>All values of a parameter (case-insensitive name), or none.</summary>
    public IEnumerable<string> Param(string name) =>
        Parameters.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase)).SelectMany(p => p.Values);

    public bool HasParam(string name, string value) =>
        Param(name).Any(v => v.Equals(value, StringComparison.OrdinalIgnoreCase));

    public void RemoveParam(string name) =>
        Parameters.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public void SetParam(string name, params string[] values)
    {
        RemoveParam(name);
        if (values.Length > 0)
        {
            Parameters.Add(new VCardParameter(name.ToUpperInvariant(), [.. values]));
        }
    }

    /// <summary>The value unescaped as text (for single-text properties like FN, NOTE).</summary>
    public string Text => VCardValue.Unescape(Value);

    /// <summary>The value split on unescaped ';' and each part unescaped (N, ADR, ORG).</summary>
    public IReadOnlyList<string> Components => VCardValue.SplitComponents(Value);
}

/// <summary>One vCard: its properties in order, without BEGIN/END.</summary>
public sealed class VCardDocument
{
    public List<VCardProperty> Properties { get; } = [];

    /// <summary>The VERSION it is written in ("3.0" when it doesn't say).</summary>
    public string Version
    {
        get => First("VERSION")?.Value.Trim() is { Length: > 0 } v ? v : "3.0";
        set
        {
            if (First("VERSION") is { } existing)
            {
                existing.Value = value;
            }
            else
            {
                Properties.Insert(0, new VCardProperty("VERSION", value));
            }
        }
    }

    public bool IsV4 => Version.StartsWith('4');

    public VCardProperty? First(string name) =>
        Properties.FirstOrDefault(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public IEnumerable<VCardProperty> All(string name) =>
        Properties.Where(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    public void RemoveAll(string name) =>
        Properties.RemoveAll(p => p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));

    /// <summary>Sets a single-valued property: replaces the first one's value (keeping its
    /// parameters), drops any others, adds one when none is there; a null value removes it.</summary>
    public void Set(string name, string? value)
    {
        if (value is null)
        {
            RemoveAll(name);
            return;
        }
        var first = First(name);
        if (first is null)
        {
            Properties.Add(new VCardProperty(name, value));
            return;
        }
        first.Value = value;
        Properties.RemoveAll(p => p != first && p.Name.Equals(name, StringComparison.OrdinalIgnoreCase));
    }

    public string? Uid => First("UID")?.Text.Trim() is { Length: > 0 } uid ? uid : null;
}

/// <summary>Escaping and splitting of vCard 3.0/4.0 text values (RFC 6350 §3.4).</summary>
public static class VCardValue
{
    public static string Escape(string text)
    {
        var sb = new StringBuilder(text.Length + 8);
        foreach (var c in text.Replace("\r\n", "\n").Replace('\r', '\n'))
        {
            switch (c)
            {
                case '\\': sb.Append("\\\\"); break;
                case ',': sb.Append("\\,"); break;
                case ';': sb.Append("\\;"); break;
                case '\n': sb.Append("\\n"); break;
                default: sb.Append(c); break;
            }
        }
        return sb.ToString();
    }

    public static string Unescape(string value)
    {
        if (!value.Contains('\\'))
        {
            return value;
        }
        var sb = new StringBuilder(value.Length);
        for (var i = 0; i < value.Length; i++)
        {
            var c = value[i];
            if (c == '\\' && i + 1 < value.Length)
            {
                var next = value[++i];
                sb.Append(next is 'n' or 'N' ? '\n' : next);
            }
            else
            {
                sb.Append(c);
            }
        }
        return sb.ToString();
    }

    /// <summary>Splits on ';' that isn't escaped, unescaping each part.</summary>
    public static IReadOnlyList<string> SplitComponents(string value) =>
        SplitRaw(value, ';').Select(Unescape).ToList();

    /// <summary>Joins parts with ';', escaping each — the inverse of <see cref="SplitComponents"/>.
    /// Trailing empty parts are kept (N and ADR have a fixed number of them).</summary>
    public static string JoinComponents(IEnumerable<string?> parts) =>
        string.Join(';', parts.Select(p => Escape(p ?? string.Empty)));

    /// <summary>Splits on an unescaped separator, leaving escapes in place.</summary>
    public static List<string> SplitRaw(string value, char separator)
    {
        var parts = new List<string>();
        var start = 0;
        for (var i = 0; i < value.Length; i++)
        {
            if (value[i] == '\\')
            {
                i++;
            }
            else if (value[i] == separator)
            {
                parts.Add(value[start..i]);
                start = i + 1;
            }
        }
        parts.Add(value[start..]);
        return parts;
    }
}
