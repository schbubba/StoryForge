using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record WorkItemFilter(
    string? QueueId = null,
    string? AssigneeType = null,
    string? AssigneeId = null,
    string? Status = null,
    string? OperationId = null,
    DateTimeOffset? DueBefore = null,
    DateTimeOffset? DueAfter = null,
    int Limit = 100,
    int Offset = 0);

public sealed partial class OperationsStore
{
    private const string WorkItemRowColumns = """
        work_item_id, organization_id, operation_id, queue_id, kind, title,
        description, status, priority, assignee_type, assignee_id, due_at,
        completion_criteria_json, blocked_reason_code, cancellation_reason_code,
        version, created_at, updated_at, completed_at, cancelled_at
        """;

    public IReadOnlyList<WorkItemRecord> ListWorkItems(
        string organizationId,
        WorkItemFilter? filter = null)
    {
        RequireOrganization(organizationId);
        filter ??= new WorkItemFilter();
        RequirePage(filter.Limit, filter.Offset);
        var status = NormalizeOptionalWorkItemStatus(filter.Status);
        var assigneeType = string.IsNullOrWhiteSpace(filter.AssigneeType)
            ? null
            : filter.AssigneeType.Trim().ToLowerInvariant();
        if (assigneeType is not null && !WorkItemAssigneeTypes.IsValid(assigneeType))
        {
            throw new OperationsValidationException(
                "assigneeType must be person, team or queue.");
        }

        var queueId = OptionalIdentifier(filter.QueueId, "queueId");
        var operationId = OptionalIdentifier(filter.OperationId, "operationId");
        var assigneeId = OptionalIdentifier(filter.AssigneeId, "assigneeId");
        if (assigneeId is not null && assigneeType is null)
        {
            throw new OperationsValidationException(
                "assigneeType is required when assigneeId is supplied.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {WorkItemRowColumns}
                FROM work_items
                WHERE organization_id = $organization
                  AND ($queue IS NULL OR queue_id = $queue)
                  AND ($operation IS NULL OR operation_id = $operation)
                  AND ($status IS NULL OR status = $status)
                  AND ($assigneeType IS NULL OR assignee_type = $assigneeType)
                  AND ($assigneeId IS NULL OR assignee_id = $assigneeId)
                  AND ($dueBefore IS NULL OR (due_at IS NOT NULL AND due_at < $dueBefore))
                  AND ($dueAfter IS NULL OR (due_at IS NOT NULL AND due_at >= $dueAfter))
                ORDER BY updated_at DESC, work_item_id
                LIMIT $limit OFFSET $offset;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$queue", queueId);
            Add(command, "$operation", operationId);
            Add(command, "$status", status);
            Add(command, "$assigneeType", assigneeType);
            Add(command, "$assigneeId", assigneeId);
            Add(command, "$dueBefore", filter.DueBefore is null ? null : Timestamp(filter.DueBefore.Value));
            Add(command, "$dueAfter", filter.DueAfter is null ? null : Timestamp(filter.DueAfter.Value));
            Add(command, "$limit", filter.Limit);
            Add(command, "$offset", filter.Offset);
            using var reader = command.ExecuteReader();
            var items = new List<WorkItemRecord>();
            while (reader.Read())
            {
                items.Add(ReadWorkItem(reader));
            }

            return items;
        }
    }

    public WorkItemRecord? GetWorkItem(string organizationId, string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadWorkItemRow(connection, null, organizationId, workItemId);
        }
    }

    public IReadOnlyList<WorkItemDependencyRecord> ListWorkItemDependencies(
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
                SELECT organization_id, work_item_id, depends_on_work_item_id,
                       created_by_user_id, created_at
                FROM work_item_dependencies
                WHERE organization_id = $organization AND work_item_id = $id
                ORDER BY depends_on_work_item_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", workItemId);
            using var reader = command.ExecuteReader();
            var dependencies = new List<WorkItemDependencyRecord>();
            while (reader.Read())
            {
                dependencies.Add(new WorkItemDependencyRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    ParseTimestamp(reader.GetString(4))));
            }

