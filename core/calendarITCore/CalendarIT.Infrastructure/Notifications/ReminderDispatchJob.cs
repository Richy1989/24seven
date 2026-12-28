using CalendarIT.Application;
using System.Globalization;
using CalendarIT.Application.Notifications;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Mail;
using CalendarIT.Infrastructure.Persistence;
using MimeKit;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Quartz;

namespace CalendarIT.Infrastructure.Notifications;

/// <summary>
/// Runs every minute: finds reminders whose trigger time (occurrence start minus lead) came since
/// the last completed run, and dispatches each once (idempotent via NotificationLog) — normally the
/// last minute, after an outage everything missed in up to <see cref="MaxCatchUp"/>, marked as late.
/// Recurrence is expanded per reminder so repeating events fire on every occurrence.
/// </summary>
[DisallowConcurrentExecution]
public sealed class ReminderDispatchJob(
    IServiceScopeFactory scopeFactory,
    TimeProvider timeProvider,
    ILogger<ReminderDispatchJob> logger,
    IOutboxSignal? outboxSignal = null) : IJob
{
    // Look back slightly further than the 1-minute cadence so a slow tick never drops a trigger.
    private static readonly TimeSpan Lookback = TimeSpan.FromSeconds(90);

    /// <summary>How far back a run catches up after the server was away. Longer ago than this, a
    /// pile of old reminders helps nobody.</summary>
    public static readonly TimeSpan MaxCatchUp = TimeSpan.FromHours(12);

    /// <summary>From this much delay on, the reminder says that it is late.</summary>
    private static readonly TimeSpan LateAfter = TimeSpan.FromMinutes(5);

    /// <summary>How long a browser reminder no device could be reached for is tried again.</summary>
    internal static readonly TimeSpan RetryPushFor = TimeSpan.FromMinutes(15);

    /// <summary>How far ahead a series' next reminder is looked up; it is checked again after
    /// that, whatever happens to it in between.</summary>
    private static readonly TimeSpan CheckAhead = TimeSpan.FromHours(24);

    /// <summary>Pushes sent at once. One slow push service then delays nobody else's reminder.</summary>
    private const int ParallelPushes = 16;

    private const string StateName = "reminder-dispatch";

    public async Task Execute(IJobExecutionContext context)
    {
        await using var scope = scopeFactory.CreateAsyncScope();
        await RunAsync(
            scope.ServiceProvider.GetRequiredService<AppDbContext>(),
            scope.ServiceProvider.GetRequiredService<IMailOutbox>(),
            scope.ServiceProvider.GetRequiredService<IWebPushSender>(),
            scope.ServiceProvider.GetRequiredService<ReminderSnoozes>(),
            context.CancellationToken);
    }

    /// <summary>
    /// One dispatch pass, against an already-resolved scope. Separate from <see cref="Execute"/>
    /// so the window arithmetic and the dedup can be tested without standing up Quartz.
    /// </summary>
    /// <param name="snoozes">Seals the Snooze button's token into browser reminders, and brings
    /// snoozed ones back; without it (tests) notifications carry no Snooze.</param>
    public async Task RunAsync(
        AppDbContext db, IMailOutbox mail, IWebPushSender push, ReminderSnoozes? snoozes = null,
        CancellationToken cancellationToken = default)
    {
        var now = ReminderOccurrences.Truncate(timeProvider.GetUtcNow().UtcDateTime);
        var lastRun = await db.JobStates.AsNoTracking().Where(j => j.Name == StateName)
            .Select(j => (DateTime?)j.LastRunUtc).SingleOrDefaultAsync(cancellationToken);
        var windowStart = now - Lookback;
        if (lastRun is { } last && last < windowStart)
        {
            windowStart = last > now - MaxCatchUp ? DateTime.SpecifyKind(last, DateTimeKind.Utc) : now - MaxCatchUp;
            logger.LogInformation("Reminders: catching up from {From:o}", windowStart);
        }

        var complete = await DispatchDueAsync(db, mail, push, snoozes, windowStart, now, cancellationToken);
        if (!complete)
        {
            return; // the next run starts from where the last complete one ended
        }
        db.ChangeTracker.Clear();
        if (await db.JobStates.Where(j => j.Name == StateName)
                .ExecuteUpdateAsync(s => s.SetProperty(j => j.LastRunUtc, now), cancellationToken) == 0)
        {
            db.JobStates.Add(new JobState { Name = StateName, LastRunUtc = now });
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    /// <summary>Everything due in (<paramref name="windowStart"/>, <paramref name="now"/>]. False when
    /// part of it couldn't even be looked at, so that it isn't taken for done.</summary>
    private async Task<bool> DispatchDueAsync(
        AppDbContext db, IMailOutbox mail, IWebPushSender push, ReminderSnoozes? snoozes, DateTime windowStart, DateTime now,
        CancellationToken cancellationToken)
    {
        var complete = true;
        try
        {
            await RetryPushesAsync(db, push, snoozes, now, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Undelivered browser reminders could not be sent again this run");
            db.ChangeTracker.Clear();
        }

        try
        {
            await DeliverSnoozedAsync(db, push, snoozes, now, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            // Snoozed reminders are a second chance; failing them must not cost the first ones.
            logger.LogWarning(ex, "Snoozed reminders could not be delivered this run");
            db.ChangeTracker.Clear();
        }

        // Tasks, on their own: whatever happens there, the event reminders below still go out.
        try
        {
            if (await TaskReminders.DispatchAsync(db, mail, push, windowStart, now, logger, cancellationToken) > 0)
            {
                outboxSignal?.Poke();
            }
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Task reminders could not be evaluated this run");
            db.ChangeTracker.Clear();
            complete = false;
        }

        // Only reminders that could possibly be due are read. A one-off event fires at
        // Start - offset, so for its trigger to land in (windowStart, now] its start must lie in
        // (windowStart, now + longest offset] — a bounded range the database can filter on,
        // instead of reading every reminder ever created once a minute. A series' occurrences aren't
        // in its row, but the moment before which none of its reminders comes due is
        // (ReminderCheckUtc, looked up below; unknown for a series just written). An all-day event begins
        // at its owner's midnight, up to a day either side of the stored one, so its range is
        // that much wider.
        var longestOffset = await db.Reminders
            .Select(r => (int?)r.MinutesBefore)
            .MaxAsync(cancellationToken) ?? 0;
        var horizon = now.AddMinutes(longestOffset);
        var allDayFrom = windowStart - ReminderOccurrences.AllDaySlack;
        var allDayTo = horizon + ReminderOccurrences.AllDaySlack;

        var reminders = await db.Reminders
            .Include(r => r.Event!).ThenInclude(e => e.Calendar)
            .Where(r => (r.Event!.RRule != null && (r.Event!.ReminderCheckUtc == null || r.Event!.ReminderCheckUtc <= now))
                || (r.Event!.StartUtc > windowStart && r.Event!.StartUtc <= horizon)
                || (r.Event!.IsAllDay && r.Event!.StartUtc > allDayFrom && r.Event!.StartUtc <= allDayTo))
            // A disabled account's reminders pause.
            .Where(r => !db.Users.Any(u => u.Id == r.Event!.Calendar!.OwnerUserId && u.DisabledAtUtc != null))
            .ToListAsync(cancellationToken);
        if (reminders.Count == 0)
        {
            return complete;
        }

        // The zone a phone's zone-less all-day events are read in. Only a refinement: should it
        // fail, those events fall back to midnight UTC and everything else still goes out.
        IReadOnlyDictionary<Guid, string> fallbackZones;
        try
        {
            fallbackZones = await ReminderOccurrences.FallbackZonesAsync(db, reminders.Select(r => r.Event!), cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Could not look up calendar zones for all-day reminders; using UTC");
            fallbackZones = new Dictionary<Guid, string>();
        }

        // Which (reminder, occurrence) pairs actually come due this tick.
        // This job serves every user at once, so nothing about one user's data may stop it: a row
        // that can't be evaluated is logged and skipped, and the rest still go out.
        var due = new List<(Reminder Reminder, DateTime OccurrenceStartUtc)>();
        foreach (var reminder in reminders)
        {
            var offset = TimeSpan.FromMinutes(reminder.MinutesBefore);
            try
            {
                // trigger in (windowStart, now]  ⇔  occurrence start in (windowStart+offset, now+offset]
                foreach (var occStart in ReminderOccurrences.InWindow(reminder.Event!, windowStart + offset, now + offset,
                             fallbackZones.GetValueOrDefault(reminder.Event!.CalendarId)))
                {
                    due.Add((reminder, occStart));
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                logger.LogWarning(ex, "Skipping reminder {ReminderId}: its event {EventId} could not be evaluated",
                    reminder.Id, reminder.EventId);
            }
        }
        if (due.Count == 0)
        {
            await NoteNextChecksAsync(db, reminders, now, cancellationToken);
            return complete;
        }

        // One query settles what was already sent, rather than a round trip per occurrence.
        var dueIds = due.Select(d => d.Reminder.Id).Distinct().ToList();
        var dueStarts = due.Select(d => d.OccurrenceStartUtc).Distinct().ToList();
        var sent = (await db.NotificationLogs
                .Where(n => dueIds.Contains(n.ReminderId) && dueStarts.Contains(n.OccurrenceStartUtc))
                .Select(n => new { n.ReminderId, n.OccurrenceStartUtc })
                .ToListAsync(cancellationToken))
            .Select(n => (n.ReminderId, n.OccurrenceStartUtc))
            .ToHashSet();

        var ownerIds = due.Select(d => d.Reminder.Event!.Calendar!.OwnerUserId).Distinct().ToList();
        var owners = await db.Users
            .Where(u => ownerIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new Owner(u.Email, u.Use24HourClock != false, u.Language), cancellationToken);

        // Browser push targets, grouped by owner: one owner may have several (one per browser).
        var subsByOwner = (await db.PushSubscriptions
                .Where(s => ownerIds.Contains(s.UserId))
                .ToListAsync(cancellationToken))
            .GroupBy(s => s.UserId)
            .ToDictionary(g => g.Key, g => g.ToList());

        var queuedMail = false;
        var fresh = due.Where(d => sent.Add((d.Reminder.Id, d.OccurrenceStartUtc))).ToList(); // the rest were already delivered

        // Mail first: queued and noted in one save each, so a crash neither loses nor repeats one.
        foreach (var (reminder, occStart) in fresh.Where(d => d.Reminder.Channel != ReminderChannel.WebPush))
        {
            var ev = reminder.Event!;
            var ownerUserId = ev.Calendar!.OwnerUserId;
            try
            {
                await QueueMailAsync(
                    reminder, ev, occStart, ownerUserId, owners.GetValueOrDefault(ownerUserId) ?? Owner.Unknown,
                    IsLate(reminder, ev, occStart, now), mail, cancellationToken);
                db.NotificationLogs.Add(LogOf(reminder.Id, occStart, now));
                await db.SaveChangesAsync(cancellationToken);
                queuedMail = true;
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                // One user's broken mailbox must not hold up everyone else's reminders.
                logger.LogWarning(ex, "Reminder {ReminderId} for {EventId} @ {Occurrence:o} failed to send",
                    reminder.Id, ev.Id, occStart);
                foreach (var entry in db.ChangeTracker.Entries().Where(e => e.State == EntityState.Added).ToList())
                {
                    entry.State = EntityState.Detached;
                }
                complete = complete && IsLate(reminder, ev, occStart, now); // for a few minutes it is tried again
            }
        }

        // Browser reminders side by side, in small groups each noted as soon as it is out.
        foreach (var group in fresh.Where(d => d.Reminder.Channel == ReminderChannel.WebPush).Chunk(ParallelPushes))
        {
            var results = await Task.WhenAll(group.Select(d =>
            {
                var ownerUserId = d.Reminder.Event!.Calendar!.OwnerUserId;
                return PushAsync(
                    d.Reminder, d.Reminder.Event!, d.OccurrenceStartUtc, owners.GetValueOrDefault(ownerUserId) ?? Owner.Unknown,
                    subsByOwner.GetValueOrDefault(ownerUserId), push, snoozes, snoozed: false,
                    IsLate(d.Reminder, d.Reminder.Event!, d.OccurrenceStartUtc, now), cancellationToken);
            }));
            foreach (var (d, result) in group.Zip(results))
            {
                Prune(db, result.Expired);
                db.NotificationLogs.Add(LogOf(d.Reminder.Id, d.OccurrenceStartUtc, now, result.Failed ? now + RetryPushFor : null));
            }
            await db.SaveChangesAsync(cancellationToken);
        }

        if (queuedMail)
        {
            outboxSignal?.Poke();
        }
        if (complete)
        {
            await NoteNextChecksAsync(db, reminders, now, cancellationToken);
        }
        return complete;
    }

    private static NotificationLog LogOf(Guid reminderId, DateTime occStart, DateTime now, DateTime? retryUntil = null) =>
        new() { Id = Guid.NewGuid(), ReminderId = reminderId, OccurrenceStartUtc = occStart, SentAtUtc = now, RetryUntilUtc = retryUntil };

    private static void Prune(AppDbContext db, IEnumerable<PushSubscription> gone)
    {
        foreach (var sub in gone.Where(s => db.Entry(s).State != EntityState.Deleted))
        {
            db.PushSubscriptions.Remove(sub);
        }
    }

    /// <summary>Whether a reminder goes out well after its time — the server was away. (An all-day
    /// event begins somewhere in a day's span around its stored date, so it takes a day more.)</summary>
    private static bool IsLate(Reminder reminder, CalendarEvent ev, DateTime occStart, DateTime now) =>
        occStart.AddMinutes(-reminder.MinutesBefore) < now - LateAfter - (ev.IsAllDay ? ReminderOccurrences.AllDaySlack : TimeSpan.Zero);

    /// <summary>
    /// Notes, for each series just looked at, before when none of its reminders comes due: the
    /// next runs leave it alone until then instead of expanding every series of every user each
    /// minute. Any change to the series clears the note (<see cref="AppDbContext"/>). All-day
    /// series without a zone stay out of this: their zone is their calendar's, and can change with
    /// any other event in it.
    /// </summary>
    private async Task NoteNextChecksAsync(AppDbContext db, List<Reminder> reminders, DateTime now, CancellationToken cancellationToken)
    {
        var notes = new List<(CalendarEvent Event, DateTime Check)>();
        foreach (var series in reminders.Where(r => r.Event!.RRule is not null).GroupBy(r => r.EventId))
        {
            var ev = series.First().Event!;
            if (ev.IsAllDay && !TimeZones.TryFind(ev.TimeZoneId, out _))
            {
                continue;
            }
            var check = now + CheckAhead;
            try
            {
                foreach (var reminder in series)
                {
                    var offset = TimeSpan.FromMinutes(reminder.MinutesBefore);
                    foreach (var occ in ReminderOccurrences.InWindow(ev, now + offset, now + offset + CheckAhead).Take(1))
                    {
                        // An all-day start is stored up to a day from where its day really begins.
                        var trigger = occ - offset - (ev.IsAllDay ? ReminderOccurrences.AllDaySlack : TimeSpan.Zero);
                        check = trigger < check ? trigger : check;
                    }
                }
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                continue; // already logged above; it is looked at again next time
            }
            if (check > now)
            {
                notes.Add((ev, check));
            }
        }
        foreach (var chunk in notes.Chunk(500))
        {
            // Not through the change tracker: this is no change to the event. One saved since it
            // was read keeps its cleared note — its version moved.
            await using var transaction = await db.Database.BeginTransactionAsync(cancellationToken);
            foreach (var (ev, check) in chunk)
            {
                await db.Events
                    .Where(e => e.Id == ev.Id && e.UpdatedAt == ev.UpdatedAt)
                    .ExecuteUpdateAsync(s => s.SetProperty(e => e.ReminderCheckUtc, check), cancellationToken);
            }
            await transaction.CommitAsync(cancellationToken);
        }
    }

    /// <summary>Browser reminders that reached no device (the push service was down): again, until
    /// one does or it is too late to matter.</summary>
    private async Task RetryPushesAsync(
        AppDbContext db, IWebPushSender push, ReminderSnoozes? snoozes, DateTime now, CancellationToken cancellationToken)
    {
        var waiting = await db.NotificationLogs.Where(n => n.RetryUntilUtc != null).OrderBy(n => n.RetryUntilUtc).Take(200).ToListAsync(cancellationToken);
        if (waiting.Count == 0)
        {
            return;
        }
        var ids = waiting.Select(n => n.ReminderId).ToList();
        var reminders = await db.Reminders
            .Include(r => r.Event!).ThenInclude(e => e.Calendar)
            .Where(r => ids.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, cancellationToken);
        var taskReminders = await db.TaskReminders
            .Include(r => r.Task!).ThenInclude(t => t.Calendar)
            .Where(r => ids.Contains(r.Id))
            .ToDictionaryAsync(r => r.Id, cancellationToken);
        var ownerIds = reminders.Values.Select(r => r.Event!.Calendar!.OwnerUserId)
            .Concat(taskReminders.Values.Select(r => r.Task!.Calendar!.OwnerUserId)).Distinct().ToList();
        var owners = await db.Users
            .Where(u => ownerIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new Owner(null, u.Use24HourClock != false, u.Language), cancellationToken);
        var subsByOwner = (await db.PushSubscriptions.Where(s => ownerIds.Contains(s.UserId)).ToListAsync(cancellationToken))
            .GroupBy(s => s.UserId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var group in waiting.Chunk(ParallelPushes))
        {
            var results = await Task.WhenAll(group.Select(async log =>
            {
                if (log.RetryUntilUtc >= now && taskReminders.TryGetValue(log.ReminderId, out var ofTask))
                {
                    var taskOwner = ofTask.Task!.Calendar!.OwnerUserId;
                    if (!TaskReminders.IsOpen(ofTask.Task) || subsByOwner.GetValueOrDefault(taskOwner) is not { Count: > 0 } subs)
                    {
                        return new PushOutcome(false, []);
                    }
                    var owner = owners.GetValueOrDefault(taskOwner) ?? Owner.Unknown;
                    using var language = Texts.In(owner.Language);
                    var text = TaskReminders.PushFor(ofTask, log.OccurrenceStartUtc, owner.Use24Hour);
                    return (await SendToAllAsync(push, subs, text, cancellationToken)).Outcome;
                }
                if (!reminders.TryGetValue(log.ReminderId, out var reminder) || log.RetryUntilUtc < now)
                {
                    return new PushOutcome(false, []); // changed or deleted since, or given up
                }
                var ownerUserId = reminder.Event!.Calendar!.OwnerUserId;
                return await PushAsync(
                    reminder, reminder.Event!, log.OccurrenceStartUtc, owners.GetValueOrDefault(ownerUserId) ?? Owner.Unknown,
                    subsByOwner.GetValueOrDefault(ownerUserId), push, snoozes, snoozed: false, late: false, cancellationToken);
            }));
            foreach (var (log, result) in group.Zip(results))
            {
                Prune(db, result.Expired);
                if (!result.Failed)
                {
                    log.RetryUntilUtc = null;
                }
            }
            await db.SaveChangesAsync(cancellationToken);
        }
    }

    private async Task QueueMailAsync(
        Reminder reminder, CalendarEvent ev, DateTime occStartUtc, Guid ownerUserId, Owner owner, bool late,
        IMailOutbox mail, CancellationToken cancellationToken)
    {
        var ownerEmail = owner.Email;

        if (string.IsNullOrWhiteSpace(ownerEmail))
        {
            logger.LogWarning("No email on file for event {EventId}; skipping reminder", ev.Id);
            return;
        }

        using var language = Texts.In(owner.Language);
        var subject = Texts.Get("reminder.subject", ("title", ev.Title));
        var body = (ev.IsAllDay
                       ? Texts.Get("reminder.mailAllDay", ("title", ev.Title), ("date", FormatDate(occStartUtc)))
                       : Texts.Get("reminder.mailTimed", ("title", ev.Title), ("when", FormatLocal(occStartUtc, ev.TimeZoneId, owner.Use24Hour)))) +
                   Details(ev, late);

        var message = new MimeMessage();
        message.To.Add(MailboxAddress.Parse(ownerEmail));
        message.Subject = subject;
        message.Body = new TextPart("plain") { Text = body };

        // Queued for the owner's own connected mail account (From uses their FromAddress override
        // when set) — staged, not saved, so it commits together with the NotificationLog row:
        // a crash between the two can neither lose the reminder nor send it twice. Without a
        // configured account there's nothing to send from, so the reminder is only logged.
        var queued = await mail.QueueAsync(ownerUserId, message, OutboxKind.Reminder, cancellationToken, save: false);
        if (queued)
        {
            logger.LogInformation("Queued {Channel} reminder for {EventId} @ {Occurrence:o}",
                reminder.Channel, ev.Id, occStartUtc);
        }
        else
        {
            logger.LogInformation(
                "[reminder:no-mail-account] user {UserId} has no connected mail account; reminder for {EventId} not sent",
                ownerUserId, ev.Id);
        }
    }

    private static string Details(CalendarEvent ev, bool late) =>
        (string.IsNullOrWhiteSpace(ev.Location) ? "" : "\n" + Texts.Get("reminder.location", ("location", ev.Location))) +
        (late ? "\n" + LateNote : "");

    internal static string LateNote => Texts.Get("reminder.late");

    /// <summary>What became of one browser reminder. <see cref="Failed"/>: there are devices, and
    /// none could be reached — worth another try.</summary>
    internal sealed record PushOutcome(bool Failed, IReadOnlyList<PushSubscription> Expired);

    /// <summary>Sends one message to all of an owner's browsers at once.</summary>
    internal static async Task<(PushOutcome Outcome, int Sent)> SendToAllAsync(
        IWebPushSender push, IReadOnlyList<PushSubscription> subscriptions, PushMessage message, CancellationToken cancellationToken)
    {
        var results = await Task.WhenAll(subscriptions.Select(async sub =>
        {
            try
            {
                return (sub, result: await push.SendAsync(sub, message, cancellationToken));
            }
            catch (Exception ex) when (ex is not OperationCanceledException)
            {
                return (sub, result: PushSendResult.Failed);
            }
        }));
        var sent = results.Count(r => r.result == PushSendResult.Sent);
        return (new PushOutcome(
            sent == 0 && results.Any(r => r.result == PushSendResult.Failed),
            results.Where(r => r.result == PushSendResult.Expired).Select(r => r.sub).ToList()), sent);
    }

    /// <summary>Touches no database: several run side by side, and a context serves one at a time.</summary>
    private async Task<PushOutcome> PushAsync(
        Reminder reminder, CalendarEvent ev, DateTime occStartUtc, Owner owner, List<PushSubscription>? subscriptions,
        IWebPushSender push, ReminderSnoozes? snoozes, bool snoozed, bool late, CancellationToken cancellationToken)
    {
        if (!push.IsConfigured)
        {
            logger.LogInformation(
                "[reminder:no-vapid] Web Push reminder for {EventId} not sent: VAPID keys are not configured", ev.Id);
            return new PushOutcome(false, []);
        }

        if (subscriptions is not { Count: > 0 })
        {
            logger.LogInformation(
                "[reminder:no-push-subscription] no browser subscriptions for event {EventId}; reminder not sent", ev.Id);
            return new PushOutcome(false, []);
        }

        using var language = Texts.In(owner.Language);
        var body = (ev.IsAllDay
                       ? Texts.Get("reminder.pushAllDay", ("date", FormatDate(occStartUtc)))
                       : Texts.Get("reminder.pushTimed", ("when", FormatLocal(occStartUtc, ev.TimeZoneId, owner.Use24Hour)))) +
                   Details(ev, late);
        // Same tag for every browser + this occurrence, so a second device doesn't stack a duplicate.
        var message = new PushMessage(
            Texts.Get(snoozed ? "reminder.snoozed" : "reminder.subject", ("title", ev.Title)), body, Url: "/", Tag: $"{reminder.Id}:{occStartUtc:O}",
            SnoozeToken: snoozes?.CreateToken(ev.Calendar!.OwnerUserId, reminder.Id, occStartUtc));

        var (outcome, sent) = await SendToAllAsync(push, subscriptions, message, cancellationToken);
        if (sent > 0)
        {
            logger.LogInformation("Sent WebPush reminder for {EventId} @ {Occurrence:o} to {Count} browser(s)", ev.Id, occStartUtc, sent);
        }
        else if (outcome.Failed)
        {
            logger.LogWarning("WebPush reminder for {EventId} @ {Occurrence:o} reached no browser; trying again", ev.Id, occStartUtc);
        }
        return outcome;
    }

    /// <summary>How late a snoozed reminder may still be pushed (the server was down, say): after
    /// that it is dropped — an hour-old "in 10 minutes" helps nobody.</summary>
    private static readonly TimeSpan SnoozeGrace = TimeSpan.FromHours(1);

    /// <summary>Pushes the snoozed reminders that have come due again, each once.</summary>
    private async Task DeliverSnoozedAsync(
        AppDbContext db, IWebPushSender push, ReminderSnoozes? snoozes, DateTime now, CancellationToken cancellationToken)
    {
        var due = await db.ReminderSnoozes
            .Include(s => s.Reminder!).ThenInclude(r => r.Event!).ThenInclude(e => e.Calendar)
            .Where(s => s.SentAtUtc == null && s.DueAtUtc <= now)
            .Where(s => !db.Users.Any(u => u.Id == s.Reminder!.Event!.Calendar!.OwnerUserId && u.DisabledAtUtc != null))
            .ToListAsync(cancellationToken);
        if (due.Count == 0)
        {
            return;
        }

        var ownerIds = due.Select(s => s.Reminder!.Event!.Calendar!.OwnerUserId).Distinct().ToList();
        var owners = await db.Users
            .Where(u => ownerIds.Contains(u.Id))
            .ToDictionaryAsync(u => u.Id, u => new Owner(null, u.Use24HourClock != false, u.Language), cancellationToken);
        var subsByOwner = (await db.PushSubscriptions.Where(s => ownerIds.Contains(s.UserId)).ToListAsync(cancellationToken))
            .GroupBy(s => s.UserId)
            .ToDictionary(g => g.Key, g => g.ToList());

        foreach (var snooze in due)
        {
            snooze.SentAtUtc = now;
            if (snooze.DueAtUtc < now - SnoozeGrace)
            {
                continue;
            }
            var ev = snooze.Reminder!.Event!;
            var ownerUserId = ev.Calendar!.OwnerUserId;
            var outcome = await PushAsync(
                snooze.Reminder, ev, snooze.OccurrenceStartUtc, owners.GetValueOrDefault(ownerUserId) ?? Owner.Unknown,
                subsByOwner.GetValueOrDefault(ownerUserId), push, snoozes, snoozed: true, late: false, cancellationToken);
            Prune(db, outcome.Expired);
            if (outcome.Failed)
            {
                snooze.SentAtUtc = null; // still due next minute, until the grace runs out
            }
        }
        await db.SaveChangesAsync(cancellationToken);
    }

    /// <summary>The reminder owner's address, clock (not chosen = 24-hour) and language.</summary>
    private sealed record Owner(string? Email, bool Use24Hour, string? Language)
    {
        public static readonly Owner Unknown = new(null, true, null);
    }

    // Dates are in the language of the text around them — never in the server's own culture,
    // which in a container is the invariant one ("Tuesday, 01 September 2026") and elsewhere
    // whatever the host happens to run. Times follow the user's 12/24-hour choice.
    internal static string FormatDate(DateTime date) =>
        date.ToString(Texts.Get("reminder.dateFormat"), Texts.Culture);

    /// <summary>A timed start in the event's own zone. Not for all-day events: their stored
    /// start is a date, and reading it through a zone names the wrong hour or even the wrong day.</summary>
    internal static string FormatLocal(DateTime utc, string? timeZoneId, bool use24Hour)
    {
        var time = use24Hour ? "HH:mm" : "h:mm tt";
        if (TimeZones.Canonical(timeZoneId) is { } zoneId && TimeZones.TryFind(zoneId, out var tz))
        {
            var local = TimeZoneInfo.ConvertTimeFromUtc(DateTime.SpecifyKind(utc, DateTimeKind.Utc), tz);
            return $"{FormatDate(local)}, {local.ToString(time, CultureInfo.InvariantCulture)} ({zoneId})";
        }
        return $"{FormatDate(utc)}, {utc.ToString(time, CultureInfo.InvariantCulture)} UTC";
    }
}
