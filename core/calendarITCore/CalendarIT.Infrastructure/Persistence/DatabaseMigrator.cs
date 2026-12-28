using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CalendarIT.Infrastructure.Persistence;

/// <summary>Applies pending EF Core migrations on startup when enabled.</summary>
public static class DatabaseMigrator
{
    /// <summary>
    /// Creates a scope, resolves <see cref="AppDbContext"/>, and applies any pending migrations.
    /// Returns what it did, so start-up can say what an upgrade changed instead of announcing
    /// "migrations applied" on every start.
    /// </summary>
    public static async Task<MigrationResult> MigrateDatabaseAsync(this IServiceProvider services, CancellationToken cancellationToken = default)
    {
        await using var scope = services.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var created = !(await db.Database.GetAppliedMigrationsAsync(cancellationToken)).Any();
        var pending = (await db.Database.GetPendingMigrationsAsync(cancellationToken)).ToList();
        var copy = !created && pending.Count > 0 && db.Database.IsSqlite()
            ? CopySqlite(db, scope.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger(typeof(DatabaseMigrator)))
            : null;
        await db.Database.MigrateAsync(cancellationToken);
        return new MigrationResult(pending, created, copy);
    }

    /// <summary>Copies kept beside the database, newest first.</summary>
    private const int KeepCopies = 2;

    private const string CopyMarker = ".before-upgrade-";

    /// <summary>
    /// A copy of the SQLite file from before it is upgraded, so an upgrade that goes wrong — or a
    /// return to the previous version, which can't read an upgraded database — costs nothing.
    /// Without room for one the upgrade goes ahead: a server that won't start helps nobody.
    /// (Postgres has its own tools; docs/self-hosting.md says how.)
    /// </summary>
    private static string? CopySqlite(AppDbContext db, ILogger logger)
    {
        var source = new SqliteConnectionStringBuilder(db.Database.GetConnectionString()).DataSource;
        if (string.IsNullOrEmpty(source) || !File.Exists(source))
        {
            return null;
        }
        var target = $"{source}{CopyMarker}{DateTime.UtcNow:yyyyMMdd-HHmmss}";
        try
        {
            // SQLite's own online backup: it includes what is still in the write-ahead log.
            using (var from = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = source, Pooling = false }.ConnectionString))
            using (var to = new SqliteConnection(new SqliteConnectionStringBuilder { DataSource = target, Pooling = false }.ConnectionString))
            {
                from.Open();
                to.Open();
                from.BackupDatabase(to);
            }
            var directory = Path.GetDirectoryName(Path.GetFullPath(source))!;
            foreach (var old in Directory.GetFiles(directory, Path.GetFileName(source) + CopyMarker + "*")
                         .OrderByDescending(f => f, StringComparer.Ordinal).Skip(KeepCopies))
            {
                File.Delete(old);
            }
            return target;
        }
        catch (Exception ex) when (ex is IOException or UnauthorizedAccessException or SqliteException)
        {
            logger.LogWarning(ex, "The database couldn't be copied before upgrading it; upgrading anyway");
            try
            {
                File.Delete(target);
            }
            catch (IOException)
            {
                // half a copy stays behind; nothing reads it
            }
            return null;
        }
    }
}

/// <summary>The migrations applied at start-up (none on an up-to-date database), and whether the
/// database was new — every migration then, which is a creation rather than an upgrade.
/// <see cref="Copy"/>: where an SQLite database was copied to first.</summary>
public sealed record MigrationResult(IReadOnlyList<string> Applied, bool Created, string? Copy = null);
