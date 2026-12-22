using System.Runtime.CompilerServices;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using Npgsql;

namespace CalendarIT.Tests;

/// <summary>
/// The database a test runs on: the in-memory SQLite connection it opened — or, with
/// <c>TEST_POSTGRES_CONNECTION</c> set to a server's connection string (CI runs the suite both ways), a
/// Postgres database of its own, copied from a template. Postgres enforces what SQLite lets
/// through: column widths, character sets, types.
/// </summary>
internal static class TestDb
{
    private static readonly string? Server = Environment.GetEnvironmentVariable("TEST_POSTGRES_CONNECTION") is { Length: > 0 } s ? s : null;

    public static bool IsPostgres => Server is not null;

    private static readonly ConditionalWeakTable<SqliteConnection, string> Databases = [];

    private static readonly Lazy<string> Template = new(CreateTemplate);

    public static DbContextOptions<AppDbContext> Options(SqliteConnection connection)
    {
        var builder = new DbContextOptionsBuilder<AppDbContext>();
        Use(builder, connection);
        return builder.Options;
    }

    public static void Use(DbContextOptionsBuilder builder, SqliteConnection connection)
    {
        if (!IsPostgres)
        {
            SqliteUnicode.Register(connection);
            builder.UseSqlite(connection);
            return;
        }
        // The SQLite connection only names the database: contexts of one test share it.
        builder.UseNpgsql(Databases.GetValue(connection, Create));
    }

    private static string Create(SqliteConnection connection)
    {
        var name = $"test_{Guid.NewGuid():N}";
        Execute($"CREATE DATABASE \"{name}\" TEMPLATE \"{Template.Value}\"");
        connection.StateChange += (_, e) => // the test is over
        {
            if (e.CurrentState == System.Data.ConnectionState.Closed)
            {
                Execute($"DROP DATABASE IF EXISTS \"{name}\" WITH (FORCE)");
            }
        };
        return ConnectionTo(name);
    }

    private static string CreateTemplate()
    {
        var name = $"template_{Guid.NewGuid():N}";
        Execute($"CREATE DATABASE \"{name}\"");
        using var db = new AppDbContext(new DbContextOptionsBuilder<AppDbContext>().UseNpgsql(ConnectionTo(name)).Options);
        db.Database.EnsureCreated();
        return name;
    }

    private static string ConnectionTo(string database) =>
        new NpgsqlConnectionStringBuilder(Server) { Database = database, Pooling = false }.ConnectionString;

    private static readonly Lock Gate = new();

    private static void Execute(string sql)
    {
        // One at a time: Postgres refuses to copy a template someone else is copying.
        lock (Gate)
        {
            using var connection = new NpgsqlConnection(ConnectionTo("postgres"));
            connection.Open();
            using var command = new NpgsqlCommand(sql, connection);
            command.ExecuteNonQuery();
        }
    }
}
