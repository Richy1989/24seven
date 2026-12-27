using System.Globalization;
using System.Text.RegularExpressions;
using Ical.Net.CalendarComponents;
using Ical.Net.DataTypes;
using Ical.Net.Evaluation;

namespace CalendarIT.Infrastructure.Calendars;

/// <summary>
/// Expands an RRULE into concrete UTC occurrences within a window, using Ical.Net so
/// recurrence + DST are computed against the event's IANA time zone. EXDATEs are applied
/// here (by UTC instant) rather than through Ical.Net, to keep the surface small.
///
/// <para>Nothing here throws, and nothing here runs unbounded. Every caller — the calendar view,
/// search, the reminder job that reads every user's series once a minute — would otherwise be one
/// bad row away from failing as a whole: a rule that no longer parses, or a valid rule that can
/// never match (BYMONTHDAY=30 in February), which Ical.Net walks to the year 9999 before giving up
/// — forty seconds of CPU for an hourly rule. Such a series simply yields nothing.</para>
/// </summary>
public static partial class RecurrenceExpander
{
    public readonly record struct Occurrence(DateTime StartUtc, DateTime EndUtc);

    /// <summary>Ceiling on occurrences one expansion yields, whatever the window.</summary>
    public const int MaxOccurrencesPerExpansion = 10_000;

    /// <summary>
    /// How many consecutive non-matching steps Ical.Net may take before giving up. Generous for
    /// any real rule (a daily Feb-29 series skips ~2,900 days at worst), and it stops an
    /// impossible one within milliseconds instead of at the end of the calendar.
    /// </summary>
    private static readonly EvaluationOptions Options = new() { MaxUnmatchedIncrementsLimit = 100_000 };

    /// <inheritdoc cref="ExDates.Parse"/>
    public static IReadOnlySet<DateTime> ParseExDates(string? raw) => ExDates.Parse(raw);

    /// <summary>
    /// Occurrences that overlap [<paramref name="fromUtc"/>, <paramref name="toUtc"/>), ascending.
    /// An all-day series is a run of dates rather than instants, so it expands without a zone and
    /// its exclusions are matched by date — and its window is read the same way, as wall-clock
    /// time: the caller passes the viewer's local window, not the UTC instants.
    /// </summary>
    /// <param name="rDates">The series' extra dates as stored (<see cref="CalendarIT.Domain.CalendarEvent.RDates"/>);
    /// they last as long as the others, and the exclusions apply to them too.</param>
    public static IEnumerable<Occurrence> Expand(
        DateTime masterStartUtc,
        DateTime masterEndUtc,
        string? timeZoneId,
        string rrule,
        IReadOnlySet<DateTime> exDatesUtc,
        DateTime fromUtc,
        DateTime toUtc,
        bool allDay = false,
        string? rDates = null)
    {
        var duration = masterEndUtc > masterStartUtc ? masterEndUtc - masterStartUtc : TimeSpan.Zero;

        CalendarEvent evt;
        try
        {
            // An id we can't resolve falls through to the UTC branch rather than throwing: rows
            // written before ids were normalised on save may still carry one, and a single such
            // row must not take down every range query the user makes.
            if (!allDay && TimeZones.Canonical(timeZoneId) is { } zoneId && TimeZones.TryFind(zoneId, out var tz))
            {
                var localStart = TimeZoneInfo.ConvertTimeFromUtc(masterStartUtc, tz); // wall-clock, Kind=Unspecified
                // Ical.Net resolves zones through tzdb and reads an id it doesn't know as UTC, so
                // it gets the tz database's spelling — not tz.Id (the Windows name on Windows), nor
                // another spelling a row stored before ids were canonicalized may hold.
                evt = BuildEvent(
                    new CalDateTime(localStart, zoneId), new CalDateTime(localStart + duration, zoneId),
                    WithLastDay(rrule, end => TimeZones.ToUtc(end, tz)));
            }
            else
            {
                // No zone, an unknown one, or an all-day series: stored times are read as UTC.
                evt = BuildEvent(
                    new CalDateTime(DateTime.SpecifyKind(masterStartUtc, DateTimeKind.Utc)),
                    new CalDateTime(DateTime.SpecifyKind(masterStartUtc + duration, DateTimeKind.Utc)),
                    allDay ? rrule : WithLastDay(rrule, end => end));
            }
        }
        catch (Exception)
        {
            return []; // a rule that no longer parses: the series has no occurrences to show
        }

        return Enumerate(evt, duration, exDatesUtc, fromUtc, toUtc, allDay, ExDates.Parse(rDates));
    }

