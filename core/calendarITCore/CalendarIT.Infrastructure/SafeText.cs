using System.Text;

namespace CalendarIT.Infrastructure;

/// <summary>
/// Text that can be stored and sent anywhere. Postgres refuses NUL and half a surrogate pair (an
/// emoji cut at a column's width), and XML has no way to write most control characters or U+FFFF —
/// one of those in one title would fail the CalDAV answer for the whole calendar. None of them
/// mean anything in a calendar or a contact, so they are dropped.
/// </summary>
public static class SafeText
{
    /// <summary>The text without the characters XML 1.0 can't carry; the same instance when there are none.</summary>
    public static string Clean(string text)
    {
        for (var i = 0; i < text.Length; i++)
        {
            var length = ValidAt(text, i);
            if (length == 0)
            {
                return Rebuild(text, i);
            }
            i += length - 1;
        }
        return text;
    }

    private static string Rebuild(string text, int firstBad)
    {
        var sb = new StringBuilder(text, 0, firstBad, text.Length);
        for (var i = firstBad + 1; i < text.Length; i++)
        {
            var length = ValidAt(text, i);
            if (length > 0)
            {
                sb.Append(text, i, length);
                i += length - 1;
            }
        }
        return sb.ToString();
    }

    /// <summary>How many chars the valid character at <paramref name="i"/> takes; 0 = not a valid one.</summary>
    private static int ValidAt(string text, int i)
    {
        var c = text[i];
        if (char.IsHighSurrogate(c))
        {
            return i + 1 < text.Length && char.IsLowSurrogate(text[i + 1]) ? 2 : 0;
        }
        return c is '\t' or '\n' or '\r' or (>= ' ' and < '\uD800') or (>= '\uE000' and <= '\uFFFD') ? 1 : 0;
    }
}
