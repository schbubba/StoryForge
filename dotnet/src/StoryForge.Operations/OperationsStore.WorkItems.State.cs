using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public void RestoreWorkItem(
        WorkItemRecord previous,
        string? timelineId,
        string? eventId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE work_items
                    SET operation_id = $operation, queue_id = $queue, kind = $kind,
                        title = $title, description = $description, status = $status,
                        priority = $priority, assignee_type = $assigneeType,
                        assignee_id = $assigneeId, due_at = $due,
                        completion_criteria_json = $criteria,
                        blocked_reason_code = $blockedReason,
                        cancellation_reason_code = $cancellationReason,
                        version = $version, created_at = $created, updated_at = $updated,
                        completed_at = $completed, cancelled_at = $cancelled
                    WHERE organization_id = $organization AND work_item_id = $id;
                    """;
                Add(update, "$operation", previous.OperationId);
                Add(update, "$queue", previous.QueueId);
                Add(update, "$kind", previous.Kind);
                Add(update, "$title", previous.Title);
                Add(update, "$description", previous.Description);
                Add(update, "$status", previous.Status);
                Add(update, "$priority", previous.Priority);
                Add(update, "$assigneeType", previous.AssigneeType);
                Add(update, "$assigneeId", previous.AssigneeId);
                Add(update, "$due", previous.DueAt is null ? null : Timestamp(previous.DueAt.Value));
                Add(update, "$criteria", JsonSerializer.Serialize(previous.CompletionCriteria, OperationsJson.Options));
                Add(update, "$blockedReason", previous.BlockedReasonCode);
                Add(update, "$cancellationReason", previous.CancellationReasonCode);
                Add(update, "$version", previous.Version);
                Add(update, "$created", Timestamp(previous.CreatedAt));
                Add(update, "$updated", Timestamp(previous.UpdatedAt));
                Add(update, "$completed", previous.CompletedAt is null ? null : Timestamp(previous.CompletedAt.Value));
                Add(update, "$cancelled", previous.CancelledAt is null ? null : Timestamp(previous.CancelledAt.Value));
                Add(update, "$organization", previous.OrganizationId);
                Add(update, "$id", previous.WorkItemId);
                update.ExecuteNonQuery();
            }

            if (eventId is not null)
            {
                DeleteWorkItemEvent(connection, transaction, previous.OrganizationId, eventId);
            }

            if (timelineId is not null)
            {
                DeleteTimeline(connection, transaction, previous.OrganizationId, timelineId);
            }

            transaction.Commit();
        }
    }

    public void DeleteWorkItemForRollback(string organizationId, string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            foreach (var statement in new[]
                     {
                         """
                         DELETE FROM work_item_dependencies
                         WHERE organization_id = $organization
                           AND (work_item_id = $id OR depends_on_work_item_id = $id);
                         """,
                         """
                         DELETE FROM work_item_events
                         WHERE organization_id = $organization AND work_item_id = $id;
                         """,
                         """
                         DELETE FROM work_item_decisions
                         WHERE organization_id = $organization AND work_item_id = $id;
                         """,
                         """
                         DELETE FROM operation_timeline
                         WHERE organization_id = $organization
                           AND entity_id = $id
                           AND entity_type = 'work_item';
                         """,
                         """
                         DELETE FROM work_items
                         WHERE organization_id = $organization AND work_item_id = $id;
                         """,
                     })
            {
                using var command = connection.CreateCommand();
                command.Transaction = transaction;
                command.CommandText = statement;
                Add(command, "$organization", organizationId);
                Add(command, "$id", workItemId);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    internal static WorkItemRecord? ReadWorkItemRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {WorkItemRowColumns}
            FROM work_items
            WHERE organization_id = $organization AND work_item_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadWorkItem(reader) : null;
    }

    private static WorkItemRecord ReadWorkItem(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)),
            ReadCriteria(reader.GetString(12)),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.GetInt32(15),
            ParseTimestamp(reader.GetString(16)),
            ParseTimestamp(reader.GetString(17)),
            reader.IsDBNull(18) ? null : ParseTimestamp(reader.GetString(18)),
            reader.IsDBNull(19) ? null : ParseTimestamp(reader.GetString(19)));

    private static IReadOnlyList<string> ReadCriteria(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<string[]>(json, OperationsJson.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    internal static string InsertWorkItemEvent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        string? operationId,
        string eventType,
        OperationsActor actor,
        string summaryCode,
        object metadata,
        DateTimeOffset now)
    {
        var eventId = OperationsIds.NewWorkItemEvent();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO work_item_events (
                event_id, organization_id, work_item_id, operation_id,
                event_type, actor_type, actor_id, summary_code,
                metadata_json, occurred_at)
            VALUES (
                $event, $organization, $workItem, $operation,
                $eventType, $actorType, $actorId, $summary,
                $metadata, $occurred);
            """;
        Add(command, "$event", eventId);
        Add(command, "$organization", organizationId);
        Add(command, "$workItem", workItemId);
        Add(command, "$operation", operationId);
        Add(command, "$eventType", eventType);
        Add(command, "$actorType", actor.Type);
        Add(command, "$actorId", actor.Id);
        Add(command, "$summary", summaryCode);
        Add(command, "$metadata", JsonSerializer.Serialize(metadata, OperationsJson.Options));
        Add(command, "$occurred", Timestamp(now));
        command.ExecuteNonQuery();
        return eventId;
    }

    internal static string InsertWorkItemTimeline(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        string? operationId,
        string eventType,
        OperationsActor actor,
        object metadata,
        DateTimeOffset now,
        object? businessPayload = null,
        bool writeBusinessEvent = true) =>
        InsertTimeline(
            connection,
            transaction,
            organizationId,
            operationId,
            "work_item",
            workItemId,
            eventType,
            actor,
            eventType,
            metadata,
            now,
            businessPayload: businessPayload,
            writeBusinessEvent: writeBusinessEvent);

    internal static void DeleteWorkItemEvent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string eventId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM work_item_events
            WHERE organization_id = $organization AND event_id = $event;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$event", eventId);
        command.ExecuteNonQuery();
    }

    private static Dictionary<string, object?> AssignAuditMetadata(
        WorkItemRecord current,
        string assigneeType,
        string assigneeId,
        string priorState,
        string newState)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["workItemId"] = current.WorkItemId,
            ["assigneeType"] = assigneeType,
            ["assigneeId"] = assigneeId,
            ["priorState"] = priorState,
            ["newState"] = newState,
        };
        if (current.OperationId is not null)
        {
            metadata["operationId"] = current.OperationId;
        }

        return metadata;
    }

    private static Dictionary<string, object?> CompleteAuditMetadata(WorkItemRecord current)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["workItemId"] = current.WorkItemId,
            ["criteriaKinds"] = current.CompletionCriteria,
            ["state"] = WorkItemStates.Done,
        };
        if (current.OperationId is not null)
        {
            metadata["operationId"] = current.OperationId;
        }

        return metadata;
    }

    private (WorkItemRecord Record, string TimelineId, string EventId) UpdateWorkItemState(
        SqliteConnection connection,
        SqliteTransaction transaction,
        WorkItemRecord current,
        string targetStatus,
        string? blockedReasonCode,
        string? cancellationReasonCode,
        OperationsActor actor,
        string eventType,
        Dictionary<string, object?> metadata,
        DateTimeOffset now,
        object? businessPayload = null)
    {
        var nextVersion = current.Version + 1;
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE work_items
                SET status = $status,
                    assignee_type = CASE WHEN $status = 'open' THEN NULL ELSE assignee_type END,
                    assignee_id = CASE WHEN $status = 'open' THEN NULL ELSE assignee_id END,
                    blocked_reason_code = $blockedReason,
                    cancellation_reason_code = $cancellationReason,
                    version = $version,
                    updated_at = $updated,
                    completed_at = CASE WHEN $status = 'done' THEN $updated ELSE completed_at END,
                    cancelled_at = CASE WHEN $status = 'cancelled' THEN $updated ELSE cancelled_at END
                WHERE organization_id = $organization AND work_item_id = $id
                  AND version = $currentVersion;
                """;
            Add(update, "$status", targetStatus);
            Add(update, "$blockedReason", blockedReasonCode);
            Add(update, "$cancellationReason", cancellationReasonCode);
            Add(update, "$version", nextVersion);
            Add(update, "$updated", Timestamp(now));
            Add(update, "$organization", current.OrganizationId);
            Add(update, "$id", current.WorkItemId);
            Add(update, "$currentVersion", current.Version);
            if (update.ExecuteNonQuery() != 1)
            {
                throw new OperationsPreconditionFailedException(
                    "The work item changed since it was read. Reload and try again.");
            }
        }

        var updated = ReadWorkItemRow(
            connection,
            transaction,
            current.OrganizationId,
            current.WorkItemId)!;
        var eventId = InsertWorkItemEvent(
            connection,
            transaction,
            current.OrganizationId,
            current.WorkItemId,
            current.OperationId,
            eventType,
            actor,
            eventType,
            metadata,
            now);
        var timelineId = InsertWorkItemTimeline(
            connection,
            transaction,
            current.OrganizationId,
            current.WorkItemId,
            current.OperationId,
            eventType,
            actor,
            metadata,
            now,
            businessPayload);
        return (updated, timelineId, eventId);
    }

    private WorkItemAssignmentResult UpdateWorkItemAssignment(
        SqliteConnection connection,
        SqliteTransaction transaction,
        WorkItemRecord current,
        string assigneeType,
        string assigneeId,
        string targetStatus,
        OperationsActor actor,
        string eventType,
        Dictionary<string, object?> metadata,
        DateTimeOffset now)
    {
        var nextVersion = current.Version + 1;
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE work_items
                SET assignee_type = $assigneeType, assignee_id = $assigneeId,
                    status = $status, version = $version, updated_at = $updated
                WHERE organization_id = $organization AND work_item_id = $id
                  AND version = $currentVersion;
                """;
            Add(update, "$assigneeType", assigneeType);
            Add(update, "$assigneeId", assigneeId);
            Add(update, "$status", targetStatus);
            Add(update, "$version", nextVersion);
            Add(update, "$updated", Timestamp(now));
            Add(update, "$organization", current.OrganizationId);
            Add(update, "$id", current.WorkItemId);
            Add(update, "$currentVersion", current.Version);
            if (update.ExecuteNonQuery() != 1)
            {
                throw new OperationsPreconditionFailedException(
                    "The work item changed since it was read. Reload and try again.");
            }
        }

        var updated = ReadWorkItemRow(
            connection,
            transaction,
            current.OrganizationId,
            current.WorkItemId)!;
        var eventId = InsertWorkItemEvent(
            connection,
            transaction,
            current.OrganizationId,
            current.WorkItemId,
            current.OperationId,
            eventType,
            actor,
            eventType,
            metadata,
            now);
        var timelineMetadata = new Dictionary<string, object?>
        {
            ["assigneeType"] = assigneeType,
            ["assigneeId"] = assigneeId,
            ["status"] = targetStatus,
        };
        if (current.AssigneeType is not null)
        {
            timelineMetadata["priorAssigneeType"] = current.AssigneeType;
            timelineMetadata["priorAssigneeId"] = current.AssigneeId;
        }

        var timelineId = InsertWorkItemTimeline(
            connection,
            transaction,
            current.OrganizationId,
            current.WorkItemId,
            current.OperationId,
            eventType,
            actor,
            timelineMetadata,
            now);
        return new WorkItemAssignmentResult(current, updated, timelineId, eventId, true);
    }

    private (WorkItemRecord Record, string TimelineId, string EventId) BumpWorkItemForDependencyChange(
        SqliteConnection connection,
        SqliteTransaction transaction,
        WorkItemRecord current,
        OperationsActor actor,
        DateTimeOffset now,
        string eventType,
        Dictionary<string, object?> metadata)
    {
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE work_items
                SET version = $version, updated_at = $updated
                WHERE organization_id = $organization AND work_item_id = $id
                  AND version = $currentVersion;
                """;
            Add(update, "$version", current.Version + 1);
            Add(update, "$updated", Timestamp(now));
            Add(update, "$organization", current.OrganizationId);
            Add(update, "$id", current.WorkItemId);
            Add(update, "$currentVersion", current.Version);
            if (update.ExecuteNonQuery() != 1)
            {
                throw new OperationsPreconditionFailedException(
                    "The work item changed since it was read. Reload and try again.");
            }
        }

        var updated = ReadWorkItemRow(
            connection,
            transaction,
            current.OrganizationId,
            current.WorkItemId)!;
        var eventId = InsertWorkItemEvent(
            connection,
            transaction,
            current.OrganizationId,
            current.WorkItemId,
            current.OperationId,
            eventType,
            actor,
            eventType,
            metadata,
            now);
        var timelineId = InsertWorkItemTimeline(
            connection,
            transaction,
            current.OrganizationId,
            current.WorkItemId,
            current.OperationId,
            eventType,
            actor,
            metadata,
            now);
        return (updated, timelineId, eventId);
    }

    private static void EnsureQueueAvailable(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string queueId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT status FROM queues
            WHERE organization_id = $organization AND queue_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", queueId);
        var status = command.ExecuteScalar() as string;
        if (status is null)
        {
            throw new OperationsValidationException(
                "queueId was not found in the organization.");
        }

        if (!string.Equals(status, DirectoryStates.Active, StringComparison.Ordinal))
        {
            throw new OperationsConflictException("The queue is disabled.");
        }
    }

    private static void EnsureAssigneeTarget(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string assigneeType,
        string assigneeId)
    {
        if (assigneeType == WorkItemAssigneeTypes.Person)
        {
            return;
        }

        var table = assigneeType == WorkItemAssigneeTypes.Team ? "teams" : "queues";
        var idColumn = assigneeType == WorkItemAssigneeTypes.Team ? "team_id" : "queue_id";
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT status FROM {table}
            WHERE organization_id = $organization AND {idColumn} = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", assigneeId);
        var status = command.ExecuteScalar() as string;
        if (status is null)
        {
            throw new OperationsValidationException(
                $"assigneeId '{assigneeId}' was not found in the organization.");
        }

        if (!string.Equals(status, DirectoryStates.Active, StringComparison.Ordinal))
        {
            throw new OperationsConflictException(
                $"The {assigneeType} assignee is disabled.");
        }
    }

    private static bool OperationExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string operationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM operations
            WHERE organization_id = $organization AND operation_id = $id
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", operationId);
        return command.ExecuteScalar() is not null;
    }

    private static bool WorkItemExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM work_items
            WHERE organization_id = $organization AND work_item_id = $id
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        return command.ExecuteScalar() is not null;
    }

    private static void EnsureDependenciesExist(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        IReadOnlyList<string> dependencyIds,
        string workItemId)
    {
        foreach (var dependencyId in dependencyIds)
        {
            if (string.Equals(dependencyId, workItemId, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    "A work item cannot depend on itself.");
            }

            if (!WorkItemExists(connection, transaction, organizationId, dependencyId))
            {
                throw new OperationsValidationException(
                    $"Dependency '{dependencyId}' was not found in the organization.");
            }
        }
    }

    private static void ValidateDependencySet(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        IReadOnlyList<string> dependencyIds)
    {
        EnsureDependenciesExist(
            connection,
            transaction,
            organizationId,
            dependencyIds,
            workItemId);
        foreach (var dependencyId in dependencyIds)
        {
            EnsureNoDependencyCycle(
                connection,
                transaction,
                organizationId,
                workItemId,
                dependencyId);
        }
    }

    private static void EnsureNoDependencyCycle(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        string dependencyId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            WITH RECURSIVE dependencies(id) AS (
                SELECT depends_on_work_item_id
                FROM work_item_dependencies
                WHERE organization_id = $organization AND work_item_id = $start
                UNION
                SELECT d.depends_on_work_item_id
                FROM work_item_dependencies d
                JOIN dependencies current ON d.work_item_id = current.id
                WHERE d.organization_id = $organization
            )
            SELECT 1 FROM dependencies WHERE id = $target LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$start", dependencyId);
        Add(command, "$target", workItemId);
        if (command.ExecuteScalar() is not null)
        {
            throw new OperationsConflictException(
                "The dependency would create a cycle between work items.");
        }
    }

    private static void EnsureDependenciesSatisfied(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        string message)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT d.depends_on_work_item_id, w.status
            FROM work_item_dependencies d
            LEFT JOIN work_items w
              ON w.organization_id = d.organization_id
             AND w.work_item_id = d.depends_on_work_item_id
            WHERE d.organization_id = $organization AND d.work_item_id = $id
              AND (w.status IS NULL OR w.status <> 'done')
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        if (command.ExecuteScalar() is not null)
        {
            throw new OperationsConflictException(message);
        }
    }
}
