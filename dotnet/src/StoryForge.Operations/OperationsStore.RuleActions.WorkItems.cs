using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private void ApplyRuleActionWorkItems(
        RuleActionContext context,
        RuleActionState state)
    {
        var connection = context.Connection;
        var transaction = context.Transaction;
        var org = context.OrganizationId;
        var actor = context.Actor;
        var action = context.Action;
        var fields = context.Fields;
        var target = context.Target;
        var now = context.Now;

        switch (action.Kind)
        {
            case "work_item.create":
            {
                var kind = NormalizeKind(PlannedString(fields, "kind"));
                var priority = NormalizeWorkItemPriority(PlannedString(fields, "priority"));
                var operationId = OptionalIdentifier(PlannedString(target, "operationId"), "operationId");
                var queueId = OptionalIdentifier(PlannedString(target, "queueId"), "queueId");
                if (operationId is not null
                    && !OperationExists(connection, transaction, org, operationId))
                {
                    throw new OperationsValidationException("target.missing");
                }

                if (queueId is not null)
                {
                    EnsureQueueAvailable(connection, transaction, org, queueId);
                }

                var id = OperationsIds.NewWorkItem();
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
                            $kind, 'Rule-created work item', NULL, 'open', $priority,
                            NULL, NULL, $due,
                            '[]', NULL,
                            NULL, 1, $created,
                            $created, NULL, NULL);
                        """;
                    Add(insert, "$id", id);
                    Add(insert, "$organization", org);
                    Add(insert, "$operation", operationId);
                    Add(insert, "$queue", queueId);
                    Add(insert, "$kind", kind);
                    Add(insert, "$priority", priority);
                    Add(insert, "$due", PlannedTimestamp(fields, "dueAt") is { } due
                        ? Timestamp(due) : null);
                    Add(insert, "$created", Timestamp(now));
                    insert.ExecuteNonQuery();
                }

                var metadata = new Dictionary<string, object?>
                {
                    ["workItemId"] = id,
                    ["kind"] = kind,
                    ["state"] = WorkItemStates.Open,
                };
                InsertWorkItemEvent(
                    connection, transaction, org, id, operationId,
                    "work_item.created", actor, "work_item.created", metadata, now);
                InsertWorkItemTimeline(
                    connection, transaction, org, id, operationId,
                    "work_item.created", actor, metadata, now);
                state.WorkItemId = id;
                state.OperationId = operationId;
                state.TargetId = id;
                break;
            }
            case "work_item.update":
            case "work_item.set_priority":
            case "work_item.set_due":
            {
                var workItemId = RequiredString(target, "workItemId");
                var current = ReadWorkItemRow(connection, transaction, org, workItemId)
                    ?? throw new OperationsValidationException("target.missing");
                EnsureWorkItemMutable(current);
                var changed = new List<string>();
                var priority = current.Priority;
                if (action.Kind is "work_item.set_priority" or "work_item.update")
                {
                    var next = NormalizeWorkItemPriority(
                        PlannedString(fields, "priority") ?? current.Priority);
                    if (!string.Equals(next, priority, StringComparison.Ordinal))
                    {
                        priority = next;
                        changed.Add("priority");
                    }
                }

                var queueId = current.QueueId;
                if (action.Kind == "work_item.update"
                    && fields.TryGetProperty("queueId", out var queueElement))
                {
                    var next = OptionalIdentifier(
                        queueElement.ValueKind == JsonValueKind.String
                            ? queueElement.GetString() : null, "queueId");
                    if (next is not null)
                    {
                        EnsureQueueAvailable(connection, transaction, org, next);
                    }

                    if (!string.Equals(next, queueId, StringComparison.Ordinal))
                    {
                        queueId = next;
                        changed.Add("queueId");
                    }
                }

                var dueAt = current.DueAt;
                if (action.Kind == "work_item.set_due"
                    || (action.Kind == "work_item.update"
                        && fields.TryGetProperty("dueAt", out _)))
                {
                    var next = PlannedTimestamp(fields, "dueAt");
                    if (next != dueAt)
                    {
                        dueAt = next;
                        changed.Add("dueAt");
                    }
                }

                using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE work_items
                        SET priority = $priority, queue_id = $queue, due_at = $due,
                            version = version + 1, updated_at = $updated
                        WHERE organization_id = $organization AND work_item_id = $id
                          AND version = $version;
                        """;
                    Add(update, "$priority", priority);
                    Add(update, "$queue", queueId);
                    Add(update, "$due", dueAt is null ? null : Timestamp(dueAt.Value));
                    Add(update, "$updated", Timestamp(now));
                    Add(update, "$organization", org);
                    Add(update, "$id", workItemId);
                    Add(update, "$version", current.Version);
                    if (update.ExecuteNonQuery() != 1)
                    {
                        throw new OperationsPreconditionFailedException(
                            "The work item changed since it was read. Reload and try again.");
                    }
                }

                var metadata = new Dictionary<string, object?>
                {
                    ["changedFields"] = changed,
                };
                InsertWorkItemEvent(
                    connection, transaction, org, workItemId, current.OperationId,
                    "work_item.updated", actor, "work_item.updated", metadata, now);
                InsertWorkItemTimeline(
                    connection, transaction, org, workItemId, current.OperationId,
                    "work_item.updated", actor, metadata, now);
                state.WorkItemId = workItemId;
                state.OperationId = current.OperationId;
                state.TargetId = workItemId;
                break;
            }
            case "work_item.transition":
            {
                var workItemId = RequiredString(target, "workItemId");
                var current = ReadWorkItemRow(connection, transaction, org, workItemId)
                    ?? throw new OperationsValidationException("target.missing");
                var next = NormalizeRequiredWorkItemStatus(
                    PlannedString(fields, "targetStatus"), "status");
                if (next is WorkItemStates.Done or WorkItemStates.Cancelled
                    or WorkItemStates.WaitingForDecision)
                {
                    throw new OperationsValidationException("transition.target-invalid");
                }

                if (WorkItemStates.IsTerminal(current.Status))
                {
                    throw new OperationsConflictException("terminal");
                }

                if (!WorkItemStates.CanTransition(current.Status, next))
                {
                    throw new OperationsConflictException("transition.invalid");
                }

                var reasonCode = OptionalIdentifier(
                    PlannedString(fields, "blockedReasonCode"), "blockedReasonCode");
                if (next == WorkItemStates.Blocked
                    && reasonCode is null
                    && currentDependencies(connection, transaction, org, workItemId).Count == 0)
                {
                    throw new OperationsValidationException("blockedReasonCode is required.");
                }

                if (current.Status == WorkItemStates.Blocked)
                {
                    EnsureDependenciesSatisfied(
                        connection, transaction, org, workItemId,
                        "Work item dependencies are not complete.");
                }

                if (next == WorkItemStates.Assigned && current.AssigneeType is null)
                {
                    throw new OperationsValidationException("assignee is required.");
                }

                UpdateWorkItemState(
                    connection, transaction, current, next,
                    next == WorkItemStates.Blocked ? reasonCode : null, null, actor,
                    "work_item.status_changed",
                    new Dictionary<string, object?>
                    {
                        ["priorStatus"] = current.Status,
                        ["status"] = next,
                    },
                    now);
                state.WorkItemId = workItemId;
                state.OperationId = current.OperationId;
                state.TargetId = workItemId;
                break;
            }
            case "work_item.assign":
            {
                var workItemId = RequiredString(target, "workItemId");
                var current = ReadWorkItemRow(connection, transaction, org, workItemId)
                    ?? throw new OperationsValidationException("target.missing");
                if (WorkItemStates.IsTerminal(current.Status))
                {
                    throw new OperationsConflictException("terminal");
                }

                if (current.AssigneeType is not null)
                {
                    throw new OperationsConflictException("already.assigned");
                }

                if (current.Status is not (WorkItemStates.Open or WorkItemStates.Assigned))
                {
                    throw new OperationsConflictException("assign.state");
                }

                var type = NormalizeAssigneeType(PlannedString(fields, "assigneeType"));
                var id = RequireAssigneeId(PlannedString(fields, "assigneeId"));
                EnsureAssigneeTarget(connection, transaction, org, type, id);
                UpdateWorkItemAssignment(
                    connection, transaction, current, type, id, WorkItemStates.Assigned,
                    actor, "work_item.assigned",
                    AssignAuditMetadata(current, type, id, current.Status, WorkItemStates.Assigned),
                    now);
                state.WorkItemId = workItemId;
                state.OperationId = current.OperationId;
                state.TargetId = workItemId;
                break;
            }
        }
    }
}
