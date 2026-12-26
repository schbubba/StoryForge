namespace StoryForge.Calendar;

/// <summary>
/// Named retention windows from the platform calendar design. Legal review can
/// change these constants without changing the retention logic.
/// </summary>
public static class CalendarRetention
{
    public const int CancelledEventTombstoneDays = 30;
    public const int RevokedFeedRetentionDays = 30;
    public const int ResolvedConflictRetentionDays = 30;
    public const int SyncMappingTombstoneMinimumDays = 30;
    public const int OutboxHistoryRetentionDays = 30;
}

/// <summary>Counts returned by one retention purge pass.</summary>
public sealed record CalendarRetentionPurgeResult(
    int CancelledEvents,
    int RevokedFeeds,
    int ResolvedConflicts,
    int SyncMappings,
    int OutboxEntries);
