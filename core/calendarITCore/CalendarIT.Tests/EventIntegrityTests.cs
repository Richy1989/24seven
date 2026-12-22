using CalendarIT.Application;
using CalendarIT.Application.Calendars;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Mail;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Tests;

/// <summary>Saving events: dates, quotas, versions, guests hearing of what concerns them only.</summary>
public sealed class EventIntegrityTests : UserFixture
{
    [Fact]
    public async Task ADateAtTheEndOfTime_IsRefused_ByTheApiAndByCalDav()
    {
        var never = new DateTimeOffset(9999, 12, 31, 0, 0, 0, TimeSpan.Zero);
        await Assert.ThrowsAsync<InvalidInputException>(() => Events().CreateAsync(Me, new SaveEventRequest { Title = "Never", Start = never, AllDay = true }));
        await Assert.ThrowsAsync<InvalidInputException>(() => Events().CreateAsync(Me, new SaveEventRequest { Title = "Long", Start = Morning, End = never }));

        var put = await Put("x.ics", Ics(VEvent("x", "SUMMARY:Never", "DTSTART;VALUE=DATE:99991231")));
        Assert.Equal(403, put.Status);
        Assert.Contains("max-date-time", put.Body);
        Assert.Empty(Db().Events);
    }

    [Fact]
    public async Task AStoredDateAtTheEndOfTime_NoLongerBreaksSyncOrExport()
    {
        var db = Db();
        foreach (var (title, start, allDay) in new[]
                 {
                     ("Never", new DateTime(9999, 12, 31, 0, 0, 0, DateTimeKind.Utc), true),
                     ("Nearly", new DateTime(9999, 12, 31, 23, 30, 0, DateTimeKind.Utc), false),
                     ("Fine", Morning.UtcDateTime, false),
                 })
        {
            db.Events.Add(new CalendarEvent
            {
                Id = Guid.NewGuid(), CalendarId = CalendarId, Uid = title, Title = title, StartUtc = start, IsAllDay = allDay,
                TimeZoneId = allDay ? null : "Europe/Vienna", UpdatedAt = Time.Now.UtcDateTime,
            });
        }
        await db.SaveChangesAsync();

        var report = await Report(QueryAll);
        Assert.Equal(207, report.Status);
        Assert.Contains("SUMMARY:Fine", report.Body);
        Assert.Contains("SUMMARY:Never", report.Body);

        var ics = await new CalendarIoService(Db(), Time).ExportAsync(Me);
        Assert.Contains("SUMMARY:Fine", ics);
        Assert.Contains("SUMMARY:Nearly", ics);
    }

    [Fact]
    public async Task AFilesImpossibleDates_AreSkipped_AndAnEndlessEndIsShortened()
    {
        var result = await new CalendarIoService(Db(), Time).ImportAsync(Me, Ics(
            VEvent("never", "SUMMARY:Never", "DTSTART;VALUE=DATE:99991231"),
            VEvent("open", "SUMMARY:Open end", "DTSTART:20260901T100000Z", "DTEND:99991231T235959Z")));

        Assert.Equal(1, result.Imported);
        Assert.Equal(1, result.Skipped);
        Assert.True(Db().Events.Single().EndUtc < EventDates.Max);
    }

    [Fact]
    public async Task AGuestWithTheSameUidTwice_DoesNotFailTheOrganizersSave()
    {
        var created = await Events().CreateAsync(Me, Request(guests: [OtherEmail]));
        var db = Db();
        var uid = db.Events.Single(e => e.Id == created.Id).Uid;
        var second = new Calendar { Id = Guid.NewGuid(), OwnerUserId = Other, Name = "Second", CreatedAt = Time.Now.UtcDateTime };
        db.Calendars.Add(second);
        db.Events.Add(new CalendarEvent { Id = Guid.NewGuid(), CalendarId = second.Id, Uid = uid, Title = "Their own", StartUtc = Morning.UtcDateTime });
        await db.SaveChangesAsync();

        await Events().UpdateAsync(Me, created.Id, Request("Moved", start: Morning.AddHours(2), guests: [OtherEmail]));

        var theirs = await Db().Events.Where(e => e.Calendar!.OwnerUserId == Other).ToListAsync();
        Assert.Equal(["Moved", "Their own"], theirs.Select(e => e.Title).Order());

        Assert.True(await Events().DeleteAsync(Me, created.Id, null));
        Assert.Equal("Their own", Db().Events.Single(e => e.Calendar!.OwnerUserId == Other).Title);
    }

