using CalendarIT.Application.Calendars;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Calendars;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Tests;

/// <summary>What a CalDAV client writes comes back as it wrote it, whoever edits in between.</summary>
public sealed class CalDavFidelityTests : UserFixture
{
    private static readonly string Rich = Ics(VEvent("rich",
        "SUMMARY:Dinner", "DTSTART;TZID=Europe/Vienna:20260907T190000", "DTEND;TZID=Europe/Vienna:20260907T210000",
        "LOCATION:Trattoria", "DESCRIPTION:Plain", "URL:https://example.org/menu?a=1,2", "TRANSP:TRANSPARENT", "STATUS:TENTATIVE", "CLASS:PRIVATE",
        "GEO:48.2;16.37", "ORGANIZER;CN=\"Rossi, Ann\":mailto:ann@example.org", "ATTENDEE;PARTSTAT=ACCEPTED;CN=Bo:mailto:bo@example.org",
        "CATEGORIES:Food,Friends",
        "X-APPLE-STRUCTURED-LOCATION;VALUE=URI;X-TITLE=\"Trattoria\\, Wien\":geo:48.2,16.37",
        "X-LONG:" + new string('ä', 200),
        "BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER:-PT15M", "DESCRIPTION:Dinner", "END:VALARM",
        "BEGIN:VALARM", "ACTION:DISPLAY", "TRIGGER;RELATED=END:-PT5M", "X-MINE:1", "END:VALARM"));

    [Fact]
    public async Task EverythingAClientWrote_ComesBack()
    {
        var put = await Put("rich.ics", Rich);
        Assert.Equal(201, put.Status);
        Assert.NotNull(put.ETag);

        var got = await Get("rich.ics");
        foreach (var line in new[]
                 {
                     "URL:https://example.org/menu?a=1,2", "TRANSP:TRANSPARENT", "STATUS:TENTATIVE", "CLASS:PRIVATE", "GEO:48.2;16.37",
                     "ORGANIZER;CN=\"Rossi, Ann\":mailto:ann@example.org", "ATTENDEE;PARTSTAT=ACCEPTED;CN=Bo:mailto:bo@example.org",
                     "X-APPLE-STRUCTURED-LOCATION;VALUE=URI;X-TITLE=\"Trattoria\\, Wien\":geo:48.2,16.37", "X-LONG:" + new string('ä', 200),
                     "TRIGGER;RELATED=END:-PT5M", "X-MINE:1", "TRIGGER:-PT15M", "SUMMARY:Dinner",
                 })
        {
            Assert.Contains(line + "\r\n", got);
        }
        Assert.DoesNotContain("X-CALENDARIT-KEPT", got);
        Assert.Equal(2, got.Split("BEGIN:VALARM").Length - 1);
        Assert.True(got.LastIndexOf("X-LONG", StringComparison.Ordinal) < got.IndexOf("BEGIN:VALARM", StringComparison.Ordinal)); // properties before components
        // Lines are folded to 75 octets.
        var raw = (await DavAsync((h, ctx) => h.GetEvent(CalendarId, "rich.ics", ctx))).Body;
        Assert.All(raw.Split("\r\n"), l => Assert.True(System.Text.Encoding.UTF8.GetByteCount(l) <= 75, l));
    }

    [Fact]
    public async Task AnEditOnTheWeb_KeepsWhatItDidntTouch_AndDropsWhatNoLongerFits()
    {
        await Put("rich.ics", Rich);
        var id = Db().Events.Single().Id;
        await Events().UpdateAsync(Me, id, Request("Dinner with Bo", location: "Trattoria", description: "Plain", start: new(2026, 9, 7, 17, 0, 0, TimeSpan.Zero)));
        var got = await Get("rich.ics");
        Assert.Contains("SUMMARY:Dinner with Bo\r\n", got);
        Assert.Contains("URL:https://example.org/menu", got);
        Assert.Contains("X-APPLE-STRUCTURED-LOCATION", got);

        await Events().UpdateAsync(Me, id, Request("Dinner with Bo", location: "Somewhere else", description: "Plain", start: new(2026, 9, 7, 17, 0, 0, TimeSpan.Zero)));
        got = await Get("rich.ics");
        Assert.DoesNotContain("X-APPLE-STRUCTURED-LOCATION", got);
        Assert.DoesNotContain("GEO:", got);
        Assert.Contains("URL:https://example.org/menu", got);
    }

    [Fact]
    public async Task ADuration_IsAnEnd()
    {
        await Put("d.ics", Ics(VEvent("d", "SUMMARY:Call", "DTSTART;TZID=Europe/Vienna:20260907T190000", "DURATION:PT1H30M")));
        await Put("t.ics", Ics(VEvent("t", "SUMMARY:Trip", "DTSTART;VALUE=DATE:20260907", "DURATION:P3D")));
        Assert.Contains("DTEND;TZID=Europe/Vienna:20260907T203000\r\n", await Get("d.ics"));
        Assert.Contains("DTEND;VALUE=DATE:20260910\r\n", await Get("t.ics"));
    }

