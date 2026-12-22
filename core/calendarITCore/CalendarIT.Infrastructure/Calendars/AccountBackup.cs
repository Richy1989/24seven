using System.IO.Compression;
using System.Text;
using System.Text.Json;
using CalendarIT.Application;
using CalendarIT.Application.Calendars;
using CalendarIT.Application.Contacts;
using CalendarIT.Domain;
using CalendarIT.Infrastructure.Persistence;
using Microsoft.EntityFrameworkCore;
using Calendar = CalendarIT.Domain.Calendar;

namespace CalendarIT.Infrastructure.Calendars;

/// <summary>EF Core-backed <see cref="IAccountBackup"/>.</summary>
public sealed class AccountBackup(
    AppDbContext db, TimeProvider timeProvider, CalendarIoService calendarIo, IContactService contacts,
    QuotaOptions? quotaOptions = null) : IAccountBackup
{
    private readonly QuotaOptions quotas = quotaOptions ?? QuotaOptions.Default;

    private const string Format = "24seven-backup";
    private const int Version = 1;
    private const string ManifestName = "backup.json";

    /// <summary>Limits on what a restore unpacks: a zip can hold far more than it weighs.</summary>
    private const int MaxFiles = 200;
    private const int MaxFileBytes = 100 * 1024 * 1024;
    private const long MaxTotalBytes = 400L * 1024 * 1024;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web) { WriteIndented = true };

    private sealed record Manifest(
        string Format, int Version, DateTimeOffset CreatedAt,
        IReadOnlyList<CategoryEntry>? Categories, IReadOnlyList<CalendarEntry>? Calendars, IReadOnlyList<AddressBookEntry>? AddressBooks);

    private sealed record CategoryEntry(string Name, string Color);

    /// <summary><see cref="File"/> is null for a subscription: its events come from the feed.</summary>
    private sealed record CalendarEntry(
        string Name, string? File, string? Color, string? TimeZone, string? DefaultCategory, string? DefaultReminders,
        string? SubscriptionUrl, int? RefreshMinutes);

    private sealed record AddressBookEntry(string Name, string File, string? Color);

    public async Task<byte[]> CreateAsync(Guid userId, CancellationToken cancellationToken = default)
    {
        var categories = await db.Categories.AsNoTracking().Where(c => c.OwnerUserId == userId)
            .OrderBy(c => c.CreatedAt).ToListAsync(cancellationToken);
        var calendars = await db.Calendars.AsNoTracking().Include(c => c.DefaultCategory).Where(c => c.OwnerUserId == userId)
            .OrderBy(c => c.CreatedAt).ToListAsync(cancellationToken);
        var books = await db.AddressBooks.AsNoTracking().Where(b => b.OwnerUserId == userId)
            .OrderBy(b => b.CreatedAt).ToListAsync(cancellationToken);

        using var buffer = new MemoryStream();
        using (var zip = new ZipArchive(buffer, ZipArchiveMode.Create, leaveOpen: true))
        {
            async Task AddAsync(string name, string content)
            {
                await using var entry = await zip.CreateEntry(name).OpenAsync(cancellationToken);
                await entry.WriteAsync(Encoding.UTF8.GetBytes(content), cancellationToken);
            }

            var calendarEntries = new List<CalendarEntry>();
            foreach (var c in calendars)
            {
                string? file = null;
                if (c.SourceUrl is null)
                {
                    file = $"calendars/{calendarEntries.Count + 1:00}-{FileName(c.Name)}.ics";
                    await AddAsync(file, await calendarIo.ExportForBackupAsync(userId, c.Id, cancellationToken));
                }
                calendarEntries.Add(new CalendarEntry(
                    c.Name, file, c.Color, c.TimeZoneId, c.DefaultCategory?.Name, c.DefaultReminders, c.SourceUrl, c.RefreshMinutes));
            }

            var bookEntries = new List<AddressBookEntry>();
            foreach (var b in books)
            {
                var file = $"contacts/{bookEntries.Count + 1:00}-{FileName(b.Name)}.vcf";
                await AddAsync(file, await contacts.ExportAsync(userId, b.Id, cancellationToken) ?? string.Empty);
                bookEntries.Add(new AddressBookEntry(b.Name, file, b.Color));
            }

            await AddAsync(ManifestName, JsonSerializer.Serialize(
                new Manifest(Format, Version, timeProvider.GetUtcNow(),
                    categories.Select(c => new CategoryEntry(c.Name, c.Color)).ToList(), calendarEntries, bookEntries), Json));
        }
        return buffer.ToArray();
    }

    public async Task<RestoreResult> RestoreAsync(Guid userId, Stream backup, CancellationToken cancellationToken = default)
    {
        var (manifest, files) = await ReadAsync(backup, cancellationToken);
        var now = timeProvider.GetUtcNow().UtcDateTime;

        // Categories first: calendars and events name them.
        var categories = await db.Categories.Where(c => c.OwnerUserId == userId).ToListAsync(cancellationToken);
        foreach (var c in manifest.Categories ?? [])
        {
            var name = c.Name?.Trim() ?? string.Empty;
            if (name.Length is 0 or > 100 || categories.Count >= quotas.Categories
                || categories.Any(known => string.Equals(known.Name, name, StringComparison.OrdinalIgnoreCase)))
            {
                continue;
            }
            var category = new Category
            {
                Id = Guid.NewGuid(), OwnerUserId = userId, Name = name, Color = CssColorMap.ToHex(c.Color) ?? "#708090",
                CreatedAt = now, UpdatedAt = now,
            };
            db.Categories.Add(category);
            categories.Add(category);
        }
        await db.SaveChangesAsync(cancellationToken);

        int madeCalendars = 0, entries = 0, addedContacts = 0, skipped = 0;
        foreach (var c in manifest.Calendars ?? [])
        {
            var (calendar, isNew) = await CalendarForAsync(userId, c, categories, now, cancellationToken);
            madeCalendars += isNew ? 1 : 0;
            if (calendar is null || c.File is null || !files.TryGetValue(c.File, out var bytes))
            {
                continue;
            }
            var result = await calendarIo.RestoreAsync(userId, Encoding.UTF8.GetString(bytes), calendar.Id, cancellationToken);
            entries += result.Imported;
            skipped += result.Skipped;
        }

        var books = await contacts.ListAddressBooksAsync(userId, cancellationToken);
        foreach (var b in manifest.AddressBooks ?? [])
        {
            if (b.File is null || !files.TryGetValue(b.File, out var bytes))
            {
                continue;
            }
            var book = books.FirstOrDefault(known => string.Equals(known.Name, b.Name?.Trim(), StringComparison.OrdinalIgnoreCase))
                ?? await contacts.CreateAddressBookAsync(
                    userId, new SaveAddressBookRequest { Name = b.Name ?? string.Empty, Color = CssColorMap.ToHex(b.Color) }, cancellationToken);
            if (bytes.Length == 0)
            {
                continue; // an empty address book
            }
            var (added, known2) = await contacts.RestoreAsync(userId, bytes, book.Id, cancellationToken);
            addedContacts += added;
            skipped += known2;
        }
        return new RestoreResult(madeCalendars, entries, addedContacts, skipped);
    }

    /// <summary>The account's calendar of that name (or subscription to that feed), made when there
    /// is none. Null when it is a subscription the account has already, or can't have.</summary>
    private async Task<(Calendar? Calendar, bool IsNew)> CalendarForAsync(
        Guid userId, CalendarEntry entry, List<Category> categories, DateTime now, CancellationToken cancellationToken)
    {
        var name = string.IsNullOrWhiteSpace(entry.Name) ? "Untitled" : ICalEventMapper.Clip(entry.Name.Trim(), 200)!;
        var own = await db.Calendars.Where(c => c.OwnerUserId == userId).OrderBy(c => c.CreatedAt).ToListAsync(cancellationToken);
        string? url = null;
        if (entry.SubscriptionUrl is not null)
        {
            url = CalendarFeedFetcher.Normalize(entry.SubscriptionUrl);
            if (url is null || own.Any(c => c.SourceUrl == url))
            {
                return (null, false);
            }
            await Quotas.EnsureSubscriptionsAsync(db, quotas, userId, cancellationToken);
        }
        else
        {
            if (own.FirstOrDefault(c => c.SourceUrl is null && string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)) is { } existing)
            {
                return (existing, false);
            }
            await Quotas.EnsureCalendarsAsync(db, quotas, userId, cancellationToken);
        }
        var calendar = new Calendar
        {
            Id = Guid.NewGuid(),
            OwnerUserId = userId,
            Name = name,
            Color = CssColorMap.ToHex(entry.Color),
            TimeZoneId = TimeZones.Normalize(entry.TimeZone),
            DefaultCategoryId = categories.FirstOrDefault(c => string.Equals(c.Name, entry.DefaultCategory?.Trim(), StringComparison.OrdinalIgnoreCase))?.Id,
            DefaultReminders = DefaultReminders.Format(DefaultReminders.Parse(entry.DefaultReminders)
                .Select(r => new ReminderInput { MinutesBefore = r.MinutesBefore, Channel = r.Channel }).ToList()),
            SourceUrl = url,
            // Fetched by the job within minutes; an address that is gone by now fails there, not here.
            RefreshMinutes = url is null ? null
                : SubscribeCalendarRequest.RefreshChoices.Contains(entry.RefreshMinutes ?? 0) ? entry.RefreshMinutes : 360,
            CreatedAt = now,
            UpdatedAt = now,
        };
        db.Calendars.Add(calendar);
        await db.SaveChangesAsync(cancellationToken);
        return (calendar, true);
    }

    private static async Task<(Manifest Manifest, Dictionary<string, byte[]> Files)> ReadAsync(Stream backup, CancellationToken cancellationToken)
    {
        const string notABackup = "That file isn't a 24seven backup.";
        var files = new Dictionary<string, byte[]>(StringComparer.Ordinal);
        try
        {
            using var zip = new ZipArchive(backup, ZipArchiveMode.Read);
            if (zip.Entries.Count > MaxFiles)
            {
                throw new InvalidInputException(notABackup);
            }
            long total = 0;
            var chunk = new byte[64 * 1024];
            foreach (var entry in zip.Entries.Where(e => e.Name.Length > 0))
            {
                // Counted as it is unpacked: the size a zip claims for an entry is only a claim.
                await using var stream = await entry.OpenAsync(cancellationToken);
                using var content = new MemoryStream();
                int read;
                while ((read = await stream.ReadAsync(chunk, cancellationToken)) > 0)
                {
                    total += read;
                    if (content.Length + read > MaxFileBytes || total > MaxTotalBytes)
                    {
                        throw new InvalidInputException("That backup is too large to restore here.");
                    }
                    content.Write(chunk, 0, read);
                }
                files[entry.FullName] = content.ToArray();
            }
        }
        catch (InvalidDataException)
        {
            throw new InvalidInputException(notABackup);
        }

        Manifest? manifest = null;
        try
        {
            manifest = files.TryGetValue(ManifestName, out var json) ? JsonSerializer.Deserialize<Manifest>(json, Json) : null;
        }
        catch (JsonException)
        {
            // said below
        }
        if (manifest?.Format != Format)
        {
            throw new InvalidInputException(notABackup);
        }
        return manifest.Version > Version
            ? throw new InvalidInputException("That backup is from a newer version of 24seven. Update this server first.")
            : (manifest, files);
    }

    /// <summary>A calendar's name as part of a file name on any system.</summary>
    private static string FileName(string name)
    {
        var safe = new string(name.Select(c => char.IsLetterOrDigit(c) || c is '-' or '_' ? c : '-').Take(60).ToArray()).Trim('-');
        return safe.Length == 0 ? "unnamed" : safe;
    }
}
