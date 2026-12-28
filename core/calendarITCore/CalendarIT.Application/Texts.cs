using System.Collections.Frozen;
using System.Globalization;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace CalendarIT.Application;

/// <summary>
/// What the server says to people — mails, notifications, error messages — in their language, from
/// <c>Locales/&lt;code&gt;.json</c> (docs/translating.md). The language is the request's (its
/// Accept-Language, set by the host) or, for work done in the background, the account's: wrap that
/// in <see cref="In"/>. Without either, and for a text a language lacks, it is English.
/// Logs and what only another program reads stay English and don't come from here.
/// </summary>
public static partial class Texts
{
    public const string Default = "en";

    private static readonly FrozenDictionary<string, FrozenDictionary<string, string>> All = Load();

    private static readonly AsyncLocal<string?> Ambient = new();

    /// <summary>The codes there are files for.</summary>
    public static IReadOnlyCollection<string> Languages => All.Keys;

    /// <summary>The language set for this request or job; null = none was.</summary>
    public static string? Current => Ambient.Value;

    /// <summary>For dates and numbers in a text. English keeps the invariant one: never the host's.</summary>
    public static CultureInfo Culture => CultureOf(Current);

    /// <summary>Everything said until the result is disposed is in this language (null = English).</summary>
    public static IDisposable In(string? language)
    {
        var scope = new Scope(Ambient.Value);
        Ambient.Value = language;
        return scope;
    }

    /// <summary>The best language of ours for an Accept-Language header ("de-AT,de;q=0.9,en;q=0.8");
    /// null when it names none.</summary>
    public static string? Match(string? acceptLanguage)
    {
        if (string.IsNullOrWhiteSpace(acceptLanguage) || acceptLanguage.Length > 500)
        {
            return null;
        }
        return acceptLanguage.Split(',')
            .Select(part => part.Split(';', StringSplitOptions.TrimEntries))
            .Select(part => (Tag: part[0], Weight: WeightOf(part)))
            .Where(wanted => wanted.Weight > 0)
            .OrderByDescending(wanted => wanted.Weight) // stable: equal ones stay in the order sent
            .Select(wanted => Find(wanted.Tag) ?? Find(wanted.Tag.Split('-')[0]))
            .FirstOrDefault(code => code is not null);
    }

    /// <summary>The text under a key; <c>{{name}}</c> in it is replaced by the argument of that name.</summary>
    public static string Get(string key, params ReadOnlySpan<(string Name, object? Value)> args)
    {
        var text = Raw(Current, key) ?? Raw(Default, key) ?? key;
        if (args.Length == 0)
        {
            return text;
        }
        var values = new Dictionary<string, string>();
        foreach (var (name, value) in args)
        {
            values[name] = value is int number ? number.ToString("N0", Culture) : value?.ToString() ?? "";
        }
        // In one pass: a title that itself reads "{{when}}" stays what it is.
        return Placeholder().Replace(text, m => values.GetValueOrDefault(m.Groups[1].Value, m.Value));
    }

    /// <summary>All texts of a language by key (for the tests).</summary>
    public static IReadOnlyDictionary<string, string> Of(string language) => All[language];

    private static string? Raw(string? language, string key) =>
        language is not null && All.TryGetValue(language, out var texts) && texts.TryGetValue(key, out var text) && text.Length > 0
            ? text
            : null;

    private static string? Find(string tag) =>
        All.Keys.FirstOrDefault(code => code.Equals(tag, StringComparison.OrdinalIgnoreCase));

    private static double WeightOf(string[] part)
    {
        var q = part.Skip(1).FirstOrDefault(p => p.StartsWith("q=", StringComparison.OrdinalIgnoreCase));
        return q is null ? 1 : double.TryParse(q[2..], NumberStyles.Float, CultureInfo.InvariantCulture, out var weight) ? weight : 0;
    }

    private static CultureInfo CultureOf(string? language)
    {
        if (language is null or Default)
        {
            return CultureInfo.InvariantCulture;
        }
        try
        {
            return CultureInfo.GetCultureInfo(language);
        }
        catch (CultureNotFoundException)
        {
            return CultureInfo.InvariantCulture; // a host without language data (ICU)
        }
    }

    private static FrozenDictionary<string, FrozenDictionary<string, string>> Load()
    {
        const string prefix = "Locales.";
        var assembly = typeof(Texts).Assembly;
        return assembly.GetManifestResourceNames()
            .Where(name => name.StartsWith(prefix, StringComparison.Ordinal))
            .ToFrozenDictionary(
                name => name[prefix.Length..^".json".Length],
                name =>
                {
                    using var stream = assembly.GetManifestResourceStream(name)!;
                    using var json = JsonDocument.Parse(stream);
                    return Flatten(json.RootElement, "").ToFrozenDictionary();
                });
    }

    private static IEnumerable<KeyValuePair<string, string>> Flatten(JsonElement element, string path) =>
        element.EnumerateObject().SelectMany(p => p.Value.ValueKind == JsonValueKind.Object
            ? Flatten(p.Value, $"{path}{p.Name}.")
            : [new($"{path}{p.Name}", p.Value.GetString() ?? "")]);

    [GeneratedRegex(@"\{\{(\w+)\}\}")]
    private static partial Regex Placeholder();

    private sealed class Scope(string? previous) : IDisposable
    {
        public void Dispose() => Ambient.Value = previous;
    }
}
