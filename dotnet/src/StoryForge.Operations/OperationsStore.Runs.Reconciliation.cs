using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public IReadOnlyList<LinkedRunStateRecord> ListOperationLinkedRuns(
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
                SELECT l.link_id, l.operation_id, l.source_type, l.source_id,
                       l.target_id, l.relation, s.project_id, s.status,
                       s.waiting_step_id, COALESCE(s.last_sequence, 0), s.observed_at
                FROM operation_links l
                LEFT JOIN operation_run_states s
                  ON s.organization_id = l.organization_id AND s.run_id = l.target_id
                WHERE l.organization_id = $organization
                  AND l.operation_id = $operation
                  AND l.target_type = 'run'
                ORDER BY l.created_at, l.link_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operationId);
            return ReadLinkedRuns(command, distinctByRun: true);
        }
    }

    public IReadOnlyList<LinkedRunStateRecord> ListWorkItemLinkedRuns(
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
                SELECT l.link_id, l.operation_id, l.source_type, l.source_id,
                       l.target_id, l.relation, s.project_id, s.status,
                       s.waiting_step_id, COALESCE(s.last_sequence, 0), s.observed_at
                FROM operation_links l
                LEFT JOIN operation_run_states s
                  ON s.organization_id = l.organization_id AND s.run_id = l.target_id
                WHERE l.organization_id = $organization
                  AND l.source_type = 'work_item' AND l.source_id = $source
                  AND l.target_type = 'run'
                ORDER BY l.created_at, l.link_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$source", workItemId);
            return ReadLinkedRuns(command, distinctByRun: true);
        }
    }

    public IReadOnlyList<RunLinkReconciliationRecord> ListRunLinksForReconciliation()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT l.organization_id, l.target_id,
                       MAX(COALESCE(s.last_sequence, 0))
                FROM operation_links l
                LEFT JOIN operation_run_states s
                  ON s.organization_id = l.organization_id AND s.run_id = l.target_id
                WHERE l.target_type = 'run'
                GROUP BY l.organization_id, l.target_id
                ORDER BY l.organization_id, l.target_id;
                """;
            using var reader = command.ExecuteReader();
            var items = new List<RunLinkReconciliationRecord>();
            while (reader.Read())
            {
                items.Add(new RunLinkReconciliationRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt64(2)));
            }

            return items;
        }
    }

    public RunLinkReconciliationRecord? GetRunLinkForReconciliation(
        string organizationId,
        string runId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(runId, "runId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT l.organization_id, l.target_id,
                       MAX(COALESCE(s.last_sequence, 0))
                FROM operation_links l
                LEFT JOIN operation_run_states s
                  ON s.organization_id = l.organization_id AND s.run_id = l.target_id
                WHERE l.target_type = 'run'
                  AND l.organization_id = $organization
                  AND l.target_id = $run
                GROUP BY l.organization_id, l.target_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$run", runId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new RunLinkReconciliationRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt64(2))
                : null;
        }
    }

    private static IReadOnlyList<LinkedRunStateRecord> ReadLinkedRuns(
        SqliteCommand command,
        bool distinctByRun)
    {
        using var reader = command.ExecuteReader();
        var items = new List<LinkedRunStateRecord>();
        var seen = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var runId = reader.GetString(4);
            if (distinctByRun && !seen.Add(runId))
            {
                continue;
            }

            items.Add(new LinkedRunStateRecord(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                runId,
                reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.GetInt64(9),
                reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10))));
        }

        return items;
    }

    private static OperationLinkRecord? EnsureRunLink(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string sourceType,
        string sourceId,
        string? owningOperationId,
        string relation,
        string runId,
        string? createdByUserId,
        DateTimeOffset now)
    {
        using (var existing = connection.CreateCommand())
        {
            existing.Transaction = transaction;
            existing.CommandText = $"""
                SELECT {LinkColumns}
                FROM operation_links
                WHERE organization_id = $organization
                  AND source_type = $sourceType AND source_id = $sourceId
                  AND target_type = 'run' AND target_id = $run
                  AND relation = $relation
                LIMIT 1;
                """;
            Add(existing, "$organization", organizationId);
            Add(existing, "$sourceType", sourceType);
            Add(existing, "$sourceId", sourceId);
            Add(existing, "$run", runId);
            Add(existing, "$relation", relation);
            using var reader = existing.ExecuteReader();
            if (reader.Read())
            {
                return null;
            }
        }

        var linkId = OperationsIds.NewLink();
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO operation_links (
                    organization_id, link_id, operation_id, source_type, source_id,
                    target_type, target_id, target_version, relation,
                    created_by_user_id, created_at)
                VALUES (
                    $organization, $link, $operation, $sourceType, $sourceId,
                    'run', $run, NULL, $relation,
                    $createdBy, $created);
                """;
            Add(insert, "$organization", organizationId);
            Add(insert, "$link", linkId);
            Add(insert, "$operation", owningOperationId);
            Add(insert, "$sourceType", sourceType);
            Add(insert, "$sourceId", sourceId);
            Add(insert, "$run", runId);
            Add(insert, "$relation", relation);
            Add(insert, "$createdBy", createdByUserId);
            Add(insert, "$created", Timestamp(now));
            insert.ExecuteNonQuery();
        }

        return new OperationLinkRecord(
            organizationId,
            linkId,
            owningOperationId,
            sourceType,
            sourceId,
            "run",
            runId,
            relation,
            createdByUserId,
            now,
            null);
    }

    private static void BackfillRunTimelineForLink(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        OperationLinkRecord link,
        DateTimeOffset now)
    {
        var observations = new List<(
            long Sequence,
            string EventType,
            string? Status,
            string? WaitingStepId,
            DateTimeOffset ObservedAt)>();
        using (var query = connection.CreateCommand())
        {
            query.Transaction = transaction;
            query.CommandText = """
                SELECT run_sequence, event_type, status, waiting_step_id, observed_at
                FROM operation_run_inbox
                WHERE organization_id = $organization AND run_id = $run
                ORDER BY run_sequence;
                """;
            Add(query, "$organization", organizationId);
            Add(query, "$run", link.TargetId);
            using var reader = query.ExecuteReader();
            while (reader.Read())
            {
                observations.Add((
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    ParseTimestamp(reader.GetString(4))));
            }
        }

        if (observations.Count == 0)
        {
            return;
        }

        var actor = new OperationsActor("service", "run-observer");
        var correlation = ReadRunCorrelation(
            connection,
            transaction,
            organizationId,
            link.TargetId);
        foreach (var observation in observations)
        {
            var metadata = new Dictionary<string, object?>
            {
                ["linkId"] = link.LinkId,
                ["sourceType"] = link.SourceType,
                ["sourceId"] = link.SourceId,
                ["targetType"] = "run",
                ["targetId"] = link.TargetId,
                ["relation"] = link.Relation,
                ["eventType"] = observation.EventType,
                ["runSequence"] = observation.Sequence,
            };
            AddRunCorrelation(metadata, correlation);
            if (observation.Status is not null)
            {
                metadata["status"] = observation.Status;
            }

            if (observation.WaitingStepId is not null)
            {
                metadata["waitingStepId"] = observation.WaitingStepId;
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                link.OperationId,
                link.SourceType,
                link.SourceId,
                observation.EventType,
                actor,
                observation.EventType,
                metadata,
                observation.ObservedAt > now ? now : observation.ObservedAt,
                writeBusinessEvent: false);
            if (BusinessEventTypes.IsValid(observation.EventType))
            {
                InsertBusinessEvent(
                    connection,
                    transaction,
                    organizationId,
                    observation.EventType,
                    "run",
                    link.TargetId,
                    BusinessEventSources.Run,
                    correlation.RequestKey,
                    $"run:{link.TargetId}:{observation.Sequence}",
                    JsonSerializer.Serialize(
                        BuildRunEventPayload(
                            observation.EventType,
                            observation.Sequence,
                            observation.Status,
                            observation.WaitingStepId,
                            correlation),
                        OperationsJson.Options),
                    observation.ObservedAt > now ? now : observation.ObservedAt,
                    countDuplicates: false);
            }
        }
    }

    private static (string? RequestKey, string? OutboxId) ReadRunCorrelation(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string runId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT request_key, outbox_id
            FROM operations_outbox
            WHERE organization_id = $organization AND run_id = $run
            ORDER BY created_at, outbox_id
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$run", runId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetString(0), reader.GetString(1))
            : (null, null);
    }

    private static Dictionary<string, object?> BuildRunEventPayload(
        string eventType,
        long runSequence,
        string? status,
        string? waitingStepId,
        (string? RequestKey, string? OutboxId) correlation)
    {
        var payload = new Dictionary<string, object?>
        {
            ["eventType"] = eventType,
            ["runSequence"] = runSequence,
        };
        if (status is not null)
        {
            payload["status"] = status;
        }

        if (waitingStepId is not null)
        {
            payload["waitingStepId"] = waitingStepId;
        }

        AddRunCorrelation(payload, correlation);
        return payload;
    }

    private static void AddRunCorrelation(
        Dictionary<string, object?> metadata,
        (string? RequestKey, string? OutboxId) correlation)
    {
        if (correlation.RequestKey is not null)
        {
            metadata["correlationId"] = correlation.RequestKey;
        }

        if (correlation.OutboxId is not null)
        {
            metadata["outboxId"] = correlation.OutboxId;
        }
    }

    private static Dictionary<string, object?> DispatchMetadata(
        OutboxRunRequestRecord request,
        string? workItemId)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["outboxId"] = request.OutboxId,
            ["runId"] = request.RunId,
            ["requestKey"] = request.RequestKey,
            ["workflowId"] = request.WorkflowId,
            ["workflowVersion"] = request.WorkflowVersion,
            ["targetType"] = "run",
            ["targetId"] = request.RunId,
            ["relation"] = "assigned_run",
        };
        if (request.OperationId is not null)
        {
            metadata["operationId"] = request.OperationId;
        }

        if (workItemId is not null)
        {
            metadata["workItemId"] = workItemId;
        }

        return metadata;
    }

    private static IReadOnlyList<OperationLinkRecord> ReadRunLinks(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string runId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {LinkColumns}
            FROM operation_links
            WHERE organization_id = $organization
              AND target_type = 'run' AND target_id = $run
            ORDER BY created_at, link_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$run", runId);
        using var reader = command.ExecuteReader();
        var links = new List<OperationLinkRecord>();
        while (reader.Read())
        {
            links.Add(ReadLink(reader));
        }

        return links;
    }

    private static OutboxRunRequestRecord? ReadOutboxRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string outboxId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {OutboxColumns}
            FROM operations_outbox
            WHERE organization_id = $organization AND outbox_id = $outbox;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$outbox", outboxId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadOutbox(reader) : null;
    }

    private static OutboxRunRequestRecord? ReadOutboxByRequestKey(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string requestKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {OutboxColumns}
            FROM operations_outbox
            WHERE organization_id = $organization AND request_key = $key;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$key", requestKey);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadOutbox(reader) : null;
    }

    private static OutboxRunRequestRecord ReadOutbox(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.IsDBNull(12) ? null : reader.GetString(12),
            reader.GetString(13),
            reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.GetString(16),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetString(18),
            reader.IsDBNull(19) ? null : reader.GetString(19),
            reader.GetString(20),
            reader.GetString(21),
            reader.GetInt32(22),
            reader.IsDBNull(23) ? null : reader.GetString(23),
            reader.IsDBNull(24) ? null : ParseTimestamp(reader.GetString(24)),
            ParseTimestamp(reader.GetString(25)),
            reader.IsDBNull(26) ? null : reader.GetString(26),
            reader.IsDBNull(27) ? null : reader.GetString(27),
            ParseTimestamp(reader.GetString(28)),
            ParseTimestamp(reader.GetString(29)),
            reader.IsDBNull(30) ? null : ParseTimestamp(reader.GetString(30)));

    private static ObservedRunStateRecord? ReadRunState(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string runId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {RunStateColumns}
            FROM operation_run_states
            WHERE organization_id = $organization AND run_id = $run;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$run", runId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new ObservedRunStateRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.GetInt64(5),
                ParseTimestamp(reader.GetString(6)))
            : null;
    }

    private static void UpsertRunState(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string runId,
        string? projectId,
        string? status,
        string? waitingStepId,
        long lastSequence,
        DateTimeOffset observedAt)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO operation_run_states (
                organization_id, run_id, project_id, status, waiting_step_id,
                last_sequence, observed_at)
            VALUES (
                $organization, $run, $project, $status, $waiting,
                $sequence, $observed)
            ON CONFLICT(organization_id, run_id) DO UPDATE SET
                project_id = COALESCE(excluded.project_id, operation_run_states.project_id),
                status = CASE
                    WHEN excluded.status IS NOT NULL
                         AND excluded.last_sequence >= operation_run_states.last_sequence
                    THEN excluded.status
                    ELSE operation_run_states.status END,
                waiting_step_id = CASE
                    WHEN excluded.status IS NOT NULL
                         AND excluded.last_sequence >= operation_run_states.last_sequence
                    THEN excluded.waiting_step_id
                    ELSE operation_run_states.waiting_step_id END,
                last_sequence = MAX(operation_run_states.last_sequence, excluded.last_sequence),
                observed_at = CASE
                    WHEN excluded.last_sequence >= operation_run_states.last_sequence
                    THEN excluded.observed_at
                    ELSE operation_run_states.observed_at END;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$run", runId);
        Add(command, "$project", projectId);
        Add(command, "$status", status);
        Add(command, "$waiting", waitingStepId);
        Add(command, "$sequence", lastSequence);
        Add(command, "$observed", Timestamp(observedAt));
        command.ExecuteNonQuery();
    }

    private static string NormalizeActorType(string? actorType)
    {
        var value = actorType?.Trim();
        if (value is not ("human" or "service"))
        {
            throw new OperationsValidationException("actorType must be human or service.");
        }

        return value;
    }

    private static string RequireRunToken(string? value, string name)
    {
        var text = value?.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(text, 200))
        {
            throw new OperationsValidationException($"{name} is required and must be a safe identifier.");
        }

        return text!;
    }

    private static string RequireRunRequestKey(string value)
    {
        var text = value.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(text, 128))
        {
            throw new OperationsValidationException("requestKey must be a bounded safe identifier.");
        }

        return text;
    }

    private static string RequireRunText(string? value, string name, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text) || text.Length > maxLength || text.Contains('\0'))
        {
            throw new OperationsValidationException(
                $"{name} is required and must be at most {maxLength} characters.");
        }

        return text;
    }

    private static string? NormalizeRunJson(string? json, string name, bool allowNull)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            if (allowNull)
            {
                return null;
            }

            throw new OperationsValidationException($"{name} must be a JSON object.");
        }

        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                throw new OperationsValidationException($"{name} must be a JSON object.");
            }

            return document.RootElement.GetRawText();
        }
        catch (JsonException)
        {
            throw new OperationsValidationException($"{name} must be valid JSON.");
        }
    }
}
