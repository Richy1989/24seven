using System.Text;
using System.Text.RegularExpressions;
using Ical.Net.CalendarComponents;
using Ical.Net.Serialization;
using ICalCalendar = Ical.Net.Calendar;

namespace CalendarIT.Infrastructure.Calendars;

/// <summary>
/// Reads and writes iCalendar text without losing what the app has no field for. Ical.Net keeps
/// unknown properties too, but re-reads and re-writes their values; what a client wrote should
/// come back as it was. So on the way in, each VEVENT's and VTODO's lines the app doesn't model
/// are copied, as text, into one private property of that component
/// (<see cref="KeptOf"/> → <c>KeptICal</c>), and on the way out that property is replaced by the
/// lines again.
/// </summary>
public static partial class ICalText
{
    /// <summary>Its value is base64 with a dot at the end: an empty value would be dropped, and
    /// "nothing kept" has to be told apart from "not read by <see cref="Load"/>".</summary>
    private const string Marker = "X-CALENDARIT-KEPT";

    /// <summary>The app's own properties in files it writes (<see cref="AccountBackup"/>): read
    /// where they mean something, never passed on.</summary>
    internal const string PrivatePrefix = "X-CALENDARIT-";

    /// <summary>Most kept per component, in characters. The longest entries (an HTML copy of the
    /// description, an inline attachment) go first when there is more.</summary>
    public const int MaxKept = 16_000;

