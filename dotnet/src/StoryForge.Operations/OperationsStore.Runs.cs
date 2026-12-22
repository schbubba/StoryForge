using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public static class OperationsOutboxStatuses
{
    public const string Pending = "pending";
    public const string Dispatching = "dispatching";
    public const string Dispatched = "dispatched";
    public const string Failed = "failed";

    public static bool IsValid(string? value) =>
        value is Pending or Dispatching or Dispatched or Failed;
}

public sealed record OutboxRunRequestInput(
    string? ProjectId,
    string? WorkflowId,
    string? WorkflowVersion,
    string InputsJson,
    string? Provider,
    string? Model,
    string? ConnectionsJson,
    string? RequestKey,
    string ActorType,
    string? ActorId,
    string ActorName,
    string? ActorUserId,
    string? ActorServiceIdentityId,
    string? ActorAgentId,
    IReadOnlyList<string>? ActorScopes);

public sealed record OutboxRunRequestRecord(
    string OrganizationId,
    string OutboxId,
    string SourceType,
    string SourceId,
    string? OperationId,
    string? WorkItemId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string InputsJson,
    string? Provider,
    string? Model,
    string? ConnectionsJson,
    string RequestKey,
    string ActorType,
    string? ActorId,
    string ActorName,
    string? ActorUserId,
    string? ActorServiceIdentityId,
    string? ActorAgentId,
    string ActorScopesJson,
    string Status,
    int Attempts,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset NextAttemptAt,
    string? LastError,
    string? RunId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DispatchedAt);

public sealed record OutboxRunRequestCreateResult(
    OutboxRunRequestRecord Request,
    bool Created,
    string? WorkItemEventId,
    string? TimelineId);

public sealed record OutboxDispatchCompletion(
    OutboxRunRequestRecord Request,
    IReadOnlyList<OperationLinkRecord> Links);

public sealed record OutboxDispatchFailure(
    OutboxRunRequestRecord Request,
    bool Final);

public sealed record ObservedRunStateRecord(
    string OrganizationId,
    string RunId,
    string? ProjectId,
    string? Status,
    string? WaitingStepId,
    long LastSequence,
    DateTimeOffset ObservedAt);

public sealed record RunObservationResult(
    bool Created,
    ObservedRunStateRecord? State);

public sealed record LinkedRunStateRecord(
    string LinkId,
    string? OperationId,
    string SourceType,
    string SourceId,
    string RunId,
    string Relation,
    string? ProjectId,
    string? Status,
    string? WaitingStepId,
    long LastSequence,
    DateTimeOffset? ObservedAt);

public sealed record RunLinkReconciliationRecord(
    string OrganizationId,
    string RunId,
    long LastSequence);

public sealed partial class OperationsStore
{
    private const string OutboxColumns = """
        organization_id, outbox_id, source_type, source_id, operation_id,
        work_item_id, project_id, workflow_id, workflow_version, inputs_json,
        provider, model, connections_json, request_key, actor_type, actor_id,
        actor_name, actor_user_id, actor_service_identity_id, actor_agent_id,
        actor_scopes_json, status, attempts, lease_owner, lease_expires_at,
        next_attempt_at, last_error, run_id, created_at, updated_at, dispatched_at
        """;

    private const string RunStateColumns = """
        organization_id, run_id, project_id, status, waiting_step_id,
        last_sequence, observed_at
        """;

