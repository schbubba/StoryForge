using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const string DecisionRowColumns = """
        decision_id, organization_id, work_item_id, operation_id, prompt,
        due_at, status, outcome, note, decider_user_id, created_by_user_id,
        created_at, updated_at, decided_at
        """;

    public IReadOnlyList<WorkItemDecisionRecord> ListWorkItemDecisions(
        string organizationId,
        string workItemId,
        string? status = null)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var cleanStatus = NormalizeOptionalDecisionStatus(status);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {DecisionRowColumns}
                FROM work_item_decisions
                WHERE organization_id = $organization
                  AND work_item_id = $workItem
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at, decision_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$workItem", workItemId);
            Add(command, "$status", cleanStatus);
            using var reader = command.ExecuteReader();
            var decisions = new List<WorkItemDecisionRecord>();
            while (reader.Read())
            {
                decisions.Add(ReadDecision(reader));
            }

            return decisions;
        }
    }

    public WorkItemDecisionRecord? GetWorkItemDecision(
        string organizationId,
        string workItemId,
        string decisionId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        RequireIdentifier(decisionId, "decisionId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadDecisionRow(
                connection,
                null,
                organizationId,
                workItemId,
                decisionId);
        }
    }

    public WorkItemDecisionResult? CreateWorkItemDecision(
        string organizationId,
        string workItemId,
        string? prompt,
        DateTimeOffset? dueAt,
        string? outcome,
        string? note,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        RequireHumanActor(actor);
        var cleanPrompt = RequireDecisionPrompt(prompt);
        var cleanNote = OptionalText(note, 4000, "note");
        var cleanOutcome = string.IsNullOrWhiteSpace(outcome)
            ? null
            : NormalizeDecisionOutcome(outcome);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var currentWorkItem = ReadWorkItemRow(
                connection,
                transaction,
                organizationId,
                workItemId);
            if (currentWorkItem is null)
            {
                return null;
            }

            EnsureExpectedWorkItem(currentWorkItem, expectedUpdatedAt, expectedVersion);
            if (WorkItemStates.IsTerminal(currentWorkItem.Status))
            {
                throw new OperationsConflictException(
                    "A terminal work item cannot have a decision.");
            }

            if (ReadOpenDecision(
                    connection,
                    transaction,
                    organizationId,
                    workItemId) is not null)
            {
                throw new OperationsConflictException(
                    "The work item already has an open decision.");
            }

            var targetStatus = cleanOutcome switch
            {
                null => WorkItemStates.WaitingForDecision,
                DecisionOutcomes.Rejected => WorkItemStates.Cancelled,
                DecisionOutcomes.Approved or DecisionOutcomes.ChangeRequested => ApprovedDecisionTarget(currentWorkItem),
                _ => WorkItemStates.WaitingForDecision,
            };
            if (cleanOutcome is null && currentWorkItem.Status == WorkItemStates.WaitingForDecision)
            {
                throw new OperationsConflictException(
                    "The work item is already waiting for a decision.");
            }

            if (currentWorkItem.Status != WorkItemStates.WaitingForDecision
                && !WorkItemStates.CanTransition(currentWorkItem.Status, WorkItemStates.WaitingForDecision))
            {
                throw new OperationsConflictException(
                    $"Work item status '{currentWorkItem.Status}' cannot move to a decision state.");
            }

            if (cleanOutcome is not null
                && !WorkItemStates.CanTransition(WorkItemStates.WaitingForDecision, targetStatus))
            {
                throw new OperationsConflictException(
                    $"A waiting work item cannot transition to '{targetStatus}'.");
            }

            if (targetStatus != WorkItemStates.Cancelled)
            {
                EnsureDependenciesSatisfied(
                    connection,
                    transaction,
                    organizationId,
                    workItemId,
                    "Work item dependencies are not complete.");
            }

            var decisionId = OperationsIds.NewDecision();
            var status = cleanOutcome is null ? DecisionStatuses.Open : DecisionStatuses.Recorded;
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO work_item_decisions (
                        decision_id, organization_id, work_item_id, operation_id,
                        prompt, due_at, status, outcome, note, decider_user_id,
                        created_by_user_id, created_at, updated_at, decided_at)
                    VALUES (
                        $id, $organization, $workItem, $operation,
                        $prompt, $due, $status, $outcome, $note, $decider,
                        $createdBy, $created, $created, $decidedAt);
                    """;
                Add(insert, "$id", decisionId);
                Add(insert, "$organization", organizationId);
                Add(insert, "$workItem", workItemId);
                Add(insert, "$operation", currentWorkItem.OperationId);
                Add(insert, "$prompt", cleanPrompt);
                Add(insert, "$due", dueAt is null ? null : Timestamp(dueAt.Value));
                Add(insert, "$status", status);
                Add(insert, "$outcome", cleanOutcome);
                Add(insert, "$note", cleanOutcome is null ? null : cleanNote);
                Add(insert, "$decider", cleanOutcome is null ? null : actor.Id);
                Add(insert, "$createdBy", actor.Id);
                Add(insert, "$created", Timestamp(now));
                Add(insert, "$decidedAt", cleanOutcome is null ? null : Timestamp(now));
                insert.ExecuteNonQuery();
            }

            var decision = ReadDecisionRow(
                connection,
                transaction,
                organizationId,
                workItemId,
                decisionId)!;
                        var cancellationReason = targetStatus == WorkItemStates.Cancelled
                ? "decision_rejected"
                : null;
            var metadata = new Dictionary<string, object?>
            {
                ["decisionId"] = decisionId,
                ["workItemId"] = workItemId,
                ["status"] = targetStatus,
            };
            if (currentWorkItem.OperationId is not null)
            {
                metadata["operationId"] = currentWorkItem.OperationId;
            }

            if (cleanOutcome is not null)
            {
                metadata["outcome"] = cleanOutcome;
                metadata["deciderUserId"] = actor.Id;
            }

            var eventType = cleanOutcome is null
                ? "work_item.decision_requested"
                : "decision.recorded";
            var updatedWorkItem = UpdateWorkItemForDecision(
                connection,
                transaction,
                currentWorkItem,
                targetStatus,
                cancellationReason,
                actor,
                eventType,
                metadata,
                now,
                out var timelineId,
                out var eventId);
            transaction.Commit();
            return new WorkItemDecisionResult(
                decision,
                null,
                currentWorkItem,
                updatedWorkItem,
                timelineId,
                eventId,
                true);
        }
    }

    public WorkItemDecisionResult? RecordWorkItemDecision(
        string organizationId,
        string workItemId,
        string? decisionId,
        string? outcome,
        string? note,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(actor);
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var cleanDecisionId = OptionalIdentifier(decisionId, "decisionId");
        var cleanOutcome = NormalizeDecisionOutcome(outcome);
        var cleanNote = OptionalText(note, 4000, "note");
        RequireHumanActor(actor);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var currentWorkItem = ReadWorkItemRow(
                connection,
                transaction,
                organizationId,
                workItemId);
            if (currentWorkItem is null)
            {
                return null;
            }

            EnsureExpectedWorkItem(currentWorkItem, expectedUpdatedAt, expectedVersion);
            if (WorkItemStates.IsTerminal(currentWorkItem.Status))
            {
                throw new OperationsConflictException(
                    "A terminal work item cannot record a decision.");
            }

            WorkItemDecisionRecord? previousDecision;
            if (cleanDecisionId is not null)
            {
                previousDecision = ReadDecisionRow(
                    connection,
                    transaction,
                    organizationId,
                    workItemId,
                    cleanDecisionId);
                if (previousDecision is null)
                {
                    throw new OperationsValidationException(
                        "decisionId was not found for this work item.");
                }
            }
            else
            {
                previousDecision = ReadOpenDecision(
                    connection,
                    transaction,
                    organizationId,
                    workItemId);
            }

            if (previousDecision is null)
            {
                throw new OperationsConflictException(
                    "The work item has no open decision to record.");
            }

            if (!string.Equals(
                    previousDecision.Status,
                    DecisionStatuses.Open,
                    StringComparison.Ordinal))
            {
                throw new OperationsConflictException(
                    "The decision has already been recorded and is immutable.");
            }

            using (var updateDecision = connection.CreateCommand())
            {
                updateDecision.Transaction = transaction;
                updateDecision.CommandText = """
                    UPDATE work_item_decisions
                    SET status = 'recorded', outcome = $outcome, note = $note,
                        decider_user_id = $decider, updated_at = $updated,
                        decided_at = $decidedAt
                    WHERE organization_id = $organization
                      AND decision_id = $id
                      AND status = 'open';
                    """;
                Add(updateDecision, "$outcome", cleanOutcome);
                Add(updateDecision, "$note", cleanNote);
                Add(updateDecision, "$decider", actor.Id);
                Add(updateDecision, "$updated", Timestamp(now));
                Add(updateDecision, "$decidedAt", Timestamp(now));
                Add(updateDecision, "$organization", organizationId);
                Add(updateDecision, "$id", previousDecision.DecisionId);
                if (updateDecision.ExecuteNonQuery() != 1)
                {
                    throw new OperationsConflictException(
                        "The decision was recorded concurrently. Reload and try again.");
                }
            }

            var recorded = ReadDecisionRow(
                connection,
                transaction,
                organizationId,
                workItemId,
                previousDecision.DecisionId)!;
            var targetStatus = currentWorkItem.Status == WorkItemStates.WaitingForDecision
                ? cleanOutcome == DecisionOutcomes.Rejected
                    ? WorkItemStates.Cancelled
                    : ApprovedDecisionTarget(currentWorkItem)
                : currentWorkItem.Status;
            if (currentWorkItem.Status == WorkItemStates.WaitingForDecision
                && !WorkItemStates.CanTransition(currentWorkItem.Status, targetStatus))
            {
                throw new OperationsConflictException(
                    $"Work item status '{currentWorkItem.Status}' cannot transition to '{targetStatus}'.");
            }

            if (targetStatus == WorkItemStates.InProgress)
            {
                EnsureDependenciesSatisfied(
                    connection,
                    transaction,
                    organizationId,
                    workItemId,
                    "Work item dependencies are not complete.");
            }

            var cancellationReason = targetStatus == WorkItemStates.Cancelled
                ? "decision_rejected"
                : null;
            var metadata = new Dictionary<string, object?>
            {
                ["decisionId"] = recorded.DecisionId,
                ["workItemId"] = workItemId,
                ["outcome"] = cleanOutcome,
                ["deciderUserId"] = actor.Id,
                ["status"] = targetStatus,
            };
            if (currentWorkItem.OperationId is not null)
            {
                metadata["operationId"] = currentWorkItem.OperationId;
            }

            var updatedWorkItem = UpdateWorkItemForDecision(
                connection,
                transaction,
                currentWorkItem,
                targetStatus,
                cancellationReason,
                actor,
                "decision.recorded",
                metadata,
                now,
                out var timelineId,
                out var eventId);
            transaction.Commit();
            return new WorkItemDecisionResult(
                recorded,
                previousDecision,
                currentWorkItem,
                updatedWorkItem,
                timelineId,
                eventId,
                true);
        }
    }

    public void RollbackCreatedRecordedDecision(
        string organizationId,
        string decisionId,
        WorkItemRecord previousWorkItem,
        string? timelineId,
        string? eventId)
    {
        ArgumentNullException.ThrowIfNull(previousWorkItem);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var deleteDecision = connection.CreateCommand())
            {
                deleteDecision.Transaction = transaction;
                deleteDecision.CommandText = """
                    DELETE FROM work_item_decisions
                    WHERE organization_id = $organization AND decision_id = $id;
                    """;
                Add(deleteDecision, "$organization", organizationId);
                Add(deleteDecision, "$id", decisionId);
                deleteDecision.ExecuteNonQuery();
            }

            RestoreWorkItemState(connection, transaction, previousWorkItem);
            if (eventId is not null)
            {
                DeleteWorkItemEvent(connection, transaction, organizationId, eventId);
            }

            if (timelineId is not null)
            {
                DeleteTimeline(connection, transaction, organizationId, timelineId);
            }

            transaction.Commit();
        }
    }

    public void RestoreRecordedDecision(
        WorkItemDecisionRecord previousDecision,
        WorkItemRecord previousWorkItem,
        string? timelineId,
        string? eventId)
    {
        ArgumentNullException.ThrowIfNull(previousDecision);
        ArgumentNullException.ThrowIfNull(previousWorkItem);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var deleteDecision = connection.CreateCommand())
            {
                deleteDecision.Transaction = transaction;
                deleteDecision.CommandText = """
                    DELETE FROM work_item_decisions
                    WHERE organization_id = $organization AND decision_id = $id;
                    """;
                Add(deleteDecision, "$organization", previousDecision.OrganizationId);
                Add(deleteDecision, "$id", previousDecision.DecisionId);
                deleteDecision.ExecuteNonQuery();
            }

            using (var insertDecision = connection.CreateCommand())
            {
                insertDecision.Transaction = transaction;
                insertDecision.CommandText = """
                    INSERT INTO work_item_decisions (
                        decision_id, organization_id, work_item_id, operation_id,
                        prompt, due_at, status, outcome, note, decider_user_id,
                        created_by_user_id, created_at, updated_at, decided_at)
                    VALUES (
                        $id, $organization, $workItem, $operation,
                        $prompt, $due, $status, $outcome, $note, $decider,
                        $createdBy, $created, $updated, $decidedAt);
                    """;
                Add(insertDecision, "$id", previousDecision.DecisionId);
                Add(insertDecision, "$organization", previousDecision.OrganizationId);
                Add(insertDecision, "$workItem", previousDecision.WorkItemId);
                Add(insertDecision, "$operation", previousDecision.OperationId);
                Add(insertDecision, "$prompt", previousDecision.Prompt);
                Add(insertDecision, "$due", previousDecision.DueAt is null ? null : Timestamp(previousDecision.DueAt.Value));
                Add(insertDecision, "$status", previousDecision.Status);
                Add(insertDecision, "$outcome", previousDecision.Outcome);
                Add(insertDecision, "$note", previousDecision.Note);
                Add(insertDecision, "$decider", previousDecision.DeciderUserId);
                Add(insertDecision, "$createdBy", previousDecision.CreatedByUserId);
                Add(insertDecision, "$created", Timestamp(previousDecision.CreatedAt));
                Add(insertDecision, "$updated", Timestamp(previousDecision.UpdatedAt));
                Add(insertDecision, "$decidedAt", previousDecision.DecidedAt is null ? null : Timestamp(previousDecision.DecidedAt.Value));
                insertDecision.ExecuteNonQuery();
            }

            RestoreWorkItemState(connection, transaction, previousWorkItem);

            if (eventId is not null)
            {
                DeleteWorkItemEvent(connection, transaction, previousWorkItem.OrganizationId, eventId);
            }

            if (timelineId is not null)
            {
                DeleteTimeline(connection, transaction, previousWorkItem.OrganizationId, timelineId);
            }

            transaction.Commit();
        }
    }

    private static void RestoreWorkItemState(
        SqliteConnection connection,
        SqliteTransaction transaction,
        WorkItemRecord previousWorkItem)
    {
        using var updateWorkItem = connection.CreateCommand();
        updateWorkItem.Transaction = transaction;
        updateWorkItem.CommandText = """
            UPDATE work_items
            SET status = $status, blocked_reason_code = $blockedReason,
                cancellation_reason_code = $cancellationReason,
                assignee_type = $assigneeType, assignee_id = $assigneeId,
                version = $version, updated_at = $updated,
                completed_at = $completed, cancelled_at = $cancelled
            WHERE organization_id = $organization AND work_item_id = $id;
            """;
        Add(updateWorkItem, "$status", previousWorkItem.Status);
        Add(updateWorkItem, "$blockedReason", previousWorkItem.BlockedReasonCode);
        Add(updateWorkItem, "$cancellationReason", previousWorkItem.CancellationReasonCode);
        Add(updateWorkItem, "$assigneeType", previousWorkItem.AssigneeType);
        Add(updateWorkItem, "$assigneeId", previousWorkItem.AssigneeId);
        Add(updateWorkItem, "$version", previousWorkItem.Version);
        Add(updateWorkItem, "$updated", Timestamp(previousWorkItem.UpdatedAt));
        Add(updateWorkItem, "$completed", previousWorkItem.CompletedAt is null ? null : Timestamp(previousWorkItem.CompletedAt.Value));
        Add(updateWorkItem, "$cancelled", previousWorkItem.CancelledAt is null ? null : Timestamp(previousWorkItem.CancelledAt.Value));
        Add(updateWorkItem, "$organization", previousWorkItem.OrganizationId);
        Add(updateWorkItem, "$id", previousWorkItem.WorkItemId);
        updateWorkItem.ExecuteNonQuery();
    }

    private static string ApprovedDecisionTarget(WorkItemRecord workItem) =>
        string.IsNullOrWhiteSpace(workItem.AssigneeType)
        || string.IsNullOrWhiteSpace(workItem.AssigneeId)
            ? WorkItemStates.Open
            : WorkItemStates.InProgress;

    private static WorkItemRecord UpdateWorkItemForDecision(
        SqliteConnection connection,
        SqliteTransaction transaction,
        WorkItemRecord current,
        string targetStatus,
        string? cancellationReasonCode,
        OperationsActor actor,
        string eventType,
        Dictionary<string, object?> metadata,
        DateTimeOffset now,
        out string timelineId,
        out string eventId)
    {
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE work_items
                SET status = $status,
                    blocked_reason_code = NULL,
                    cancellation_reason_code = $cancellationReason,
                    version = $version,
                    updated_at = $updated,
                    completed_at = CASE WHEN $status = 'done' THEN $updated ELSE completed_at END,
                    cancelled_at = CASE WHEN $status = 'cancelled' THEN $updated ELSE cancelled_at END
                WHERE organization_id = $organization AND work_item_id = $id
                  AND version = $currentVersion;
                """;
            Add(update, "$status", targetStatus);
            Add(update, "$cancellationReason", cancellationReasonCode);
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
        eventId = InsertWorkItemEvent(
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
        timelineId = InsertWorkItemTimeline(
            connection,
            transaction,
            current.OrganizationId,
            current.WorkItemId,
            current.OperationId,
            eventType,
            actor,
            metadata,
            now);
        return updated;
    }

    private static WorkItemDecisionRecord? ReadOpenDecision(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {DecisionRowColumns}
            FROM work_item_decisions
            WHERE organization_id = $organization
              AND work_item_id = $workItem
              AND status = 'open'
            ORDER BY created_at, decision_id
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$workItem", workItemId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadDecision(reader) : null;
    }

    private static WorkItemDecisionRecord? ReadDecisionRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId,
        string decisionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {DecisionRowColumns}
            FROM work_item_decisions
            WHERE organization_id = $organization
              AND work_item_id = $workItem
              AND decision_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$workItem", workItemId);
        Add(command, "$id", decisionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadDecision(reader) : null;
    }

    private static WorkItemDecisionRecord ReadDecision(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : ParseTimestamp(reader.GetString(5)),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            ParseTimestamp(reader.GetString(11)),
            ParseTimestamp(reader.GetString(12)),
            reader.IsDBNull(13) ? null : ParseTimestamp(reader.GetString(13)));

    private static string? NormalizeOptionalDecisionStatus(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var status = value.Trim().ToLowerInvariant();
        if (status is not (DecisionStatuses.Open or DecisionStatuses.Recorded))
        {
            throw new OperationsValidationException("status must be open or recorded.");
        }

        return status;
    }

    private static string RequireDecisionPrompt(string? value)
    {
        var prompt = value?.Trim() ?? string.Empty;
        if (prompt.Length == 0 || prompt.Length > 4000 || prompt.Contains('\0'))
        {
            throw new OperationsValidationException(
                "prompt is required and must be at most 4000 characters.");
        }

        return prompt;
    }

    private static string NormalizeDecisionOutcome(string? value)
    {
        var outcome = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!DecisionOutcomes.IsValid(outcome))
        {
            throw new OperationsValidationException(
                "outcome must be approved, rejected or change_requested.");
        }

        return outcome;
    }

    private static void RequireHumanActor(OperationsActor actor)
    {
        if (!string.Equals(actor.Type, "human", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(actor.Id))
        {
            throw new OperationsValidationException(
                "Standalone decisions require a human actor.");
        }
    }
}
