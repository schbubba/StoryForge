using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record RuleRunActionRequest(
    int Index,
    string Kind,
    JsonElement Target,
    JsonElement Fields,
    JsonElement Inputs);

public sealed record RuleRunActionBatchResult(
    bool Succeeded,
    string? FailureCode,
    string? FailedActionKind,
    string? FailedOperationId,
    IReadOnlyList<RuleRunActionOutcomeRecord> Outcomes);

public sealed partial class OperationsStore
{
    public RuleRunActionBatchResult? ApplyRuleRunActions(
        string organizationId,
        string ruleRunId,
        string leaseToken,
        string automationIdentityId,
        string ruleId,
        int ruleVersion,
        IReadOnlyList<RuleRunActionRequest> actions,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        RequireIdentifier(leaseToken, "leaseToken");
        RequireIdentifier(automationIdentityId, "automationIdentityId");
        RequireIdentifier(ruleId, "ruleId");
        ArgumentNullException.ThrowIfNull(actions);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadRuleRunForOrganization(
                connection, transaction, organizationId, ruleRunId, includeActions: false);
            if (current is null
                || current.Status != RuleRunStatuses.Running
                || !string.Equals(current.LeaseToken, leaseToken, StringComparison.Ordinal)
                || current.LeaseExpiresAt is null
                || current.LeaseExpiresAt <= now)
            {
                return null;
            }

            var outcomes = new List<RuleRunActionOutcomeRecord>();
            foreach (var action in actions)
            {
                try
                {
                    outcomes.Add(ApplyRuleActionInTransaction(
                        connection,
                        transaction,
                        organizationId,
                        ruleRunId,
                        ruleId,
                        automationIdentityId,
                        action,
                        now));
                }
                catch (OperationCanceledException)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    var isConflict = exception is OperationsConflictException
                        or OperationsPreconditionFailedException;
                    var code = exception switch
                    {
                        OperationsValidationException validation => validation.Code,
                        OperationsConflictException conflict => conflict.Code,
                        OperationsPreconditionFailedException => "precondition.failed",
                        _ => "action.failed",
                    };
                    var failed = new RuleRunActionOutcomeRecord(
                        action.Index,
                        action.Kind,
                        "failed",
                        ResultCode: code);
                    return new RuleRunActionBatchResult(
                        false,
                        isConflict ? "action.conflict" : "action.failed",
                        action.Kind,
                        ResultString(action.Target, "operationId"),
                        outcomes.Append(failed).ToArray());
                }
            }

            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM rule_run_actions
                    WHERE organization_id = $organization AND rule_run_id = $run;
                    """;
                Add(delete, "$organization", organizationId);
                Add(delete, "$run", ruleRunId);
                delete.ExecuteNonQuery();
            }

            var summaries = new List<Dictionary<string, object?>>();
            foreach (var outcome in outcomes)
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO rule_run_actions (
                        rule_run_action_id, organization_id, rule_run_id,
                        action_index, action_kind, status, target_type, target_id,
                        result_code, result_json, created_at, updated_at)
                    VALUES (
                        $action, $organization, $run,
                        $index, $kind, $status, $targetType, $targetId,
                        $resultCode, $resultJson, $created, $updated);
                    """;
                Add(insert, "$action", OperationsIds.NewRuleRunAction());
                Add(insert, "$organization", organizationId);
                Add(insert, "$run", ruleRunId);
                Add(insert, "$index", outcome.Index);
                Add(insert, "$kind", outcome.ActionKind);
                Add(insert, "$status", outcome.Status);
                Add(insert, "$targetType", outcome.TargetType);
                Add(insert, "$targetId", outcome.TargetId);
                Add(insert, "$resultCode", outcome.ResultCode);
                Add(insert, "$resultJson", outcome.ResultJson);
                Add(insert, "$created", Timestamp(now));
                Add(insert, "$updated", Timestamp(now));
                insert.ExecuteNonQuery();
                summaries.Add(new Dictionary<string, object?>
                {
                    ["index"] = outcome.Index,
                    ["actionKind"] = outcome.ActionKind,
                    ["status"] = outcome.Status,
                    ["targetType"] = outcome.TargetType,
                    ["targetId"] = outcome.TargetId,
                    ["resultCode"] = outcome.ResultCode,
                });
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE rule_runs
                    SET status = 'succeeded',
                        outcome = 'actions_applied',
                        failure_code = NULL,
                        action_results_json = $results,
                        state_read_at = $read,
                        claim_owner = NULL,
                        lease_token = NULL,
                        lease_expires_at = NULL,
                        updated_at = $updated
                    WHERE organization_id = $organization
                      AND rule_run_id = $run
                      AND status = 'running'
                      AND lease_token = $token;
                    """;
                Add(update, "$results", JsonSerializer.Serialize(summaries, OperationsJson.Options));
                Add(update, "$read", Timestamp(now));
                Add(update, "$updated", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$run", ruleRunId);
                Add(update, "$token", leaseToken);
                if (update.ExecuteNonQuery() != 1)
                {
                    return null;
                }
            }

            transaction.Commit();
            return new RuleRunActionBatchResult(true, null, null, null, outcomes);
        }
    }

    private RuleRunActionOutcomeRecord ApplyRuleActionInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string org,
        string ruleRunId,
        string ruleId,
        string identityId,
        RuleRunActionRequest action,
        DateTimeOffset now)
    {
        var actor = new OperationsActor("service", identityId);
        var fields = action.Fields;
        var target = action.Target;
        var targetType = TargetTypeForAction(action.Kind);
        string? targetId = null;
        string? operationId = null;
        string? workItemId = null;
        string? projectId = null;
        string? outboxId = null;
        string? reservationSetId = null;
        var resultCode = "succeeded";

        switch (action.Kind)
        {
            case "work_item.create":
            {
                var kind = NormalizeKind(PlannedString(fields, "kind"));
                var priority = NormalizeWorkItemPriority(PlannedString(fields, "priority"));
                operationId = OptionalIdentifier(PlannedString(target, "operationId"), "operationId");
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
                workItemId = id;
                targetId = id;
                break;
            }
            case "work_item.update":
            case "work_item.set_priority":
            case "work_item.set_due":
            {
                workItemId = RequiredString(target, "workItemId");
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
                operationId = current.OperationId;
                targetId = workItemId;
                break;
            }
            case "work_item.transition":
            {
                workItemId = RequiredString(target, "workItemId");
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
                operationId = current.OperationId;
                targetId = workItemId;
                break;
            }
            case "work_item.assign":
            {
                workItemId = RequiredString(target, "workItemId");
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
                operationId = current.OperationId;
                targetId = workItemId;
                break;
            }
            case "operation.transition":
            {
                operationId = RequiredString(target, "operationId");
                var current = ReadOperationRow(connection, transaction, org, operationId)
                    ?? throw new OperationsValidationException("target.missing");
                if (OperationPriorities.IsTerminal(current.State))
                {
                    throw new OperationsConflictException("terminal");
                }

                var next = PlannedString(fields, "targetState")?.Trim() ?? string.Empty;
                if (!OperationsDefinitionValidator.IsSafeToken(next, 64))
                {
                    throw new OperationsValidationException("state is required.");
                }

                if (next is OperationStates.Closed or OperationStates.Cancelled)
                {
                    throw new OperationsConflictException("state.invalid");
                }

                var definition = GetOperationTypeVersion(
                    connection, transaction, org,
                    current.OperationTypeKey, current.OperationTypeVersion)
                    ?? throw new InvalidOperationException("The operation definition version is missing.");
                if (!definition.Schema.States.Contains(next, StringComparer.Ordinal))
                {
                    throw new OperationsValidationException("state is not declared by the operation type.");
                }

                if (!definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                    || !allowed.Contains(next, StringComparer.Ordinal))
                {
                    throw new OperationsConflictException("transition.invalid");
                }

                using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE operations
                        SET state = $state, updated_at = $updated
                        WHERE organization_id = $organization AND operation_id = $id;
                        """;
                    Add(update, "$state", next);
                    Add(update, "$updated", Timestamp(now));
                    Add(update, "$organization", org);
                    Add(update, "$id", operationId);
                    update.ExecuteNonQuery();
                }

                InsertTimeline(
                    connection, transaction, org, operationId,
                    "operation", operationId, "operation.state_changed", actor,
                    "operation.updated",
                    new Dictionary<string, object?>
                    {
                        ["priorState"] = current.State,
                        ["newState"] = next,
                    },
                    now);
                targetId = operationId;
                break;
            }
            case "record.update":
            case "record.transition":
            {
                var recordId = RequiredString(target, "recordId");
                var current = ReadRecordRow(connection, transaction, org, recordId)
                    ?? throw new OperationsValidationException("target.missing");
                var definition = GetRecordTypeVersion(
                    connection, transaction, org,
                    current.RecordTypeKey, current.RecordTypeVersion)
                    ?? throw new InvalidOperationException("The record type version is missing.");
                if (!string.Equals(
                        definition.State, OperationsDefinitionStates.Published, StringComparison.Ordinal))
                {
                    throw new OperationsConflictException("definition.disabled");
                }

                var fieldsJson = current.FieldsJson;
                var nextStateValue = current.State;
                if (action.Kind == "record.update")
                {
                    if (fields.ValueKind != JsonValueKind.Object || !fields.EnumerateObject().Any())
                    {
                        throw new OperationsValidationException("action.invalid-fields");
                    }

                    fieldsJson = OperationsPayloadValidator.Validate(
                        definition.Schema.Fields, fields, "data").Json;
                }
                else
                {
                    var next = PlannedString(fields, "targetState");
                    if (string.IsNullOrWhiteSpace(next)
                        || !definition.Schema.States.Contains(next, StringComparer.Ordinal))
                    {
                        throw new OperationsValidationException("state is not declared by the record type.");
                    }

                    if (!string.Equals(next, current.State, StringComparison.Ordinal))
                    {
                        if (!definition.Schema.Transitions.TryGetValue(current.State, out var allowed)
                            || !allowed.Contains(next, StringComparer.Ordinal))
                        {
                            throw new OperationsConflictException("transition.invalid");
                        }

                        nextStateValue = next;
                    }
                }

                using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE records
                        SET state = $state, fields_json = $fields, updated_at = $updated
                        WHERE organization_id = $organization AND record_id = $record
                          AND operation_id = $operation;
                        """;
                    Add(update, "$state", nextStateValue);
                    Add(update, "$fields", fieldsJson);
                    Add(update, "$updated", Timestamp(now));
                    Add(update, "$organization", org);
                    Add(update, "$record", recordId);
                    Add(update, "$operation", current.OperationId);
                    update.ExecuteNonQuery();
                }

                InsertTimeline(
                    connection, transaction, org, current.OperationId,
                    "record", recordId, "record.updated", actor, "record.updated",
                    new Dictionary<string, object?> { ["changedFields"] = new[] { "fields" } },
                    now);
                operationId = current.OperationId;
                targetType = "record";
                targetId = recordId;
                break;
            }
            case "commitment.create":
            {
                operationId = RequiredString(target, "operationId");
                if (ReadOperationRow(connection, transaction, org, operationId) is null)
                {
                    throw new OperationsValidationException("target.missing");
                }

                var kind = PlannedString(fields, "kind")?.Trim() ?? string.Empty;
                if (!OperationsDefinitionValidator.IsSafeToken(kind, 64))
                {
                    throw new OperationsValidationException("kind is required.");
                }

                var dueAt = PlannedTimestamp(fields, "dueAt")
                    ?? throw new OperationsValidationException("action.invalid-fields");
                var zone = RequireTimeZone(PlannedString(fields, "timeZone"));
                var party = OptionalIdentifier(
                    PlannedString(fields, "responsiblePartyId"), "responsiblePartyId");
                if (party is not null && !PartyExists(connection, transaction, org, party))
                {
                    throw new OperationsValidationException("responsiblePartyId was not found.");
                }

                var id = OperationsIds.NewCommitment();
                using (var insert = connection.CreateCommand())
                {
                    insert.Transaction = transaction;
                    insert.CommandText = """
                        INSERT INTO commitments (
                            commitment_id, organization_id, operation_id, kind, title,
                            due_at, service_window_start, service_window_end, time_zone,
                            responsible_party_id, state, created_at, updated_at,
                            fulfilled_at, cancelled_at, cancellation_reason_code)
                        VALUES (
                            $id, $organization, $operation, $kind, 'Rule commitment',
                            $due, NULL, NULL, $zone,
                            $party, 'promised', $created, $updated,
                            NULL, NULL, NULL);
                        """;
                    Add(insert, "$id", id);
                    Add(insert, "$organization", org);
                    Add(insert, "$operation", operationId);
                    Add(insert, "$kind", kind);
                    Add(insert, "$due", Timestamp(dueAt));
                    Add(insert, "$zone", zone);
                    Add(insert, "$party", party);
                    Add(insert, "$created", Timestamp(now));
                    Add(insert, "$updated", Timestamp(now));
                    insert.ExecuteNonQuery();
                }

                InsertTimeline(
                    connection, transaction, org, operationId,
                    "commitment", id, "commitment.created", actor, "commitment.created",
                    new Dictionary<string, object?>
                    {
                        ["kind"] = kind,
                        ["state"] = CommitmentStates.Promised,
                    },
                    now);
                targetType = "commitment";
                targetId = id;
                break;
            }
            case "commitment.change_due":
            case "commitment.fulfill":
            case "commitment.cancel":
            {
                var commitmentId = RequiredString(target, "commitmentId");
                string? ownerOperationId;
                using (var owner = connection.CreateCommand())
                {
                    owner.Transaction = transaction;
                    owner.CommandText = """
                        SELECT operation_id FROM commitments
                        WHERE organization_id = $organization AND commitment_id = $commitment;
                        """;
                    Add(owner, "$organization", org);
                    Add(owner, "$commitment", commitmentId);
                    ownerOperationId = owner.ExecuteScalar() as string;
                }

                var current = ownerOperationId is null
                    ? null
                    : ReadCommitmentRow(
                        connection, transaction, org, ownerOperationId, commitmentId);
                if (current is null)
                {
                    throw new OperationsValidationException("target.missing");
                }

                operationId = current.OperationId;
                targetId = commitmentId;
                if (CommitmentStates.IsTerminal(current.State))
                {
                    throw new OperationsConflictException("terminal");
                }

                switch (action.Kind)
                {
                    case "commitment.change_due":
                    {
                        var dueAt = PlannedTimestamp(fields, "dueAt");
                        var (cleanDue, _, _) = NormalizeCommitmentDue(dueAt, null, null);
                        var zone = PlannedString(fields, "timeZone") is { } requestedZone
                            ? RequireTimeZone(requestedZone) : current.TimeZone;
                        using var update = connection.CreateCommand();
                        update.Transaction = transaction;
                        update.CommandText = """
                            UPDATE commitments
                            SET due_at = $due, time_zone = $zone, updated_at = $updated
                            WHERE organization_id = $organization AND operation_id = $operation
                              AND commitment_id = $commitment;
                            """;
                        Add(update, "$due", cleanDue is null ? null : Timestamp(cleanDue.Value));
                        Add(update, "$zone", zone);
                        Add(update, "$updated", Timestamp(now));
                        Add(update, "$organization", org);
                        Add(update, "$operation", operationId);
                        Add(update, "$commitment", commitmentId);
                        update.ExecuteNonQuery();
                        InsertTimeline(
                            connection, transaction, org, operationId,
                            "commitment", commitmentId, "commitment.due_changed", actor,
                            "commitment.due_changed",
                            new Dictionary<string, object?>
                            {
                                ["changedFields"] = new[] { "dueAt" },
                            },
                            now);
                        break;
                    }
                    case "commitment.fulfill":
                    {
                        using var update = connection.CreateCommand();
                        update.Transaction = transaction;
                        update.CommandText = """
                            UPDATE commitments
                            SET state = 'fulfilled', fulfilled_at = $updated, updated_at = $updated
                            WHERE organization_id = $organization AND operation_id = $operation
                              AND commitment_id = $commitment;
                            """;
                        Add(update, "$updated", Timestamp(now));
                        Add(update, "$organization", org);
                        Add(update, "$operation", operationId);
                        Add(update, "$commitment", commitmentId);
                        update.ExecuteNonQuery();
                        InsertTimeline(
                            connection, transaction, org, operationId,
                            "commitment", commitmentId, "commitment.fulfilled", actor,
                            "commitment.fulfilled",
                            new Dictionary<string, object?>
                            {
                                ["priorState"] = current.State,
                                ["state"] = CommitmentStates.Fulfilled,
                            },
                            now);
                        break;
                    }
                    default:
                    {
                        var reason = PlannedString(fields, "reasonCode");
                        using var update = connection.CreateCommand();
                        update.Transaction = transaction;
                        update.CommandText = """
                            UPDATE commitments
                            SET state = 'cancelled', cancelled_at = $updated,
                                cancellation_reason_code = $reason, updated_at = $updated
                            WHERE organization_id = $organization AND operation_id = $operation
                              AND commitment_id = $commitment;
                            """;
                        Add(update, "$reason", reason);
                        Add(update, "$updated", Timestamp(now));
                        Add(update, "$organization", org);
                        Add(update, "$operation", operationId);
                        Add(update, "$commitment", commitmentId);
                        update.ExecuteNonQuery();
                        InsertTimeline(
                            connection, transaction, org, operationId,
                            "commitment", commitmentId, "commitment.cancelled", actor,
                            "commitment.cancelled",
                            new Dictionary<string, object?>
                            {
                                ["priorState"] = current.State,
                                ["state"] = CommitmentStates.Cancelled,
                            },
                            now);
                        break;
                    }
                }

                targetType = "commitment";
                break;
            }
            case "event.emit":
            {
                var subjectType = RequiredString(fields, "subjectType");
                var subjectId = RequiredString(fields, "subjectId");
                RequireEventReference(subjectType, "subjectType");
                RequireEventReference(subjectId, "subjectId");
                var conditionKey = RequiredString(fields, "conditionKey");
                var attentionType = RequiredString(fields, "attentionType");
                var severity = RequiredString(fields, "severity");
                RequireEventReference(conditionKey, "conditionKey");
                RequireEventReference(attentionType, "attentionType");
                if (!RuleNotificationValues.IsValidSeverity(severity))
                {
                    throw new OperationsValidationException("severity is invalid.");
                }

                var eventKey = $"notif:{conditionKey}:{subjectType}:{subjectId}";
                if (eventKey.Length > 256)
                {
                    throw new OperationsValidationException("event key is too long.");
                }

                var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["conditionKey"] = conditionKey,
                    ["attentionType"] = attentionType,
                    ["severity"] = severity,
                    ["ruleId"] = ruleId,
                    ["ruleRunId"] = ruleRunId,
                }, OperationsJson.Options);
                var notificationEventId = InsertBusinessEvent(
                    connection, transaction, org, "notification.requested",
                    subjectType, subjectId, BusinessEventSources.Internal,
                    ruleRunId, eventKey, payloadJson, now);
                if (notificationEventId is not null)
                {
                    QueueNotificationActionsInTransaction(
                        connection, transaction, org, ruleId,
                        notificationEventId, eventKey, subjectType, subjectId,
                        payloadJson, now);
                }

                targetType = subjectType;
                targetId = subjectId;
                operationId = ResultString(target, "operationId");
                break;
            }
            case "workflow.run.request":
            {
                projectId = RequiredString(target, "projectId");
                var workflowId = RequiredString(fields, "workflowId");
                var workflowVersion = RequiredString(fields, "workflowVersion");
                var inputsJson = action.Inputs.ValueKind == JsonValueKind.Object
                    ? action.Inputs.GetRawText() : "{}";
                var requestKey = $"rule:{ruleRunId}:{action.Index}";
                var existing = ReadOutboxByRequestKey(
                    connection, transaction, org, requestKey);
                if (existing is not null)
                {
                    outboxId = existing.OutboxId;
                }
                else
                {
                    outboxId = OperationsIds.NewOutboxRequest();
                    using var insert = connection.CreateCommand();
                    insert.Transaction = transaction;
                    insert.CommandText = """
                        INSERT INTO operations_outbox (
                            organization_id, outbox_id, source_type, source_id,
                            operation_id, work_item_id, project_id, workflow_id,
                            workflow_version, inputs_json, provider, model,
                            connections_json, request_key, actor_type, actor_id,
                            actor_name, actor_user_id, actor_service_identity_id,
                            actor_agent_id, actor_scopes_json, status, attempts,
                            lease_owner, lease_expires_at, next_attempt_at,
                            last_error, run_id, created_at, updated_at, dispatched_at)
                        VALUES (
                            $organization, $outbox, 'operation', $source,
                            $operation, $workItem, $project, $workflow,
                            $version, $inputs, NULL, NULL,
                            NULL, $requestKey, 'service', $actor,
                            $actorName, NULL, $actorService,
                            NULL, '["read","run"]', 'pending', 0,
                            NULL, NULL, $now,
                            NULL, NULL, $now, $now, NULL);
                        """;
                    Add(insert, "$organization", org);
                    Add(insert, "$outbox", outboxId);
                    Add(insert, "$source", ruleRunId);
                    Add(insert, "$operation", OptionalIdentifier(
                        PlannedString(target, "operationId"), "operationId"));
                    Add(insert, "$workItem", OptionalIdentifier(
                        PlannedString(target, "workItemId"), "workItemId"));
                    Add(insert, "$project", projectId);
                    Add(insert, "$workflow", workflowId);
                    Add(insert, "$version", workflowVersion);
                    Add(insert, "$inputs", inputsJson);
                    Add(insert, "$requestKey", requestKey);
                    Add(insert, "$actor", identityId);
                    Add(insert, "$actorName", identityId);
                    Add(insert, "$actorService", identityId);
                    Add(insert, "$now", Timestamp(now));
                    insert.ExecuteNonQuery();
                }

                targetType = "outbox";
                targetId = outboxId;
                break;
            }
            case "reservation.request":
            {
                var resourceId = RequiredString(target, "resourceId");
                var startAt = PlannedTimestamp(fields, "startAt")
                    ?? throw new OperationsValidationException("action.invalid-fields");
                var endAt = PlannedTimestamp(fields, "endAt")
                    ?? throw new OperationsValidationException("action.invalid-fields");
                var quantity = PlannedInteger(fields, "quantity", 1, 1, 100000);
                var holdMinutes = PlannedInteger(fields, "holdMinutes", 15, 1, 10080);
                var operation = OptionalIdentifier(
                    PlannedString(target, "operationId"), "operationId");
                var commitment = OptionalIdentifier(
                    PlannedString(target, "commitmentId"), "commitmentId");
                var workItem = OptionalIdentifier(
                    PlannedString(target, "workItemId"), "workItemId");
                var held = HoldReservationSetInTransaction(
                    connection,
                    transaction,
                    org,
                    new ReservationSetCreateInput(
                        [new ReservationItemInput(resourceId, startAt, endAt, quantity)],
                        operation,
                        commitment,
                        workItem,
                        holdMinutes),
                    actor,
                    now);
                reservationSetId = held.ReservationSetId;
                operationId = held.OperationId;
                workItemId = workItem;
                targetType = "reservation";
                targetId = held.ReservationSetId;
                break;
            }
            default:
                throw new OperationsValidationException("action.unknown");
        }

        var resultJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["targetType"] = targetType,
            ["targetId"] = targetId,
            ["operationId"] = operationId,
            ["workItemId"] = workItemId,
            ["projectId"] = projectId,
            ["outboxId"] = outboxId,
            ["reservationSetId"] = reservationSetId,
        }, OperationsJson.Options);
        return new RuleRunActionOutcomeRecord(
            action.Index,
            action.Kind,
            "succeeded",
            targetType,
            targetId,
            resultCode,
            resultJson);
    }

    private static string TargetTypeForAction(string kind) => kind switch
    {
        "work_item.create" or "work_item.update" or "work_item.transition"
            or "work_item.assign" or "work_item.set_priority"
            or "work_item.set_due" => "work_item",
        "operation.transition" => "operation",
        "record.update" or "record.transition" => "record",
        "commitment.create" or "commitment.change_due"
            or "commitment.fulfill" or "commitment.cancel" => "commitment",
        "workflow.run.request" => "outbox",
        "event.emit" => "event",
        "reservation.request" => "reservation",
        _ => "rule",
    };

    private static string RequiredString(JsonElement obj, string key)
    {
        if (obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString()))
        {
            return value.GetString()!;
        }

        throw new OperationsValidationException("action.invalid-fields");
    }

    private static string? PlannedString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()!.Trim()
                : null;

    private static string? ResultString(JsonElement obj, string key) =>
        PlannedString(obj, key);

    private static int PlannedInteger(
        JsonElement obj,
        string key,
        int defaultValue,
        int minimum,
        int maximum)
    {
        if (obj.ValueKind != JsonValueKind.Object
            || !obj.TryGetProperty(key, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return defaultValue;
        }

        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var number)
            || number < minimum
            || number > maximum)
        {
            throw new OperationsValidationException("action.invalid-fields");
        }

        return number;
    }

    private static DateTimeOffset? PlannedTimestamp(JsonElement obj, string key)
    {
        var value = PlannedString(obj, key);
        if (value is null)
        {
            return null;
        }

        return DateTimeOffset.TryParse(
            value,
            System.Globalization.CultureInfo.InvariantCulture,
            System.Globalization.DateTimeStyles.AssumeUniversal
                | System.Globalization.DateTimeStyles.AdjustToUniversal,
            out var parsed)
            ? parsed
            : throw new OperationsValidationException("action.invalid-fields");
    }
}