    public OutboxRunRequestCreateResult? CreateWorkItemRunRequest(
        string organizationId,
        string workItemId,
        OutboxRunRequestInput input,
        OperationsActor actor,
        DateTimeOffset now,
        bool deferDispatch = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var projectId = RequireRunToken(input.ProjectId, "projectId");
        var workflowId = RequireRunToken(input.WorkflowId, "workflowId");
        var workflowVersion = RequireRunToken(input.WorkflowVersion, "workflowVersion");
        var inputsJson = NormalizeRunJson(input.InputsJson, "inputs", allowNull: false)!;
        var connectionsJson = NormalizeRunJson(
            input.ConnectionsJson,
            "connections",
            allowNull: true);
        var provider = OperationsDefinitionValidator.OptionalSafeToken(input.Provider, "provider");
        var model = OperationsDefinitionValidator.OptionalSafeToken(input.Model, "model");
        var actorType = NormalizeActorType(input.ActorType);
        var actorId = OptionalIdentifier(input.ActorId, "actorId");
        var actorName = RequireRunText(input.ActorName, "actorName", 200);
        var actorUserId = OptionalIdentifier(input.ActorUserId, "actorUserId");
        var actorServiceIdentityId = OptionalIdentifier(
            input.ActorServiceIdentityId,
            "actorServiceIdentityId");
        var actorAgentId = OptionalIdentifier(input.ActorAgentId, "actorAgentId");
        var scopes = (input.ActorScopes ?? [])
            .Select(scope => RequireRunToken(scope, "actorScopes"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var actorScopesJson = JsonSerializer.Serialize(scopes, OperationsJson.Options);
        var requestedKey = string.IsNullOrWhiteSpace(input.RequestKey)
            ? null
            : RequireRunRequestKey(input.RequestKey);
        var outboxId = OperationsIds.NewOutboxRequest();
        var requestKey = requestedKey ?? $"outbox:{outboxId}";

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var operationId = ReadWorkItemOperationId(
                connection,
                transaction,
                organizationId,
                workItemId);
            if (operationId is null
                && !LinkWorkItemExists(connection, transaction, organizationId, workItemId))
            {
                return null;
            }

            if (ReadOutboxByRequestKey(
                    connection,
                    transaction,
                    organizationId,
                    requestKey) is { } existing)
            {
                if (!string.Equals(existing.SourceType, "work_item", StringComparison.Ordinal)
                    || !string.Equals(existing.SourceId, workItemId, StringComparison.Ordinal)
                    || !string.Equals(existing.ProjectId, projectId, StringComparison.Ordinal)
                    || !string.Equals(existing.WorkflowId, workflowId, StringComparison.Ordinal)
                    || !string.Equals(
                        existing.WorkflowVersion,
                        workflowVersion,
                        StringComparison.Ordinal))
                {
                    throw new OperationsConflictException(
                        "requestKey was already used for a different run request.");
                }

                return new OutboxRunRequestCreateResult(existing, false, null, null);
            }

            using (var insert = connection.CreateCommand())
            {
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
                        $organization, $outbox, 'work_item', $workItem,
                        $operation, $workItem, $project, $workflow,
                        $version, $inputs, $provider, $model,
                        $connections, $requestKey, $actorType, $actorId,
                        $actorName, $actorUser, $actorService,
                        $actorAgent, $actorScopes, 'pending', 0,
                        NULL, NULL, $nextAttempt,
                        NULL, NULL, $created, $created, NULL);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$outbox", outboxId);
                Add(insert, "$workItem", workItemId);
                Add(insert, "$operation", operationId);
                Add(insert, "$project", projectId);
                Add(insert, "$workflow", workflowId);
                Add(insert, "$version", workflowVersion);
                Add(insert, "$inputs", inputsJson);
                Add(insert, "$provider", provider);
                Add(insert, "$model", model);
                Add(insert, "$connections", connectionsJson);
                Add(insert, "$requestKey", requestKey);
                Add(insert, "$actorType", actorType);
                Add(insert, "$actorId", actorId);
                Add(insert, "$actorName", actorName);
                Add(insert, "$actorUser", actorUserId);
                Add(insert, "$actorService", actorServiceIdentityId);
                Add(insert, "$actorAgent", actorAgentId);
                Add(insert, "$actorScopes", actorScopesJson);
                Add(insert, "$nextAttempt", Timestamp(deferDispatch ? now.AddYears(100) : now));
                Add(insert, "$created", Timestamp(now));
                insert.ExecuteNonQuery();
            }

            var metadata = new Dictionary<string, object?>
            {
                ["outboxId"] = outboxId,
                ["requestKey"] = requestKey,
                ["projectId"] = projectId,
                ["workflowId"] = workflowId,
                ["workflowVersion"] = workflowVersion,
                ["status"] = OperationsOutboxStatuses.Pending,
            };
            if (operationId is not null)
            {
                metadata["operationId"] = operationId;
            }

            var eventId = InsertWorkItemEvent(
                connection,
                transaction,
                organizationId,
                workItemId,
                operationId,
                "work_item.run_requested",
                actor,
                "work_item.run_requested",
                metadata,
                now);
            var timelineId = InsertWorkItemTimeline(
                connection,
                transaction,
                organizationId,
                workItemId,
                operationId,
                "work_item.run_requested",
                actor,
                metadata,
                now);
            var created = ReadOutboxRow(connection, transaction, organizationId, outboxId)!;
            transaction.Commit();
            return new OutboxRunRequestCreateResult(created, true, eventId, timelineId);
        }
    }

