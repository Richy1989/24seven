using CalendarIT.Application.Mail;
using CalendarIT.Infrastructure.Identity;
using CalendarIT.Infrastructure.Mail;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.AspNetCore.DataProtection;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Tests;

public sealed class MailAccountServiceTests : IDisposable
{
    private readonly SqliteConnection _connection;
    private readonly AppDbContext _db;
    private readonly MailAccountService _service;
    private readonly Guid _userId = Guid.NewGuid();

    public MailAccountServiceTests()
    {
        _connection = new SqliteConnection("DataSource=:memory:");
        _connection.Open();
        _db = new AppDbContext(TestDb.Options(_connection));
        _db.Database.EnsureCreated();
        _db.Users.Add(new ApplicationUser { Id = _userId, UserName = "mail@test", NormalizedUserName = "MAIL@TEST" });
        _db.SaveChanges();
        _service = new MailAccountService(_db, new EphemeralDataProtectionProvider(), TimeProvider.System);
    }

    public void Dispose()
    {
        _db.Dispose();
        _connection.Dispose();
    }

    private static SaveMailAccountRequest Request(string? password = "s3cret", string? fromAddress = null) => new()
    {
        Address = "richy@example.com",
        FromAddress = fromAddress,
        SmtpHost = "smtp.example.com",
        SmtpPort = 587,
        SmtpUseSsl = false,
        ImapHost = "imap.example.com",
        ImapPort = 993,
        ImapUseSsl = true,
        Username = "richy@example.com",
        Password = password,
    };

    [Fact]
    public async Task SaveAndGet_RoundTrips_WithoutExposingThePassword()
    {
        await _service.SaveAsync(_userId, Request());

        var dto = await _service.GetAsync(_userId);
        Assert.NotNull(dto);
        Assert.Equal("richy@example.com", dto!.Address);
        Assert.Equal("smtp.example.com", dto.SmtpHost);
        Assert.True(dto.HasPassword);

        // The password is stored, but only as ciphertext.
        var stored = await _db.MailAccounts.SingleAsync();
        Assert.NotEqual("s3cret", stored.PasswordProtected);
        Assert.DoesNotContain("s3cret", stored.PasswordProtected);
    }

    [Fact]
    public async Task Save_WithBlankPassword_KeepsTheStoredOne()
    {
        await _service.SaveAsync(_userId, Request(password: "s3cret"));
        var before = (await _db.MailAccounts.AsNoTracking().SingleAsync()).PasswordProtected;

        await _service.SaveAsync(_userId, Request(password: null));

        var after = (await _db.MailAccounts.AsNoTracking().SingleAsync()).PasswordProtected;
        Assert.Equal(before, after);
        Assert.True((await _service.GetAsync(_userId))!.HasPassword);
    }

    [Fact]
    public async Task Get_WhenProtectionKeysWereLost_DegradesToHasPasswordFalse()
    {
        await _service.SaveAsync(_userId, Request());

        // A different provider can't unprotect the old ciphertext — like lost/rotated keys.
        var rekeyed = new MailAccountService(_db, new EphemeralDataProtectionProvider(), TimeProvider.System);
        var dto = await rekeyed.GetAsync(_userId);

        Assert.NotNull(dto);
        Assert.False(dto!.HasPassword);
    }

    [Fact]
    public async Task Save_RoundTripsTheFromAddress_AndBlankBecomesNull()
    {
        await _service.SaveAsync(_userId, Request(fromAddress: "  noreply@example.com "));
        Assert.Equal("noreply@example.com", (await _service.GetAsync(_userId))!.FromAddress);

        await _service.SaveAsync(_userId, Request(fromAddress: "   "));
        Assert.Null((await _service.GetAsync(_userId))!.FromAddress);
    }

    [Fact]
    public async Task Delete_RemovesTheAccount()
    {
        await _service.SaveAsync(_userId, Request());
        Assert.True(await _service.DeleteAsync(_userId));
        Assert.Null(await _service.GetAsync(_userId));
        Assert.False(await _service.DeleteAsync(_userId));
    }

    [Fact]
    public async Task ANewServerOrUser_NeedsThePasswordAgain()
    {
        await _service.SaveAsync(_userId, Request());
        SaveMailAccountRequest With(string smtp = "smtp.example.com", string? imap = "imap.example.com", string user = "richy@example.com",
            bool ssl = false, string? password = null) => new()
        {
            Address = "richy@example.com", SmtpHost = smtp, SmtpPort = 587, SmtpUseSsl = ssl,
            ImapHost = imap, ImapPort = 993, ImapUseSsl = true, Username = user, Password = password, ScanIntervalMinutes = 10,
        };

        foreach (var elsewhere in new[] { With(smtp: "evil.example.net"), With(imap: "evil.example.net"), With(user: "someone"), With(ssl: true) })
        {
            await Assert.ThrowsAsync<CalendarIT.Application.InvalidInputException>(() => _service.SaveAsync(_userId, elsewhere));
        }
        Assert.Equal("smtp.example.com", (await _db.MailAccounts.AsNoTracking().SingleAsync()).SmtpHost);

        await _service.SaveAsync(_userId, With(smtp: "SMTP.example.com")); // the same server
        await _service.SaveAsync(_userId, With(imap: null));               // sends it nowhere new
        await _service.SaveAsync(_userId, With(smtp: "new.example.com", password: "s3cret"));
        Assert.Equal("new.example.com", (await _db.MailAccounts.AsNoTracking().SingleAsync()).SmtpHost);
    }
}
