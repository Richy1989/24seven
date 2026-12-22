using CalendarIT.Domain;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Infrastructure.Mail;

/// <summary>Applies an inbound iMIP REQUEST/CANCEL to the recipient's own calendar.</summary>
public interface IIncomingInvitationService
{
    /// <summary>
    /// A REQUEST adds (or updates) the event on the recipient's default calendar as a received
    /// invitation (status NeedsAction); a CANCEL removes it. Returns true only when a row
    /// actually changed. Idempotent: a re-sent REQUEST with the same or older SEQUENCE is a no-op.
    /// <paramref name="senderVerified"/> says whether the message came From the organizer it
    /// names; when it didn't (a forward), a REQUEST still lands but always as pending, and a
    /// CANCEL is refused.
    /// </summary>
    Task<bool> ApplyRequestAsync(Guid recipientUserId, ImipRequest request, bool senderVerified = true, CancellationToken cancellationToken = default);
}

/// <summary>
/// EF Core-backed delivery of invitations others send us over email. The event is written onto
/// the recipient's own default calendar, keyed by shared UID + owner, and flagged with
/// <see cref="CalendarEvent.InvitationStatus"/> so the UI can show it as pending. It carries no
/// attendees or reminders of its own, so the recipient editing or deleting it never fans out
/// further invitations — it is just an event on their calendar (mirrors the same-instance copy).
///
/// An inbound message can only ever touch the mailbox owner's calendar, and it will never
/// overwrite an event the user actually owns: a matching UID whose <c>InvitationStatus</c> is
/// null (i.e. their own event) is left untouched, so a forged or colliding UID can't stomp it.
///
/// <para>An invitation not sent by its organizer — typically one the user forwarded to
/// themselves, so From is the forwarder — is delivered all the same, because all it can do is
/// propose an event: it lands (or, when it moves an invitation forward, lands again) as
/// NeedsAction, and the user accepts or declines it. It can't cancel: a CANCEL deletes without
/// asking, so it has to come from the organizer.</para>
///
/// <para>A series arrives whole (master plus RECURRENCE-ID overrides) and is written whole; an
/// update or cancellation of single instances carries only those, and touches only them.</para>
/// </summary>
public sealed class IncomingInvitationService(AppDbContext db, TimeProvider timeProvider) : IIncomingInvitationService
{
    public async Task<bool> ApplyRequestAsync(Guid recipientUserId, ImipRequest request, bool senderVerified = true, CancellationToken cancellationToken = default)
    {
        // A UID is unique per calendar only, so there may be several.
        var sameUid = await db.Events
            .Include(e => e.Reminders)
            .Include(e => e.Attendees)
            .Include(e => e.Overrides).ThenInclude(o => o.Reminders)
            .AsSplitQuery()
            .Where(e => e.Uid == request.Uid && e.Calendar!.OwnerUserId == recipientUserId && e.Calendar.SourceUrl == null && e.SeriesMasterId == null)
            .OrderBy(e => e.CreatedAt)
            .ToListAsync(cancellationToken);
        var existing = sameUid.FirstOrDefault(e => e.InvitationStatus is not null) ?? sameUid.FirstOrDefault();

        // Only ever a received invitation — never the user's own event under a colliding UID.
        if (existing is { InvitationStatus: null })
        {
            return false;
        }

        var now = timeProvider.GetUtcNow().UtcDateTime;

        if (request.Method == ImipRequestMethod.Cancel)
        {
            if (existing is null || !senderVerified)
            {
                return false;
            }
            if (request.IsInstanceOnly && existing.RRule is not null)
            {
                // Cancelling some occurrences: suppress just those (and drop their edits).
                var cancelled = (request.Overrides ?? [])
                    .Select(ICalEventMapper.ReadRecurrenceIdUtc)
                    .OfType<DateTime>()
                    .ToHashSet();
                var suppressed = ExDates.Parse(existing.ExDates);
                suppressed.UnionWith(cancelled);
                existing.ExDates = ExDates.Format(suppressed.Order());
                foreach (var o in existing.Overrides.Where(o => o.RecurrenceIdUtc is { } r && cancelled.Contains(ExDates.TruncateToSeconds(r))).ToList())
                {
                    existing.Overrides.Remove(o);
                    db.Events.Remove(o);
                }
                existing.UpdatedAt = now;
            }
            else
            {
                db.Events.Remove(existing); // its overrides go with it
            }
            await db.SaveChangesAsync(cancellationToken);
            return true;
        }

        if (existing is not null && request.Sequence < existing.Sequence)
        {
            return false; // a stale re-send of an older version; the current copy already wins
        }
        var stamp = StampOf(request.Event);
        if (existing is not null && request.Sequence == existing.Sequence
            && (!senderVerified || !IsNewer(stamp, existing)))
        {
            return false; // the same version again; don't undo what the user did to it since
        }
        if (existing is null && await WasDeletedAsync(recipientUserId, request, cancellationToken))
        {
            return false; // the user deleted this very version; only a newer one is worth asking about
        }
        if (!ICalEventMapper.HasStorableStart(request.Event))
        {
            return false;
        }

        var writer = new SeriesWriter(db);
        CalendarEvent evt;
        if (request.IsInstanceOnly && existing is { RRule: not null })
        {
            // An update to single occurrences of a series we already have.
            writer.UpsertOverrides(existing, request.Overrides ?? [], now, categories: null, replaceAlarms: false);
            evt = existing;
        }
        else
        {
            var calendarId = existing?.CalendarId
                ?? (await DefaultCalendar.GetOrCreateAsync(db, timeProvider, recipientUserId, cancellationToken)).Id;
            // Copy the organizer's event fields (title/times/tz/rrule/…); no categories to resolve
            // against, so an incoming COLOR is kept as the legacy hex fallback. Someone else's
            // alarms aren't ours, so reminders are left alone.
            evt = writer.Write(
                existing, request.Event, request.IsInstanceOnly ? [] : request.Overrides ?? [],
                calendarId, request.Uid, now, categories: null, replaceAlarms: false);
        }

        // New invitations are pending; so is any change the organizer didn't send themselves.
        if (existing is null || !senderVerified)
        {
            evt.InvitationStatus = AttendeeStatus.NeedsAction;
        }

        // Uid, CreatedAt, InvitationStatus and OrganizerEmail are ours to own and are set here.
        evt.Sequence = Math.Max(evt.Sequence, request.Sequence);
        evt.OrganizerEmail = request.OrganizerEmail;
        evt.InvitationStampUtc = stamp ?? evt.InvitationStampUtc;
        foreach (var o in evt.Overrides)
        {
            SeriesWriter.InheritFromMaster(o, evt);
        }

        await db.SaveChangesAsync(cancellationToken);
        return true;
    }

    /// <summary>Of two messages with the same SEQUENCE the one stamped later wins (RFC 5546
    /// §2.1.5) — some calendars send changes without raising it. An invitation from before stamps
    /// were kept is compared by when it was last changed here.</summary>
    private static bool IsNewer(DateTime? stamp, CalendarEvent existing) =>
        stamp is { } at && at > (existing.InvitationStampUtc ?? existing.UpdatedAt);

    private static DateTime? StampOf(Ical.Net.CalendarComponents.CalendarEvent ve)
    {
        try
        {
            return ve.DtStamp is { } stamp ? ExDates.TruncateToSeconds(DateTime.SpecifyKind(stamp.AsUtc, DateTimeKind.Utc)) : null;
        }
        catch (Exception)
        {
            return null;
        }
    }

    private Task<bool> WasDeletedAsync(Guid userId, ImipRequest request, CancellationToken cancellationToken) =>
        db.DeletedResources.AnyAsync(
            d => d.Uid == request.Uid && d.InvitationSequence != null && d.InvitationSequence >= request.Sequence
                && db.Calendars.Any(c => c.Id == d.CalendarId && c.OwnerUserId == userId),
            cancellationToken);
}
