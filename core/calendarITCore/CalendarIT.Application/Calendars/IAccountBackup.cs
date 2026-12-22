namespace CalendarIT.Application.Calendars;

/// <summary>What a restore added; what was there already is counted as skipped.</summary>
public sealed record RestoreResult(int Calendars, int Entries, int Contacts, int Skipped);

/// <summary>
/// A whole account in one file and back: every calendar with its events, guests, reminders and
/// tasks, subscriptions, categories, and every address book. A zip of ordinary .ics and .vcf files
/// — each opens in any other calendar or contacts program — and a <c>backup.json</c> that says how
/// they belong together.
/// </summary>
public interface IAccountBackup
{
    Task<byte[]> CreateAsync(Guid userId, CancellationToken cancellationToken = default);

    /// <summary>Adds what the backup holds to the account. Calendars and address books are matched
    /// by name and entries by their UID, so restoring twice, or into an account still in use, adds
    /// only what is missing and changes nothing that is there. Nobody is invited or notified.</summary>
    Task<RestoreResult> RestoreAsync(Guid userId, Stream backup, CancellationToken cancellationToken = default);
}