    private sealed class BrokenMailer : IInvitationMailer
    {
        public Task SendRequestAsync(Guid userId, CalendarEvent evt, IReadOnlyList<Attendee> recipients, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("no");

        public Task SendCancelAsync(Guid userId, CalendarEvent evt, IReadOnlyList<Attendee> recipients, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("no");

        public Task SendReplyAsync(Guid userId, CalendarEvent evt, AttendeeStatus status, CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("no");
    }

    [Fact]
    public async Task WhenGuestsCantBeTold_TheSaveStillSucceeds()
    {
        var created = await Events(new BrokenMailer()).CreateAsync(Me, Request(guests: ["guest@example.org"]));
        var updated = await Events(new BrokenMailer()).UpdateAsync(Me, created.Id, Request("New title"));

        Assert.Equal("New title", updated!.Title);
        Assert.Equal("New title", Db().Events.Single().Title);
        Assert.True(await Events(new BrokenMailer()).DeleteAsync(Me, created.Id, null));
    }

    [Fact]
    public async Task EditedOccurrencesAddedByAnUpdate_CountTowardsTheQuota()
    {
        Quota = new QuotaOptions { Events = 5 };
        var master = VEvent("s", "SUMMARY:Daily", "DTSTART:20260907T090000Z", "RRULE:FREQ=DAILY;COUNT=30");
        Assert.Equal(201, (await Put("s.ics", Ics(master))).Status);
        string Edited(int n) => Ics([master, .. Enumerable.Range(7, n).Select(d =>
            VEvent("s", $"RECURRENCE-ID:202609{d:00}T090000Z", $"DTSTART:202609{d:00}T100000Z", "SUMMARY:Later"))]);

        Assert.Equal(204, (await Put("s.ics", Edited(4))).Status);
        Assert.Equal(507, (await Put("s.ics", Edited(10))).Status);
        Assert.Equal(204, (await Put("s.ics", Edited(4))).Status); // no more than before
        Assert.Equal(5, await Db().Events.CountAsync());
    }

    [Theory]
    [InlineData("FREQ=HOURLY;BYMINUTE=0,1,2,3,4,5", false)]
    [InlineData("FREQ=HOURLY;BYSECOND=0,30", false)]
    [InlineData("FREQ=DAILY;BYHOUR=8,9;BYMINUTE=0,1,2,3,4,5,6,7,8,9,10,11,12,13,14,15", false)]
    [InlineData("FREQ=DAILY;BYHOUR=8,20;BYMINUTE=0,30", true)]
    [InlineData("FREQ=HOURLY;BYMINUTE=30", true)]
    [InlineData("FREQ=HOURLY;INTERVAL=2", true)]
    public void ARule_MayNotRunMoreOftenThanHourly_HoweverItIsWritten(string rule, bool accepted) =>
        Assert.Equal(accepted, RecurrenceRules.TryNormalize(rule, out _, out _));

    [Fact]
    public async Task AChangeMadeOnAnOldVersion_IsRefused_AndOneWithoutAVersionIsNot()
    {
        var created = await Events().CreateAsync(Me, Request());
        Time.Now = Time.Now.AddMinutes(1);
        var phone = await Events().UpdateAsync(Me, created.Id, Request("From the phone"));
        Assert.NotEqual(created.Version, phone!.Version);

        await Assert.ThrowsAsync<StaleVersionException>(() =>
            Events().UpdateAsync(Me, created.Id, Request("From an old tab", baseVersion: created.Version)));
        Assert.Equal("From the phone", Db().Events.Single().Title);

        Assert.NotNull(await Events().UpdateAsync(Me, created.Id, Request("Current", baseVersion: phone.Version)));
        Assert.NotNull(await Events().UpdateAsync(Me, created.Id, Request("Unchecked")));
    }

    [Fact]
    public async Task TasksAndContacts_AreGuardedTheSameWay()
    {
        TaskService Tasks() => new(Db(), Time);
        var task = await Tasks().CreateAsync(Me, new SaveTaskRequest { Title = "Pay" });
        Time.Now = Time.Now.AddMinutes(1);
        await Tasks().SetDoneAsync(Me, task.Id, true);
        await Assert.ThrowsAsync<StaleVersionException>(() =>
            Tasks().UpdateAsync(Me, task.Id, new SaveTaskRequest { Title = "Pay more", BaseVersion = task.Version }));

        CalendarIT.Infrastructure.Contacts.ContactService Contacts() => new(Db(), Time);
        var ann = await Contacts().CreateAsync(Me, new Application.Contacts.SaveContactRequest { GivenName = "Ann" });
        Time.Now = Time.Now.AddMinutes(1);
        var renamed = await Contacts().UpdateAsync(Me, ann.Id, new Application.Contacts.SaveContactRequest { GivenName = "Anna", BaseVersion = ann.Version });
        await Assert.ThrowsAsync<StaleVersionException>(() =>
            Contacts().UpdateAsync(Me, ann.Id, new Application.Contacts.SaveContactRequest { GivenName = "Anne", BaseVersion = ann.Version }));
        Assert.Equal("Anna", renamed!.GivenName);
    }

    [Fact]
    public async Task AnOccurrence_CarriesItsSeriesVersion()
    {
        var series = await Events().CreateAsync(Me, Request(rule: "FREQ=DAILY;COUNT=5"));
        Time.Now = Time.Now.AddMinutes(1);
        var edited = await Events().UpsertOccurrenceAsync(Me, series.Id, Morning.AddDays(1), Request("Moved", start: Morning.AddDays(1).AddHours(1), baseVersion: series.Version));
        var listed = await Events().GetEventsAsync(Me, Morning.AddDays(-1), Morning.AddDays(10));

        Assert.Equal(5, listed.Count);
        Assert.All(listed, e => Assert.Equal(edited!.Version, e.Version));
        await Assert.ThrowsAsync<StaleVersionException>(() =>
            Events().UpsertOccurrenceAsync(Me, series.Id, Morning.AddDays(2), Request(baseVersion: series.Version)));
    }

    [Fact]
    public async Task TwoSavesAtOnce_TheSecondIsRefusedByTheDatabase()
    {
        var created = await Events().CreateAsync(Me, Request());
        var (first, second) = (Db(), Db());
        var a = await first.Events.SingleAsync(e => e.Id == created.Id);
        var b = await second.Events.SingleAsync(e => e.Id == created.Id);
        (a.Title, a.UpdatedAt) = ("A", Time.Now.UtcDateTime.AddSeconds(1));
        (b.Title, b.UpdatedAt) = ("B", Time.Now.UtcDateTime.AddSeconds(2));
        await first.SaveChangesAsync();
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(() => second.SaveChangesAsync());
    }

    [Fact]
    public async Task GuestsAreMailed_OnlyWhenSomethingTheySeeChanges()
    {
        var category = new Category { Id = Guid.NewGuid(), OwnerUserId = Me, Name = "Job interviews", Color = "#112233" };
        var db = Db();
        db.Categories.Add(category);
        await db.SaveChangesAsync();
        string[] guests = ["a@example.org", "b@example.org"];
        var created = await Events().CreateAsync(Me, Request(guests: guests));
        Mailer.Requests.Clear();
        var sequence = Db().Events.Single(e => e.Id == created.Id).Sequence;

        await Events().UpdateAsync(Me, created.Id, Request(guests: guests, categoryId: category.Id,
            reminders: [new ReminderInput { MinutesBefore = 5, Channel = "WebPush" }]));
        Assert.Empty(Mailer.Requests);
        Assert.Equal(sequence, Db().Events.Single(e => e.Id == created.Id).Sequence);

        await Events().UpdateAsync(Me, created.Id, Request(guests: [.. guests, "c@example.org"]));
        Assert.Equal(["c@example.org"], Assert.Single(Mailer.Requests).Recipients); // the new one only
        Mailer.Requests.Clear();

        await Events().UpdateAsync(Me, created.Id, Request(location: "Room 2"));
        Assert.Equal(3, Assert.Single(Mailer.Requests).Recipients.Length);
    }

    [Fact]
    public async Task AReminderOnOneOccurrence_IsNoNewsForGuests_MovingItIs()
    {
        var series = await Events().CreateAsync(Me, Request(rule: "FREQ=DAILY;COUNT=5", guests: ["a@example.org"]));
        Mailer.Requests.Clear();
        var second = Morning.AddDays(1);

        await Events().UpsertOccurrenceAsync(Me, series.Id, second,
            Request(start: second, reminders: [new ReminderInput { MinutesBefore = 10, Channel = "WebPush" }]));
        Assert.Empty(Mailer.Requests);

        await Events().UpsertOccurrenceAsync(Me, series.Id, second, Request(start: second.AddHours(1)));
        Assert.Single(Mailer.Requests);
        Mailer.Requests.Clear();
        await Events().DeleteAsync(Me, series.Id, Morning.AddDays(3));
        Assert.Single(Mailer.Requests);
    }

    [Fact]
    public async Task AnUpdateWithoutReminders_KeepsThem_AnEmptyListClearsThem()
    {
        var created = await Events().CreateAsync(Me, Request(reminders: [new ReminderInput { MinutesBefore = 15, Channel = "WebPush" }]));
        Assert.Single((await Events().UpdateAsync(Me, created.Id, Request("Renamed")))!.Reminders);
        Assert.Empty((await Events().UpdateAsync(Me, created.Id, Request("Renamed", reminders: [])))!.Reminders);
    }

    [Fact]
    public async Task MovingIntoACalendarThatHasTheUid_IsRefused_NotAnError()
    {
        var db = Db();
        var work = new Calendar { Id = Guid.NewGuid(), OwnerUserId = Me, Name = "Work", CreatedAt = Time.Now.UtcDateTime };
        db.Calendars.Add(work);
        await db.SaveChangesAsync();
        var created = await Events().CreateAsync(Me, Request());
        db.Events.Add(new CalendarEvent
        {
            Id = Guid.NewGuid(), CalendarId = work.Id, Uid = db.Events.AsNoTracking().Single().Uid, Title = "Copy", StartUtc = Morning.UtcDateTime,
        });
        await db.SaveChangesAsync();

        await Assert.ThrowsAsync<InvalidInputException>(() => Events().UpdateAsync(Me, created.Id, Request(calendarId: work.Id)));
    }

    [Theory]
    [InlineData("Ärzte")]
    [InlineData("ärzte")]
    [InlineData("ÖSTERREICH")]
    [InlineData("österreich")]
    public async Task SearchFindsUmlauts_InAnyCase(string query)
    {
        await Events().CreateAsync(Me, Request("Ärztetermin Österreich"));
        Assert.Single(await Events().SearchAsync(Me, query, 10));
    }

    [Fact]
    public async Task ChangingACategory_ChangesTheVersionOfItsEvents()
    {
        var categories = new CategoryService(Db(), Time);
        var made = (await categories.CreateAsync(Me, new SaveCategoryRequest { Name = "Work", Color = "#112233" })).Category!;
        var created = await Events().CreateAsync(Me, Request(categoryId: made.Id));
        Time.Now = Time.Now.AddMinutes(1);
        await new CategoryService(Db(), Time).UpdateAsync(Me, made.Id, new SaveCategoryRequest { Name = "Office", Color = "#112233" });
        var renamed = await Events().GetByIdAsync(Me, created.Id);
        Assert.NotEqual(created.Version, renamed!.Version);

        Time.Now = Time.Now.AddMinutes(1);
        await new CategoryService(Db(), Time).DeleteAsync(Me, made.Id);
        Assert.NotEqual(renamed.Version, (await Events().GetByIdAsync(Me, created.Id))!.Version);
    }

    [Fact]
    public async Task TheFirstCalendar_IsMadeOnce_HoweverManyAskAtOnce()
    {
        // The race, made certain: two contexts that have both already seen "no calendar".
        var (first, second) = (Db(), Db());
        Calendar New() => new() { Id = DefaultCalendar.IdFor(Other), OwnerUserId = Other, Name = "Personal", CreatedAt = Time.Now.UtcDateTime };
        first.Calendars.Add(New());
        second.Calendars.Add(New());
        await first.SaveChangesAsync();
        await Assert.ThrowsAnyAsync<DbUpdateException>(() => second.SaveChangesAsync());

        Assert.Equal(DefaultCalendar.IdFor(Other), (await DefaultCalendar.GetOrCreateAsync(Db(), Time, Other)).Id);
        Assert.Single(await new CalendarService(Db(), Time).ListAsync(Other));
    }
}
