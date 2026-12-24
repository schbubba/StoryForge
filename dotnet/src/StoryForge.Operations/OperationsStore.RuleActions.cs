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

    private sealed record RuleActionContext(
        SqliteConnection Connection,
        SqliteTransaction Transaction,
        string OrganizationId,
        string RuleRunId,
        string RuleId,
        string IdentityId,
        OperationsActor Actor,
        RuleRunActionRequest Action,
        JsonElement Fields,
        JsonElement Target,
        DateTimeOffset Now);

    private sealed class RuleActionState
    {
        public RuleActionState(string targetType)
        {
            TargetType = targetType;
        }

        public string TargetType { get; set; }
        public string? TargetId { get; set; }
        public string? OperationId { get; set; }
        public string? WorkItemId { get; set; }
        public string? ProjectId { get; set; }
        public string? OutboxId { get; set; }
        public string? ReservationSetId { get; set; }
        public string ResultCode { get; set; } = "succeeded";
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
        var context = new RuleActionContext(
            connection,
            transaction,
            org,
            ruleRunId,
            ruleId,
            identityId,
            new OperationsActor("service", identityId),
            action,
            action.Fields,
            action.Target,
            now);
        var state = new RuleActionState(TargetTypeForAction(action.Kind));

        switch (action.Kind)
        {
            case "work_item.create":
            case "work_item.update":
            case "work_item.set_priority":
            case "work_item.set_due":
            case "work_item.transition":
            case "work_item.assign":
                ApplyRuleActionWorkItems(context, state);
                break;
            case "operation.transition":
                ApplyRuleActionOperation(context, state);
                break;
            case "record.update":
            case "record.transition":
                ApplyRuleActionRecord(context, state);
                break;
            case "commitment.create":
            case "commitment.change_due":
            case "commitment.fulfill":
            case "commitment.cancel":
                ApplyRuleActionCommitment(context, state);
                break;
            case "event.emit":
                ApplyRuleActionEvent(context, state);
                break;
            case "workflow.run.request":
                ApplyRuleActionWorkflow(context, state);
                break;
            case "reservation.request":
                ApplyRuleActionReservation(context, state);
                break;
            default:
                throw new OperationsValidationException("action.unknown");
        }

        var resultJson = JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["targetType"] = state.TargetType,
            ["targetId"] = state.TargetId,
            ["operationId"] = state.OperationId,
            ["workItemId"] = state.WorkItemId,
            ["projectId"] = state.ProjectId,
            ["outboxId"] = state.OutboxId,
            ["reservationSetId"] = state.ReservationSetId,
        }, OperationsJson.Options);
        return new RuleRunActionOutcomeRecord(
            action.Index,
            action.Kind,
            "succeeded",
            state.TargetType,
            state.TargetId,
            state.ResultCode,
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
