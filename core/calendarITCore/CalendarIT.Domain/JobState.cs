namespace CalendarIT.Domain;

/// <summary>When a background job last finished, so it can catch up after the server was down.</summary>
public class JobState
{
    public string Name { get; set; } = string.Empty;

    public DateTime LastRunUtc { get; set; }
}
