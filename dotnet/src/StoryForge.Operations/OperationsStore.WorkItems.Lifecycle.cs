using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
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
}