            return dependencies;
        }
    }

    public IReadOnlyList<WorkItemEventRecord> ListWorkItemEvents(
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
                SELECT sequence, event_id, organization_id, work_item_id,
                       operation_id, event_type, actor_type, actor_id,
                       summary_code, metadata_json, occurred_at
                FROM work_item_events
                WHERE organization_id = $organization AND work_item_id = $id
                ORDER BY sequence;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", workItemId);
            using var reader = command.ExecuteReader();
            var events = new List<WorkItemEventRecord>();
            while (reader.Read())
            {
                events.Add(new WorkItemEventRecord(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.GetString(8),
                    reader.GetString(9),
                    ParseTimestamp(reader.GetString(10))));
            }

            return events;
        }
    }

    public WorkItemChangeResult CreateWorkItem(
        string organizationId,
        WorkItemCreateInput input,
        OperationsActor actor,
        DateTimeOffset now,
        bool writeBusinessEvent = true)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireOrganization(organizationId);
        var kind = NormalizeKind(input.Kind);
        var title = RequireWorkItemTitle(input.Title);
        var description = OptionalText(input.Description, 4000, "description");
        var priority = NormalizeWorkItemPriority(input.Priority);
        var operationId = OptionalIdentifier(input.OperationId, "operationId");
        var queueId = OptionalIdentifier(input.QueueId, "queueId");
        var completionCriteria = NormalizeCompletionCriteria(input.CompletionCriteria);
        var dependencyIds = NormalizeDependencyIds(input.DependsOnWorkItemIds);
        var workItemId = OperationsIds.NewWorkItem();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (operationId is not null
                && !OperationExists(connection, transaction, organizationId, operationId))
            {
                throw new OperationsValidationException(
                    "operationId was not found in the organization.");
            }

            if (queueId is not null)
            {
                EnsureQueueAvailable(connection, transaction, organizationId, queueId);
            }

            EnsureDependenciesExist(
                connection,
                transaction,
                organizationId,
                dependencyIds,
                workItemId);
            var criteriaJson = JsonSerializer.Serialize(
                completionCriteria,
                OperationsJson.Options);
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO work_items (
                        work_item_id, organization_id, operation_id, queue_id,
                        kind, title, description, status, priority,
                        assignee_type, assignee_id, due_at,
                        completion_criteria_json, blocked_reason_code,
                        cancellation_reason_code, version, created_at,
                        updated_at, completed_at, cancelled_at)
                    VALUES (
                        $id, $organization, $operation, $queue,
                        $kind, $title, $description, 'open', $priority,
                        NULL, NULL, $due,
                        $criteria, NULL,
                        NULL, 1, $created,
                        $created, NULL, NULL);
                    """;
                Add(insert, "$id", workItemId);
                Add(insert, "$organization", organizationId);
                Add(insert, "$operation", operationId);
                Add(insert, "$queue", queueId);
                Add(insert, "$kind", kind);
                Add(insert, "$title", title);
                Add(insert, "$description", description);
                Add(insert, "$priority", priority);
                Add(insert, "$due", input.DueAt is null ? null : Timestamp(input.DueAt.Value));
                Add(insert, "$criteria", criteriaJson);
                Add(insert, "$created", Timestamp(now));
                insert.ExecuteNonQuery();
            }

            foreach (var dependencyId in dependencyIds)
            {
                InsertDependencyRow(
                    connection,
                    transaction,
                    organizationId,
                    workItemId,
                    dependencyId,
                    actor.Id,
                    now);
            }

            var current = ReadWorkItemRow(connection, transaction, organizationId, workItemId)!;
            var metadata = new Dictionary<string, object?>
            {
                ["workItemId"] = workItemId,
                ["kind"] = kind,
                ["state"] = current.Status,
            };
            if (operationId is not null)
            {
                metadata["operationId"] = operationId;
            }

            if (queueId is not null)
            {
                metadata["queueId"] = queueId;
            }

            var eventId = InsertWorkItemEvent(
                connection,
                transaction,
                organizationId,
                workItemId,
                operationId,
                "work_item.created",
                actor,
                "work_item.created",
                metadata,
                now);
            var timelineId = InsertWorkItemTimeline(
                connection,
                transaction,
                organizationId,
                workItemId,
                operationId,
                "work_item.created",
                actor,
                new Dictionary<string, object?>
                {
                    ["kind"] = kind,
                    ["state"] = current.Status,
                },
                now,
                writeBusinessEvent: writeBusinessEvent);
            transaction.Commit();
            return new WorkItemChangeResult(
                current,
                current,
                [],
                null,
                current.Status,
                timelineId,
                eventId,
                true);
        }
    }

    public WorkItemChangeResult? UpdateWorkItem(
        string organizationId,
        string workItemId,
        WorkItemUpdateInput input,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadWorkItemRow(connection, transaction, organizationId, workItemId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedWorkItem(current, expectedUpdatedAt, expectedVersion);
            EnsureWorkItemMutable(current);
            var changedFields = new List<string>();
            var kind = current.Kind;
            if (input.Kind is not null)
            {
                var value = NormalizeKind(input.Kind);
                if (!string.Equals(value, kind, StringComparison.Ordinal))
                {
                    kind = value;
                    changedFields.Add("kind");
                }
            }

            var title = current.Title;
            if (input.Title is not null)
            {
                var value = RequireWorkItemTitle(input.Title);
                if (!string.Equals(value, title, StringComparison.Ordinal))
                {
                    title = value;
                    changedFields.Add("title");
                }
            }

            var description = current.Description;
            if (input.Description is not null)
            {
                var value = OptionalText(input.Description, 4000, "description");
                if (!string.Equals(value, description, StringComparison.Ordinal))
                {
                    description = value;
                    changedFields.Add("description");
                }
            }

            var priority = current.Priority;
            if (input.Priority is not null)
            {
                var value = NormalizeWorkItemPriority(input.Priority);
                if (!string.Equals(value, priority, StringComparison.Ordinal))
                {
                    priority = value;
                    changedFields.Add("priority");
                }
            }

            var queueId = current.QueueId;
            if (input.QueueSpecified)
            {
                var value = OptionalIdentifier(input.QueueId, "queueId");
                if (value is not null)
                {
                    EnsureQueueAvailable(connection, transaction, organizationId, value);
                }

                if (!string.Equals(value, queueId, StringComparison.Ordinal))
                {
                    queueId = value;
                    changedFields.Add("queueId");
                }
            }

            var dueAt = current.DueAt;
            if (input.DueAtSpecified && input.DueAt != dueAt)
            {
                dueAt = input.DueAt;
                changedFields.Add("dueAt");
            }

            var criteria = current.CompletionCriteria;
            if (input.CompletionCriteria is not null)
            {
                var value = NormalizeCompletionCriteria(input.CompletionCriteria);
                if (!value.SequenceEqual(criteria, StringComparer.Ordinal))
                {
                    criteria = value;
                    changedFields.Add("completionCriteria");
                }
            }

            var dependencyIds = currentDependencies(
                connection,
                transaction,
                organizationId,
                workItemId);
            if (input.DependenciesSpecified)
            {
                var requested = NormalizeDependencyIds(input.DependsOnWorkItemIds);
                ValidateDependencySet(
                    connection,
                    transaction,
                    organizationId,
                    workItemId,
                    requested);
                if (!requested.SequenceEqual(dependencyIds, StringComparer.Ordinal))
                {
                    dependencyIds = requested;
                    changedFields.Add("dependsOnWorkItemIds");
                }
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new WorkItemChangeResult(
                    current,
                    current,
                    [],
                    current.Status,
                    current.Status,
                    null,
                    null,
                    false);
            }

            var nextVersion = current.Version + 1;
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE work_items
                    SET kind = $kind, title = $title, description = $description,
                        priority = $priority, queue_id = $queue, due_at = $due,
                        completion_criteria_json = $criteria, version = $version,
                        updated_at = $updated
                    WHERE organization_id = $organization AND work_item_id = $id
                      AND version = $currentVersion;
                    """;
                Add(update, "$kind", kind);
                Add(update, "$title", title);
                Add(update, "$description", description);
                Add(update, "$priority", priority);
                Add(update, "$queue", queueId);
                Add(update, "$due", dueAt is null ? null : Timestamp(dueAt.Value));
                Add(update, "$criteria", JsonSerializer.Serialize(criteria, OperationsJson.Options));
                Add(update, "$version", nextVersion);
                Add(update, "$updated", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$id", workItemId);
                Add(update, "$currentVersion", current.Version);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new OperationsPreconditionFailedException(
                        "The work item changed since it was read. Reload and try again.");
                }
            }

            if (input.DependenciesSpecified && changedFields.Contains("dependsOnWorkItemIds"))
            {
                ReplaceDependencies(
                    connection,
                    transaction,
                    organizationId,
                    workItemId,
                    dependencyIds,
                    actor.Id,
                    now);
            }

            var updated = ReadWorkItemRow(connection, transaction, organizationId, workItemId)!;
            var eventId = InsertWorkItemEvent(
                connection,
                transaction,
                organizationId,
                workItemId,
                current.OperationId,
                "work_item.updated",
                actor,
                "work_item.updated",
                new Dictionary<string, object?>
                {
                    ["changedFields"] = changedFields,
                },
                now);
            var timelineId = InsertWorkItemTimeline(
                connection,
                transaction,
                organizationId,
                workItemId,
                current.OperationId,
                "work_item.updated",
                actor,
                new Dictionary<string, object?>
                {
                    ["changedFields"] = changedFields,
                },
                now);
            transaction.Commit();
            return new WorkItemChangeResult(
                current,
                updated,
                changedFields,
                current.Status,
                updated.Status,
                timelineId,
                eventId,
                true);
        }
    }

}
