using System.Globalization;
using System.Text.Encodings.Web;
using System.Text.Json;
using System.Text.Json.Nodes;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Calendars;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;

namespace CalendarIT.Tests;

/// <summary>
/// testdata/ics-vectors.json: calendar files as other programs write them (and broken ones), with
/// what this server's import makes of each. The Android app reads such files itself (.ics import,
/// CalDAV) and checks itself against the same list, so a file means the same on the phone and on
/// the web. UPDATE_ICS_VECTORS=1 rewrites the expected values from this server (review the diff).
/// </summary>
public sealed class IcsVectorsTests : UserFixture
{
    private static string VectorsPath()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "testdata", "ics-vectors.json")))
        {
            dir = dir.Parent;
        }
        return Path.Combine(dir?.FullName ?? throw new FileNotFoundException("testdata/ics-vectors.json"), "testdata", "ics-vectors.json");
    }

    private static string? Iso(DateTime? utc) => utc?.ToString("yyyy-MM-dd'T'HH:mm:ss'Z'", CultureInfo.InvariantCulture);

    private static JsonArray Dates(string? lines) => new((lines ?? string.Empty)
        .Split('\n', StringSplitOptions.RemoveEmptyEntries)
        .Select(d => DateTime.Parse(d, CultureInfo.InvariantCulture, DateTimeStyles.AdjustToUniversal | DateTimeStyles.AssumeUniversal))
        .Distinct().Order().Select(d => (JsonNode)JsonValue.Create(Iso(d))!).ToArray());

    private static JsonArray Minutes(IEnumerable<int> minutes) => new(minutes.Distinct().Order().Select(m => (JsonNode)JsonValue.Create(m)).ToArray());

    private async Task<JsonArray> ImportAsync(JsonNode vector)
    {
        var ics = string.Join("\r\n", vector["ics"]!.AsArray().Select(l => l!.GetValue<string>())) + "\r\n";
        await Db().Events.ExecuteDeleteAsync();
        await Db().Tasks.ExecuteDeleteAsync();
        await new CalendarIoService(Db(), Time).ImportAsync(Me, ics, CalendarId);

        var result = new JsonArray();
        await using var db = Db();
        var events = await db.Events.AsNoTracking().Include(e => e.Overrides).ThenInclude(o => o.Reminders).Include(e => e.Reminders)
            .Where(e => e.SeriesMasterId == null).ToListAsync();
        foreach (var e in events.OrderBy(e => e.Title, StringComparer.Ordinal).ThenBy(e => e.StartUtc))
        {
            result.Add(new JsonObject
            {
                ["title"] = e.Title, ["description"] = e.Description, ["location"] = e.Location,
                ["start"] = Iso(e.StartUtc), ["end"] = Iso(e.EndUtc), ["allDay"] = e.IsAllDay,
                ["timeZone"] = e.IsAllDay ? null : e.TimeZoneId, ["rule"] = e.RRule,
                ["exDates"] = Dates(e.ExDates), ["rDates"] = Dates(e.RDates),
                ["reminders"] = Minutes(e.Reminders.Select(r => r.MinutesBefore)),
                ["edited"] = new JsonArray(e.Overrides.OrderBy(o => o.RecurrenceIdUtc).Select(o => (JsonNode)new JsonObject
                {
                    ["occurrence"] = Iso(o.RecurrenceIdUtc), ["title"] = o.Title, ["start"] = Iso(o.StartUtc), ["end"] = Iso(o.EndUtc), ["allDay"] = o.IsAllDay,
                }).ToArray()),
            });
        }
        foreach (var t in await db.Tasks.AsNoTracking().Include(t => t.Reminders).OrderBy(t => t.Title).ToListAsync())
        {
            result.Add(new JsonObject
            {
                ["task"] = t.Title, ["notes"] = t.Notes, ["due"] = Iso(t.DueUtc), ["dueAllDay"] = t.DueAllDay,
                ["status"] = t.Status.ToString(), ["priority"] = t.Priority, ["reminders"] = Minutes(t.Reminders.Select(r => r.MinutesBefore)),
            });
        }
        return result;
    }

    /// <summary>"sameClocks": which of several zones with the same clocks is named depends on the
    /// tz data of the machine (and on the app's); only the clocks have to agree.</summary>
    private static JsonNode? Comparable(JsonNode vector, JsonNode? read)
    {
        if (vector["sameClocks"] is null || read is not JsonArray items)
        {
            return read;
        }
        var copy = items.DeepClone().AsArray();
        foreach (var item in copy)
        {
            if (item!["timeZone"]?.GetValue<string>() is { } id && TimeZones.TryFind(id, out var zone))
            {
                item["timeZone"] = $"{zone.GetUtcOffset(new DateTime(2027, 1, 12, 17, 0, 0, DateTimeKind.Utc))} {zone.GetUtcOffset(new DateTime(2027, 7, 12, 17, 0, 0, DateTimeKind.Utc))}";
            }
        }
        return copy;
    }

    [Fact]
    public async Task TheServer_ReadsEveryFile_AsRecorded()
    {
        var options = new JsonSerializerOptions { WriteIndented = true, Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };
        var path = VectorsPath();
        var vectors = JsonNode.Parse(await File.ReadAllTextAsync(path))!.AsArray();
        var update = Environment.GetEnvironmentVariable("UPDATE_ICS_VECTORS") == "1";
        var wrong = new List<string>();
        foreach (var v in vectors)
        {
            JsonNode got;
            try
            {
                got = await ImportAsync(v!);
            }
            catch (Exception ex)
            {
                got = JsonValue.Create($"{ex.GetType().Name}: {ex.Message}");
            }
            if (update)
            {
                v!["expected"] = got;
            }
            else if (!JsonNode.DeepEquals(Comparable(v!, v!["expected"]), Comparable(v!, got)))
            {
                wrong.Add($"{v["name"]}:\n  expected {v["expected"]?.ToJsonString(options)}\n  got      {got.ToJsonString(options)}");
            }
        }
        if (update)
        {
            await File.WriteAllTextAsync(path, vectors.ToJsonString(options) + "\n");
        }
        Assert.True(wrong.Count == 0, string.Join("\n", wrong));
    }
}
