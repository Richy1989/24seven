using CalendarIT.Application;
using CalendarIT.Domain;

namespace CalendarIT.Infrastructure.Calendars;

/// <summary>
/// The dates an event or task may have. A date at the edge of what the calendar can count to
/// (9999-12-31, "never") is accepted by both databases, and then every step past it — an hour's
/// default length, the exclusive end of an all-day event, a time zone — throws, taking the whole
/// calendar's sync and export with it. The lower bound leaves room for the years some programs
/// write for "no year" (1604, 1601).
/// </summary>
public static class EventDates
{
    public static readonly DateTime Min = new(1600, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    /// <summary>Exclusive.</summary>
    public static readonly DateTime Max = new(2200, 1, 1, 0, 0, 0, DateTimeKind.Utc);

    public const string OutOfRangeMessage = "Dates have to lie between the years 1600 and 2199.";

    public static bool IsStorable(DateTime value) => value >= Min && value < Max;

    /// <summary>Refuses input the API can answer with a 400.</summary>
    public static void Ensure(params DateTime?[] values)
    {
        if (values.Any(v => v is { } date && !IsStorable(date)))
        {
            throw new InvalidInputException(OutOfRangeMessage);
        }
    }

    /// <summary>When a timed event ends: its end, or an hour after its start. Never throws, also
    /// for a row stored before dates were checked.</summary>
    public static DateTime EndOf(CalendarEvent e) => e.EndUtc ?? Add(e.StartUtc, TimeSpan.FromHours(1));

    /// <summary><paramref name="value"/> + <paramref name="span"/>, stopping at the end of the calendar.</summary>
    public static DateTime Add(DateTime value, TimeSpan span) =>
        value > DateTime.MaxValue - span ? DateTime.SpecifyKind(DateTime.MaxValue, value.Kind) : value + span;
}