    /// <summary>What the app stores in fields of its own, or writes afresh every time.</summary>
    private static readonly HashSet<string> EventFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "UID", "DTSTART", "DTEND", "DURATION", "DTSTAMP", "LAST-MODIFIED", "SEQUENCE", "SUMMARY", "DESCRIPTION", "LOCATION",
        "RRULE", "EXDATE", "RDATE", "RECURRENCE-ID", "COLOR", "CATEGORIES", Marker,
    };

    private static readonly HashSet<string> TaskFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "UID", "DUE", "DTSTAMP", "CREATED", "LAST-MODIFIED", "SEQUENCE", "SUMMARY", "DESCRIPTION", "STATUS", "PRIORITY",
        "COMPLETED", "PERCENT-COMPLETE", "RELATED-TO", "RRULE", Marker,
    };

    /// <summary>Parses iCalendar text from outside, with each component's extra lines attached.
    /// Throws what Ical.Net throws on text that isn't iCalendar. What only spoils one event is
    /// not that: a rule that doesn't parse is left out (the event stays, once), and several
    /// calendars in one file are read as one.</summary>
    public static ICalCalendar? Load(string ics) => ICalCalendar.Load(Attach(SafeText.Clean(ics.TrimStart('\uFEFF'))));

    /// <summary>
    /// <see cref="Load"/> for a file or feed of many events: one that Ical.Net can't read is left
    /// out (and counted) instead of costing all the others. Not for a CalDAV PUT, whose client has
    /// to hear that its resource wasn't taken.
    /// </summary>
    public static ICalCalendar? LoadReadable(string ics, out int unreadable)
    {
        unreadable = 0;
        try
        {
            return Load(ics);
        }
        catch (Exception)
        {
            var head = new StringBuilder();
            var blocks = new List<string>();
            var block = new StringBuilder();
            var depth = 0;
            foreach (var line in Unfold(Attach(SafeText.Clean(ics.TrimStart('\uFEFF')))))
            {
                var name = NameOf(line);
                depth += name == "BEGIN" ? 1 : 0;
                var target = depth >= 2 ? block : head;
                if (!(depth == 1 && name == "END"))
                {
                    target.Append(line).Append("\r\n");
                }
                if (name == "END" && --depth == 1)
                {
                    var component = block.ToString();
                    if (component.StartsWith("BEGIN:VEVENT", StringComparison.OrdinalIgnoreCase)
                        || component.StartsWith("BEGIN:VTODO", StringComparison.OrdinalIgnoreCase))
                    {
                        blocks.Add(component);
                    }
                    else if (component.StartsWith("BEGIN:VTIMEZONE", StringComparison.OrdinalIgnoreCase))
                    {
                        head.Append(component);
                    }
                    block.Clear();
                }
            }
            bool Reads(string components)
            {
                try
                {
                    return ICalCalendar.Load($"{head}{components}END:VCALENDAR\r\n") is not null;
                }
                catch (Exception)
                {
                    return false;
                }
            }
            if (blocks.Count is 0 or > MaxRetried || (long)head.Length * blocks.Count > MaxRetriedChars)
            {
                throw;
            }
            var good = blocks.Where(Reads).ToList();
            if (good.Count == 0)
            {
                throw;
            }
            unreadable = blocks.Count - good.Count;
            return ICalCalendar.Load($"{head}{string.Concat(good)}END:VCALENDAR\r\n");
        }
    }

    private const int MaxRetried = 5_000;
    private const long MaxRetriedChars = 50_000_000;

    /// <summary>Writes a calendar, the attached lines in their place.</summary>
    public static string Serialize(ICalCalendar calendar) =>
        Restore(new CalendarSerializer().SerializeToString(calendar)!);

    /// <summary>The lines attached to a component read by <see cref="Load"/>: null when it wasn't
    /// (its caller doesn't keep them), empty when there are none.</summary>
    public static string? KeptOf(ICalendarComponent component)
    {
        if (component.Properties[Marker]?.Value?.ToString() is not { } encoded)
        {
            return null;
        }
        try
        {
            return Encoding.UTF8.GetString(Convert.FromBase64String(encoded.TrimEnd('.')));
        }
        catch (FormatException)
        {
            return string.Empty;
        }
    }

    /// <summary>Attaches stored lines to a component about to be written.</summary>
    public static void Keep(CalendarComponent component, string? kept)
    {
        if (!string.IsNullOrEmpty(kept))
        {
            component.AddProperty(Marker, Convert.ToBase64String(Encoding.UTF8.GetBytes(kept)) + ".");
        }
    }

    /// <summary>The kept lines without the properties <paramref name="drop"/> picks by name and line.</summary>
    public static string? Without(string? kept, Func<string, string, bool> drop)
    {
        if (string.IsNullOrEmpty(kept))
        {
            return null;
        }
        var left = Entries(kept).Where(e => e.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase) || !drop(NameOf(e), e)).ToList();
        return left.Count == 0 ? null : string.Join('\n', left);
    }

    /// <summary>The email of an ATTENDEE or ORGANIZER line, or null.</summary>
    public static string? AddressOf(string line)
    {
        var at = line.LastIndexOf("mailto:", StringComparison.OrdinalIgnoreCase);
        return at < 0 ? null : line[(at + "mailto:".Length)..].Trim();
    }

    // ---------------------------------------------------------------- reading

    private static string Attach(string ics)
    {
        var output = new StringBuilder(ics.Length + 256);
        var stack = new List<string>();
        List<string>? kept = null;   // of the VEVENT/VTODO being read
        StringBuilder? block = null; // a component nested in it
        var depth = 0;               // of the VEVENT/VTODO on the stack
        var calendars = 0;
        var closedAt = 0;            // where the calendar just read ended
        foreach (var line in Unfold(ics))
        {
            var name = NameOf(line);
            if (stack.Count == 0 && name == "BEGIN" && ValueOf(line) == "VCALENDAR" && ++calendars > 1)
            {
                // Another calendar behind the first: its components join that one's.
                stack.Add("VCALENDAR");
                output.Length = closedAt;
                continue;
            }
            if (calendars > 1 && stack.Count == 1 && name is not ("BEGIN" or "END"))
            {
                continue; // that calendar's own properties
            }
            if (name == "RRULE" && !IsRule(ValueOf(line)))
            {
                continue;
            }
            if (name == "BEGIN")
            {
                var component = ValueOf(line);
                stack.Add(component);
                if (kept is null && component is ("VEVENT" or "VTODO"))
                {
                    kept = [];
                    depth = stack.Count;
                }
                else if (kept is not null && stack.Count == depth + 1)
                {
                    block = new StringBuilder();
                }
                block?.Append(block.Length == 0 ? "" : "\n").Append(line);
            }
            else if (name == "END")
            {
                block?.Append('\n').Append(line);
                if (kept is not null && stack.Count == depth + 1 && block is not null)
                {
                    if (!IsReminder(block.ToString(), stack[depth - 1]))
                    {
                        kept.Add(block.ToString());
                    }
                    block = null;
                }
                else if (kept is not null && stack.Count == depth)
                {
                    output.Append(Marker).Append(':')
                        .Append(Convert.ToBase64String(Encoding.UTF8.GetBytes(Clip(kept)))).Append(".\r\n");
                    kept = null;
                }
                if (stack.Count > 0)
                {
                    stack.RemoveAt(stack.Count - 1);
                }
            }
            else if (block is not null)
            {
                block.Append('\n').Append(line);
            }
            else if (kept is not null && line.Length > 0
                && !name.StartsWith(PrivatePrefix, StringComparison.Ordinal)
                && !(stack[depth - 1] == "VEVENT" ? EventFields : TaskFields).Contains(name))
            {
                kept.Add(line);
            }
            if (name == "END" && stack.Count == 0)
            {
                closedAt = output.Length;
            }
            if (name != Marker)
            {
                output.Append(line).Append("\r\n");
            }
        }
        return output.ToString();
    }

    /// <summary>Whether Ical.Net can read a repeat rule; one it can't would fail the whole file.</summary>
    private static bool IsRule(string value)
    {
        try
        {
            _ = new Ical.Net.DataTypes.RecurrenceRule(value);
            return value.Contains("FREQ=", StringComparison.Ordinal);
        }
        catch (Exception)
        {
            return false;
        }
    }

    /// <summary>Whether a nested component is an alarm the app stores as a reminder of its own:
    /// some minutes before an event's start. (A task's alarms are the phone's own business — the
    /// app's task reminders aren't sent there — unless one is marked as the app's.)</summary>
    private static bool IsReminder(string block, string parent)
    {
        if (!block.StartsWith("BEGIN:VALARM", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var lines = block.Split('\n');
        if (parent == "VTODO")
        {
            return lines.Any(l => NameOf(l) == ICalEventMapper.ChannelProperty);
        }
        if (lines.FirstOrDefault(l => NameOf(l) == "TRIGGER") is not { } trigger || trigger.Contains("RELATED=END", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }
        var match = TriggerDuration().Match(ValueOf(trigger));
        if (!match.Success)
        {
            return false; // a moment, not a lead time
        }
        long Part(string group) => long.TryParse(match.Groups[group].Value, out var n) ? Math.Min(n, 1_000_000) : 0;
        var minutes = Part("w") * 7 * 24 * 60 + Part("d") * 24 * 60 + Part("h") * 60 + Part("m");
        var seconds = Part("s");
        return minutes + seconds == 0 || (match.Groups["sign"].Value == "-" && minutes <= ICalEventMapper.MaxReminderMinutes);
    }

    [GeneratedRegex(@"^(?<sign>[+-]?)P(?:(?<w>\d+)W)?(?:(?<d>\d+)D)?(?:T(?:(?<h>\d+)H)?(?:(?<m>\d+)M)?(?:(?<s>\d+)S)?)?$", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex TriggerDuration();

    private static string Clip(List<string> kept)
    {
        var total = kept.Sum(k => k.Length + 1);
        foreach (var longest in kept.OrderByDescending(k => k.Length).ToList())
        {
            if (total <= MaxKept)
            {
                break;
            }
            kept.Remove(longest);
            total -= longest.Length + 1;
        }
        return string.Join('\n', kept);
    }

    private static IEnumerable<string> Unfold(string text)
    {
        StringBuilder? current = null;
        var quoted = false;
        foreach (var raw in text.Split('\n'))
        {
            var line = raw.EndsWith('\r') ? raw[..^1] : raw;
            // vCalendar 1.0 (.vcs): a quoted-printable value goes on after a "=" at the line's end.
            if (quoted && current is { Length: > 0 } && current[^1] == '=')
            {
                current.Length--;
                current.Append(line);
                continue;
            }
            if (current is not null && line.Length > 0 && line[0] is (' ' or '\t'))
            {
                current.Append(line, 1, line.Length - 1);
                continue;
            }
            if (current is { Length: > 0 })
            {
                yield return Plain(current.ToString());
            }
            current = new StringBuilder(line);
            quoted = IsQuotedPrintable(line);
        }
        if (current is { Length: > 0 })
        {
            yield return Plain(current.ToString());
        }
    }

    private static bool IsQuotedPrintable(string line)
    {
        var colon = line.IndexOf(':');
        return colon > 0 && line.AsSpan(0, colon).Contains("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>A quoted-printable line as iCalendar writes text; any other as it is.</summary>
    private static string Plain(string line)
    {
        if (!IsQuotedPrintable(line))
        {
            return line;
        }
        var colon = line.IndexOf(':');
        var parameters = line[..colon].Split(';');
        var charset = parameters.FirstOrDefault(p => p.StartsWith("CHARSET=", StringComparison.OrdinalIgnoreCase))?["CHARSET=".Length..];
        var text = Contacts.VCardReader.DecodeQuotedPrintable(line[(colon + 1)..], charset)
            .Replace("\\", "\\\\").Replace(";", "\\;").Replace(",", "\\,").Replace("\r\n", "\\n").Replace("\n", "\\n").Replace("\r", "\\n");
        var kept = parameters.Where(p => !p.StartsWith("CHARSET=", StringComparison.OrdinalIgnoreCase)
            && !p.StartsWith("ENCODING=", StringComparison.OrdinalIgnoreCase) && !p.Equals("QUOTED-PRINTABLE", StringComparison.OrdinalIgnoreCase));
        return $"{string.Join(';', kept)}:{text}";
    }

    // ---------------------------------------------------------------- writing

    private static string Restore(string ics)
    {
        if (!ics.Contains(Marker, StringComparison.Ordinal))
        {
            return ics;
        }
        var output = new StringBuilder(ics.Length);
        // Properties go where the marker stood; nested components belong after every property.
        var blocks = new List<string>();
        foreach (var line in Unfold(ics))
        {
            if (line.StartsWith(Marker + ":", StringComparison.Ordinal))
            {
                foreach (var entry in Entries(Encoding.UTF8.GetString(Convert.FromBase64String(line[(Marker.Length + 1)..].TrimEnd('.')))))
                {
                    if (entry.StartsWith("BEGIN:", StringComparison.OrdinalIgnoreCase))
                    {
                        blocks.Add(entry);
                    }
                    else
                    {
                        Fold(output, entry);
                    }
                }
                continue;
            }
            if (line is "END:VEVENT" or "END:VTODO")
            {
                foreach (var l in blocks.SelectMany(b => b.Split('\n')))
                {
                    Fold(output, l);
                }
                blocks.Clear();
            }
            Fold(output, line);
        }
        return output.ToString();
    }

    /// <summary>Kept text as entries: a property line, or a whole nested component.</summary>
    private static IEnumerable<string> Entries(string kept)
    {
        var depth = 0;
        var block = new StringBuilder();
        foreach (var line in kept.Split('\n', StringSplitOptions.RemoveEmptyEntries))
        {
            var name = NameOf(line);
            if (depth == 0 && name != "BEGIN")
            {
                yield return line;
                continue;
            }
            block.Append(block.Length == 0 ? "" : "\n").Append(line);
            depth += name switch { "BEGIN" => 1, "END" => -1, _ => 0 };
            if (depth == 0)
            {
                yield return block.ToString();
                block.Clear();
            }
        }
    }

    /// <summary>Appends a line folded at 75 octets (RFC 5545 §3.1), never inside a character.</summary>
    private static void Fold(StringBuilder output, string line)
    {
        var octets = 0;
        foreach (var rune in line.EnumerateRunes())
        {
            if (octets + rune.Utf8SequenceLength > 75)
            {
                output.Append("\r\n ");
                octets = 1;
            }
            output.Append(rune.ToString());
            octets += rune.Utf8SequenceLength;
        }
        output.Append("\r\n");
    }

    private static string NameOf(string line)
    {
        var end = line.AsSpan().IndexOfAny(';', ':');
        return (end < 0 ? line : line[..end]).Trim().ToUpperInvariant();
    }

    private static string ValueOf(string line)
    {
        var quoted = false;
        for (var i = 0; i < line.Length; i++)
        {
            if (line[i] == '"')
            {
                quoted = !quoted;
            }
            else if (line[i] == ':' && !quoted)
            {
                return line[(i + 1)..].Trim().ToUpperInvariant();
            }
        }
        return string.Empty;
    }
}
