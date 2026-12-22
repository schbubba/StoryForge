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

    public WorkItemChangeResult? TransitionWorkItem(
        string organizationId,
        string workItemId,
        string? targetStatus,
        string? blockedReasonCode,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var target = NormalizeRequiredWorkItemStatus(targetStatus, "status");
        if (target is WorkItemStates.Done or WorkItemStates.Cancelled)
        {
            throw new OperationsValidationException(
                "Use complete or cancel to end a work item.");
        }

        var reasonCode = OptionalIdentifier(blockedReasonCode, "blockedReasonCode");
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot transition.");
            }

            if (!WorkItemStates.CanTransition(current.Status, target))
            {
                throw new OperationsConflictException(
                    $"Work item status '{current.Status}' cannot transition to '{target}'.");
            }

            if (target == WorkItemStates.Blocked
                && reasonCode is null
                && currentDependencies(connection, transaction, organizationId, workItemId).Count == 0)
            {
                throw new OperationsValidationException(
                    "blockedReasonCode or a dependency is required to block a work item.");
            }

            if (current.Status == WorkItemStates.Blocked
                || target == WorkItemStates.Done)
            {
                EnsureDependenciesSatisfied(
                    connection,
                    transaction,
                    organizationId,
                    workItemId,
                    "Work item dependencies are not complete.");
            }

            if (target == WorkItemStates.Assigned && current.AssigneeType is null)
            {
                throw new OperationsValidationException(
                    "Assign an assignee before moving a work item to assigned.");
            }

            var updated = UpdateWorkItemState(
                connection,
                transaction,
                current,
                target,
                target == WorkItemStates.Blocked ? reasonCode : null,
                null,
                actor,
                "work_item.status_changed",
                new Dictionary<string, object?>
                {
                    ["priorStatus"] = current.Status,
                    ["status"] = target,
                },
                now);
            transaction.Commit();
            return new WorkItemChangeResult(
                current,
                updated.Record,
                ["status"],
                current.Status,
                target,
                updated.TimelineId,
                updated.EventId,
                true);
        }
    }

    public WorkItemAssignmentResult? AssignWorkItem(
        string organizationId,
        string workItemId,
        string? assigneeType,
        string? assigneeId,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var type = NormalizeAssigneeType(assigneeType);
        var id = RequireAssigneeId(assigneeId);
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot be assigned.");
            }

            if (current.AssigneeType is not null)
            {
                throw new OperationsConflictException(
                    "The work item is already assigned. Use reassign.");
            }

            if (current.Status is not (WorkItemStates.Open or WorkItemStates.Assigned))
            {
                throw new OperationsConflictException(
                    $"Work item status '{current.Status}' cannot be assigned.");
            }

            EnsureAssigneeTarget(connection, transaction, organizationId, type, id);
            var updated = UpdateWorkItemAssignment(
                connection,
                transaction,
                current,
                type,
                id,
                WorkItemStates.Assigned,
                actor,
                "work_item.assigned",
                AssignAuditMetadata(current, type, id, current.Status, WorkItemStates.Assigned),
                now);
            transaction.Commit();
            return new WorkItemAssignmentResult(
                current,
                updated.Current,
                updated.TimelineId,
                updated.EventId,
                true);
        }
    }

    public WorkItemAssignmentResult? ReassignWorkItem(
        string organizationId,
        string workItemId,
        string? assigneeType,
        string? assigneeId,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var type = NormalizeAssigneeType(assigneeType);
        var id = RequireAssigneeId(assigneeId);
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot be reassigned.");
            }

            if (current.AssigneeType is null && current.Status == WorkItemStates.Open)
            {
                throw new OperationsValidationException(
                    "The work item is not assigned. Use assign.");
            }

            EnsureAssigneeTarget(connection, transaction, organizationId, type, id);
            var metadata = new Dictionary<string, object?>
            {
                ["workItemId"] = workItemId,
                ["assigneeType"] = type,
                ["assigneeId"] = id,
                ["state"] = current.Status,
            };
            if (current.OperationId is not null)
            {
                metadata["operationId"] = current.OperationId;
            }

            if (current.AssigneeType is not null)
            {
                metadata["priorAssigneeType"] = current.AssigneeType;
            }

            if (current.AssigneeId is not null)
            {
                metadata["priorAssigneeId"] = current.AssigneeId;
            }

            var updated = UpdateWorkItemAssignment(
                connection,
                transaction,
                current,
                type,
                id,
                current.Status,
                actor,
                "work_item.reassigned",
                metadata,
                now);
            transaction.Commit();
            return new WorkItemAssignmentResult(
                current,
                updated.Current,
                updated.TimelineId,
                updated.EventId,
                false);
        }
    }

    public WorkItemChangeResult? CompleteWorkItem(
        string organizationId,
        string workItemId,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot be completed.");
            }

            if (current.Status != WorkItemStates.InProgress)
            {
                throw new OperationsConflictException(
                    "Only an in-progress work item can be completed.");
            }

            EnsureDependenciesSatisfied(
                connection,
                transaction,
                organizationId,
                workItemId,
                "Work item dependencies are not complete.");
            EnsureCompletionCriteriaSatisfied(
                connection,
                transaction,
                organizationId,
                workItemId,
                current.CompletionCriteria);
            var metadata = CompleteTimelineMetadata(
                connection,
                transaction,
                organizationId,
                current);
            var updated = UpdateWorkItemState(
                connection,
                transaction,
                current,
                WorkItemStates.Done,
                null,
                null,
                actor,
                "work_item.completed",
                metadata,
                now,
                businessPayload: BuildCompletionEventPayload(metadata));
            transaction.Commit();
            return new WorkItemChangeResult(
                current,
                updated.Record,
                ["status"],
                current.Status,
                WorkItemStates.Done,
                updated.TimelineId,
                updated.EventId,
                true);
        }
    }

    public WorkItemChangeResult? CancelWorkItem(
        string organizationId,
        string workItemId,
        string? reasonCode,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var cleanReason = RequireSafeToken(reasonCode, "reasonCode", 64);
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException("A terminal work item cannot be cancelled.");
            }

            var metadata = new Dictionary<string, object?>
            {
                ["workItemId"] = workItemId,
                ["priorState"] = current.Status,
                ["state"] = WorkItemStates.Cancelled,
                ["reasonCode"] = cleanReason,
            };
            if (current.OperationId is not null)
            {
                metadata["operationId"] = current.OperationId;
            }

            var updated = UpdateWorkItemState(
                connection,
                transaction,
                current,
                WorkItemStates.Cancelled,
                null,
                cleanReason,
                actor,
                "work_item.cancelled",
                metadata,
                now);
            transaction.Commit();
            return new WorkItemChangeResult(
                current,
                updated.Record,
                ["status"],
                current.Status,
                WorkItemStates.Cancelled,
                updated.TimelineId,
                updated.EventId,
                true);
        }
    }

    public WorkItemChangeResult? AddWorkItemDependency(
        string organizationId,
        string workItemId,
        string? dependsOnWorkItemId,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var dependencyId = RequireSafeToken(dependsOnWorkItemId, "dependsOnWorkItemId", 200);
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
            if (WorkItemStates.IsTerminal(current.Status))
            {
                throw new OperationsConflictException(
                    "A terminal work item cannot change dependencies.");
            }

            if (string.Equals(workItemId, dependencyId, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    "A work item cannot depend on itself.");
            }

            if (!WorkItemExists(connection, transaction, organizationId, dependencyId))
            {
                throw new OperationsValidationException(
                    "dependsOnWorkItemId was not found in the organization.");
            }

            EnsureNoDependencyCycle(
                connection,
                transaction,
                organizationId,
                workItemId,
                dependencyId);
            var existing = currentDependencies(connection, transaction, organizationId, workItemId);
            if (existing.Contains(dependencyId, StringComparer.Ordinal))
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

            InsertDependencyRow(
                connection,
                transaction,
                organizationId,
                workItemId,
                dependencyId,
                actor.Id,
                now);
            var updated = BumpWorkItemForDependencyChange(
                connection,
                transaction,
                current,
                actor,
                now,
                "work_item.dependency_added",
                new Dictionary<string, object?>
                {
                    ["dependsOnWorkItemId"] = dependencyId,
                });
            transaction.Commit();
            return new WorkItemChangeResult(
                current,
                updated.Record,
                ["dependsOnWorkItemIds"],
                current.Status,
                current.Status,
                updated.TimelineId,
                updated.EventId,
                true);
        }
    }

    public WorkItemChangeResult? RemoveWorkItemDependency(
        string organizationId,
        string workItemId,
        string dependsOnWorkItemId,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        RequireIdentifier(dependsOnWorkItemId, "dependsOnWorkItemId");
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
            var existing = currentDependencies(connection, transaction, organizationId, workItemId);
            if (!existing.Contains(dependsOnWorkItemId, StringComparer.Ordinal))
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

            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM work_item_dependencies
                    WHERE organization_id = $organization
                      AND work_item_id = $id
                      AND depends_on_work_item_id = $dependsOn;
                    """;
                Add(delete, "$organization", organizationId);
                Add(delete, "$id", workItemId);
                Add(delete, "$dependsOn", dependsOnWorkItemId);
                delete.ExecuteNonQuery();
            }

            var updated = BumpWorkItemForDependencyChange(
                connection,
                transaction,
                current,
                actor,
                now,
                "work_item.dependency_removed",
                new Dictionary<string, object?>
                {
                    ["dependsOnWorkItemId"] = dependsOnWorkItemId,
                });
            transaction.Commit();
            return new WorkItemChangeResult(
                current,
                updated.Record,
                ["dependsOnWorkItemIds"],
                current.Status,
                current.Status,
                updated.TimelineId,
                updated.EventId,
                true);
        }
    }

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

    public WorkItemCompletionReadinessRecord? GetWorkItemCompletionReadiness(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var connection = Open();
            var current = ReadWorkItemRow(connection, null, organizationId, workItemId);
            if (current is null)
            {
                return null;
            }

            var blockers = new List<string>();
            if (WorkItemStates.IsTerminal(current.Status))
            {
                if (!string.Equals(
                        current.Status,
                        WorkItemStates.Done,
                        StringComparison.Ordinal))
                {
                    blockers.Add("A cancelled work item cannot be completed.");
                }
            }
            else
            {
                if (HasIncompleteDependencies(
                        connection,
                        null,
                        organizationId,
                        workItemId))
                {
                    blockers.Add("Work item dependencies are not complete.");
                }

                blockers.AddRange(CriteriaBlockers(
                    connection,
                    null,
                    organizationId,
                    workItemId,
                    current.OperationId,
                    current.CompletionCriteria));
            }

            return new WorkItemCompletionReadinessRecord(blockers.Count == 0, blockers);
        }
    }

    private static void EnsureCompletionCriteriaSatisfied(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        IReadOnlyList<string> criteria)
    {
        var operationId = ReadWorkItemOperationId(
            connection,
            transaction,
            organizationId,
            workItemId);
        var blockers = CriteriaBlockers(
            connection,
            transaction,
            organizationId,
            workItemId,
            operationId,
            criteria);
        if (blockers.Count > 0)
        {
            throw new OperationsConflictException(blockers[0]);
        }
    }

    private static bool HasIncompleteDependencies(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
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
        return command.ExecuteScalar() is not null;
    }

    private static List<string> CriteriaBlockers(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId,
        string? operationId,
        IReadOnlyList<string> criteria)
    {
        var blockers = new List<string>();
        if (criteria.Contains(WorkItemCompletionCriteriaKinds.DecisionRecorded, StringComparer.Ordinal))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT 1 FROM work_item_decisions
                WHERE organization_id = $organization
                  AND work_item_id = $id
                  AND status = 'recorded'
                  AND outcome = 'approved'
                LIMIT 1;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", workItemId);
            if (command.ExecuteScalar() is null)
            {
                blockers.Add(
                    "An approved recorded decision is required to complete this work item.");
            }
        }

        if (criteria.Contains(WorkItemCompletionCriteriaKinds.LinkedRunSucceeded, StringComparer.Ordinal)
            && !HasSucceededLinkedRun(
                connection,
                transaction,
                organizationId,
                workItemId,
                operationId))
        {
            blockers.Add(
                "A linked successful run is required to complete this work item.");
        }

        if (criteria.Contains(WorkItemCompletionCriteriaKinds.ArtifactEvidence, StringComparer.Ordinal)
            && !HasArtifactEvidence(
                connection,
                transaction,
                organizationId,
                workItemId,
                operationId))
        {
            blockers.Add(
                "A linked artifact reference is required to complete this work item.");
        }

        return blockers;
    }

    private static bool HasSucceededLinkedRun(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId,
        string? operationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
            FROM operation_links l
            JOIN operation_run_states s
              ON s.organization_id = l.organization_id
             AND s.run_id = l.target_id
            WHERE l.organization_id = $organization
              AND l.target_type = 'run'
              AND s.status = 'succeeded'
              AND (
                (l.source_type = 'work_item' AND l.source_id = $id)
                OR (
                  $operation IS NOT NULL
                  AND l.source_type = 'operation'
                  AND l.source_id = $operation
                )
              )
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        Add(command, "$operation", operationId);
        return command.ExecuteScalar() is not null;
    }

    private static bool HasArtifactEvidence(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId,
        string? operationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
            FROM operation_links l
            WHERE l.organization_id = $organization
              AND l.target_type = 'artifact'
              AND (
                (l.source_type = 'work_item' AND l.source_id = $id)
                OR (
                  $operation IS NOT NULL
                  AND l.source_type = 'operation'
                  AND l.source_id = $operation
                )
              )
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        Add(command, "$operation", operationId);
        return command.ExecuteScalar() is not null;
    }

    private static Dictionary<string, object?> CompleteTimelineMetadata(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        WorkItemRecord current)
    {
        var metadata = CompleteAuditMetadata(current);
        var runIds = new List<string>();
        using (var runs = connection.CreateCommand())
        {
            runs.Transaction = transaction;
            runs.CommandText = """
                SELECT DISTINCT l.target_id
                FROM operation_links l
                JOIN operation_run_states s
                  ON s.organization_id = l.organization_id
                 AND s.run_id = l.target_id
                WHERE l.organization_id = $organization
                  AND l.target_type = 'run'
                  AND s.status = 'succeeded'
                  AND (
                    (l.source_type = 'work_item' AND l.source_id = $id)
                    OR (
                      $operation IS NOT NULL
                      AND l.source_type = 'operation'
                      AND l.source_id = $operation
                    )
                  )
                ORDER BY l.target_id;
                """;
            Add(runs, "$organization", organizationId);
            Add(runs, "$id", current.WorkItemId);
            Add(runs, "$operation", current.OperationId);
            using var reader = runs.ExecuteReader();
            while (reader.Read())
            {
                runIds.Add(reader.GetString(0));
            }
        }

        if (runIds.Count > 0)
        {
            metadata["linkedRunIds"] = runIds;
        }

        var artifacts = new List<Dictionary<string, object?>>();
        using (var links = connection.CreateCommand())
        {
            links.Transaction = transaction;
            links.CommandText = """
                SELECT l.link_id, l.target_id, l.target_version, l.relation
                FROM operation_links l
                WHERE l.organization_id = $organization
                  AND l.target_type = 'artifact'
                  AND (
                    (l.source_type = 'work_item' AND l.source_id = $id)
                    OR (
                      $operation IS NOT NULL
                      AND l.source_type = 'operation'
                      AND l.source_id = $operation
                    )
                  )
                ORDER BY l.created_at, l.link_id;
                """;
            Add(links, "$organization", organizationId);
            Add(links, "$id", current.WorkItemId);
            Add(links, "$operation", current.OperationId);
            using var reader = links.ExecuteReader();
            while (reader.Read())
            {
                artifacts.Add(new Dictionary<string, object?>
                {
                    ["linkId"] = reader.GetString(0),
                    ["artifactId"] = reader.GetString(1),
                    ["version"] = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    ["relation"] = reader.GetString(3),
                });
            }
        }

        if (artifacts.Count > 0)
        {
            metadata["artifactReferences"] = artifacts;
        }

        return metadata;
    }

    /// <summary>
    /// Flattens completion metadata for the business event payload so the event
    /// stays within the safe payload limits: scalar values or scalar arrays of
    /// at most 16 items. Timeline and work item event metadata keep their full
    /// reference shape.
    /// </summary>
    private static Dictionary<string, object?> BuildCompletionEventPayload(
        Dictionary<string, object?> metadata)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in metadata)
        {
            switch (value)
            {
                case List<string> list:
                    payload[key] = list.Take(16).ToArray();
                    break;
                case List<Dictionary<string, object?>> references:
                    var artifactIds = new List<string>();
                    foreach (var reference in references.Take(16))
                    {
                        if (reference.GetValueOrDefault("artifactId") is string artifactId
                            && artifactId.Length <= BusinessEventPayloadValidator.MaxStringLength)
                        {
                            artifactIds.Add(artifactId);
                        }
                    }

                    payload[key] = artifactIds.ToArray();
                    break;
                default:
                    payload[key] = value is string[] array
                        ? array.Take(16).ToArray()
                        : value;
                    break;
            }
        }

        return payload;
    }

    private static IReadOnlyList<string> currentDependencies(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT depends_on_work_item_id
            FROM work_item_dependencies
            WHERE organization_id = $organization AND work_item_id = $id
            ORDER BY depends_on_work_item_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    private static void InsertDependencyRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        string dependsOnWorkItemId,
        string? createdByUserId,
        DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO work_item_dependencies (
                organization_id, work_item_id, depends_on_work_item_id,
                created_by_user_id, created_at)
            VALUES ($organization, $id, $dependsOn, $createdBy, $created);
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        Add(command, "$dependsOn", dependsOnWorkItemId);
        Add(command, "$createdBy", createdByUserId);
        Add(command, "$created", Timestamp(now));
        command.ExecuteNonQuery();
    }

    private static void ReplaceDependencies(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        IReadOnlyList<string> dependencyIds,
        string? createdByUserId,
        DateTimeOffset now)
    {
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM work_item_dependencies
                WHERE organization_id = $organization AND work_item_id = $id;
                """;
            Add(delete, "$organization", organizationId);
            Add(delete, "$id", workItemId);
            delete.ExecuteNonQuery();
        }

        foreach (var dependencyId in dependencyIds)
        {
            InsertDependencyRow(
                connection,
                transaction,
                organizationId,
                workItemId,
                dependencyId,
                createdByUserId,
                now);
        }
    }

    private static void EnsureExpectedWorkItem(
        WorkItemRecord current,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion)
    {
        EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
        if (expectedVersion is not null && current.Version != expectedVersion.Value)
        {
            throw new OperationsPreconditionFailedException(
                "The work item changed since it was read. Reload and try again.");
        }
    }

    private static void EnsureWorkItemMutable(WorkItemRecord current)
    {
        if (WorkItemStates.IsTerminal(current.Status))
        {
            throw new OperationsConflictException("A terminal work item cannot be updated.");
        }
    }

    private static string NormalizeKind(string? value)
    {
        var kind = string.IsNullOrWhiteSpace(value)
            ? "task"
            : value.Trim().ToLowerInvariant();
        if (!OperationsDefinitionValidator.IsSafeToken(kind, 64))
        {
            throw new OperationsValidationException("kind must be a safe identifier.");
        }

        return kind;
    }

    private static string RequireWorkItemTitle(string? value)
    {
        var title = value?.Trim() ?? string.Empty;
        if (title.Length == 0 || title.Length > 200 || title.Contains('\0'))
        {
            throw new OperationsValidationException(
                "title is required and must be at most 200 characters.");
        }

        return title;
    }

    private static string NormalizeWorkItemPriority(string? value)
    {
        var priority = string.IsNullOrWhiteSpace(value)
            ? WorkItemPriorities.Normal
            : value.Trim().ToLowerInvariant();
        if (!WorkItemPriorities.IsValid(priority))
        {
            throw new OperationsValidationException(
                "priority must be low, normal, high or urgent.");
        }

        return priority;
    }

    private static string NormalizeAssigneeType(string? value)
    {
        var type = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!WorkItemAssigneeTypes.IsValid(type))
        {
            throw new OperationsValidationException(
                "assigneeType must be person, team or queue.");
        }

        return type;
    }

    private static string RequireAssigneeId(string? value) =>
        RequireSafeToken(value, "assigneeId", 200);

    private static string NormalizeRequiredWorkItemStatus(string? value, string name)
    {
        var status = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!WorkItemStates.IsValid(status))
        {
            throw new OperationsValidationException(
                $"{name} must be open, assigned, in_progress, blocked, waiting_for_decision, done or cancelled.");
        }

        return status;
    }

    private static string? NormalizeOptionalWorkItemStatus(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : NormalizeRequiredWorkItemStatus(value, "status");

    private static IReadOnlyList<string> NormalizeCompletionCriteria(
        IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [WorkItemCompletionCriteriaKinds.ManualConfirmation];
        }

        if (values.Count > 20)
        {
            throw new OperationsValidationException(
                "completionCriteria has too many entries.");
        }

        var result = new List<string>();
        foreach (var value in values)
        {
            var clean = value?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!WorkItemCompletionCriteriaKinds.IsValid(clean))
            {
                throw new OperationsValidationException(
                    "completionCriteria supports manual_confirmation, decision_recorded, linked_run_succeeded and artifact_evidence.");
            }

            if (!result.Contains(clean, StringComparer.Ordinal))
            {
                result.Add(clean);
            }
        }

        return result.Count == 0
            ? [WorkItemCompletionCriteriaKinds.ManualConfirmation]
            : result;
    }

    private static IReadOnlyList<string> NormalizeDependencyIds(
        IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [];
        }

        if (values.Count > 200)
        {
            throw new OperationsValidationException(
                "dependsOnWorkItemIds has too many entries.");
        }

        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var clean = RequireSafeToken(value, "dependsOnWorkItemIds", 200);
            result.Add(clean);
        }

        return result.ToArray();
    }

    private static string RequireSafeToken(string? value, string name, int maxLength)
    {
        var text = value?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(text, maxLength))
        {
            throw new OperationsValidationException(
                $"{name} must be a safe identifier.");
        }

        return text;
    }
}
