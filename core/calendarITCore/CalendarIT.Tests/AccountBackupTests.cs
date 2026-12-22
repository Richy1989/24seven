using System.IO.Compression;
using System.Text;
using CalendarIT.Application;
using CalendarIT.Application.Calendars;
using CalendarIT.Application.Contacts;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Contacts;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Tests;

public sealed class AccountBackupTests : UserFixture
{
    private AccountBackup Backup()
    {
        var db = Db();
        return new AccountBackup(db, Time, new CalendarIoService(db, Time), new ContactService(db, Time));
    }

    private async Task<byte[]> FullAccountAsync()
    {
        var db = Db();
        var category = new Category { Id = Guid.NewGuid(), OwnerUserId = Me, Name = "Family", Color = "#aa3344" };
        var work = new Calendar
        {
            Id = Guid.NewGuid(), OwnerUserId = Me, Name = "Work / Büro", DefaultCategoryId = category.Id, DefaultReminders = "15:WebPush",
            CreatedAt = Time.Now.UtcDateTime.AddMinutes(1),
        };
        db.Categories.Add(category);
        db.Calendars.Add(work);
        db.Calendars.Add(new Calendar
        {
            Id = Guid.NewGuid(), OwnerUserId = Me, Name = "Holidays", SourceUrl = "https://example.org/h.ics", RefreshMinutes = 720,
            CreatedAt = Time.Now.UtcDateTime.AddMinutes(2),
        });
        db.Events.Add(new CalendarEvent
        {
            Id = Guid.NewGuid(), CalendarId = CalendarId, Uid = "invited", Title = "Invited", StartUtc = Morning.UtcDateTime, Sequence = 3,
            InvitationStatus = AttendeeStatus.Accepted, OrganizerEmail = "boss@example.org",
        });
        await db.SaveChangesAsync();

        var series = await Events().CreateAsync(Me, Request("Series", rule: "FREQ=DAILY;COUNT=5", guests: ["guest@example.org"], calendarId: work.Id,
            reminders: [new ReminderInput { MinutesBefore = 5, Channel = "Email" }]));
        await Events().UpsertOccurrenceAsync(Me, series.Id, Morning.AddDays(1), Request("Moved", start: Morning.AddDays(1).AddHours(2)));
        db = Db();
        db.Attendees.Single().Status = AttendeeStatus.Tentative;
        await db.SaveChangesAsync();
        await new TaskService(Db(), Time).CreateAsync(Me, new SaveTaskRequest
        {
            Title = "Pay", CalendarId = work.Id, Due = Morning, Reminders = [new ReminderInput { MinutesBefore = 30, Channel = "WebPush" }],
        });
        var contacts = new ContactService(Db(), Time);
        var book = await contacts.CreateAddressBookAsync(Me, new SaveAddressBookRequest { Name = "Clients", Color = "#00ff00" });
        await contacts.CreateAsync(Me, new SaveContactRequest { AddressBookId = book.Id, GivenName = "Ann", FamilyName = "Rossi" });
        return await Backup().CreateAsync(Me);
    }

    [Fact]
    public async Task AWholeAccount_ComesBack_InANewOne()
    {
        var zip = await FullAccountAsync();
        Mailer.Requests.Clear();

        var result = await Backup().RestoreAsync(Other, new MemoryStream(zip));

        Assert.Equal(new RestoreResult(Calendars: 3, Entries: 3, Contacts: 1, Skipped: 0), result);
        Assert.Empty(Mailer.Requests);
        var db = Db();
        var work = await db.Calendars.Include(c => c.DefaultCategory).SingleAsync(c => c.OwnerUserId == Other && c.Name == "Work / Büro");
        Assert.Equal("Family", work.DefaultCategory!.Name);
        Assert.Equal("15:WebPush", work.DefaultReminders);
        var feed = await db.Calendars.SingleAsync(c => c.OwnerUserId == Other && c.SourceUrl != null);
        Assert.Equal(("https://example.org/h.ics", 720), (feed.SourceUrl, feed.RefreshMinutes));

        var series = await db.Events.Include(e => e.Attendees).Include(e => e.Reminders).Include(e => e.Overrides)
            .SingleAsync(e => e.CalendarId == work.Id && e.SeriesMasterId == null);
        Assert.Equal("Moved", series.Overrides.Single().Title);
        Assert.Equal(("guest@example.org", AttendeeStatus.Tentative), (series.Attendees.Single().Email, series.Attendees.Single().Status));
        Assert.Equal((5, ReminderChannel.Email), (series.Reminders.Single().MinutesBefore, series.Reminders.Single().Channel));

        var invited = await db.Events.SingleAsync(e => e.Uid == "invited" && e.Calendar!.OwnerUserId == Other);
        Assert.Equal((AttendeeStatus.Accepted, "boss@example.org", 3), (invited.InvitationStatus!.Value, invited.OrganizerEmail, invited.Sequence));
        Assert.Null(invited.KeptICal);
        Assert.Equal(30, (await db.TaskReminders.SingleAsync(r => r.Task!.CalendarId == work.Id)).MinutesBefore);
        Assert.Equal("Clients", (await db.Contacts.Include(c => c.AddressBook).SingleAsync(c => c.AddressBook!.OwnerUserId == Other)).AddressBook!.Name);
    }

    [Fact]
    public async Task RestoringIntoTheSameAccount_ChangesNothing_AndBringsBackWhatWasDeleted()
    {
        var zip = await FullAccountAsync();
        var again = await Backup().RestoreAsync(Me, new MemoryStream(zip));
        Assert.Equal((0, 0, 0), (again.Calendars, again.Entries, again.Contacts));

        var db = Db();
        db.Events.Remove(db.Events.Single(e => e.Uid == "invited"));
        await db.SaveChangesAsync();
        Assert.Equal(1, (await Backup().RestoreAsync(Me, new MemoryStream(zip))).Entries);
    }

    [Fact]
    public async Task OtherFiles_AreRefusedWithAReason()
    {
        await Assert.ThrowsAsync<InvalidInputException>(() => Backup().RestoreAsync(Me, new MemoryStream(Encoding.UTF8.GetBytes("BEGIN:VCALENDAR"))));

        static MemoryStream Zip(string name, string content)
        {
            var buffer = new MemoryStream();
            using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
            using (var entry = zip.CreateEntry(name).Open())
            {
                entry.Write(Encoding.UTF8.GetBytes(content));
            }
            buffer.Position = 0;
            return buffer;
        }
        await Assert.ThrowsAsync<InvalidInputException>(() => Backup().RestoreAsync(Me, Zip("a.txt", "x")));
        await Assert.ThrowsAsync<InvalidInputException>(() => Backup().RestoreAsync(Me, Zip("backup.json", "{")));
        var newer = await Assert.ThrowsAsync<InvalidInputException>(() =>
            Backup().RestoreAsync(Me, Zip("backup.json", "{\"format\":\"24seven-backup\",\"version\":99}")));
        Assert.Contains("newer version", newer.Message);
    }
}
