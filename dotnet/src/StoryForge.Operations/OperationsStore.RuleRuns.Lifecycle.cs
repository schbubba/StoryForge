using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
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
}
