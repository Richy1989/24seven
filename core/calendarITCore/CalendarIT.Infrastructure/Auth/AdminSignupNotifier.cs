using CalendarIT.Application;
using CalendarIT.Application.Auth;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Mail;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Options;
using MimeKit;

namespace CalendarIT.Infrastructure.Auth;

/// <summary>Tells the server's admins that someone signed up.</summary>
public interface IAdminSignupNotifier
{
    /// <summary>Queues the notice; never throws — a sign-up never fails over it.</summary>
    Task NotifyAsync(string activation, CancellationToken cancellationToken = default);
}

/// <summary>
/// Mails each admin about new sign-ups — through the server's mail account when there is one,
/// else through the admin's own connected account, to themselves. Bundled: at most one mail per
/// admin per <see cref="Cooldown"/>, listing everyone waiting, so a burst of sign-ups (spam
/// included) is one mail, not a flood. Without any mail account the web app's badge still shows
/// who waits (Settings → Users).
/// </summary>
public sealed class AdminSignupNotifier(
    AppDbContext db,
    IMailOutbox outbox,
    IOptions<AuthOptions> authOptions,
    ILogger<AdminSignupNotifier> logger,
    IMemoryCache? cache = null) : IAdminSignupNotifier
{
    public static readonly TimeSpan Cooldown = TimeSpan.FromMinutes(15);

    /// <summary>Accounts named in one mail; the rest are counted.</summary>
    private const int MaxListed = 20;

    public async Task NotifyAsync(string activation, CancellationToken cancellationToken = default)
    {
        try
        {
            await NotifyCoreAsync(activation, cancellationToken);
        }
        catch (Exception ex) when (ex is not OperationCanceledException)
        {
            logger.LogWarning(ex, "Couldn't queue the new-account notice for the admins");
        }
    }

    private async Task NotifyCoreAsync(string activation, CancellationToken cancellationToken)
    {
        var admins = await (from u in db.Users
                            join ur in db.UserRoles on u.Id equals ur.UserId
                            join r in db.Roles on ur.RoleId equals r.Id
                            where r.NormalizedName == "ADMIN" && u.EmailConfirmed && u.DisabledAtUtc == null && u.Email != null
                            select new { u.Id, u.Email, u.Language }).ToListAsync(cancellationToken);
        if (admins.Count == 0)
        {
            return;
        }
        var waiting = await db.Users.AsNoTracking()
            .Where(u => !u.EmailConfirmed)
            .Select(u => new { u.Email, u.CreatedAtUtc })
            .ToListAsync(cancellationToken);
        if (waiting.Count == 0)
        {
            return;
        }
        foreach (var admin in admins)
        {
            if (cache is not null)
            {
                var key = $"admin-signup-notice:{admin.Id:N}";
                if (cache.TryGetValue(key, out _))
                {
                    continue; // one went out moments ago; the badge in the app shows the rest
                }
                cache.Set(key, true, Cooldown);
            }

            using var language = Texts.In(admin.Language);
            var message = new MimeMessage();
            message.To.Add(MailboxAddress.Parse(admin.Email!));
            message.Subject = Texts.Get(waiting.Count == 1 ? "mail.signup.subject_one" : "mail.signup.subject_other", ("count", waiting.Count));
            message.Body = new TextPart("plain") { Text = Body([.. waiting.Select(u => (u.Email, u.CreatedAtUtc))], activation) };
            // The server's account first; else the admin's own, to themselves.
            if (await outbox.QueueSystemAsync(admin.Id, message, OutboxKind.AdminNotice, cancellationToken)
                || await outbox.QueueAsync(admin.Id, message, OutboxKind.AdminNotice, cancellationToken))
            {
                logger.LogInformation("Told admin {AdminId} about {Count} account(s) waiting for activation", admin.Id, waiting.Count);
            }
        }
    }

    private string Body(IReadOnlyList<(string? Email, DateTime? CreatedAtUtc)> waiting, string activation)
    {
        var listed = waiting
            .OrderByDescending(u => u.CreatedAtUtc ?? DateTime.MinValue)
            .Take(MaxListed)
            .Select(u => "  • " + u.Email)
            .ToList();
        if (waiting.Count > MaxListed)
        {
            listed.Add("  " + Texts.Get("mail.signup.more", ("count", waiting.Count - MaxListed)));
        }
        var settings = Texts.Get("mail.signup.settings");
        return Texts.Get(
            "mail.signup.body",
            ("accounts", string.Join("\n", listed)),
            ("how", Texts.Get(activation == AccountActivation.Email ? "mail.signup.byEmail" : "mail.signup.byAdmin")),
            ("settings", string.IsNullOrWhiteSpace(authOptions.Value.PublicBaseUrl)
                ? settings
                : $"{settings}: {authOptions.Value.PublicBaseUrl!.TrimEnd('/')}/?settings=users"));
    }
}