    [Fact]
    public async Task APropertyTheClientRemoved_IsGone()
    {
        await Put("rich.ics", Rich);
        await Put("rich.ics", Ics(VEvent("rich", "SUMMARY:Dinner", "DTSTART:20260907T170000Z")));
        Assert.DoesNotContain("URL:", await Get("rich.ics"));
    }

    [Fact]
    public async Task GuestsInvitedOnTheWeb_ReachThePhone_AndSurviveItsEdits()
    {
        var created = await Events().CreateAsync(Me, Request(guests: ["guest@example.org"]));
        var name = Db().Events.Single().Uid + ".ics";
        var got = await Get(name);
        Assert.Contains("mailto:guest@example.org", got);
        Assert.Contains($"ORGANIZER:mailto:{MyEmail}", got);

        var put = await Put(name, got.Replace("SUMMARY:Meeting", "SUMMARY:Renamed on the phone"));
        Assert.Equal(204, put.Status);
        Assert.Null(put.ETag); // guests are managed here: the client reads it back
        got = await Get(name);
        Assert.Contains("SUMMARY:Renamed on the phone", got);
        Assert.Single(got.Split("\r\n").Where(l => l.StartsWith("ATTENDEE")));
        Assert.Single(got.Split("\r\n").Where(l => l.StartsWith("ORGANIZER")));

        // Uninvited on the web, the guest doesn't come back from what the phone once sent.
        await Events().UpdateAsync(Me, created.Id, Request("Renamed on the phone", guests: []));
        Assert.DoesNotContain("guest@example.org", await Get(name));
    }

    [Fact]
    public async Task AResource_KeepsTheNameItsClientGaveIt()
    {
        var ics = Ics(VEvent("the-uid", "SUMMARY:Named", "DTSTART:20260907T170000Z"));
        Assert.Equal(201, (await Put("my name.ics", ics)).Status);
        Assert.Contains("SUMMARY:Named", await Get("my name.ics"));

        var href = $"/dav/calendars/{CalendarId:N}/my%20name.ics";
        Assert.Contains(href, (await Report(QueryAll)).Body);
        var multiget = await Report($"<c:calendar-multiget xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:prop><c:calendar-data/></d:prop><d:href>{href}</d:href><d:href>/dav/x/nothing.ics</d:href></c:calendar-multiget>");
        Assert.Contains("SUMMARY:Named", multiget.Body);
        Assert.Contains("nothing.ics</d:href><d:status>HTTP/1.1 404", multiget.Body);

        // Updated and deleted under that name; the UID under another is a conflict.
        Assert.Equal(204, (await Put("my name.ics", ics.Replace("Named", "Again"))).Status);
        var clash = await Put("other.ics", ics);
        Assert.Equal(409, clash.Status);
        Assert.Contains("no-uid-conflict", clash.Body);

        string Sync(string token) => $"<d:sync-collection xmlns:d=\"DAV:\"><d:sync-token>{token}</d:sync-token><d:prop><d:getetag/></d:prop></d:sync-collection>";
        var token = System.Xml.Linq.XDocument.Parse((await Report(Sync(""))).Body).Descendants(System.Xml.Linq.XName.Get("sync-token", "DAV:")).Single().Value;
        Assert.Equal(204, (await DavAsync((h, ctx) => h.DeleteEvent(CalendarId, "my name.ics", ctx))).Status);
        Assert.Contains($"{href}</d:href><d:status>HTTP/1.1 404", (await Report(Sync(token))).Body);
        Assert.Equal(201, (await Put("my name.ics", ics)).Status); // and may be used again
    }

    [Fact]
    public async Task ACancelledOccurrence_IsDeletedNotShown()
    {
        await Put("s.ics", Ics(
            VEvent("s", "SUMMARY:Daily", "DTSTART:20260907T090000Z", "RRULE:FREQ=DAILY;COUNT=4"),
            VEvent("s", "SUMMARY:Daily", "RECURRENCE-ID:20260908T090000Z", "DTSTART:20260908T090000Z", "STATUS:CANCELLED")));

        var shown = await Events().GetEventsAsync(Me, Morning.AddDays(-1), Morning.AddDays(10));
        Assert.Equal([7, 9, 10], shown.Select(e => e.Start.Day));
        Assert.Contains("EXDATE:20260908T090000Z", await Get("s.ics"));
    }

