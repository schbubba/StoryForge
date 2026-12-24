using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record RelativeReferenceResolution(
    DateTimeOffset? Instant,
    string SubjectType,
    string SubjectId,
    string? OperationId);

public sealed record TriggerRuntimeSettingsInput(
    string? CatchUpPolicy,
    int? CatchUpLimit,
    int? RetryMaxAttempts,
    int? RetryBaseSeconds);

public sealed record TriggerFireRecord(
    string TriggerFireId,
    string OrganizationId,
    string TriggerId,
    string ScheduledFor,
    string Status,
    string? RuleRunId,
    string? LeaseToken,
    string? FailureCode,
    string? Outcome,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record ClaimedTimeTriggerRecord(
    RuleRunRecord Run,
    RuleTriggerRecord Trigger);

public sealed partial class OperationsStore
{
    private const string TriggerColumns = """
        t.trigger_id, t.organization_id, t.rule_id, t.rule_version, t.kind,
        t.enabled, t.created_at, t.updated_at, t.status, t.next_due_at,
        t.last_fired_at, t.catch_up_policy, t.catch_up_limit,
        t.retry_max_attempts, t.retry_base_seconds, t.attempt_count,
        t.failure_code, t.last_outcome, t.claimed_by, t.claimed_at,
        t.claimed_scheduled_for, t.lease_token, t.lease_expires_at,
        t.scheduled_reference_at, t.last_skipped_count,
        t.last_skipped_first_for, t.last_skipped_last_for,
        t.catch_up_remaining
        """;
}
