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
}
