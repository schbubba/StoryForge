using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record IntegrationActionUnknownResult(
    IntegrationActionRecord Action,
    IntegrationActionExceptionRecord Exception);

public sealed partial class OperationsStore
{
    internal List<IntegrationActionRecord> QueueNotificationActionsInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string ruleId,
        string? businessEventId,
        string eventKey,
        string subjectType,
        string subjectId,
        string notificationPayloadJson,
        DateTimeOffset now)
    {
        var queued = new List<IntegrationActionRecord>();
        var connections = new List<IntegrationConnectionRecord>();
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = $"""
                SELECT {ConnectionColumns}
                FROM integration_connections
                WHERE organization_id = $organization AND status = 'active'
                ORDER BY connection_id;
                """;
            Add(select, "$organization", organizationId);
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                connections.Add(ReadConnection(reader));
            }
        }

        foreach (var integrationConnection in connections)
        {
            if (!HasActiveGrantInTransaction(
                    connection, transaction, organizationId,
                    integrationConnection.ConnectionId, IntegrationGranteeTypes.Rule,
                    ruleId, IntegrationActionOperations.NotificationDeliver))
            {
                continue;
            }

            var idempotencyKey = $"notif:{eventKey}";
            if (idempotencyKey.Length > 200)
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(eventKey)))
                    .ToLowerInvariant();
                idempotencyKey = $"notif:{hash[..32]}";
            }

            var actionId = OperationsIds.NewIntegrationAction();
            var targetJson = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["subjectType"] = subjectType,
                ["subjectId"] = subjectId,
            }, OperationsJson.Options);
            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT OR IGNORE INTO integration_action_outbox (
                        organization_id, action_id, connection_id, operation, rule_id,
                        source_event_id, source_type, source_id, target_json, request_json,
                        idempotency_key, status, attempts, timeout_seconds,
                        lease_owner, lease_expires_at, next_attempt_at,
                        last_error_code, last_error, external_id, external_freshness_at,
                        response_json, exception_work_item_id, created_at, updated_at,
                        completed_at)
                    VALUES (
                        $organization, $id, $connection, $operation, $rule,
                        $event, 'business_event', $source, $target, $request,
                        $key, 'pending', 0, 15,
                        NULL, NULL, $now,
                        NULL, NULL, NULL, NULL,
                        NULL, NULL, $now, $now, NULL);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$id", actionId);
                Add(insert, "$connection", integrationConnection.ConnectionId);
                Add(insert, "$operation", IntegrationActionOperations.NotificationDeliver);
                Add(insert, "$rule", ruleId);
                Add(insert, "$event", businessEventId);
                Add(insert, "$source", subjectId);
                Add(insert, "$target", targetJson);
                Add(insert, "$request", notificationPayloadJson);
                Add(insert, "$key", idempotencyKey);
                Add(insert, "$now", Timestamp(now));
                if (insert.ExecuteNonQuery() == 1)
                {
                    queued.Add(ReadActionById(
                        connection, transaction, organizationId, actionId)!);
                }
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                throw new OperationsConflictException(
                    "Notification action could not be queued for this grant.",
                    "integration.action.conflict");
            }
        }

        return queued;
    }

    public IntegrationActionEnqueueResult EnqueueIntegrationAction(
        string organizationId,
        IntegrationActionEnqueueInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        var connectionId = input.ConnectionId?.Trim() ?? string.Empty;
        RequireIdentifier(connectionId, "connectionId");
        var operation = input.Operation?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!IntegrationActionOperations.IsValid(operation))
        {
            throw new OperationsValidationException(
                "operation must be notification.deliver or webhook.post.");
        }

        var idempotencyKey = IntegrationValidation.RequireIdempotencyKey(input.IdempotencyKey);
        var ruleId = IntegrationValidation.OptionalSafeToken(input.RuleId, "ruleId", 128);
        var payloadJson = NormalizeActionPayload(input.Payload);
        var actionId = OperationsIds.NewIntegrationAction();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var integrationConnection = ReadConnectionById(
                connection, transaction, organizationId, connectionId)
                ?? throw new OperationsNotFoundException("integration_connection", connectionId);
            if (integrationConnection.Status != IntegrationConnectionStatuses.Active)
            {
                throw new OperationsConflictException(
                    "The connection is disabled.", "integration.connection.disabled");
            }

            var allowed = ruleId is not null
                ? HasActiveGrantInTransaction(
                    connection, transaction, organizationId, connectionId,
                    IntegrationGranteeTypes.Rule, ruleId, operation)
                : HasAnyActiveGrantForOperationInTransaction(
                    connection, transaction, organizationId, connectionId, operation);
            if (!allowed)
            {
                throw new OperationsConflictException(
                    "No active grant allows this operation on this connection.",
                    "integration.grant.required");
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT OR IGNORE INTO integration_action_outbox (
                        organization_id, action_id, connection_id, operation, rule_id,
                        source_event_id, source_type, source_id, target_json, request_json,
                        idempotency_key, status, attempts, timeout_seconds,
                        lease_owner, lease_expires_at, next_attempt_at,
                        last_error_code, last_error, external_id, external_freshness_at,
                        response_json, exception_work_item_id, created_at, updated_at,
                        completed_at)
                    VALUES (
                        $organization, $id, $connection, $operation, $rule,
                        NULL, 'admin', $source, '{}', $request,
                        $key, 'pending', 0, 15,
                        NULL, NULL, $now,
                        NULL, NULL, NULL, NULL,
                        NULL, NULL, $now, $now, NULL);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$id", actionId);
                Add(insert, "$connection", connectionId);
                Add(insert, "$operation", operation);
                Add(insert, "$rule", ruleId);
                Add(insert, "$source", ruleId ?? connectionId);
                Add(insert, "$request", payloadJson);
                Add(insert, "$key", idempotencyKey);
                Add(insert, "$now", Timestamp(now));
                var created = insert.ExecuteNonQuery() == 1;
                var action = ReadActionByKey(
                    connection, transaction, organizationId, connectionId, idempotencyKey)!;
                transaction.Commit();
                return new IntegrationActionEnqueueResult(action, created);
            }
        }
    }

    public IReadOnlyList<IntegrationActionRecord> ListActions(
        string organizationId,
        string? status = null,
        int limit = 100)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ActionColumns}
                FROM integration_action_outbox
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at DESC, action_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", status);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var items = new List<IntegrationActionRecord>();
            while (reader.Read())
            {
                items.Add(ReadAction(reader));
            }

            return items;
        }
    }

    public IntegrationActionRecord? GetAction(string organizationId, string actionId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(actionId, "actionId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadActionById(connection, null, organizationId, actionId);
        }
    }

    public IReadOnlyList<IntegrationActionRecord> ClaimDueIntegrationActions(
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
            var candidates = new List<IntegrationActionRecord>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"""
                    SELECT {ActionColumns}
                    FROM integration_action_outbox
                    WHERE (status = 'pending'
                           AND (next_attempt_at IS NULL OR next_attempt_at <= $now))
                       OR (status = 'dispatching'
                           AND (lease_expires_at IS NULL OR lease_expires_at <= $now))
                    ORDER BY created_at, action_id
                    LIMIT $limit;
                    """;
                Add(select, "$now", Timestamp(now));
                Add(select, "$limit", bounded);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    candidates.Add(ReadAction(reader));
                }
            }

            var claimed = new List<IntegrationActionRecord>(candidates.Count);
            foreach (var candidate in candidates)
            {
                using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE integration_action_outbox
                        SET status = 'dispatching',
                            lease_owner = $owner,
                            lease_expires_at = $expires,
                            attempts = attempts + 1,
                            updated_at = $now
                        WHERE organization_id = $organization AND action_id = $action
                          AND status IN ('pending', 'dispatching');
                        """;
                    Add(update, "$owner", leaseOwner);
                    Add(update, "$expires", Timestamp(leaseExpiresAt));
                    Add(update, "$now", Timestamp(now));
                    Add(update, "$organization", candidate.OrganizationId);
                    Add(update, "$action", candidate.ActionId);
                    if (update.ExecuteNonQuery() == 1)
                    {
                        claimed.Add(ReadActionById(
                            connection, transaction, candidate.OrganizationId,
                            candidate.ActionId)!);
                    }
                }
            }

            transaction.Commit();
            return claimed;
        }
    }

    public IntegrationActionRecord? SucceedIntegrationAction(
        string organizationId,
        string actionId,
        string leaseOwner,
        string? externalId,
        DateTimeOffset? freshnessAt,
        string responseJson,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(actionId, "actionId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE integration_action_outbox
                SET status = 'succeeded', external_id = $external,
                    external_freshness_at = $freshness, response_json = $response,
                    lease_owner = NULL, lease_expires_at = NULL, next_attempt_at = NULL,
                    last_error_code = NULL, last_error = NULL,
                    updated_at = $now, completed_at = $now
                WHERE organization_id = $organization AND action_id = $action
                  AND status = 'dispatching' AND lease_owner = $owner;
                """;
            Add(update, "$external", externalId);
            Add(update, "$freshness", freshnessAt is null ? null : Timestamp(freshnessAt.Value));
            Add(update, "$response", responseJson);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$action", actionId);
            Add(update, "$owner", leaseOwner);
            if (update.ExecuteNonQuery() != 1)
            {
                transaction.Commit();
                return null;
            }

            var updated = ReadActionById(connection, transaction, organizationId, actionId)!;
            transaction.Commit();
            return updated;
        }
    }

    public (IntegrationActionRecord Action, bool Final)? FailIntegrationAction(
        string organizationId,
        string actionId,
        string leaseOwner,
        string reasonCode,
        string detail,
        int maxAttempts,
        TimeSpan retryDelay,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(actionId, "actionId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadActionById(connection, transaction, organizationId, actionId);
            if (current is null
                || current.Status != IntegrationActionStatuses.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                transaction.Commit();
                return null;
            }

            var final = current.Attempts >= maxAttempts;
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE integration_action_outbox
                SET status = $status, last_error_code = $code, last_error = $error,
                    lease_owner = NULL, lease_expires_at = NULL,
                    next_attempt_at = $next, updated_at = $now,
                    completed_at = $completed
                WHERE organization_id = $organization AND action_id = $action;
                """;
            Add(update, "$status", final
                ? IntegrationActionStatuses.Failed
                : IntegrationActionStatuses.Pending);
            Add(update, "$code", reasonCode);
            Add(update, "$error", detail);
            Add(update, "$next", final ? null : Timestamp(now + retryDelay));
            Add(update, "$now", Timestamp(now));
            Add(update, "$completed", final ? Timestamp(now) : null);
            Add(update, "$organization", organizationId);
            Add(update, "$action", actionId);
            update.ExecuteNonQuery();
            var updated = ReadActionById(connection, transaction, organizationId, actionId)!;
            transaction.Commit();
            return (updated, final);
        }
    }

    public IntegrationActionUnknownResult? MarkIntegrationActionUnknown(
        string organizationId,
        string actionId,
        string leaseOwner,
        string reasonCode,
        string detail,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(actionId, "actionId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadActionById(connection, transaction, organizationId, actionId);
            if (current is null
                || current.Status != IntegrationActionStatuses.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                transaction.Commit();
                return null;
            }

            var workItemId = OperationsIds.NewWorkItem();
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
                        $id, $organization, NULL, NULL,
                        'integration_exception', 'Integration action needs review', $detail,
                        'open', 'high',
                        NULL, NULL, NULL,
                        '[]', NULL,
                        NULL, 1, $now,
                        $now, NULL, NULL);
                    """;
                Add(insert, "$id", workItemId);
                Add(insert, "$organization", organizationId);
                Add(insert, "$detail",
                    detail.Length > 1000 ? detail[..1000] : detail);
                Add(insert, "$now", Timestamp(now));
                insert.ExecuteNonQuery();
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE integration_action_outbox
                    SET status = 'unknown', last_error_code = $code, last_error = $error,
                        lease_owner = NULL, lease_expires_at = NULL, next_attempt_at = NULL,
                        exception_work_item_id = $workItem, updated_at = $now,
                        completed_at = $now
                    WHERE organization_id = $organization AND action_id = $action;
                    """;
                Add(update, "$code", reasonCode);
                Add(update, "$error", detail);
                Add(update, "$workItem", workItemId);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$action", actionId);
                update.ExecuteNonQuery();
            }

            var exceptionId = OperationsIds.NewIntegrationException();
            using (var exception = connection.CreateCommand())
            {
                exception.Transaction = transaction;
                exception.CommandText = """
                    INSERT INTO integration_action_exceptions (
                        organization_id, exception_id, action_id, connection_id,
                        work_item_id, status, reason_code, detail, resolution_note,
                        created_at, updated_at, resolved_at)
                    VALUES (
                        $organization, $id, $action, $connection,
                        $workItem, 'open', $code, $detail, NULL,
                        $now, $now, NULL);
                    """;
                Add(exception, "$organization", organizationId);
                Add(exception, "$id", exceptionId);
                Add(exception, "$action", actionId);
                Add(exception, "$connection", current.ConnectionId);
                Add(exception, "$workItem", workItemId);
                Add(exception, "$code", reasonCode);
                Add(exception, "$detail", detail.Length > 1000 ? detail[..1000] : detail);
                Add(exception, "$now", Timestamp(now));
                exception.ExecuteNonQuery();
            }

            var action = ReadActionById(connection, transaction, organizationId, actionId)!;
            var exceptionRow = ReadExceptionById(
                connection, transaction, organizationId, exceptionId)!;
            transaction.Commit();
            return new IntegrationActionUnknownResult(action, exceptionRow);
        }
    }

    public IReadOnlyList<IntegrationActionExceptionRecord> ListExceptions(
        string organizationId,
        string? status = null,
        int limit = 100)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ExceptionColumns}
                FROM integration_action_exceptions
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at DESC, exception_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", status);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var items = new List<IntegrationActionExceptionRecord>();
            while (reader.Read())
            {
                items.Add(ReadException(reader));
            }

            return items;
        }
    }

    public IntegrationActionRecord? RetryFailedIntegrationAction(
        string organizationId,
        string actionId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(actionId, "actionId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadActionById(connection, transaction, organizationId, actionId)
                ?? throw new OperationsNotFoundException("integration_action", actionId);
            if (current.Status == IntegrationActionStatuses.Unknown)
            {
                throw new OperationsConflictException(
                    "An unknown outcome is never retried automatically. Resolve the exception work item.",
                    "integration.action.unknown");
            }

            if (current.Status != IntegrationActionStatuses.Failed)
            {
                throw new OperationsConflictException(
                    "Only failed actions can be retried.",
                    "integration.action.not-failed");
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE integration_action_outbox
                SET status = 'pending', attempts = 0, next_attempt_at = $now,
                    lease_owner = NULL, lease_expires_at = NULL,
                    last_error_code = NULL, last_error = NULL,
                    updated_at = $now, completed_at = NULL
                WHERE organization_id = $organization AND action_id = $action;
                """;
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$action", actionId);
            update.ExecuteNonQuery();
            var updated = ReadActionById(connection, transaction, organizationId, actionId)!;
            transaction.Commit();
            return updated;
        }
    }

    public IntegrationActionExceptionRecord ResolveIntegrationException(
        string organizationId,
        string exceptionId,
        string? resolutionNote,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(exceptionId, "exceptionId");
        var note = string.IsNullOrWhiteSpace(resolutionNote)
            ? null
            : resolutionNote.Trim();
        if (note is { Length: > 500 } || note?.Any(char.IsControl) == true)
        {
            throw new OperationsValidationException(
                "resolutionNote must be at most 500 printable characters.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadExceptionById(connection, transaction, organizationId, exceptionId)
                ?? throw new OperationsNotFoundException("integration_exception", exceptionId);
            if (current.Status == "resolved")
            {
                transaction.Commit();
                return current;
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE integration_action_exceptions
                    SET status = 'resolved', resolution_note = $note,
                        updated_at = $now, resolved_at = $now
                    WHERE organization_id = $organization AND exception_id = $id;
                    """;
                Add(update, "$note", note);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$id", exceptionId);
                update.ExecuteNonQuery();
            }

            using (var complete = connection.CreateCommand())
            {
                complete.Transaction = transaction;
                complete.CommandText = """
                    UPDATE work_items
                    SET status = 'done', version = version + 1,
                        updated_at = $now, completed_at = $now
                    WHERE organization_id = $organization AND work_item_id = $workItem
                      AND status = 'open';
                    """;
                Add(complete, "$now", Timestamp(now));
                Add(complete, "$organization", organizationId);
                Add(complete, "$workItem", current.WorkItemId);
                complete.ExecuteNonQuery();
            }

            var updated = ReadExceptionById(connection, transaction, organizationId, exceptionId)!;
            transaction.Commit();
            return updated;
        }
    }
}
