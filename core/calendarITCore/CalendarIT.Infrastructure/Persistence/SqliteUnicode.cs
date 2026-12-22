using System.Data.Common;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore.Diagnostics;

namespace CalendarIT.Infrastructure.Persistence;

/// <summary>
/// SQLite's own <c>lower()</c> knows only A–Z, so "Ärzte" stayed as it was while the search term
/// became "ärzte", and searches with an umlaut (or an accent, or anything Greek or Cyrillic) found
/// nothing. Every connection gets one that knows all letters, as Postgres' does.
/// </summary>
public sealed class SqliteUnicode : DbConnectionInterceptor
{
    public override void ConnectionOpened(DbConnection connection, ConnectionEndEventData eventData) => Register(connection);

    public override Task ConnectionOpenedAsync(DbConnection connection, ConnectionEndEventData eventData, CancellationToken cancellationToken = default)
    {
        Register(connection);
        return Task.CompletedTask;
    }

    public static void Register(DbConnection connection)
    {
        if (connection is SqliteConnection sqlite)
        {
            sqlite.CreateFunction("lower", (string? text) => text?.ToLowerInvariant(), isDeterministic: true);
            sqlite.CreateFunction("upper", (string? text) => text?.ToUpperInvariant(), isDeterministic: true);
        }
    }
}
