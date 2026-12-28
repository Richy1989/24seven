using CalendarIT.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Infrastructure.Identity;

/// <summary>The language each account is written to in (<see cref="ApplicationUser.Language"/>).</summary>
public static class UserLanguages
{
    public static Task<string?> OfAsync(AppDbContext db, Guid userId, CancellationToken cancellationToken = default) =>
        db.Users.Where(u => u.Id == userId).Select(u => u.Language).FirstOrDefaultAsync(cancellationToken);

    /// <summary>Keeps it; null (the client named none we have) leaves it as it was. One conditional
    /// UPDATE: the concurrency stamp stays.</summary>
    public static async Task SetAsync(
        AppDbContext db, Guid userId, string? language, bool onlyIfUnknown, CancellationToken cancellationToken = default)
    {
        if (language is null)
        {
            return;
        }
        await db.Users
            .Where(u => u.Id == userId && (u.Language == null || (!onlyIfUnknown && u.Language != language)))
            .ExecuteUpdateAsync(s => s.SetProperty(u => u.Language, language), cancellationToken);
    }
}
