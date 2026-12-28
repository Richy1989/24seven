using CalendarIT.Application;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Identity;
using CalendarIT.Infrastructure.Mail;
using CalendarIT.Infrastructure.Notifications;
using CalendarIT.Infrastructure.Profile;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using MimeKit;

namespace CalendarIT.Tests;

/// <summary>What is written while nobody is asking — mails, notifications — is in the account's language.</summary>
public sealed class AccountLanguageTests : UserFixture
{
    private Task<string?> LanguageAsync() => UserLanguages.OfAsync(Db(), Me);

    [Fact]
    public async Task PickedLanguage_IsKept_AndOneTheServerLacksMeansEnglish()
    {
        var profile = new ProfileService(Db());
        Assert.Null(await LanguageAsync());

        await profile.SetLanguageAsync(Me, "de-AT");
        Assert.Equal("de", await LanguageAsync());

        await profile.SetLanguageAsync(Me, "xx");
        Assert.Equal("en", await LanguageAsync());
        Assert.Null(await UserLanguages.OfAsync(Db(), Other));
    }

    [Fact]
    public async Task ARefresh_FillsInAnUnknownLanguage_ButKeepsAPickedOne()
    {
        await UserLanguages.SetAsync(Db(), Me, null, onlyIfUnknown: true);
        Assert.Null(await LanguageAsync());
        await UserLanguages.SetAsync(Db(), Me, "de", onlyIfUnknown: true);
        Assert.Equal("de", await LanguageAsync());
        await UserLanguages.SetAsync(Db(), Me, "en", onlyIfUnknown: true);
        Assert.Equal("de", await LanguageAsync());
        await UserLanguages.SetAsync(Db(), Me, "en", onlyIfUnknown: false);
        Assert.Equal("en", await LanguageAsync());
    }

    [Fact]
    public async Task Reminders_AreInTheOwnersLanguage()
    {
        var db = Db();
        await UserLanguages.SetAsync(db, Me, "de", onlyIfUnknown: false);
        var theirs = (await DefaultCalendar.GetOrCreateAsync(db, Time, Other)).Id;
        foreach (var calendar in new[] { CalendarId, theirs })
        {
            db.Events.Add(new CalendarEvent
            {
                Id = Guid.NewGuid(), CalendarId = calendar, Uid = $"{Guid.NewGuid():N}@x", Title = "Zahnarzt", Location = "Wien",
                StartUtc = new DateTime(2026, 9, 1, 9, 0, 0, DateTimeKind.Utc), TimeZoneId = "Europe/Vienna",
                CreatedAt = Time.Now.UtcDateTime, UpdatedAt = Time.Now.UtcDateTime,
                Reminders =
                [
                    new Reminder { Id = Guid.NewGuid(), MinutesBefore = 60, Channel = ReminderChannel.Email },
                    new Reminder { Id = Guid.NewGuid(), MinutesBefore = 60, Channel = ReminderChannel.WebPush },
                ],
            });
        }
        db.PushSubscriptions.Add(new PushSubscription { Id = Guid.NewGuid(), UserId = Me, Endpoint = "https://push.example/1", P256dh = "k", Auth = "a" });
        await db.SaveChangesAsync();

        var mail = new FakeMailOutbox();
        var push = new FakeWebPushSender();
        await new ReminderDispatchJob(
            new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>(),
            Time, NullLogger<ReminderDispatchJob>.Instance).RunAsync(db, mail, push);

        var mine = Assert.Single(mail.Sent, m => m.UserId == Me).Message;
        Assert.Equal("Erinnerung: Zahnarzt", mine.Subject);
        Assert.Equal("„Zahnarzt“ beginnt: Dienstag, 1. September 2026, 11:00 (Europe/Vienna).\nOrt: Wien", ((TextPart)mine.Body!).Text);
        var other = Assert.Single(mail.Sent, m => m.UserId == Other).Message;
        Assert.Equal("Reminder: Zahnarzt", other.Subject);
        Assert.Contains("Tuesday, 1 September 2026", ((TextPart)other.Body!).Text);
        var message = Assert.Single(push.Sent).Message;
        Assert.Equal("Erinnerung: Zahnarzt", message.Title);
        Assert.StartsWith("Beginn: Dienstag, 1. September 2026, 11:00", message.Body);
        Assert.Null(Texts.Current);
    }

    [Fact]
    public async Task StarterNames_AreInTheAccountsLanguage()
    {
        await UserLanguages.SetAsync(Db(), Other, "de", onlyIfUnknown: false);
        Assert.Equal("Persönlich", (await DefaultCalendar.GetOrCreateAsync(Db(), Time, Other)).Name);
        Assert.Equal("Personal", (await Db().Calendars.SingleAsync(c => c.Id == CalendarId)).Name);
    }

    [Fact]
    public void Invitations_AreInTheLanguageThatIsSet()
    {
        var me = new MailAccount { UserId = Me, Address = MyEmail, SmtpHost = "smtp.example.com", Username = MyEmail };
        var guest = new Attendee { Email = "guest@example.com" };
        var day = new CalendarEvent
        {
            Id = Guid.NewGuid(), Uid = "x@y", Title = "Ausflug", IsAllDay = true, OrganizerEmail = "boss@example.com",
            StartUtc = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc), Attendees = [guest],
        };
        using var german = Texts.In("de");

        var invitation = InvitationBuilder.BuildRequest(me, day, guest);
        Assert.Equal("Einladung: Ausflug", invitation.Subject);
        Assert.Contains("Dienstag, 1. Dezember 2026 (ganztägig)", invitation.TextBody);
        var reply = InvitationBuilder.BuildReply(me, day, AttendeeStatus.Tentative);
        Assert.Equal("Mit Vorbehalt zugesagt: Ausflug", reply.Subject);
        Assert.Contains("PARTSTAT=TENTATIVE", ((MultipartAlternative)reply.Body!).OfType<TextPart>().Last().Text);
    }
}
