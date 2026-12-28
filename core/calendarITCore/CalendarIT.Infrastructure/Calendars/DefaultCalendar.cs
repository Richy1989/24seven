using CalendarIT.Infrastructure.Identity;
using CalendarIT.Application;
using System.Security.Cryptography;
using System.Text;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Calendar = CalendarIT.Domain.Calendar;

namespace CalendarIT.Infrastructure.Calendars;

/// <summary>
/// "Which calendar does something land on when nobody said?" — the user's first calendar,
/// created on demand.
///
/// Four services needed this (creating an event, importing an .ics, delivering an invite to a
/// local guest, accepting one that arrived by email) and each carried its own copy, which had
/// already drifted: some persisted the new calendar immediately and some left it to the caller,
/// so whether a fresh account ended up with a "Personal" calendar depended on which path
/// happened to run first. One implementation, one answer: the calendar is saved before it is
/// returned, so the caller always gets a row that exists.
/// </summary>
public static class DefaultCalendar
{
    public static async Task<Calendar> GetOrCreateAsync(
        AppDbContext db, TimeProvider timeProvider, Guid userId, CancellationToken cancellationToken = default)
    {
        if (await FirstAsync(db, userId, cancellationToken) is { } first)
        {
            return first;
        }

        // A new account's first requests arrive together, and each finds no calendar: they take
        // turns, and the later ones find what the first made.
        await Creating.WaitAsync(cancellationToken);
        try
        {
            return await FirstAsync(db, userId, cancellationToken) ?? await CreateAsync(db, timeProvider, userId, cancellationToken);
        }
        finally
        {
            Creating.Release();
        }
    }

    /// <summary>Held while a first calendar or address book is made; rare and short.</summary>
    internal static readonly SemaphoreSlim Creating = new(1);

    /// <summary>"First by CreatedAt" is the definition of default — it survives renames and deletes.
    /// A subscription is never it: nothing can be written there.</summary>
    private static Task<Calendar?> FirstAsync(AppDbContext db, Guid userId, CancellationToken cancellationToken) =>
        db.Calendars
            .Where(c => c.OwnerUserId == userId && c.SourceUrl == null)
            .OrderBy(c => c.CreatedAt)
            .FirstOrDefaultAsync(cancellationToken);

    private static async Task<Calendar> CreateAsync(
        AppDbContext db, TimeProvider timeProvider, Guid userId, CancellationToken cancellationToken)
    {
        using var language = Texts.In(await UserLanguages.OfAsync(db, userId, cancellationToken));
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var calendar = new Calendar
        {
            // Always the same id for an account: should two servers share the database, it lets one
            // through and the other finds that row below.
            Id = IdFor(userId),
            OwnerUserId = userId,
            Name = Texts.Get("starter.calendar"),
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Calendars.Add(calendar);
        try
        {
            await db.SaveChangesAsync(cancellationToken);
            return calendar;
        }
        catch (DbUpdateException ex)
        {
            db.Entry(calendar).State = EntityState.Detached;
            return await FirstAsync(db, userId, cancellationToken)
                ?? throw new InvalidOperationException("The default calendar could not be created.", ex);
        }
    }

    /// <summary>The id of an account's first calendar, made from the account's own.</summary>
    internal static Guid IdFor(Guid userId)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes($"default-calendar:{userId:N}"));
        return new Guid(hash.AsSpan(0, 16));
    }
}
