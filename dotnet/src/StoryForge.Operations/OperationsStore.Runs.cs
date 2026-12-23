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
}
