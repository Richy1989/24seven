using System.Security.Claims;
using System.Text;
using CalendarIT.Application.Calendars;
using CalendarIT.CalDav;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Identity;
using CalendarIT.Infrastructure.Mail;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;

namespace CalendarIT.Tests;

/// <summary>One database with two active users, "me" with a calendar, a clock to move, and the
/// services and CalDAV handler over them. Every <see cref="Db"/> is a fresh context, as each
/// request has one.</summary>
public abstract class UserFixture : IDisposable
{
    protected sealed class Clock(DateTimeOffset now) : TimeProvider
    {
        public DateTimeOffset Now { get; set; } = now;

        public override DateTimeOffset GetUtcNow() => Now;
    }

    protected const string MyEmail = "me@example.com";
    protected const string OtherEmail = "other@example.com";

    private readonly SqliteConnection _connection = new("DataSource=:memory:");
    private readonly ServiceProvider _http = new ServiceCollection().AddLogging().BuildServiceProvider();
    private readonly List<AppDbContext> _contexts = [];

    protected Guid Me { get; } = Guid.NewGuid();

    protected Guid Other { get; } = Guid.NewGuid();

    protected Guid CalendarId { get; }

    protected Clock Time { get; } = new(new DateTimeOffset(2026, 9, 1, 8, 0, 0, TimeSpan.Zero));

    protected FakeInvitationMailer Mailer { get; } = new();

    protected QuotaOptions Quota { get; set; } = QuotaOptions.Default;

    protected UserFixture()
    {
        _connection.Open();
        var db = Db();
        db.Database.EnsureCreated();
        foreach (var (id, email) in new[] { (Me, MyEmail), (Other, OtherEmail) })
        {
            db.Users.Add(new ApplicationUser
            {
                Id = id, UserName = email, NormalizedUserName = email.ToUpperInvariant(),
                Email = email, NormalizedEmail = email.ToUpperInvariant(), EmailConfirmed = true,
            });
        }
        db.SaveChanges();
        CalendarId = DefaultCalendar.GetOrCreateAsync(db, Time, Me).GetAwaiter().GetResult().Id;
    }

    public void Dispose()
    {
        _contexts.ForEach(c => c.Dispose());
        _http.Dispose();
        _connection.Dispose();
        GC.SuppressFinalize(this);
    }

    protected AppDbContext Db()
    {
        var db = new AppDbContext(TestDb.Options(_connection));
        _contexts.Add(db);
        return db;
    }

    protected EventService Events(IInvitationMailer? mailer = null, IInternalInvitationDelivery? delivery = null)
    {
        var db = Db();
        return new EventService(db, Time, mailer ?? Mailer, delivery ?? new InternalInvitationDelivery(db, Time), Quota);
    }

    protected static readonly DateTimeOffset Morning = new(2026, 9, 7, 9, 0, 0, TimeSpan.Zero);

    protected static SaveEventRequest Request(
        string title = "Meeting", string? rule = null, DateTimeOffset? start = null, string[]? guests = null,
        IReadOnlyList<ReminderInput>? reminders = null, string? location = null, Guid? calendarId = null, Guid? categoryId = null,
        string? baseVersion = null, string? description = null, string zone = "Europe/Vienna") => new()
    {
        Title = title,
        Description = description,
        Location = location,
        Start = start ?? Morning,
        End = (start ?? Morning).AddHours(1),
        TimeZone = zone,
        Recurrence = rule,
        Reminders = reminders,
        Attendees = guests?.Select(g => new AttendeeInput { Email = g }).ToList(),
        CalendarId = calendarId,
        CategoryId = categoryId,
        BaseVersion = baseVersion,
    };

    // ---------------------------------------------------------------- CalDAV

    protected static string Ics(params string[] vevents) =>
        "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Phone//EN\r\n" + string.Concat(vevents) + "END:VCALENDAR\r\n";

    protected static string VEvent(string uid, params string[] lines) =>
        $"BEGIN:VEVENT\r\nUID:{uid}\r\nDTSTAMP:20260901T080000Z\r\n" + string.Concat(lines.Select(l => l + "\r\n")) + "END:VEVENT\r\n";

    protected sealed record DavAnswer(int Status, string Body, string? ETag);

    protected async Task<DavAnswer> DavAsync(
        Func<CalDavHandler, HttpContext, Task<IResult>> call, string? body = null, string? ifMatch = null, bool ifNoneMatch = false)
    {
        var ctx = new DefaultHttpContext
        {
            User = new ClaimsPrincipal(new ClaimsIdentity(
                [new Claim(ClaimTypes.NameIdentifier, Me.ToString()), new Claim(ClaimTypes.Name, MyEmail)], "Test")),
            RequestServices = _http,
        };
        ctx.Request.Headers["Depth"] = "1";
        if (ifMatch is not null)
        {
            ctx.Request.Headers.IfMatch = ifMatch;
        }
        if (ifNoneMatch)
        {
            ctx.Request.Headers.IfNoneMatch = "*";
        }
        if (body is not null)
        {
            var bytes = Encoding.UTF8.GetBytes(body);
            ctx.Request.Body = new MemoryStream(bytes);
            ctx.Request.ContentLength = bytes.Length;
        }
        ctx.Response.Body = new MemoryStream();
        await (await call(new CalDavHandler(Db(), Time, Quota), ctx)).ExecuteAsync(ctx);
        ctx.Response.Body.Position = 0;
        return new DavAnswer(ctx.Response.StatusCode, await new StreamReader(ctx.Response.Body).ReadToEndAsync(),
            ctx.Response.Headers.ETag.ToString() is { Length: > 0 } etag ? etag : null);
    }

    protected Task<DavAnswer> Put(string name, string ics, string? ifMatch = null, bool create = false) =>
        DavAsync((h, ctx) => h.PutEvent(CalendarId, name, ctx), ics, ifMatch, create);

    /// <summary>The resource's text, unfolded, so a test can look for whole lines.</summary>
    protected async Task<string> Get(string name) =>
        (await DavAsync((h, ctx) => h.GetEvent(CalendarId, name, ctx))).Body.Replace("\r\n ", "");

    protected Task<DavAnswer> Report(string xml) => DavAsync((h, ctx) => h.Report(CalendarId, ctx), xml);

    protected const string QueryAll =
        "<c:calendar-query xmlns:d=\"DAV:\" xmlns:c=\"urn:ietf:params:xml:ns:caldav\"><d:prop><d:getetag/><c:calendar-data/></d:prop></c:calendar-query>";
}
