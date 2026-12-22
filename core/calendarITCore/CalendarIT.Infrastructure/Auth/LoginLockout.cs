using System.Net;
using System.Net.Sockets;
using CalendarIT.Infrastructure.Identity;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.AspNetCore.Identity;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Caching.Memory;

namespace CalendarIT.Infrastructure.Auth;

/// <summary>
/// The brake on password guessing, for the web login and CalDAV alike. Locking an account after
/// ten wrong passwords stops guessing — and hands anyone who knows the address a way to keep its
/// owner out, by guessing wrong on purpose. So the account-wide lock (Identity's, ten failures,
/// fifteen minutes) holds for strangers only: an address the account has signed in from before
/// gets in with the right password, and is counted on its own.
/// </summary>
public sealed class LoginLockout(UserManager<ApplicationUser> userManager, AppDbContext db, IMemoryCache? cache)
{
    /// <summary>Wrong passwords one address may send for one account in <see cref="Window"/>.</summary>
    public const int MaxFailuresPerAddress = 10;

    public static readonly TimeSpan Window = TimeSpan.FromMinutes(15);

    private static readonly TimeSpan RememberAddress = TimeSpan.FromDays(30);

    private sealed class Counter
    {
        public int Failures;
    }

    public async Task<bool> IsLockedAsync(ApplicationUser user, string? address, CancellationToken cancellationToken = default)
    {
        var from = Normalize(address);
        if (cache is not null && from is not null
            && cache.TryGetValue(FailuresKey(user, from), out Counter? c) && c!.Failures >= MaxFailuresPerAddress)
        {
            return true;
        }
        return await userManager.IsLockedOutAsync(user) && !await IsKnownAsync(user.Id, from, cancellationToken);
    }

    public async Task FailedAsync(ApplicationUser user, string? address)
    {
        if (cache is not null && Normalize(address) is { } from)
        {
            var counter = cache.GetOrCreate(FailuresKey(user, from), e =>
            {
                e.AbsoluteExpirationRelativeToNow = Window;
                return new Counter();
            })!;
            Interlocked.Increment(ref counter.Failures);
        }
        await userManager.AccessFailedAsync(user);
    }

    public async Task SucceededAsync(ApplicationUser user, string? address)
    {
        if (cache is not null && Normalize(address) is { } from)
        {
            cache.Remove(FailuresKey(user, from));
            cache.Set(KnownKey(user.Id, from), true, RememberAddress);
        }
        if (await userManager.GetAccessFailedCountAsync(user) > 0)
        {
            await userManager.ResetAccessFailedCountAsync(user);
        }
    }

    /// <summary>Whether the account has a session from this address, or signed in from it (a
    /// CalDAV client has no session) since the server started.</summary>
    private async Task<bool> IsKnownAsync(Guid userId, string? from, CancellationToken cancellationToken)
    {
        if (from is null || cache is null)
        {
            return false; // nothing to count its failures by: the account-wide lock is all there is
        }
        if (cache.TryGetValue(KnownKey(userId, from), out _))
        {
            return true;
        }
        var addresses = await db.RefreshTokens.AsNoTracking()
            .Where(t => t.UserId == userId && t.IpAddress != null)
            .Select(t => t.IpAddress!)
            .Distinct()
            .ToListAsync(cancellationToken);
        return addresses.Any(a => Normalize(a) == from);
    }

    /// <summary>An address to count by: IPv4 as it is, IPv6 by its /64 — a single connection has a
    /// whole one to pick from.</summary>
    internal static string? Normalize(string? address)
    {
        if (!IPAddress.TryParse(address, out var ip))
        {
            return null;
        }
        if (ip.IsIPv4MappedToIPv6)
        {
            ip = ip.MapToIPv4();
        }
        return ip.AddressFamily == AddressFamily.InterNetworkV6
            ? Convert.ToHexString(ip.GetAddressBytes().AsSpan(0, 8))
            : ip.ToString();
    }

    // With the security stamp, which a new password changes: whoever proved the account is theirs
    // by resetting it isn't kept out by the guesses that made them.
    private static string FailuresKey(ApplicationUser user, string from) => $"login-failures:{user.Id:N}:{user.SecurityStamp}:{from}";

    private static string KnownKey(Guid userId, string from) => $"login-known:{userId:N}:{from}";
}