    [Fact]
    public async Task ExtraDates_AreShown_Kept_AndCanBeDeleted()
    {
        await Put("r.ics", Ics(VEvent("r", "SUMMARY:Course", "DTSTART;TZID=Europe/Vienna:20260907T090000", "DTEND;TZID=Europe/Vienna:20260907T100000",
            "RRULE:FREQ=WEEKLY;COUNT=2", "RDATE;TZID=Europe/Vienna:20260910T110000,20260918T090000")));
        await Put("o.ics", Ics(VEvent("o", "SUMMARY:Only dates", "DTSTART;VALUE=DATE:20260907", "RDATE;VALUE=DATE:20260909,20260907")));

        async Task<string[]> Shown(string title) =>
            (await Events().GetEventsAsync(Me, Morning.AddDays(-1), Morning.AddDays(30)))
                .Where(e => e.Title == title).Select(e => e.Start.UtcDateTime.ToString("dd HH:mm")).ToArray();
        Assert.Equal(["07 07:00", "10 09:00", "14 07:00", "18 07:00"], await Shown("Course"));
        Assert.Equal(["07 00:00", "09 00:00"], await Shown("Only dates"));
        Assert.Contains("RDATE;TZID=Europe/Vienna:20260910T110000", await Get("r.ics"));

        var series = Db().Events.Single(e => e.Uid == "r");
        await Events().DeleteAsync(Me, series.Id, new DateTimeOffset(2026, 9, 10, 9, 0, 0, TimeSpan.Zero));
        Assert.Equal(["07 07:00", "14 07:00", "18 07:00"], await Shown("Course"));
        await Events().DeleteFollowingAsync(Me, series.Id, new DateTimeOffset(2026, 9, 14, 7, 0, 0, TimeSpan.Zero));
        Assert.Equal(["07 07:00"], await Shown("Course"));
    }

    [Theory]
    [InlineData("ACTION:DISPLAY", ReminderChannel.WebPush)]
    [InlineData("ACTION:AUDIO", ReminderChannel.WebPush)]
    [InlineData("ACTION:EMAIL", ReminderChannel.Email)]
    public async Task APhonesAlarm_IsANotification_UnlessItSaysMail(string action, ReminderChannel expected)
    {
        await Put("a.ics", Ics(VEvent("a", "SUMMARY:A", "DTSTART:20260907T170000Z", "BEGIN:VALARM", action, "TRIGGER:-PT10M", "DESCRIPTION:A", "END:VALARM")));
        Assert.Equal(expected, Db().Reminders.Single().Channel);
    }

    [Fact]
    public async Task ATasksOwnLines_AndItsPhonesAlarm_ComeBack()
    {
        const string todo = "BEGIN:VTODO\r\nUID:t\r\nDTSTAMP:20260901T080000Z\r\nSUMMARY:Tax\r\nDTSTART;VALUE=DATE:20260901\r\nDUE;VALUE=DATE:20260910\r\nCATEGORIES:Money\r\nX-TASKS:7\r\n" +
                            "BEGIN:VALARM\r\nACTION:DISPLAY\r\nTRIGGER;RELATED=END:-PT1H\r\nDESCRIPTION:Tax\r\nEND:VALARM\r\nEND:VTODO\r\n";
        Assert.Equal(201, (await Put("t.ics", Ics(todo))).Status);
        var got = await Get("t.ics");
        Assert.Contains("X-TASKS:7", got);
        Assert.Contains("CATEGORIES:Money", got);
        Assert.Contains("TRIGGER;RELATED=END:-PT1H", got);
        Assert.Empty(Db().TaskReminders);

        var id = Db().Tasks.Single().Id;
        await new TaskService(Db(), Time).UpdateAsync(Me, id, new SaveTaskRequest { Title = "Tax", Due = new(2026, 8, 20, 0, 0, 0, TimeSpan.Zero), DueAllDay = true });
        got = await Get("t.ics");
        Assert.DoesNotContain("DTSTART", got); // would lie after the new due date
        Assert.Contains("X-TASKS:7", got);
    }

    [Fact]
    public async Task ALotOfExtra_IsCutToALimit_KeepingTheSmallLines()
    {
        await Put("big.ics", Ics(VEvent("big", "SUMMARY:Big", "DTSTART:20260907T170000Z", "X-ALT-DESC:" + new string('x', 20_000), "URL:https://example.org")));
        var kept = Db().Events.Single().KeptICal!;
        Assert.Equal("URL:https://example.org", kept);
    }

    [Fact]
    public async Task ExportThenImport_KeepsGuestsAndTaskReminders_ButInvitesNobody()
    {
        await Events().CreateAsync(Me, Request(guests: ["guest@example.org"]));
        await new TaskService(Db(), Time).CreateAsync(Me, new SaveTaskRequest
        {
            Title = "Pay", Due = Morning, Reminders = [new ReminderInput { MinutesBefore = 30, Channel = "WebPush" }],
        });
        var ics = await new CalendarIoService(Db(), Time).ExportAsync(Me);

        await new CalendarIoService(Db(), Time).ImportAsync(Other, ics);

        var db = Db();
        var imported = await db.Events.Include(e => e.Attendees).SingleAsync(e => e.Calendar!.OwnerUserId == Other);
        Assert.Empty(imported.Attendees); // someone else's file: nobody is this user's guest
        Assert.Contains("guest@example.org", imported.KeptICal);
        Assert.Equal(30, (await db.TaskReminders.SingleAsync(r => r.Task!.Calendar!.OwnerUserId == Other)).MinutesBefore);
    }
}
