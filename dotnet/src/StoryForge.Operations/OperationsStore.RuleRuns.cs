using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public static class RuleRunStatuses
{
    public const string Pending = "pending";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string NotMatched = "not_matched";
    public const string Failed = "failed";

    public static bool IsValid(string? value) =>
        value is Pending or Running or Succeeded or NotMatched or Failed;
}

public sealed record AutomationIdentityDesignationRecord(
    string OrganizationId,
    string ServiceIdentityId,
    string? DesignatedByUserId,
    DateTimeOffset DesignatedAt,
    DateTimeOffset UpdatedAt);

public sealed record RuleRunActionRecord(
    string RuleRunActionId,
    string RuleRunId,
    int ActionIndex,
    string ActionKind,
    string Status,
    string? TargetType,
    string? TargetId,
    string? ResultCode,
    string ResultJson,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record RuleRunRecord(
    string RuleRunId,
    string OrganizationId,
    string RuleId,
    int RuleVersion,
    string? TriggerId,
    string? EventId,
    long? EventSequence,
    string TriggerOrEventKey,
    DateTimeOffset StateReadAt,
    string Status,
    string? Outcome,
    string ActionResultsJson,
    int AttemptCount,
    string? FailureCode,
    string AutomationIdentityId,
    string? ClaimOwner,
    string? LeaseToken,
    DateTimeOffset? LeaseExpiresAt,
    string? ExceptionWorkItemId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<RuleRunActionRecord> Actions);

public sealed record RuleRunActionOutcomeRecord(
    int Index,
    string ActionKind,
    string Status,
    string? TargetType = null,
    string? TargetId = null,
    string? ResultCode = null,
    string ResultJson = "{}");

public sealed record RuleNotificationEmitResult(string? EventId, bool Created);

public sealed partial class OperationsStore
{
    private const string RuleRunColumns = """
        rule_run_id, organization_id, rule_id, rule_version, trigger_id,
        event_id, event_sequence, trigger_or_event_key, state_read_at,
        status, outcome, action_results_json, attempt_count, failure_code,
        automation_identity_id, claim_owner, lease_token, lease_expires_at,
        exception_work_item_id, created_at, updated_at
        """;

    public AutomationIdentityDesignationRecord? GetAutomationIdentityDesignation(
        string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, service_identity_id, designated_by_user_id,
                       designated_at, updated_at
                FROM automation_identity_designations
                WHERE organization_id = $organization;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new AutomationIdentityDesignationRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    ParseTimestamp(reader.GetString(3)),
                    ParseTimestamp(reader.GetString(4)))
                : null;
        }
    }

    public AutomationIdentityDesignationRecord SetAutomationIdentityDesignation(
        string organizationId,
        string serviceIdentityId,
        string? designatedByUserId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(serviceIdentityId, "serviceIdentityId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var existing = ReadAutomationDesignation(
                connection, transaction, organizationId);
            var designatedAt = existing?.DesignatedAt ?? now;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO automation_identity_designations (
                        organization_id, service_identity_id, designated_by_user_id,
                        designated_at, updated_at)
                    VALUES ($organization, $identity, $by, $designated, $updated)
                    ON CONFLICT(organization_id) DO UPDATE SET
                        service_identity_id = excluded.service_identity_id,
                        designated_by_user_id = excluded.designated_by_user_id,
                        designated_at = excluded.designated_at,
                        updated_at = excluded.updated_at;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$identity", serviceIdentityId);
                Add(command, "$by", designatedByUserId);
                Add(command, "$designated", Timestamp(designatedAt));
                Add(command, "$updated", Timestamp(now));
                command.ExecuteNonQuery();
            }

            var record = new AutomationIdentityDesignationRecord(
                organizationId, serviceIdentityId, designatedByUserId, designatedAt, now);
            transaction.Commit();
            return record;
        }
    }

    public bool ClearAutomationIdentityDesignation(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM automation_identity_designations
                WHERE organization_id = $organization;
                """;
            Add(command, "$organization", organizationId);
            return command.ExecuteNonQuery() > 0;
        }
    }

    public void RollbackAutomationIdentityDesignation(
        string organizationId,
        AutomationIdentityDesignationRecord? previous)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (previous is null)
            {
                using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM automation_identity_designations
                    WHERE organization_id = $organization;
                    """;
                Add(delete, "$organization", organizationId);
                delete.ExecuteNonQuery();
            }
            else
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText = """
                    INSERT INTO automation_identity_designations (
                        organization_id, service_identity_id, designated_by_user_id,
                        designated_at, updated_at)
                    VALUES ($organization, $identity, $by, $designated, $updated)
                    ON CONFLICT(organization_id) DO UPDATE SET
                        service_identity_id = excluded.service_identity_id,
                        designated_by_user_id = excluded.designated_by_user_id,
                        designated_at = excluded.designated_at,
                        updated_at = excluded.updated_at;
                    """;
                Add(restore, "$organization", organizationId);
                Add(restore, "$identity", previous.ServiceIdentityId);
                Add(restore, "$by", previous.DesignatedByUserId);
                Add(restore, "$designated", Timestamp(previous.DesignatedAt));
                Add(restore, "$updated", Timestamp(previous.UpdatedAt));
                restore.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    private static AutomationIdentityDesignationRecord? ReadAutomationDesignation(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, service_identity_id, designated_by_user_id,
                   designated_at, updated_at
            FROM automation_identity_designations
            WHERE organization_id = $organization;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new AutomationIdentityDesignationRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                ParseTimestamp(reader.GetString(3)),
                ParseTimestamp(reader.GetString(4)))
            : null;
    }

    /// <summary>
    /// Advances each organization's event cursor and creates one pending run per
    /// matching enabled event rule and event. The unique run key makes replay
    /// idempotent.
    /// </summary>
    public int EnqueueEventRuleRuns(DateTimeOffset now, int maxEventsPerOrganization = 200)
    {
        var limit = Math.Clamp(maxEventsPerOrganization, 1, 1000);
        var enqueued = 0;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organizations = new List<string>();
            using (var list = connection.CreateCommand())
            {
                list.Transaction = transaction;
                list.CommandText = """
                    SELECT DISTINCT organization_id FROM business_events
                    ORDER BY organization_id;
                    """;
                using var reader = list.ExecuteReader();
                while (reader.Read())
                {
                    organizations.Add(reader.GetString(0));
                }
            }

            foreach (var organizationId in organizations)
            {
                long lastSequence;
                using (var cursor = connection.CreateCommand())
                {
                    cursor.Transaction = transaction;
                    cursor.CommandText = """
                        SELECT last_sequence FROM rule_event_cursors
                        WHERE organization_id = $organization;
                        """;
                    Add(cursor, "$organization", organizationId);
                    lastSequence = cursor.ExecuteScalar() is long value ? value : 0;
                }

                var events = new List<BusinessEventRecord>();
                using (var query = connection.CreateCommand())
                {
                    query.Transaction = transaction;
                    query.CommandText = """
                        SELECT sequence, event_id, organization_id, event_type,
                               subject_type, subject_id, source, correlation_id,
                               event_key, payload_json, occurred_at, created_at
                        FROM business_events
                        WHERE organization_id = $organization AND sequence > $after
                        ORDER BY sequence
                        LIMIT $limit;
                        """;
                    Add(query, "$organization", organizationId);
                    Add(query, "$after", lastSequence);
                    Add(query, "$limit", limit);
                    using var reader = query.ExecuteReader();
                    while (reader.Read())
                    {
                        events.Add(new BusinessEventRecord(
                            reader.GetInt64(0),
                            reader.GetString(1),
                            reader.GetString(2),
                            reader.GetString(3),
                            reader.GetString(4),
                            reader.GetString(5),
                            reader.GetString(6),
                            reader.IsDBNull(7) ? null : reader.GetString(7),
                            reader.GetString(8),
                            reader.GetString(9),
                            ParseTimestamp(reader.GetString(10)),
                            ParseTimestamp(reader.GetString(11))));
                    }
                }

                if (events.Count == 0)
                {
                    continue;
                }

                var rules = LoadEnabledEventRules(connection, transaction, organizationId);
                foreach (var businessEvent in events)
                {
                    foreach (var rule in rules)
                    {
                        if (!RuleEventFilterMatches(rule.TriggerDefinition, businessEvent))
                        {
                            continue;
                        }

                        var runId = OperationsIds.NewRuleRun();
                        using var insert = connection.CreateCommand();
                        insert.Transaction = transaction;
                        insert.CommandText = """
                            INSERT INTO rule_runs (
                                rule_run_id, organization_id, rule_id, rule_version,
                                trigger_id, event_id, event_sequence,
                                trigger_or_event_key, state_read_at, status, outcome,
                                action_results_json, attempt_count, failure_code,
                                automation_identity_id, claim_owner, lease_token,
                                lease_expires_at, exception_work_item_id, created_at,
                                updated_at)
                            VALUES (
                                $run, $organization, $rule, $version,
                                $trigger, $event, $sequence,
                                $key, $stateRead, 'pending', NULL,
                                '[]', 0, NULL,
                                $identity, NULL, NULL,
                                NULL, NULL, $created,
                                $created)
                            ON CONFLICT (
                                organization_id, rule_id, rule_version, trigger_or_event_key)
                            DO NOTHING;
                            """;
                        Add(insert, "$run", runId);
                        Add(insert, "$organization", organizationId);
                        Add(insert, "$rule", rule.RuleId);
                        Add(insert, "$version", rule.Version);
                        Add(insert, "$trigger", rule.TriggerId);
                        Add(insert, "$event", businessEvent.EventId);
                        Add(insert, "$sequence", businessEvent.Sequence);
                        Add(insert, "$key", businessEvent.EventKey);
                        Add(insert, "$stateRead", Timestamp(now));
                        Add(insert, "$identity", rule.AutomationIdentityId);
                        Add(insert, "$created", Timestamp(now));
                        enqueued += insert.ExecuteNonQuery();
                    }
                }

                var nextSequence = events[^1].Sequence;
                using (var save = connection.CreateCommand())
                {
                    save.Transaction = transaction;
                    save.CommandText = """
                        INSERT INTO rule_event_cursors (
                            organization_id, last_sequence, updated_at)
                        VALUES ($organization, $sequence, $updated)
                        ON CONFLICT(organization_id) DO UPDATE SET
                            last_sequence = excluded.last_sequence,
                            updated_at = excluded.updated_at;
                        """;
                    Add(save, "$organization", organizationId);
                    Add(save, "$sequence", nextSequence);
                    Add(save, "$updated", Timestamp(now));
                    save.ExecuteNonQuery();
                }
            }

            transaction.Commit();
        }

        return enqueued;
    }

    public int RecoverExpiredRuleRuns(DateTimeOffset now)
    {
        var recovered = 0;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var expired = new List<(string RunId, string? Token)>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = """
                    SELECT rule_run_id, lease_token
                    FROM rule_runs
                    WHERE status = 'running'
                      AND (event_id IS NOT NULL OR trigger_id IS NULL)
                      AND lease_expires_at IS NOT NULL
                      AND lease_expires_at <= $now;
                    """;
                Add(select, "$now", Timestamp(now));
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    expired.Add((
                        reader.GetString(0),
                        reader.IsDBNull(1) ? null : reader.GetString(1)));
                }
            }

            foreach (var item in expired)
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE rule_runs
                    SET status = 'pending',
                        claim_owner = NULL,
                        lease_token = $newToken,
                        lease_expires_at = NULL,
                        updated_at = $updated
                    WHERE rule_run_id = $run
                      AND status = 'running'
                      AND ($oldToken IS NULL OR lease_token = $oldToken);
                    """;
                Add(update, "$newToken", Guid.NewGuid().ToString("N"));
                Add(update, "$updated", Timestamp(now));
                Add(update, "$run", item.RunId);
                Add(update, "$oldToken", item.Token);
                recovered += update.ExecuteNonQuery();
            }

            transaction.Commit();
        }

        return recovered;
    }

    public IReadOnlyList<RuleRunRecord> ClaimPendingRuleRuns(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20)
    {
        RequireIdentifier(leaseOwner, "leaseOwner");
        var bounded = Math.Clamp(limit, 1, 100);
        var claimed = new List<RuleRunRecord>();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var candidates = new List<(string RunId, string? Token)>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = """
                    SELECT rule_run_id, lease_token
                    FROM rule_runs
                    WHERE status = 'pending'
                      AND (event_id IS NOT NULL OR trigger_id IS NULL)
                    ORDER BY created_at, rule_run_id
                    LIMIT $limit;
                    """;
                Add(select, "$limit", bounded);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    candidates.Add((
                        reader.GetString(0),
                        reader.IsDBNull(1) ? null : reader.GetString(1)));
                }
            }

            foreach (var candidate in candidates)
            {
                var token = Guid.NewGuid().ToString("N");
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE rule_runs
                    SET status = 'running',
                        claim_owner = $owner,
                        lease_token = $token,
                        lease_expires_at = $expires,
                        attempt_count = attempt_count + 1,
                        updated_at = $updated
                    WHERE rule_run_id = $run
                      AND status = 'pending'
                      AND (event_id IS NOT NULL OR trigger_id IS NULL)
                      AND ($oldToken IS NULL OR lease_token = $oldToken);
                    """;
                Add(update, "$owner", leaseOwner);
                Add(update, "$token", token);
                Add(update, "$expires", Timestamp(leaseExpiresAt));
                Add(update, "$updated", Timestamp(now));
                Add(update, "$run", candidate.RunId);
                Add(update, "$oldToken", candidate.Token);
                if (update.ExecuteNonQuery() == 1)
                {
                    var record = ReadRuleRun(
                        connection, transaction, candidate.RunId, includeActions: false);
                    if (record is not null)
                    {
                        claimed.Add(record);
                    }
                }
            }

            transaction.Commit();
        }

        return claimed;
    }

    public RuleRunRecord? GetRuleRun(string organizationId, string ruleRunId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadRuleRunForOrganization(
                connection, null, organizationId, ruleRunId, includeActions: true);
        }
    }

    public IReadOnlyList<RuleRunRecord> ListRuleRuns(
        string organizationId,
        string? ruleId = null,
        string? status = null,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        if (ruleId is not null)
        {
            RequireIdentifier(ruleId, "ruleId");
        }

        if (status is not null && !RuleRunStatuses.IsValid(status))
        {
            throw new OperationsValidationException(
                "status must be pending, running, succeeded, not_matched or failed.");
        }

        var bounded = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {RuleRunColumns}
                FROM rule_runs
                WHERE organization_id = $organization
                  AND ($rule IS NULL OR rule_id = $rule)
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at DESC, rule_run_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$rule", ruleId);
            Add(command, "$status", status);
            Add(command, "$limit", bounded);
            var items = new List<RuleRunRecord>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    items.Add(ReadRuleRun(reader, []));
                }
            }

            return items
                .Select(item => item with
                {
                    Actions = ReadRuleRunActions(
                        connection, null, organizationId, item.RuleRunId),
                })
                .ToArray();
        }
    }

    public RuleRunRecord? CompleteRuleRun(
        string organizationId,
        string ruleRunId,
        string leaseToken,
        string status,
        string? outcome,
        string? failureCode,
        string? exceptionWorkItemId,
        IReadOnlyList<RuleRunActionOutcomeRecord> actions,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        RequireIdentifier(leaseToken, "leaseToken");
        if (status is not (RuleRunStatuses.Succeeded
            or RuleRunStatuses.NotMatched
            or RuleRunStatuses.Failed))
        {
            throw new OperationsValidationException(
                "A completed rule run must be succeeded, not_matched or failed.");
        }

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
            foreach (var action in actions)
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
                Add(insert, "$index", action.Index);
                Add(insert, "$kind", action.ActionKind);
                Add(insert, "$status", action.Status);
                Add(insert, "$targetType", action.TargetType);
                Add(insert, "$targetId", action.TargetId);
                Add(insert, "$resultCode", action.ResultCode);
                Add(insert, "$resultJson", action.ResultJson);
                Add(insert, "$created", Timestamp(now));
                Add(insert, "$updated", Timestamp(now));
                insert.ExecuteNonQuery();
                summaries.Add(new Dictionary<string, object?>
                {
                    ["index"] = action.Index,
                    ["actionKind"] = action.ActionKind,
                    ["status"] = action.Status,
                    ["targetType"] = action.TargetType,
                    ["targetId"] = action.TargetId,
                    ["resultCode"] = action.ResultCode,
                });
            }

            var actionResultsJson = JsonSerializer.Serialize(summaries, OperationsJson.Options);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE rule_runs
                    SET status = $status,
                        outcome = $outcome,
                        failure_code = $failure,
                        action_results_json = $results,
                        state_read_at = $read,
                        exception_work_item_id = COALESCE($exception, exception_work_item_id),
                        claim_owner = NULL,
                        lease_token = NULL,
                        lease_expires_at = NULL,
                        updated_at = $updated
                    WHERE organization_id = $organization
                      AND rule_run_id = $run
                      AND status = 'running'
                      AND lease_token = $token;
                    """;
                Add(update, "$status", status);
                Add(update, "$outcome", outcome);
                Add(update, "$failure", failureCode);
                Add(update, "$results", actionResultsJson);
                Add(update, "$read", Timestamp(now));
                Add(update, "$exception", exceptionWorkItemId);
                Add(update, "$updated", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$run", ruleRunId);
                Add(update, "$token", leaseToken);
                update.ExecuteNonQuery();
            }

            var completed = ReadRuleRunForOrganization(
                connection, transaction, organizationId, ruleRunId, includeActions: true);
            transaction.Commit();
            return completed;
        }
    }

    public RuleRunRecord? RetryRuleRun(
        string organizationId,
        string ruleRunId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE rule_runs
                    SET status = 'pending',
                        outcome = NULL,
                        failure_code = NULL,
                        claim_owner = NULL,
                        lease_token = $token,
                        lease_expires_at = NULL,
                        updated_at = $updated
                    WHERE organization_id = $organization
                      AND rule_run_id = $run
                      AND status = 'failed'
                      AND (event_id IS NOT NULL OR trigger_id IS NULL);
                    """;
                Add(update, "$token", Guid.NewGuid().ToString("N"));
                Add(update, "$updated", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$run", ruleRunId);
                if (update.ExecuteNonQuery() != 1)
                {
                    transaction.Commit();
                    return null;
                }
            }

            var record = ReadRuleRunForOrganization(
                connection, transaction, organizationId, ruleRunId, includeActions: true);
            transaction.Commit();
            return record;
        }
    }

    public bool SetRuleRunExceptionWorkItem(
        string organizationId,
        string ruleRunId,
        string workItemId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE rule_runs
                SET exception_work_item_id = $workItem, updated_at = $updated
                WHERE organization_id = $organization
                  AND rule_run_id = $run
                  AND exception_work_item_id IS NULL;
                """;
            Add(command, "$workItem", workItemId);
            Add(command, "$updated", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$run", ruleRunId);
            return command.ExecuteNonQuery() > 0;
        }
    }

    public BusinessEventRecord? GetBusinessEvent(string organizationId, string eventId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(eventId, "eventId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT sequence, event_id, organization_id, event_type,
                       subject_type, subject_id, source, correlation_id,
                       event_key, payload_json, occurred_at, created_at
                FROM business_events
                WHERE organization_id = $organization AND event_id = $event;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$event", eventId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new BusinessEventRecord(
                    reader.GetInt64(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.GetString(8),
                    reader.GetString(9),
                    ParseTimestamp(reader.GetString(10)),
                    ParseTimestamp(reader.GetString(11)))
                : null;
        }
    }

    public string? FindRecordOperationId(string organizationId, string recordId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(recordId, "recordId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT operation_id FROM records
                WHERE organization_id = $organization AND record_id = $record;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$record", recordId);
            return command.ExecuteScalar() as string;
        }
    }

    public string? FindCommitmentOperationId(string organizationId, string commitmentId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(commitmentId, "commitmentId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT operation_id FROM commitments
                WHERE organization_id = $organization AND commitment_id = $commitment;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$commitment", commitmentId);
            return command.ExecuteScalar() as string;
        }
    }

    public RuleNotificationEmitResult EmitRuleNotificationEvent(
        string organizationId,
        string subjectType,
        string subjectId,
        string conditionKey,
        string attentionType,
        string severity,
        string ruleId,
        string ruleRunId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        RequireEventReference(conditionKey, "conditionKey");
        RequireEventReference(attentionType, "attentionType");
        if (!RuleNotificationValues.IsValidSeverity(severity))
        {
            throw new OperationsValidationException(
                "severity must be low, normal, high or urgent.");
        }

        RequireIdentifier(ruleId, "ruleId");
        RequireIdentifier(ruleRunId, "ruleRunId");
        var eventKey = $"notif:{conditionKey}:{subjectType}:{subjectId}";
        if (eventKey.Length > 256)
        {
            throw new OperationsValidationException("The notification event key is too long.");
        }

        var payloadJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["conditionKey"] = conditionKey,
            ["attentionType"] = attentionType,
            ["severity"] = severity,
            ["ruleId"] = ruleId,
            ["ruleRunId"] = ruleRunId,
        }, OperationsJson.Options);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var eventId = InsertBusinessEvent(
                connection,
                transaction,
                organizationId,
                "notification.requested",
                subjectType,
                subjectId,
                BusinessEventSources.Internal,
                ruleRunId,
                eventKey,
                payloadJson,
                now);
            transaction.Commit();
            return new RuleNotificationEmitResult(eventId, eventId is not null);
        }
    }

    public OutboxRunRequestCreateResult? CreateRuleRunRequest(
        string organizationId,
        string ruleRunId,
        int actionIndex,
        string projectId,
        string workflowId,
        string workflowVersion,
        string inputsJson,
        string serviceIdentityId,
        string? operationId,
        string? workItemId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(ruleRunId, "ruleRunId");
        var project = RequireRunToken(projectId, "projectId");
        var workflow = RequireRunToken(workflowId, "workflowId");
        var version = RequireRunToken(workflowVersion, "workflowVersion");
        var inputs = NormalizeRunJson(inputsJson, "inputs", allowNull: false)!;
        RequireIdentifier(serviceIdentityId, "serviceIdentityId");
        var op = OptionalIdentifier(operationId, "operationId");
        var work = OptionalIdentifier(workItemId, "workItemId");
        var requestKey = $"rule:{ruleRunId}:{actionIndex}";
        var outboxId = OperationsIds.NewOutboxRequest();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var ownerCheck = connection.CreateCommand())
            {
                ownerCheck.Transaction = transaction;
                ownerCheck.CommandText = """
                    SELECT 1 FROM rule_runs
                    WHERE organization_id = $organization AND rule_run_id = $run;
                    """;
                Add(ownerCheck, "$organization", organizationId);
                Add(ownerCheck, "$run", ruleRunId);
                if (ownerCheck.ExecuteScalar() is null)
                {
                    transaction.Commit();
                    return null;
                }
            }

            if (ReadOutboxByRequestKey(
                    connection, transaction, organizationId, requestKey) is { } existing)
            {
                transaction.Commit();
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
                        $organization, $outbox, 'operation', $source,
                        $operation, $workItem, $project, $workflow,
                        $version, $inputs, NULL, NULL,
                        NULL, $requestKey, 'service', $actor,
                        $actorName, NULL, $actorService,
                        NULL, '["read","run"]', 'pending', 0,
                        NULL, NULL, $now,
                        NULL, NULL, $now, $now, NULL);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$outbox", outboxId);
                Add(insert, "$source", ruleRunId);
                Add(insert, "$operation", op);
                Add(insert, "$workItem", work);
                Add(insert, "$project", project);
                Add(insert, "$workflow", workflow);
                Add(insert, "$version", version);
                Add(insert, "$inputs", inputs);
                Add(insert, "$requestKey", requestKey);
                Add(insert, "$actor", serviceIdentityId);
                Add(insert, "$actorName", serviceIdentityId);
                Add(insert, "$actorService", serviceIdentityId);
                Add(insert, "$now", Timestamp(now));
                insert.ExecuteNonQuery();
            }

            var created = ReadOutboxRow(connection, transaction, organizationId, outboxId)!;
            transaction.Commit();
            return new OutboxRunRequestCreateResult(created, true, null, null);
        }
    }

    private sealed record EnabledEventRule(
        string RuleId,
        int Version,
        string TriggerId,
        string AutomationIdentityId,
        RuleTriggerDefinition TriggerDefinition);

    private static List<EnabledEventRule> LoadEnabledEventRules(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId)
    {
        var rules = new List<EnabledEventRule>();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT r.rule_id, r.current_version, t.trigger_id,
                   rv.automation_identity_id, rv.trigger_json
            FROM rules r
            JOIN rule_versions rv
              ON rv.organization_id = r.organization_id
             AND rv.rule_id = r.rule_id
             AND rv.version = r.current_version
            JOIN triggers t
              ON t.organization_id = r.organization_id
             AND t.rule_id = r.rule_id
             AND t.rule_version = r.current_version
            WHERE r.organization_id = $organization
              AND r.status = 'enabled'
              AND t.kind = 'event'
              AND t.enabled = 1
            ORDER BY r.rule_id;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            RuleTriggerDefinition? trigger = null;
            try
            {
                trigger = JsonSerializer.Deserialize<RuleTriggerDefinition>(
                    reader.GetString(4), RuleJson.Options);
            }
            catch (JsonException)
            {
            }

            if (trigger is null
                || !string.Equals(
                    trigger.Kind, RuleTriggerKinds.Event, StringComparison.Ordinal))
            {
                continue;
            }

            rules.Add(new EnabledEventRule(
                reader.GetString(0),
                reader.GetInt32(1),
                reader.GetString(2),
                reader.GetString(3),
                trigger));
        }

        return rules;
    }

    private static bool RuleEventFilterMatches(
        RuleTriggerDefinition trigger,
        BusinessEventRecord businessEvent)
    {
        if (!string.Equals(trigger.EventType, businessEvent.EventType, StringComparison.Ordinal))
        {
            return false;
        }

        if (trigger.Source is not null
            && !string.Equals(trigger.Source, businessEvent.Source, StringComparison.Ordinal))
        {
            return false;
        }

        return trigger.SubjectType is null
            || string.Equals(
                trigger.SubjectType, businessEvent.SubjectType, StringComparison.Ordinal);
    }

    private static RuleRunRecord? ReadRuleRunForOrganization(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string ruleRunId,
        bool includeActions)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {RuleRunColumns}
            FROM rule_runs
            WHERE organization_id = $organization AND rule_run_id = $run;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$run", ruleRunId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var record = ReadRuleRun(
            reader,
            includeActions
                ? ReadRuleRunActions(
                    connection, transaction, organizationId, ruleRunId)
                : []);
        reader.Close();
        return record;
    }

    private static RuleRunRecord? ReadRuleRun(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string ruleRunId,
        bool includeActions)
    {
        string organizationId;
        RuleRunRecord record;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"""
                SELECT {RuleRunColumns}
                FROM rule_runs
                WHERE rule_run_id = $run;
                """;
            Add(command, "$run", ruleRunId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            organizationId = reader.GetString(1);
            record = ReadRuleRun(reader, []);
        }

        return includeActions
            ? record with
            {
                Actions = ReadRuleRunActions(connection, transaction, organizationId, ruleRunId),
            }
            : record;
    }

    private static IReadOnlyList<RuleRunActionRecord> ReadRuleRunActions(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string ruleRunId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT rule_run_action_id, rule_run_id, action_index, action_kind,
                   status, target_type, target_id, result_code, result_json,
                   created_at, updated_at
            FROM rule_run_actions
            WHERE organization_id = $organization AND rule_run_id = $run
            ORDER BY action_index;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$run", ruleRunId);
        using var reader = command.ExecuteReader();
        var actions = new List<RuleRunActionRecord>();
        while (reader.Read())
        {
            actions.Add(new RuleRunActionRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetString(8),
                ParseTimestamp(reader.GetString(9)),
                ParseTimestamp(reader.GetString(10))));
        }

        return actions;
    }

    private static RuleRunRecord ReadRuleRun(
        SqliteDataReader reader,
        IReadOnlyList<RuleRunActionRecord> actions) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetInt64(6),
            reader.GetString(7),
            ParseTimestamp(reader.GetString(8)),
            reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.GetString(11),
            reader.GetInt32(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.IsDBNull(17) ? null : ParseTimestamp(reader.GetString(17)),
            reader.IsDBNull(18) ? null : reader.GetString(18),
            ParseTimestamp(reader.GetString(19)),
            ParseTimestamp(reader.GetString(20)),
            actions);
}