    public void DeleteCreatedOutboxRequest(
        string organizationId,
        string outboxId,
        string? workItemEventId,
        string? timelineId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM operations_outbox
                    WHERE organization_id = $organization AND outbox_id = $outbox;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$outbox", outboxId);
                command.ExecuteNonQuery();
            }

            if (!string.IsNullOrWhiteSpace(workItemEventId))
            {
                DeleteWorkItemEvent(connection, transaction, organizationId, workItemEventId);
            }

            if (!string.IsNullOrWhiteSpace(timelineId))
            {
                DeleteTimeline(connection, transaction, organizationId, timelineId);
            }

            transaction.Commit();
        }
    }

    /// <summary>
    /// Makes a deferred request claimable after its mandatory audit event is
    /// recorded. A deferred row is invisible to the dispatcher, so a failing
    /// audit rollback can never race with a run start.
    /// </summary>
    public OutboxRunRequestRecord? ActivateOutboxRequest(
        string organizationId,
        string outboxId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE operations_outbox
                    SET next_attempt_at = $now, updated_at = $now
                    WHERE organization_id = $organization
                      AND outbox_id = $outbox
                      AND status = 'pending';
                    """;
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                update.ExecuteNonQuery();
            }

            var activated = ReadOutboxRow(connection, transaction, organizationId, outboxId);
            transaction.Commit();
            return activated;
        }
    }

    public IReadOnlyList<OutboxRunRequestRecord> ListWorkItemRunRequests(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {OutboxColumns}
                FROM operations_outbox
                WHERE organization_id = $organization
                  AND source_type = 'work_item' AND source_id = $source
                ORDER BY created_at DESC, outbox_id DESC;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$source", workItemId);
            using var reader = command.ExecuteReader();
            var items = new List<OutboxRunRequestRecord>();
            while (reader.Read())
            {
                items.Add(ReadOutbox(reader));
            }

            return items;
        }
    }

    public IReadOnlyList<OutboxRunRequestRecord> ListOperationOutboxRequests(
        string organizationId,
        string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {OutboxColumns}
                FROM operations_outbox
                WHERE organization_id = $organization
                  AND operation_id = $operation
                ORDER BY created_at DESC, outbox_id DESC;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operationId);
            using var reader = command.ExecuteReader();
            var items = new List<OutboxRunRequestRecord>();
            while (reader.Read())
            {
                items.Add(ReadOutbox(reader));
            }

            return items;
        }
    }

    public IReadOnlyList<OutboxRunRequestRecord> ListFailedOutboxRequests(
        string organizationId,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {OutboxColumns}
                FROM operations_outbox
                WHERE organization_id = $organization
                  AND status = 'failed'
                  AND operation_id IS NOT NULL
                ORDER BY updated_at DESC, outbox_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var items = new List<OutboxRunRequestRecord>();
            while (reader.Read())
            {
                items.Add(ReadOutbox(reader));
            }

            return items;
        }
    }

    public IReadOnlyList<OutboxRunRequestRecord> ClaimDueOutboxRequests(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20)
    {
        RequireIdentifier(leaseOwner, "leaseOwner");
        var bounded = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var candidates = new List<OutboxRunRequestRecord>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"""
                    SELECT {OutboxColumns}
                    FROM operations_outbox
                    WHERE (status = 'pending'
                           AND (next_attempt_at IS NULL OR next_attempt_at <= $now))
                       OR (status = 'dispatching'
                           AND (lease_expires_at IS NULL OR lease_expires_at <= $now))
                    ORDER BY created_at, outbox_id
                    LIMIT $limit;
                    """;
                Add(select, "$now", Timestamp(now));
                Add(select, "$limit", bounded);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    candidates.Add(ReadOutbox(reader));
                }
            }

            var claimed = new List<OutboxRunRequestRecord>(candidates.Count);
            foreach (var candidate in candidates)
            {
                using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE operations_outbox
                        SET status = 'dispatching',
                            lease_owner = $owner,
                            lease_expires_at = $expires,
                            attempts = attempts + 1,
                            updated_at = $now
                        WHERE organization_id = $organization AND outbox_id = $outbox;
                        """;
                    Add(update, "$owner", leaseOwner);
                    Add(update, "$expires", Timestamp(leaseExpiresAt));
                    Add(update, "$now", Timestamp(now));
                    Add(update, "$organization", candidate.OrganizationId);
                    Add(update, "$outbox", candidate.OutboxId);
                    update.ExecuteNonQuery();
                }

                claimed.Add(candidate with
                {
                    Status = OperationsOutboxStatuses.Dispatching,
                    Attempts = candidate.Attempts + 1,
                    LeaseOwner = leaseOwner,
                    LeaseExpiresAt = leaseExpiresAt,
                    UpdatedAt = now,
                });
            }

            transaction.Commit();
            return claimed;
        }
    }

    public OutboxDispatchCompletion? CompleteOutboxDispatch(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string runId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        RequireIdentifier(runId, "runId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOutboxRow(connection, transaction, organizationId, outboxId);
            if (current is null
                || !string.Equals(
                    current.Status,
                    OperationsOutboxStatuses.Dispatching,
                    StringComparison.Ordinal)
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE operations_outbox
                    SET status = 'dispatched',
                        run_id = $run,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error = NULL,
                        dispatched_at = $now,
                        updated_at = $now
                    WHERE organization_id = $organization AND outbox_id = $outbox;
                    """;
                Add(update, "$run", runId);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                update.ExecuteNonQuery();
            }

            var actor = new OperationsActor(current.ActorType, current.ActorId);
            var links = new List<OperationLinkRecord>();
            if (!string.IsNullOrWhiteSpace(current.WorkItemId))
            {
                var workItemId = current.WorkItemId!;
                var operationId = current.OperationId ?? ReadWorkItemOperationId(
                    connection,
                    transaction,
                    organizationId,
                    workItemId);
                var link = EnsureRunLink(
                    connection,
                    transaction,
                    organizationId,
                    "work_item",
                    workItemId,
                    operationId,
                    "assigned_run",
                    runId,
                    current.ActorUserId ?? current.ActorId,
                    now);
                if (link is not null)
                {
                    links.Add(link);
                    BackfillRunTimelineForLink(
                        connection,
                        transaction,
                        organizationId,
                        link,
                        now);
                    var metadata = DispatchMetadata(current, workItemId: workItemId);
                    InsertWorkItemEvent(
                        connection,
                        transaction,
                        organizationId,
                        workItemId,
                        operationId,
                        "work_item.run_dispatched",
                        actor,
                        "work_item.run_dispatched",
                        metadata,
                        now);
                    InsertWorkItemTimeline(
                        connection,
                        transaction,
                        organizationId,
                        workItemId,
                        operationId,
                        "work_item.run_dispatched",
                        actor,
                        metadata,
                        now);
                }
            }

            if (!string.IsNullOrWhiteSpace(current.OperationId))
            {
                var operationId = current.OperationId!;
                var link = EnsureRunLink(
                    connection,
                    transaction,
                    organizationId,
                    "operation",
                    operationId,
                    operationId,
                    "assigned_run",
                    runId,
                    current.ActorUserId ?? current.ActorId,
                    now);
                if (link is not null)
                {
                    links.Add(link);
                    BackfillRunTimelineForLink(
                        connection,
                        transaction,
                        organizationId,
                        link,
                        now);
                    var metadata = DispatchMetadata(current, workItemId: current.WorkItemId);
                    InsertTimeline(
                        connection,
                        transaction,
                        organizationId,
                        operationId,
                        "link",
                        link.LinkId,
                        "operation.run.dispatched",
                        actor,
                        "operation.run.dispatched",
                        metadata,
                        now,
                        businessSubjectType: "operation",
                        businessSubjectId: operationId);
                }
            }

            var updated = current with
            {
                Status = OperationsOutboxStatuses.Dispatched,
                RunId = runId,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                LastError = null,
                DispatchedAt = now,
                UpdatedAt = now,
            };
            transaction.Commit();
            return new OutboxDispatchCompletion(updated, links);
        }
    }

    public OutboxDispatchFailure? FailOutboxDispatch(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string lastError,
        bool retryable,
        int maxAttempts,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        var error = RequireRunText(lastError, "lastError", 500);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOutboxRow(connection, transaction, organizationId, outboxId);
            if (current is null
                || !string.Equals(
                    current.Status,
                    OperationsOutboxStatuses.Dispatching,
                    StringComparison.Ordinal)
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            var final = !retryable || current.Attempts >= Math.Max(1, maxAttempts);
            var next = final ? now : nextAttemptAt ?? now;
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE operations_outbox
                    SET status = $status,
                        last_error = $error,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        next_attempt_at = $next,
                        updated_at = $now
                    WHERE organization_id = $organization AND outbox_id = $outbox;
                    """;
                Add(update, "$status",
                    final ? OperationsOutboxStatuses.Failed : OperationsOutboxStatuses.Pending);
                Add(update, "$error", error);
                Add(update, "$next", Timestamp(next));
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                update.ExecuteNonQuery();
            }

            var failurePayload = new Dictionary<string, object?>
            {
                ["outboxId"] = current.OutboxId,
                ["sourceType"] = current.SourceType,
                ["sourceId"] = current.SourceId,
                ["requestKey"] = current.RequestKey,
                ["projectId"] = current.ProjectId,
                ["workflowId"] = current.WorkflowId,
                ["workflowVersion"] = current.WorkflowVersion,
                ["attempts"] = current.Attempts,
                ["final"] = final,
                ["reasonCode"] = retryable ? "retryable_failure" : "dispatch_failed",
            };
            if (current.OperationId is not null)
            {
                failurePayload["operationId"] = current.OperationId;
            }

            if (current.WorkItemId is not null)
            {
                failurePayload["workItemId"] = current.WorkItemId;
            }

            InsertBusinessEvent(
                connection,
                transaction,
                organizationId,
                "outbox.dispatch.failed",
                current.SourceType,
                current.SourceId,
                BusinessEventSources.System,
                current.RequestKey,
                $"outbox:{outboxId}:failed:{current.Attempts}",
                JsonSerializer.Serialize(failurePayload, OperationsJson.Options),
                now);

            var updated = current with
            {
                Status = final ? OperationsOutboxStatuses.Failed : OperationsOutboxStatuses.Pending,
                LastError = error,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                NextAttemptAt = next,
                UpdatedAt = now,
            };
            transaction.Commit();
            return new OutboxDispatchFailure(updated, final);
        }
    }

    public RunObservationResult RecordRunObserved(
        string organizationId,
        string runId,
        long runSequence,
        string? projectId,
        string eventType,
        string? status,
        string? waitingStepId,
        DateTimeOffset occurredAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(runId, "runId");
        if (runSequence <= 0)
        {
            throw new OperationsValidationException("runSequence must be positive.");
        }

        RequireState(eventType, "eventType");
        var cleanStatus = OperationsDefinitionValidator.OptionalSafeToken(status, "status");
        var cleanWaiting = OperationsDefinitionValidator.OptionalSafeToken(
            waitingStepId,
            "waitingStepId");
        var cleanProject = OptionalIdentifier(projectId, "projectId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            int inserted;
            using (var inbox = connection.CreateCommand())
            {
                inbox.Transaction = transaction;
                inbox.CommandText = """
                    INSERT OR IGNORE INTO operation_run_inbox (
                        organization_id, run_id, run_sequence, inbox_id,
                        project_id, event_type, status, waiting_step_id,
                        occurred_at, observed_at)
                    VALUES (
                        $organization, $run, $sequence, $inbox,
                        $project, $eventType, $status, $waiting,
                        $occurred, $observed);
                    """;
                Add(inbox, "$organization", organizationId);
                Add(inbox, "$run", runId);
                Add(inbox, "$sequence", runSequence);
                Add(inbox, "$inbox", OperationsIds.NewRunInbox());
                Add(inbox, "$project", cleanProject);
                Add(inbox, "$eventType", eventType);
                Add(inbox, "$status", cleanStatus);
                Add(inbox, "$waiting", cleanWaiting);
                Add(inbox, "$occurred", Timestamp(occurredAt));
                Add(inbox, "$observed", Timestamp(now));
                inserted = inbox.ExecuteNonQuery();
            }

            if (inserted == 0)
            {
                if (BusinessEventTypes.IsValid(eventType))
                {
                    CountBusinessEventDuplicateIfExists(
                        connection,
                        transaction,
                        organizationId,
                        $"run:{runId}:{runSequence}",
                        eventType,
                        now);
                }

                var existing = ReadRunState(connection, transaction, organizationId, runId);
                transaction.Commit();
                return new RunObservationResult(false, existing);
            }

            UpsertRunState(
                connection,
                transaction,
                organizationId,
                runId,
                cleanProject,
                cleanStatus,
                cleanWaiting,
                runSequence,
                now);
            var links = ReadRunLinks(connection, transaction, organizationId, runId);
            var correlation = ReadRunCorrelation(connection, transaction, organizationId, runId);
            var actor = new OperationsActor("service", "run-observer");
            var businessPayload = BuildRunEventPayload(
                eventType, runSequence, cleanStatus, cleanWaiting, correlation);
            foreach (var link in links)
            {
                var metadata = new Dictionary<string, object?>
                {
                    ["linkId"] = link.LinkId,
                    ["sourceType"] = link.SourceType,
                    ["sourceId"] = link.SourceId,
                    ["targetType"] = "run",
                    ["targetId"] = runId,
                    ["relation"] = link.Relation,
                    ["eventType"] = eventType,
                    ["runSequence"] = runSequence,
                };
                AddRunCorrelation(metadata, correlation);
                if (cleanStatus is not null)
                {
                    metadata["status"] = cleanStatus;
                }

                if (cleanWaiting is not null)
                {
                    metadata["waitingStepId"] = cleanWaiting;
                }

                InsertTimeline(
                    connection,
                    transaction,
                    organizationId,
                    link.OperationId,
                    link.SourceType,
                    link.SourceId,
                    eventType,
                    actor,
                    eventType,
                    metadata,
                    now,
                    writeBusinessEvent: false);
            }

            if (links.Count > 0 && BusinessEventTypes.IsValid(eventType))
            {
                InsertBusinessEvent(
                    connection,
                    transaction,
                    organizationId,
                    eventType,
                    "run",
                    runId,
                    BusinessEventSources.Run,
                    correlation.RequestKey,
                    $"run:{runId}:{runSequence}",
                    JsonSerializer.Serialize(businessPayload, OperationsJson.Options),
                    now);
            }

            var state = ReadRunState(connection, transaction, organizationId, runId);
            transaction.Commit();
            return new RunObservationResult(true, state);
        }
    }

    public bool SyncObservedRunState(
        string organizationId,
        string runId,
        string? projectId,
        string? status,
        string? waitingStepId,
        long lastSequence,
        DateTimeOffset observedAt)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(runId, "runId");
        if (lastSequence < 0)
        {
            throw new OperationsValidationException("lastSequence must not be negative.");
        }

        var cleanStatus = OperationsDefinitionValidator.OptionalSafeToken(status, "status");
        var cleanWaiting = OperationsDefinitionValidator.OptionalSafeToken(
            waitingStepId,
            "waitingStepId");
        var cleanProject = OptionalIdentifier(projectId, "projectId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadRunState(connection, transaction, organizationId, runId);
            if (current is not null
                && string.Equals(current.Status, cleanStatus, StringComparison.Ordinal)
                && string.Equals(current.WaitingStepId, cleanWaiting, StringComparison.Ordinal)
                && current.LastSequence >= lastSequence)
            {
                transaction.Commit();
                return false;
            }

            UpsertRunState(
                connection,
                transaction,
                organizationId,
                runId,
                cleanProject,
                cleanStatus,
                cleanWaiting,
                lastSequence,
                observedAt);
            var links = ReadRunLinks(connection, transaction, organizationId, runId);
            var correlation = ReadRunCorrelation(connection, transaction, organizationId, runId);
            var actor = new OperationsActor("service", "run-observer");
            var businessPayload = BuildRunEventPayload(
                "run.reconciled", lastSequence, cleanStatus, cleanWaiting, correlation);
            foreach (var link in links)
            {
                var metadata = new Dictionary<string, object?>
                {
                    ["linkId"] = link.LinkId,
                    ["sourceType"] = link.SourceType,
                    ["sourceId"] = link.SourceId,
                    ["targetType"] = "run",
                    ["targetId"] = runId,
                    ["relation"] = link.Relation,
                    ["eventType"] = "run.reconciled",
                    ["runSequence"] = lastSequence,
                };
                AddRunCorrelation(metadata, correlation);
                if (cleanStatus is not null)
                {
                    metadata["status"] = cleanStatus;
                }

                if (cleanWaiting is not null)
                {
                    metadata["waitingStepId"] = cleanWaiting;
                }

                InsertTimeline(
                    connection,
                    transaction,
                    organizationId,
                    link.OperationId,
                    link.SourceType,
                    link.SourceId,
                    "run.reconciled",
                    actor,
                    "run.reconciled",
                    metadata,
                    observedAt,
                    writeBusinessEvent: false);
            }

            if (links.Count > 0)
            {
                InsertBusinessEvent(
                    connection,
                    transaction,
                    organizationId,
                    "run.reconciled",
                    "run",
                    runId,
                    BusinessEventSources.Run,
                    correlation.RequestKey,
                    $"run:{runId}:reconcile:{lastSequence}",
                    JsonSerializer.Serialize(businessPayload, OperationsJson.Options),
                    observedAt);
            }

            transaction.Commit();
            return true;
        }
    }

    public ObservedRunStateRecord? GetObservedRunState(
        string organizationId,
        string runId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(runId, "runId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadRunState(connection, null, organizationId, runId);
        }
    }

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
