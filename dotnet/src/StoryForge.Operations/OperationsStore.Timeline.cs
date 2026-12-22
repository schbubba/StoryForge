using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public IReadOnlyList<OperationTimelineEntryRecord> ListOrganizationTimeline(
        string organizationId,
        int limit = 100)
    {
        RequireOrganization(organizationId);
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
                ORDER BY sequence DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$limit", boundedLimit);
            using var reader = command.ExecuteReader();
            var entries = new List<OperationTimelineEntryRecord>();
            while (reader.Read())
            {
                entries.Add(new OperationTimelineEntryRecord(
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
                    ParseTimestamp(reader.GetString(11))));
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
                entries.Add(new OperationTimelineEntryRecord(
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
                    ParseTimestamp(reader.GetString(11))));
            }

            return entries;
        }
    }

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
        DateTimeOffset now)
    {
        var timelineId = OperationsIds.NewTimelineEntry();
        using var command = connection.CreateCommand();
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
        Add(command, "$metadata", JsonSerializer.Serialize(metadata, OperationsJson.Options));
        Add(command, "$occurred", Timestamp(now));
        command.ExecuteNonQuery();
        return timelineId;
    }

    internal static void DeleteTimeline(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string timelineId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM operation_timeline
            WHERE organization_id = $organization AND timeline_id = $timeline;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$timeline", timelineId);
        command.ExecuteNonQuery();
    }
}
