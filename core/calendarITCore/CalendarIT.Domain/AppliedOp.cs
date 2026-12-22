namespace CalendarIT.Domain;

/// <summary>
/// A change an app pushed and the server applied, by the name the app gave it. When the answer
/// got lost and the app sends the change again, it gets the same result instead of a conflict
/// with itself. Pruned after a while (<c>MaintenanceJob</c>).
/// </summary>
public class AppliedOp
{
    public Guid UserId { get; set; }

    public string OpId { get; set; } = string.Empty;

    /// <summary>Hash of the whole change: only the very same one gets the remembered answer.</summary>
    public string Fingerprint { get; set; } = string.Empty;

    /// <summary>The result's versions, as JSON (what queued changes are rebased on).</summary>
    public string? Versions { get; set; }

    public DateTime AppliedAtUtc { get; set; }
}
