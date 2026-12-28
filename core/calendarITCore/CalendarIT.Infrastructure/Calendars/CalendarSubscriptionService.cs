using CalendarIT.Infrastructure.Identity;
using System.Security.Cryptography;
using System.Text;
using CalendarIT.Application;
using CalendarIT.Application.Calendars;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging;
using Calendar = CalendarIT.Domain.Calendar;
using ICalCalendar = Ical.Net.Calendar;
using ICalEvent = Ical.Net.CalendarComponents.CalendarEvent;

namespace CalendarIT.Infrastructure.Calendars;

/// <summary>
/// Subscribed calendars: a read-only calendar mirroring an .ics feed — a holiday calendar, a
/// sports schedule, a colleague's published calendar. The feed is outside input like any import
/// (fetched by <see cref="CalendarFeedFetcher"/>, written through <see cref="SeriesWriter"/>,
/// which clips and validates), and it is mirrored by UID: what appears is added, what changes is
/// updated, what disappears is removed. An unchanged event keeps its modification time, so phones
/// don't re-download the whole calendar after every refresh.
/// </summary>
public sealed class CalendarSubscriptionService(
    AppDbContext db,
    TimeProvider timeProvider,
    CalendarFeedFetcher fetcher,
    ILogger<CalendarSubscriptionService> logger,
    QuotaOptions? quotaOptions = null) : ICalendarSubscriptionService
{
    private readonly QuotaOptions quotas = quotaOptions ?? QuotaOptions.Default;

    /// <summary>Events kept per subscription; a feed with more is refused, not truncated.</summary>
    public const int MaxEvents = 20_000;

    /// <summary>Subscriptions refreshed per job run, so one run stays short whatever the count.</summary>
    private const int BatchSize = 20;

    public async Task<CalendarDto> SubscribeAsync(Guid userId, SubscribeCalendarRequest request, CancellationToken cancellationToken = default)
    {
        var url = CalendarFeedFetcher.Normalize(request.Url)
            ?? throw new InvalidInputException(Texts.Get("subscription.notAnAddress"));
        var refresh = CheckedRefresh(request.RefreshMinutes);
        await Quotas.EnsureSubscriptionsAsync(db, quotas, userId, cancellationToken);
        if (request.DefaultCategoryId is { } categoryId
            && !await db.Categories.AnyAsync(c => c.Id == categoryId && c.OwnerUserId == userId, cancellationToken))
        {
            throw new InvalidInputException(Texts.Get("category.missing"));
        }

        // Fetched before anything is stored: a wrong address leaves no empty calendar behind.
        var result = await fetcher.FetchAsync(url, null, null, cancellationToken);
        if (result is FeedFetchResult.Failed failed)
        {
            throw new InvalidInputException(failed.Message);
        }
        var fetched = (FeedFetchResult.Fetched)result;
        var parsed = Parse(fetched.Ics) ?? throw new InvalidInputException(Texts.Get("subscription.unreadableAnswer"));

        var now = timeProvider.GetUtcNow().UtcDateTime;
        var name = request.Name?.Trim() is { Length: > 0 } given ? given : FeedName(parsed) ?? new Uri(url).Host;
        var calendar = new Calendar
        {
            Id = Guid.NewGuid(),
            OwnerUserId = userId,
            Name = name.Length > 200 ? name[..200] : name,
            DefaultCategoryId = request.DefaultCategoryId,
            SourceUrl = url,
            RefreshMinutes = refresh,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Calendars.Add(calendar);
        Mirror(calendar, parsed, existing: [], now);
        Succeeded(calendar, fetched, now);
        await db.SaveChangesAsync(cancellationToken);
        return await new CalendarService(db, timeProvider).ToDtoAsync(calendar, cancellationToken);
    }

    public async Task<CalendarDto?> RefreshAsync(Guid userId, Guid calendarId, CancellationToken cancellationToken = default)
    {
        var calendar = await db.Calendars.SingleOrDefaultAsync(
            c => c.Id == calendarId && c.OwnerUserId == userId && c.SourceUrl != null, cancellationToken);
        if (calendar is null)
        {
            return null;
        }
        // Asked for by hand: fetch in full, even if the server would say "not modified".
        calendar.SourceETag = null;
        calendar.SourceLastModified = null;
        await RefreshOneAsync(calendar, cancellationToken);
        return await new CalendarService(db, timeProvider).ToDtoAsync(calendar, cancellationToken);
    }

    public async Task<CalendarDto?> SetRefreshMinutesAsync(Guid userId, Guid calendarId, int minutes, CancellationToken cancellationToken = default)
    {
        var calendar = await db.Calendars.SingleOrDefaultAsync(
            c => c.Id == calendarId && c.OwnerUserId == userId && c.SourceUrl != null, cancellationToken);
        if (calendar is null)
        {
            return null;
        }
        calendar.RefreshMinutes = CheckedRefresh(minutes);
        calendar.NextFetchUtc = (calendar.LastFetchedUtc ?? timeProvider.GetUtcNow().UtcDateTime).AddMinutes(minutes);
        await db.SaveChangesAsync(cancellationToken);
        return await new CalendarService(db, timeProvider).ToDtoAsync(calendar, cancellationToken);
    }

    /// <summary>The job's work: the subscriptions whose refresh is due, oldest first. One that
    /// fails is recorded on its calendar and the rest go on.</summary>
    public async Task<int> RefreshDueAsync(CancellationToken cancellationToken = default)
    {
        var now = timeProvider.GetUtcNow().UtcDateTime;
        var due = await db.Calendars
            .Where(c => c.SourceUrl != null && (c.NextFetchUtc == null || c.NextFetchUtc <= now))
            // A disabled account's feeds pause (and pick up again when it is enabled).
            .Where(c => !db.Users.Any(u => u.Id == c.OwnerUserId && u.DisabledAtUtc != null))
            .OrderBy(c => c.NextFetchUtc)
            .Take(BatchSize)
            .ToListAsync(cancellationToken);
        foreach (var calendar in due)
        {
            using var language = Texts.In(await UserLanguages.OfAsync(db, calendar.OwnerUserId, cancellationToken));
            try
            {
                await RefreshOneAsync(calendar, cancellationToken);
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Refreshing subscribed calendar {CalendarId} failed", calendar.Id);
                db.ChangeTracker.Clear();
                var failure = Texts.Get("subscription.failed");
                await db.Calendars.Where(c => c.Id == calendar.Id).ExecuteUpdateAsync(s => s
                    .SetProperty(c => c.LastFetchError, failure)
                    .SetProperty(c => c.NextFetchUtc, now.AddMinutes(calendar.RefreshMinutes ?? 360)), cancellationToken);
            }
        }
        return due.Count;
    }

    private async Task RefreshOneAsync(Calendar calendar, CancellationToken cancellationToken)
    {
        var result = await fetcher.FetchAsync(calendar.SourceUrl!, calendar.SourceETag, calendar.SourceLastModified, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;
        calendar.NextFetchUtc = now.AddMinutes(calendar.RefreshMinutes ?? 360);
        switch (result)
        {
            case FeedFetchResult.NotModified:
                calendar.LastFetchedUtc = now;
                calendar.LastFetchError = null;
                break;
            case FeedFetchResult.Failed failed:
                calendar.LastFetchError = failed.Message.Length > 500 ? failed.Message[..500] : failed.Message;
                break;
            case FeedFetchResult.Fetched fetched:
                var parsed = Parse(fetched.Ics);
                if (parsed is null)
                {
                    calendar.LastFetchError = Texts.Get("subscription.unreadable");
                    break;
                }
                if (parsed.Events.Count > MaxEvents)
                {
                    calendar.LastFetchError = Texts.Get("subscription.tooMany", ("count", MaxEvents));
                    break;
                }
                var existing = await db.Events
                    .Include(e => e.Reminders)
                    .Include(e => e.Overrides).ThenInclude(o => o.Reminders)
                    .Where(e => e.CalendarId == calendar.Id && e.SeriesMasterId == null)
                    .AsSplitQuery()
                    .ToListAsync(cancellationToken);
                Mirror(calendar, parsed, existing, now);
                Succeeded(calendar, fetched, now);
                break;
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    private static void Succeeded(Calendar calendar, FeedFetchResult.Fetched fetched, DateTime now)
    {
        calendar.LastFetchedUtc = now;
        calendar.LastFetchError = null;
        calendar.NextFetchUtc = now.AddMinutes(calendar.RefreshMinutes ?? 360);
        calendar.SourceETag = fetched.ETag is { Length: <= 200 } etag ? etag : null;
        calendar.SourceLastModified = fetched.LastModified is { Length: <= 100 } modified ? modified : null;
    }

    /// <summary>Makes the calendar's events what the feed says, by UID. Staged, not saved.</summary>
    private void Mirror(Calendar calendar, ICalCalendar parsed, List<CalendarEvent> existing, DateTime now)
    {
        var byUid = existing.ToDictionary(e => e.Uid, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var writer = new SeriesWriter(db);
        var rewritten = new List<(CalendarEvent Written, DateTime Before)>();

        foreach (var group in parsed.Events.GroupBy(UidOf))
        {
            var uid = group.Key;
            if (uid.Length > ICalEventMapper.MaxUidLength || !seen.Add(uid))
            {
                continue;
            }
            var (master, overrides) = SeriesWriter.Split(group);
            var primary = master ?? overrides.FirstOrDefault();
            if (primary is null || !ICalEventMapper.HasStorableStart(primary) || ICalEventMapper.IsCancelled(primary))
            {
                seen.Remove(uid); // called off at the source, or no date to put it on
                continue;
            }
            byUid.TryGetValue(uid, out var row);
            var before = row?.UpdatedAt;
            // No categories are made from the feed's CATEGORIES (a busy feed would fill the
            // user's list); its events take the calendar's default category instead. Alarms are
            // the feed author's, not the user's: none are copied.
            var written = writer.Write(row, primary, master is null ? [] : overrides, calendar.Id, uid, now,
                categories: null, replaceAlarms: false, inheritedCategoryId: calendar.DefaultCategoryId);
            if (before is { } was)
            {
                rewritten.Add((written, was));
            }
        }
        KeepUnchanged(rewritten);

        foreach (var gone in existing.Where(e => !seen.Contains(e.Uid)))
        {
            db.Events.Remove(gone); // its edited occurrences go with it
        }
        if (existing.Count > 0 || seen.Count > 0)
        {
            calendar.UpdatedAt = now;
        }
    }

    /// <summary>
    /// Gives the series a rewrite left as they were their modification times back, so phones don't
    /// fetch them again. Looks at everything tracked once, for all of them: doing it per event made
    /// a refresh take as long as the square of the feed's size.
    /// </summary>
    private void KeepUnchanged(List<(CalendarEvent Written, DateTime Before)> rewritten)
    {
        db.ChangeTracker.DetectChanges();
        var autoDetect = db.ChangeTracker.AutoDetectChangesEnabled;
        db.ChangeTracker.AutoDetectChangesEnabled = false;
        try
        {
            var rows = db.ChangeTracker.Entries<CalendarEvent>().ToLookup(e => e.Entity.SeriesMasterId ?? e.Entity.Id);
            var seriesOf = db.ChangeTracker.Entries<CalendarEvent>().ToDictionary(e => e.Entity.Id, e => e.Entity.SeriesMasterId ?? e.Entity.Id);
            var changed = db.ChangeTracker.Entries()
                .Where(IsChanged)
                .Select(e => e.Entity switch
                {
                    CalendarEvent ev => ev.SeriesMasterId ?? ev.Id,
                    Reminder r => seriesOf.GetValueOrDefault(r.EventId),
                    _ => Guid.Empty,
                })
                .ToHashSet();
            foreach (var (written, before) in rewritten.Where(r => !changed.Contains(r.Written.Id)))
            {
                foreach (var entry in rows[written.Id])
                {
                    var property = entry.Property(e => e.UpdatedAt);
                    property.CurrentValue = property.OriginalValue;
                    property.IsModified = false;
                }
                written.UpdatedAt = before;
            }
        }
        finally
        {
            db.ChangeTracker.AutoDetectChangesEnabled = autoDetect;
        }
    }

    /// <summary>Whether a row changes in this save in anything but its modification time.</summary>
    private static bool IsChanged(Microsoft.EntityFrameworkCore.ChangeTracking.EntityEntry entry) =>
        entry.State is EntityState.Added or EntityState.Deleted
        || (entry.State == EntityState.Modified
            && entry.Properties.Any(p => p.IsModified && p.Metadata.Name != nameof(CalendarEvent.UpdatedAt)));

    /// <summary>A VEVENT's UID — or, for one without (they exist), a stable stand-in made from what
    /// it is, so it keeps its identity from one refresh to the next.</summary>
    private static string UidOf(ICalEvent ve)
    {
        if (!string.IsNullOrWhiteSpace(ve.Uid))
        {
            return ve.Uid;
        }
        var key = $"{ve.Start?.Value:O}|{ve.Summary}|{ve.RecurrenceIdentifier?.StartTime?.Value:O}";
        return $"{Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(key)))[..32]}@feed";
    }

    private static ICalCalendar? Parse(string ics)
    {
        try
        {
            return ICalText.LoadReadable(ics, out _);
        }
        catch (Exception)
        {
            return null;
        }
    }

    /// <summary>The feed's own name (X-WR-CALNAME), when it gives a sensible one.</summary>
    private static string? FeedName(ICalCalendar parsed)
    {
        var name = parsed.Properties.FirstOrDefault(p => string.Equals(p.Name, "X-WR-CALNAME", StringComparison.OrdinalIgnoreCase))?.Value?.ToString()?.Trim();
        return string.IsNullOrEmpty(name) ? null : new string(name.Where(c => !char.IsControl(c)).ToArray());
    }

    private static int CheckedRefresh(int minutes) =>
        SubscribeCalendarRequest.RefreshChoices.Contains(minutes)
            ? minutes
            : throw new InvalidInputException(Texts.Get("subscription.refresh"));
}
