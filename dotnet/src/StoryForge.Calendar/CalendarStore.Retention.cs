namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    /// <summary>
    /// Applies the documented retention windows: cancelled events, revoked feeds,
    /// resolved conflicts, sync mapping tombstones and terminal outbox history.
    /// A sync mapping tombstone is removed only after both sides agree (or the
    /// binding is gone) and at least 30 days have passed since the latest
    /// tombstone; one-sided tombstones on a live binding are kept.
    /// </summary>
    public CalendarRetentionPurgeResult PurgeRetention(DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        var cancelledCutoff = Timestamp(
            nowUtc.AddDays(-CalendarRetention.CancelledEventTombstoneDays));
        var feedCutoff = Timestamp(
            nowUtc.AddDays(-CalendarRetention.RevokedFeedRetentionDays));
        var conflictCutoff = Timestamp(
            nowUtc.AddDays(-CalendarRetention.ResolvedConflictRetentionDays));
        var mappingCutoff = Timestamp(
            nowUtc.AddDays(-CalendarRetention.SyncMappingTombstoneMinimumDays));
        var outboxCutoff = Timestamp(
            nowUtc.AddDays(-CalendarRetention.OutboxHistoryRetentionDays));

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);

            foreach (var table in new[]
                     {
                         "platform_event_reminders",
                         "platform_event_participants",
                         "platform_event_occurrences",
                     })
            {
                using var deleteChildren = connection.CreateCommand();
                deleteChildren.Transaction = transaction;
                deleteChildren.CommandText = $"""
                    DELETE FROM {table}
                    WHERE event_id IN (
                        SELECT event_id FROM platform_events
                        WHERE status = 'cancelled' AND cancelled_at <= $cutoff);
                    """;
                Add(deleteChildren, "$cutoff", cancelledCutoff);
                deleteChildren.ExecuteNonQuery();
            }

            int cancelledEvents;
            using (var deleteEvents = connection.CreateCommand())
            {
                deleteEvents.Transaction = transaction;
                deleteEvents.CommandText = """
                    DELETE FROM platform_events
                    WHERE status = 'cancelled' AND cancelled_at <= $cutoff;
                    """;
                Add(deleteEvents, "$cutoff", cancelledCutoff);
                cancelledEvents = deleteEvents.ExecuteNonQuery();
            }

            int revokedFeeds;
            using (var deleteFeeds = connection.CreateCommand())
            {
                deleteFeeds.Transaction = transaction;
                deleteFeeds.CommandText = """
                    DELETE FROM platform_feeds
                    WHERE status = 'revoked' AND revoked_at <= $cutoff;
                    """;
                Add(deleteFeeds, "$cutoff", feedCutoff);
                revokedFeeds = deleteFeeds.ExecuteNonQuery();
            }

            int resolvedConflicts;
            using (var deleteConflicts = connection.CreateCommand())
            {
                deleteConflicts.Transaction = transaction;
                deleteConflicts.CommandText = """
                    DELETE FROM platform_sync_conflicts
                    WHERE state IN ('resolved_local', 'resolved_external')
                      AND resolved_at <= $cutoff;
                    """;
                Add(deleteConflicts, "$cutoff", conflictCutoff);
                resolvedConflicts = deleteConflicts.ExecuteNonQuery();
            }

            int mappings;
            using (var deleteMappings = connection.CreateCommand())
            {
                deleteMappings.Transaction = transaction;
                deleteMappings.CommandText = """
                    DELETE FROM platform_sync_mappings
                    WHERE (local_tombstone_at IS NOT NULL OR external_tombstone_at IS NOT NULL)
                      AND MAX(
                            COALESCE(local_tombstone_at, ''),
                            COALESCE(external_tombstone_at, '')) <= $cutoff
                      AND (
                            (local_tombstone_at IS NOT NULL AND external_tombstone_at IS NOT NULL)
                            OR NOT EXISTS (
                                SELECT 1 FROM platform_sync_bindings binding
                                WHERE binding.organization_id = platform_sync_mappings.organization_id
                                  AND binding.binding_id = platform_sync_mappings.binding_id));
                    """;
                Add(deleteMappings, "$cutoff", mappingCutoff);
                mappings = deleteMappings.ExecuteNonQuery();
            }

            int outboxEntries;
            using (var deleteOutbox = connection.CreateCommand())
            {
                deleteOutbox.Transaction = transaction;
                deleteOutbox.CommandText = """
                    DELETE FROM platform_sync_outbox
                    WHERE status IN ('succeeded', 'failed')
                      AND completed_at IS NOT NULL
                      AND completed_at <= $cutoff;
                    """;
                Add(deleteOutbox, "$cutoff", outboxCutoff);
                outboxEntries = deleteOutbox.ExecuteNonQuery();
            }

            transaction.Commit();
            return new CalendarRetentionPurgeResult(
                cancelledEvents,
                revokedFeeds,
                resolvedConflicts,
                mappings,
                outboxEntries);
        }
    }
}
