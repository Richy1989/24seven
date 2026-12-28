using CalendarIT.Application;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Notifications;
using Ical.Net.Serialization;
using MimeKit;
using DomainEvent = CalendarIT.Domain.CalendarEvent;
using ICalAttendee = Ical.Net.DataTypes.Attendee;
using ICalCalendar = Ical.Net.Calendar;
using ICalEvent = Ical.Net.CalendarComponents.CalendarEvent;
using Organizer = Ical.Net.DataTypes.Organizer;

namespace CalendarIT.Infrastructure.Mail;

/// <summary>
/// Builds iMIP (RFC 6047) invitation emails: a plain-text summary plus a text/calendar
/// part carrying METHOD:REQUEST (invite/update) or METHOD:CANCEL. Pure — no I/O — so
/// the message shape is unit-testable. Written in the language that is set (<see cref="Texts.In"/>).
/// </summary>
public static class InvitationBuilder
{
    public static MimeMessage BuildRequest(MailAccount organizer, DomainEvent evt, Attendee recipient) =>
        Build(organizer, evt, recipient, "REQUEST",
            subject: Texts.Get("invitation.subject", ("title", evt.Title)),
            intro: Texts.Get("invitation.intro", ("organizer", organizer.Address)));

    public static MimeMessage BuildCancel(MailAccount organizer, DomainEvent evt, Attendee recipient) =>
        Build(organizer, evt, recipient, "CANCEL",
            subject: Texts.Get("invitation.cancelSubject", ("title", evt.Title)),
            intro: Texts.Get("invitation.cancelIntro", ("organizer", organizer.Address)));

    /// <summary>
    /// An iMIP REPLY: our RSVP to an invitation we received. Carries METHOD:REPLY with the same
    /// UID/SEQUENCE, the original ORGANIZER, and a single ATTENDEE — us — with our PARTSTAT, which
    /// is how the organizer's calendar matches the response back to the guest they invited.
    /// </summary>
    public static MimeMessage BuildReply(MailAccount replier, DomainEvent evt, AttendeeStatus status)
    {
        var (partStat, text) = status switch
        {
            AttendeeStatus.Accepted => ("ACCEPTED", "invitation.accepted"),
            AttendeeStatus.Declined => ("DECLINED", "invitation.declined"),
            AttendeeStatus.Tentative => ("TENTATIVE", "invitation.tentative"),
            _ => ("NEEDS-ACTION", "invitation.responded"),
        };

        var organizerEmail = evt.OrganizerEmail
            ?? throw new ArgumentException("Cannot reply to an invitation with no organizer.", nameof(evt));

        var ve = ICalEventMapper.ToSharedEvents(evt, null)[0];
        ve.Sequence = evt.Sequence;
        ve.Organizer = new Organizer($"mailto:{organizerEmail}");
        // A REPLY names exactly one attendee: the person replying.
        ve.Attendees.Clear();
        ve.Attendees.Add(new ICalAttendee($"mailto:{replier.Address}")
        {
            CommonName = replier.Address,
            ParticipationStatus = partStat,
        });

        var cal = new ICalCalendar { ProductId = "-//CalendarIT//EN", Method = "REPLY" };
        cal.Events.Add(ve);
        var ics = new CalendarSerializer().SerializeToString(cal)!;

        var calendarPart = new TextPart("calendar") { Text = ics };
        calendarPart.ContentType.Parameters.Add("method", "REPLY");

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(replier.Address, replier.Address));
        message.To.Add(MailboxAddress.Parse(organizerEmail));
        message.Subject = Texts.Get(text, ("title", evt.Title));
        message.Body = new MultipartAlternative
        {
            new TextPart("plain") { Text = Texts.Get(text + "Text", ("guest", replier.Address), ("title", evt.Title)) },
            calendarPart,
        };
        return message;
    }

    private static MimeMessage Build(
        MailAccount organizer, DomainEvent evt, Attendee recipient, string method, string subject, string intro)
    {
        var cal = new ICalCalendar { ProductId = "-//CalendarIT//EN", Method = method };
        foreach (var ve in ToInviteEvents(organizer, evt, method, recipient))
        {
            cal.Events.Add(ve);
        }
        var ics = new CalendarSerializer().SerializeToString(cal)!;

        var lines = new List<string> { intro, string.Empty, evt.Title, When(evt) };
        if (!string.IsNullOrWhiteSpace(evt.Location))
        {
            lines.Add(evt.Location);
        }
        if (!string.IsNullOrWhiteSpace(evt.Description))
        {
            lines.Add(string.Empty);
            lines.Add(evt.Description);
        }

        var calendarPart = new TextPart("calendar") { Text = ics };
        calendarPart.ContentType.Parameters.Add("method", method);

        var message = new MimeMessage();
        message.From.Add(new MailboxAddress(organizer.Address, organizer.Address));
        message.To.Add(new MailboxAddress(recipient.Name ?? recipient.Email, recipient.Email));
        message.Subject = subject;
        message.Body = new MultipartAlternative
        {
            new TextPart("plain") { Text = string.Join('\n', lines) },
            calendarPart,
        };
        return message;
    }

    /// <summary>When it is, on the clock of the event's own zone, as reminders say it.</summary>
    private static string When(DomainEvent evt)
    {
        if (evt.IsAllDay)
        {
            var first = ReminderDispatchJob.FormatDate(evt.StartUtc);
            return evt.EndUtc is { } last && last.Date > evt.StartUtc.Date
                ? Texts.Get("invitation.allDay", ("date", $"{first} – {ReminderDispatchJob.FormatDate(last)}"))
                : Texts.Get("invitation.allDay", ("date", first));
        }
        return ReminderDispatchJob.FormatLocal(evt.StartUtc, evt.TimeZoneId, use24Hour: true);
    }

    /// <summary>
    /// The VEVENTs as sent to guests: the series with its edited occurrences (a REQUEST is the
    /// whole current state; without the overrides a moved occurrence would just disappear from
    /// the guest's calendar), or the bare event for a CANCEL. Each carries ORGANIZER/ATTENDEE/SEQUENCE.
    /// </summary>
    private static IEnumerable<ICalEvent> ToInviteEvents(MailAccount organizer, DomainEvent evt, string method, Attendee recipient) =>
        ICalEventMapper.ToSharedEvents(evt, method == "CANCEL" ? null : evt.Overrides)
            .Select(ve => Decorate(ve, organizer, evt, method, recipient));

    private static ICalEvent Decorate(ICalEvent ve, MailAccount organizer, DomainEvent evt, string method, Attendee recipient)
    {
        ve.Sequence = evt.Sequence;
        ve.Organizer = new Organizer($"mailto:{organizer.Address}");
        if (method == "CANCEL")
        {
            ve.Status = "CANCELLED";
        }
        // A CANCEL for a guest just removed from the event must still list them, or their
        // calendar can't match the cancellation to themselves.
        var attendees = evt.Attendees.Any(a => a.Email.Equals(recipient.Email, StringComparison.OrdinalIgnoreCase))
            ? evt.Attendees
            : evt.Attendees.Append(recipient);
        foreach (var a in attendees)
        {
            ve.Attendees.Add(ICalEventMapper.ToICalAttendee(a));
        }
        return ve;
    }
}
