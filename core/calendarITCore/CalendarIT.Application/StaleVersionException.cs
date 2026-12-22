namespace CalendarIT.Application;

/// <summary>The thing was changed elsewhere since the version the caller's change was made on.
/// The host answers 409; nothing was saved.</summary>
public sealed class StaleVersionException() : Exception(DefaultMessage)
{
    public const string DefaultMessage =
        "This was changed somewhere else in the meantime, so your change wasn't saved. Open it again to see the current version.";

    /// <param name="sent">The version the caller's change was made on; null or blank = not checked.</param>
    /// <param name="current">The version the thing has now.</param>
    public static void ThrowIfStale(string? sent, string current)
    {
        if (!string.IsNullOrWhiteSpace(sent) && sent.Trim() != current)
        {
            throw new StaleVersionException();
        }
    }
}
