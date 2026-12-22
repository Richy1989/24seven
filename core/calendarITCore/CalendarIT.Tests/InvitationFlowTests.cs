using CalendarIT.Application.Calendars;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Mail;
using CalendarIT.Infrastructure.Notifications;
using MailKit;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Tests;

/// <summary>Received invitations stay as the user left them, and answers reach the user's phone.</summary>
public sealed class InvitationFlowTests : UserFixture
{
    private static ImipRequest Invite(int sequence = 0, string title = "Review", string stamp = "20260801T080000Z", string method = "REQUEST") =>
        ImipRequestParser.TryParse(
            $"BEGIN:VCALENDAR\r\nVERSION:2.0\r\nMETHOD:{method}\r\nBEGIN:VEVENT\r\nUID:inv\r\nSEQUENCE:{sequence}\r\nDTSTAMP:{stamp}\r\n" +
            $"DTSTART:20260907T090000Z\r\nDTEND:20260907T100000Z\r\nORGANIZER:mailto:boss@example.org\r\nSUMMARY:{title}\r\nEND:VEVENT\r\nEND:VCALENDAR\r\n")!;

    private Task<bool> Receive(ImipRequest request) => new IncomingInvitationService(Db(), Time).ApplyRequestAsync(Me, request);

    [Fact]
    public async Task TheSameInvitationAgain_ChangesNothing()
    {
        Assert.True(await Receive(Invite()));
        var id = Db().Events.Single().Id;
        await Events().UpdateAsync(Me, id, Request("My own title for it"));

        Assert.False(await Receive(Invite()));
        Assert.Equal("My own title for it", Db().Events.Single().Title);

        // A later message with the same number (some calendars don't raise it) is news.
        Assert.True(await Receive(Invite(title: "Review, moved", stamp: "20260901T120000Z")));
        Assert.Equal("Review, moved", Db().Events.Single().Title);
    }

    [Fact]
    public async Task ADeletedInvitation_StaysDeleted_UntilThereIsANewVersion()
    {
        await Receive(Invite(sequence: 2));
        await Events().DeleteAsync(Me, Db().Events.Single().Id, null);

        Assert.False(await Receive(Invite(sequence: 2)));
        Assert.False(await Receive(Invite(sequence: 1)));
        Assert.Empty(Db().Events);
        Assert.True(await Receive(Invite(sequence: 3)));
    }

    [Fact]
    public async Task DeletedOnAPhone_CountsToo()
    {
        await Receive(Invite());
        Assert.Equal(204, (await DavAsync((h, ctx) => h.DeleteEvent(CalendarId, "inv.ics", ctx))).Status);
        Assert.False(await Receive(Invite()));
    }

    [Fact]
    public async Task TheUsersOwnCopyUnderTheSameUid_DoesNotBreakAnything()
    {
        await Receive(Invite());
        var db = Db();
        var second = new Calendar { Id = Guid.NewGuid(), OwnerUserId = Me, Name = "Second", CreatedAt = Time.Now.UtcDateTime };
        db.Calendars.Add(second);
        db.Events.Add(new CalendarEvent { Id = Guid.NewGuid(), CalendarId = second.Id, Uid = "inv", Title = "Mine", StartUtc = Morning.UtcDateTime });
        await db.SaveChangesAsync();

        Assert.True(await Receive(Invite(sequence: 1, title: "Updated")));
        Assert.Equal(["Mine", "Updated"], Db().Events.Select(e => e.Title).ToList().Order());
    }

    [Fact]
    public async Task AGuestsAnswer_GivesTheEventANewVersion()
    {
        var created = await Events().CreateAsync(Me, Request(guests: ["guest@example.org"]));
        var uid = Db().Events.Single().Uid;
        Time.Now = Time.Now.AddMinutes(1);
        Assert.True(await new InvitationReplyService(Db(), Time).ApplyReplyAsync(Me, new ImipReply(uid, "guest@example.org", AttendeeStatus.Accepted, 0)));

        var after = await Events().GetByIdAsync(Me, created.Id);
        Assert.Equal("Accepted", after!.Attendees.Single().Status);
        Assert.NotEqual(created.Version, after.Version);
    }

    [Fact]
    public void AnInboxWithNothingNew_YieldsNothing()
    {
        // What a server answers to "UID 8:*" when 7 is the newest.
        Assert.Empty(InvitationInboxJob.Unseen([new UniqueId(7)], seen: 7));
        Assert.Equal([8u, 9u], InvitationInboxJob.Unseen([new UniqueId(9), new UniqueId(7), new UniqueId(8)], seen: 7).Select(u => u.Id));
    }
}