    /// <summary>
    /// A timed series' UNTIL given as a date (RFC 5545 wants a time there, not everyone writes one)
    /// means through that day, as other calendars read it — not up to its midnight.
    /// </summary>
    private static string WithLastDay(string rrule, Func<DateTime, DateTime> toUtc) =>
        DateUntil().Replace(rrule, m =>
            DateTime.TryParseExact(m.Groups[1].Value, "yyyyMMdd", CultureInfo.InvariantCulture, DateTimeStyles.None, out var day)
                ? $"UNTIL={toUtc(day.AddDays(1).AddSeconds(-1)).ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)}"
                : m.Value);

    [GeneratedRegex(@"UNTIL=(\d{8})(?=;|\s*$)", RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex DateUntil();

    private static CalendarEvent BuildEvent(CalDateTime start, CalDateTime end, string rrule) =>
        new() { Start = start, End = end, RecurrenceRule = new RecurrenceRule(rrule) };

    private static IEnumerable<Occurrence> Enumerate(
        CalendarEvent evt, TimeSpan duration, IReadOnlySet<DateTime> exDatesUtc, DateTime fromUtc, DateTime toUtc, bool allDay,
        IReadOnlySet<DateTime> extraUtc)
    {
        var excludedDays = allDay ? exDatesUtc.Select(DateOnly.FromDateTime).ToHashSet() : null;

        // How long an occurrence occupies the window. An all-day one lasts through the end of its
        // last day: its stored end is that day's midnight, a day short of where it really stops.
        var span = allDay ? duration + TimeSpan.FromDays(1) : duration;

        // Start looking one span early, so an occurrence that began before the window but is
        // still running inside it is found too (a multi-day series seen from its second day).
        var lower = fromUtc - DateTime.MinValue > span ? fromUtc - span : DateTime.MinValue;

        var yielded = 0;
        foreach (var startUtc in Starts(evt, DateTime.SpecifyKind(lower, DateTimeKind.Utc), toUtc, extraUtc))
        {
            var overlaps = span > TimeSpan.Zero ? EventDates.Add(startUtc, span) > fromUtc : startUtc >= fromUtc;
            var excluded = excludedDays is not null
                ? excludedDays.Contains(DateOnly.FromDateTime(startUtc))
                : exDatesUtc.Contains(ExDates.TruncateToSeconds(startUtc));
            if (!overlaps || excluded)
            {
                continue;
            }

            yield return new Occurrence(startUtc, EventDates.Add(startUtc, duration));
            if (++yielded >= MaxOccurrencesPerExpansion)
            {
                yield break;
            }
        }
    }

    /// <summary>The rule's starts from <paramref name="lower"/> to before <paramref name="toUtc"/>
    /// with the extra dates among them, ascending, each once.</summary>
    private static IEnumerable<DateTime> Starts(CalendarEvent evt, DateTime lower, DateTime toUtc, IReadOnlySet<DateTime> extraUtc)
    {
        var extra = new Queue<DateTime>(extraUtc.Where(d => d >= lower && d < toUtc).Order());
        foreach (var start in RuleStarts(evt, lower, toUtc))
        {
            while (extra.TryPeek(out var next) && next <= ExDates.TruncateToSeconds(start))
            {
                extra.Dequeue();
                if (next < ExDates.TruncateToSeconds(start))
                {
                    yield return next;
                }
            }
            yield return start;
        }
        foreach (var rest in extra)
        {
            yield return rest;
        }
    }

    private static IEnumerable<DateTime> RuleStarts(CalendarEvent evt, DateTime lower, DateTime toUtc)
    {
        IEnumerator<Ical.Net.DataTypes.Occurrence> source;
        try
        {
            source = evt.GetOccurrences(new CalDateTime(lower), Options).GetEnumerator();
        }
        catch (Exception)
        {
            yield break;
        }

        using (source)
        {
            while (true)
            {
                DateTime startUtc;
                try
                {
                    if (!source.MoveNext())
                    {
                        yield break;
                    }
                    startUtc = source.Current.Period.StartTime.AsUtc;
                }
                catch (Exception)
                {
                    // Ical.Net gave up mid-walk (limit hit, end of the calendar, a zone it can't
                    // resolve): stop here and keep what was found.
                    yield break;
                }

                if (startUtc >= toUtc)
                {
                    yield break; // occurrences are ascending; stop once past the window
                }
                yield return startUtc;
            }
        }
    }
}
