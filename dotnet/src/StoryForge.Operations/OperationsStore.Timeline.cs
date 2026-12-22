using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record OperationTimelinePageRecord(
    IReadOnlyList<OperationTimelineEntryRecord> Items,
    string? NextCursor);

public sealed partial class OperationsStore
{
    public IReadOnlyList<OperationTimelineEntryRecord> ListOrganizationTimeline(
        string organizationId,
        int limit = 100) =>
        ListOrganizationTimelinePage(organizationId, limit).Items;

    /// <summary>
    /// Organization timeline, newest first. The cursor is the sequence of the
    /// last returned entry; pass it back to read the next older page.
    /// </summary>
    public OperationTimelinePageRecord ListOrganizationTimelinePage(
        string organizationId,
        int limit = 50,
        long? beforeSequence = null,
        string? operationId = null)
    {
        RequireOrganization(organizationId);
        var cleanOperation = OptionalIdentifier(operationId, "operationId");
        var boundedLimit = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT sequence, timeline_id, organization_id, operation_id,
                       entity_type, entity_id, event_type, actor_type, actor_id,
                       summary_code, metadata_json, occurred_at
                FROM operation_timeline
                WHERE organization_id = $organization
                  AND ($before IS NULL OR sequence < $before)
                  AND ($operation IS NULL OR operation_id = $operation)
                ORDER BY sequence DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$before", beforeSequence);
            Add(command, "$operation", cleanOperation);
            Add(command, "$limit", boundedLimit + 1);
            using var reader = command.ExecuteReader();
            var entries = new List<OperationTimelineEntryRecord>();
            while (reader.Read())
            {
                entries.Add(ReadTimelineEntry(reader));
            }

            return ToPage(entries, boundedLimit);
        }
    }

    public IReadOnlyList<OperationTimelineEntryRecord> ListWorkItemTimeline(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT sequence, timeline_id, organization_id, operation_id,
                       entity_type, entity_id, event_type, actor_type, actor_id,
                       summary_code, metadata_json, occurred_at
                FROM operation_timeline
                WHERE organization_id = $organization
                  AND entity_type = 'work_item'
                  AND entity_id = $id
                ORDER BY sequence;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", workItemId);
            using var reader = command.ExecuteReader();
            var entries = new List<OperationTimelineEntryRecord>();
            while (reader.Read())
            {
                entries.Add(ReadTimelineEntry(reader));
            }

            return entries;
        }
    }

    public IReadOnlyList<OperationTimelineEntryRecord> ListTimeline(
        string organizationId,
        string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT sequence, timeline_id, organization_id, operation_id,
                       entity_type, entity_id, event_type, actor_type, actor_id,
                       summary_code, metadata_json, occurred_at
                FROM operation_timeline
                WHERE organization_id = $organization AND operation_id = $operation
                ORDER BY sequence;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operationId);
            using var reader = command.ExecuteReader();
            var entries = new List<OperationTimelineEntryRecord>();
            while (reader.Read())
            {
                entries.Add(ReadTimelineEntry(reader));
            }

            return entries;
        }
    }

    /// <summary>
    /// One operation's timeline, oldest first. The cursor is the sequence of
    /// the last returned entry; pass it back to read the next newer page.
    /// </summary>
    public OperationTimelinePageRecord ListTimelinePage(
        string organizationId,
        string operationId,
        int limit = 100,
        long? afterSequence = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var boundedLimit = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT sequence, timeline_id, organization_id, operation_id,
                       entity_type, entity_id, event_type, actor_type, actor_id,
                       summary_code, metadata_json, occurred_at
                FROM operation_timeline
                WHERE organization_id = $organization AND operation_id = $operation
                  AND ($after IS NULL OR sequence > $after)
                ORDER BY sequence
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operationId);
            Add(command, "$after", afterSequence);
            Add(command, "$limit", boundedLimit + 1);
            using var reader = command.ExecuteReader();
            var entries = new List<OperationTimelineEntryRecord>();
            while (reader.Read())
            {
                entries.Add(ReadTimelineEntry(reader));
            }

            return ToPage(entries, boundedLimit);
        }
    }

    private static OperationTimelinePageRecord ToPage(
        List<OperationTimelineEntryRecord> entries,
        int limit)
    {
        if (entries.Count <= limit)
        {
            return new OperationTimelinePageRecord(entries, null);
        }

        var items = entries.GetRange(0, limit);
        var cursor = items[^1].Sequence.ToString(CultureInfo.InvariantCulture);
        return new OperationTimelinePageRecord(items, cursor);
    }

    private static OperationTimelineEntryRecord ReadTimelineEntry(SqliteDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetString(9),
            reader.GetString(10),
            ParseTimestamp(reader.GetString(11)));

    /// <summary>
    /// Writes one operational timeline entry and, in the same transaction, the
    /// matching business event when the event type is in the approved registry.
    /// The default event key is derived from the generated timeline id, which is
    /// the command id written in the same transaction. Run observation events
    /// pass their deterministic run sequence key and subject explicitly.
    /// </summary>
    internal static string InsertTimeline(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string? operationId,
        string entityType,
        string entityId,
        string eventType,
        OperationsActor actor,
        string summaryCode,
        object metadata,
        DateTimeOffset now,
        string? businessEventKey = null,
        string? businessSubjectType = null,
        string? businessSubjectId = null,
        string? businessSource = null,
        object? businessPayload = null,
        bool writeBusinessEvent = true)
    {
        var timelineId = OperationsIds.NewTimelineEntry();
        var metadataJson = JsonSerializer.Serialize(metadata, OperationsJson.Options);
        var businessPayloadJson = businessPayload is null
            ? metadataJson
            : JsonSerializer.Serialize(businessPayload, OperationsJson.Options);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO operation_timeline (
                    timeline_id, organization_id, operation_id, entity_type, entity_id,
                    event_type, actor_type, actor_id, summary_code, metadata_json, occurred_at)
                VALUES (
                    $timeline, $organization, $operation, $entityType, $entityId,
                    $eventType, $actorType, $actorId, $summary, $metadata, $occurred);
                """;
            Add(command, "$timeline", timelineId);
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operationId);
            Add(command, "$entityType", entityType);
            Add(command, "$entityId", entityId);
            Add(command, "$eventType", eventType);
            Add(command, "$actorType", actor.Type);
            Add(command, "$actorId", actor.Id);
            Add(command, "$summary", summaryCode);
            Add(command, "$metadata", metadataJson);
            Add(command, "$occurred", Timestamp(now));
            command.ExecuteNonQuery();
        }

        if (writeBusinessEvent && BusinessEventTypes.IsValid(eventType))
        {
            var source = businessSource
                ?? (eventType.StartsWith("run.", StringComparison.Ordinal)
                    ? BusinessEventSources.Run
                    : BusinessEventSources.Internal);
            InsertBusinessEvent(
                connection,
                transaction,
                organizationId,
                eventType,
                businessSubjectType ?? entityType,
                businessSubjectId ?? entityId,
                source,
                ExtractCorrelationId(metadataJson),
                businessEventKey ?? $"cmd:{timelineId}:0:{eventType}",
                businessPayloadJson,
                now);
        }

        return timelineId;
    }

    internal static void DeleteTimeline(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string timelineId)
    {
        string? eventType = null;
        using (var lookup = connection.CreateCommand())
        {
            lookup.Transaction = transaction;
            lookup.CommandText = """
                SELECT event_type FROM operation_timeline
                WHERE organization_id = $organization AND timeline_id = $timeline;
                """;
            Add(lookup, "$organization", organizationId);
            Add(lookup, "$timeline", timelineId);
            eventType = lookup.ExecuteScalar() as string;
        }

        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM operation_timeline
                WHERE organization_id = $organization AND timeline_id = $timeline;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$timeline", timelineId);
            command.ExecuteNonQuery();
        }

        if (eventType is not null && BusinessEventTypes.IsValid(eventType))
        {
            DeleteBusinessEventForTimeline(
                connection,
                transaction,
                organizationId,
                timelineId,
                eventType);
        }
    }
}
