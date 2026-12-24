using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public RuleTriggerRecord? CompleteTimeTriggerSuccess(
        string organizationId,
        string triggerId,
        string leaseToken,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        RequireIdentifier(leaseToken, "leaseToken");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var trigger = ReadTriggerById(connection, transaction, organizationId, triggerId);
            if (trigger is null
                || trigger.Status is not (TriggerStatuses.Due or TriggerStatuses.Running)
                || !string.Equals(trigger.LeaseToken, leaseToken, StringComparison.Ordinal)
                || trigger.LeaseExpiresAt is null
                || trigger.LeaseExpiresAt <= now)
            {
                return null;
            }

            var fire = FindFireByRunOrSlot(
                connection, transaction, organizationId, trigger, runId: null);
            var run = fire?.RuleRunId is null
                ? null
                : ReadRuleRun(connection, transaction, fire.RuleRunId, includeActions: false);
            if (fire is null
                || run is null
                || run.Status is not (RuleRunStatuses.Succeeded or RuleRunStatuses.NotMatched))
            {
                return null;
            }

            FinalizeSuccessInTransaction(connection, transaction, trigger, fire, run, now);
            var updated = ReadTriggerById(connection, transaction, organizationId, triggerId);
            transaction.Commit();
            return updated;
        }
    }

    public RuleTriggerRecord? CompleteTimeTriggerFailure(
        string organizationId,
        string triggerId,
        string leaseToken,
        string failureCode,
        bool retryable,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        RequireIdentifier(leaseToken, "leaseToken");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var trigger = ReadTriggerById(connection, transaction, organizationId, triggerId);
            if (trigger is null
                || trigger.Status is not (TriggerStatuses.Due or TriggerStatuses.Running)
                || !string.Equals(trigger.LeaseToken, leaseToken, StringComparison.Ordinal)
                || trigger.LeaseExpiresAt is null
                || trigger.LeaseExpiresAt <= now)
            {
                return null;
            }

            var fire = FindFireByRunOrSlot(
                connection, transaction, organizationId, trigger, runId: null);
            var run = fire?.RuleRunId is null
                ? null
                : ReadRuleRun(connection, transaction, fire.RuleRunId, includeActions: false);
            if (fire is null || run is null)
            {
                return null;
            }

            FinalizeFailureInTransaction(
                connection, transaction, trigger, fire, run, failureCode, retryable, now);
            var updated = ReadTriggerById(connection, transaction, organizationId, triggerId);
            transaction.Commit();
            return updated;
        }
    }

    public RuleTriggerRecord? CompleteTimeTriggerReferenceSkipped(
        string organizationId,
        string triggerId,
        string leaseToken,
        string failureCode,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        RequireIdentifier(leaseToken, "leaseToken");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var trigger = ReadTriggerById(connection, transaction, organizationId, triggerId);
            if (trigger is null
                || trigger.Status is not (TriggerStatuses.Due or TriggerStatuses.Running)
                || !string.Equals(trigger.LeaseToken, leaseToken, StringComparison.Ordinal)
                || trigger.LeaseExpiresAt is null
                || trigger.LeaseExpiresAt <= now)
            {
                return null;
            }

            var fire = FindFireByRunOrSlot(
                connection, transaction, organizationId, trigger, runId: null);
            if (fire is null)
            {
                return null;
            }

            FinalizeReferenceSkipInTransaction(
                connection, transaction, trigger, fire, failureCode, now);
            var updated = ReadTriggerById(connection, transaction, organizationId, triggerId);
            transaction.Commit();
            return updated;
        }
    }

    private static void FinalizeExistingFire(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RuleTriggerRecord trigger,
        TriggerFireRecord fire,
        DateTimeOffset? nextDue,
        DateTimeOffset now)
    {
        var run = fire.RuleRunId is null
            ? null
            : ReadRuleRun(connection, transaction, fire.RuleRunId, includeActions: false);
        if (run is not null
            && run.Status is RuleRunStatuses.Succeeded or RuleRunStatuses.NotMatched)
        {
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE triggers
                SET status = $status,
                    next_due_at = $nextDue,
                    last_fired_at = $now,
                    last_outcome = $outcome,
                    failure_code = NULL,
                    attempt_count = 0,
                    claimed_by = NULL,
                    claimed_at = NULL,
                    claimed_scheduled_for = NULL,
                    lease_token = NULL,
                    lease_expires_at = NULL,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(update, "$status",
                RuleTimeSchedules.IsRecurring(trigger.Definition)
                    ? TriggerStatuses.Scheduled
                    : TriggerStatuses.Succeeded);
            Add(update, "$nextDue", nextDue is { } due ? Timestamp(due) : null);
            Add(update, "$now", Timestamp(now));
            Add(update, "$outcome", run.Outcome ?? "succeeded");
            Add(update, "$organization", trigger.OrganizationId);
            Add(update, "$trigger", trigger.TriggerId);
            update.ExecuteNonQuery();
            return;
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE triggers
                SET status = 'failed',
                    next_due_at = NULL,
                    failure_code = $failure,
                    last_outcome = 'failed',
                    claimed_by = NULL,
                    claimed_at = NULL,
                    claimed_scheduled_for = $slot,
                    lease_token = NULL,
                    lease_expires_at = NULL,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(update, "$failure", fire.FailureCode ?? "slot.already_resolved");
            Add(update, "$slot", fire.ScheduledFor);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", trigger.OrganizationId);
            Add(update, "$trigger", trigger.TriggerId);
            update.ExecuteNonQuery();
        }
    }

    private static TriggerFireRecord InsertFireForRun(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RuleTriggerRecord trigger,
        string canonical,
        RuleRunRecord run,
        DateTimeOffset now)
    {
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO trigger_fires (
                    trigger_fire_id, organization_id, trigger_id, scheduled_for,
                    status, rule_run_id, lease_token, failure_code, outcome,
                    created_at, updated_at)
                VALUES (
                    $fire, $organization, $trigger, $slot,
                    'claimed', $run, NULL, NULL, NULL, $now, $now)
                ON CONFLICT (trigger_id, scheduled_for) DO NOTHING;
                """;
            Add(insert, "$fire", OperationsIds.NewTriggerFire());
            Add(insert, "$organization", trigger.OrganizationId);
            Add(insert, "$trigger", trigger.TriggerId);
            Add(insert, "$slot", canonical);
            Add(insert, "$run", run.RuleRunId);
            Add(insert, "$now", Timestamp(now));
            insert.ExecuteNonQuery();
        }

        return ReadTriggerFire(connection, transaction, trigger.TriggerId, canonical)
            ?? throw new OperationsConflictException("The trigger fire could not be read.");
    }

    private static void FinalizeSuccessInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RuleTriggerRecord trigger,
        TriggerFireRecord fire,
        RuleRunRecord run,
        DateTimeOffset now)
    {
        var status = string.Equals(run.Status, RuleRunStatuses.Succeeded, StringComparison.Ordinal)
            ? "succeeded"
            : "not_matched";
        using (var updateFire = connection.CreateCommand())
        {
            updateFire.Transaction = transaction;
            updateFire.CommandText = """
                UPDATE trigger_fires
                SET status = $status,
                    outcome = $outcome,
                    failure_code = NULL,
                    lease_token = NULL,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_fire_id = $fire;
                """;
            Add(updateFire, "$status", status);
            Add(updateFire, "$outcome", run.Outcome);
            Add(updateFire, "$now", Timestamp(now));
            Add(updateFire, "$organization", trigger.OrganizationId);
            Add(updateFire, "$fire", fire.TriggerFireId);
            updateFire.ExecuteNonQuery();
        }

        var recurring = RuleTimeSchedules.IsRecurring(trigger.Definition);
        var nextDue = recurring
            ? trigger.NextDueAt
                ?? RuleTimeSchedules.NextRecurringSlot(
                    trigger.Definition, ParseTimestamp(fire.ScheduledFor))
            : null;
        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE triggers
                SET status = $status,
                    next_due_at = $nextDue,
                    last_fired_at = $now,
                    last_outcome = $outcome,
                    failure_code = NULL,
                    attempt_count = 0,
                    claimed_by = NULL,
                    claimed_at = NULL,
                    claimed_scheduled_for = NULL,
                    lease_token = NULL,
                    lease_expires_at = NULL,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(update, "$status", recurring
                ? TriggerStatuses.Scheduled
                : TriggerStatuses.Succeeded);
            Add(update, "$nextDue", nextDue is { } due ? Timestamp(due) : null);
            Add(update, "$now", Timestamp(now));
            Add(update, "$outcome", run.Outcome ?? "succeeded");
            Add(update, "$organization", trigger.OrganizationId);
            Add(update, "$trigger", trigger.TriggerId);
            update.ExecuteNonQuery();
        }

        InsertBusinessEvent(
            connection,
            transaction,
            trigger.OrganizationId,
            "trigger.fired",
            "trigger",
            trigger.TriggerId,
            BusinessEventSources.Internal,
            run.RuleRunId,
            $"trigger:{trigger.TriggerId}:{fire.ScheduledFor}:trigger.fired",
            JsonSerializer.Serialize(
                new Dictionary<string, object?>
                {
                    ["ruleRunId"] = run.RuleRunId,
                    ["outcome"] = run.Outcome ?? "succeeded",
                },
                OperationsJson.Options),
            now,
            now);
    }

    private static void FinalizeReferenceSkipInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RuleTriggerRecord trigger,
        TriggerFireRecord fire,
        string failureCode,
        DateTimeOffset now)
    {
        using (var updateFire = connection.CreateCommand())
        {
            updateFire.Transaction = transaction;
            updateFire.CommandText = """
                UPDATE trigger_fires
                SET status = 'skipped',
                    outcome = 'reference_skipped',
                    failure_code = $failure,
                    lease_token = NULL,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_fire_id = $fire;
                """;
            Add(updateFire, "$failure", failureCode);
            Add(updateFire, "$now", Timestamp(now));
            Add(updateFire, "$organization", trigger.OrganizationId);
            Add(updateFire, "$fire", fire.TriggerFireId);
            updateFire.ExecuteNonQuery();
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE triggers
                SET status = 'cancelled',
                    next_due_at = NULL,
                    last_outcome = 'skipped',
                    failure_code = $failure,
                    attempt_count = 0,
                    claimed_by = NULL,
                    claimed_at = NULL,
                    claimed_scheduled_for = NULL,
                    lease_token = NULL,
                    lease_expires_at = NULL,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(update, "$failure", failureCode);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", trigger.OrganizationId);
            Add(update, "$trigger", trigger.TriggerId);
            update.ExecuteNonQuery();
        }
    }

    private static void FinalizeFailureInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RuleTriggerRecord trigger,
        TriggerFireRecord fire,
        RuleRunRecord run,
        string failureCode,
        bool retryable,
        DateTimeOffset now)
    {
        using (var updateFire = connection.CreateCommand())
        {
            updateFire.Transaction = transaction;
            updateFire.CommandText = """
                UPDATE trigger_fires
                SET status = 'failed',
                    outcome = 'failed',
                    failure_code = $failure,
                    lease_token = NULL,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_fire_id = $fire;
                """;
            Add(updateFire, "$failure", failureCode);
            Add(updateFire, "$now", Timestamp(now));
            Add(updateFire, "$organization", trigger.OrganizationId);
            Add(updateFire, "$fire", fire.TriggerFireId);
            updateFire.ExecuteNonQuery();
        }

        var attempts = trigger.AttemptCount + 1;
        var canRetry = retryable && attempts < trigger.RetryMaxAttempts;
        DateTimeOffset? nextDue = null;
        if (canRetry)
        {
            var backoff = trigger.RetryBaseSeconds
                * (long)Math.Pow(2, Math.Min(attempts - 1, 10));
            backoff = Math.Min(backoff, RuleTimeSchedules.MaxRetryBackoffSeconds);
            nextDue = now.AddSeconds(backoff);
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE triggers
                SET status = 'failed',
                    next_due_at = $nextDue,
                    last_fired_at = $now,
                    last_outcome = 'failed',
                    failure_code = $failure,
                    attempt_count = $attempts,
                    claimed_by = NULL,
                    claimed_at = NULL,
                    claimed_scheduled_for = $slot,
                    lease_token = NULL,
                    lease_expires_at = NULL,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(update, "$nextDue", nextDue is { } due ? Timestamp(due) : null);
            Add(update, "$now", Timestamp(now));
            Add(update, "$failure", failureCode);
            Add(update, "$attempts", attempts);
            Add(update, "$slot", fire.ScheduledFor);
            Add(update, "$organization", trigger.OrganizationId);
            Add(update, "$trigger", trigger.TriggerId);
            update.ExecuteNonQuery();
        }

        if (attempts == 1)
        {
            InsertBusinessEvent(
                connection,
                transaction,
                trigger.OrganizationId,
                "trigger.failed",
                "trigger",
                trigger.TriggerId,
                BusinessEventSources.Internal,
                run.RuleRunId,
                $"trigger:{trigger.TriggerId}:{fire.ScheduledFor}:trigger.failed",
                JsonSerializer.Serialize(
                    new Dictionary<string, object?>
                    {
                        ["ruleRunId"] = run.RuleRunId,
                        ["reasonCode"] = failureCode,
                    },
                    OperationsJson.Options),
                now,
                now);
        }
    }

    private static void RecordSkippedSlotRange(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RuleTriggerRecord trigger,
        string policy,
        DateTimeOffset first,
        DateTimeOffset last,
        long count,
        DateTimeOffset now)
    {
        if (count <= 0)
        {
            return;
        }

        var payload = JsonSerializer.Serialize(
            new Dictionary<string, object?>
            {
                ["policy"] = policy,
                ["skippedCount"] = count,
                ["firstSkippedFor"] = RuleTimeSchedules.Canonical(first),
                ["lastSkippedFor"] = RuleTimeSchedules.Canonical(last),
            },
            OperationsJson.Options);
        InsertBusinessEvent(
            connection,
            transaction,
            trigger.OrganizationId,
            "trigger.slot_skipped",
            "trigger",
            trigger.TriggerId,
            BusinessEventSources.Internal,
            null,
            $"trigger:{trigger.TriggerId}:{RuleTimeSchedules.Canonical(last)}:trigger.slot_skipped",
            payload,
            now,
            now);
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE triggers
            SET last_skipped_count = $count,
                last_skipped_first_for = $first,
                last_skipped_last_for = $last,
                updated_at = $now
            WHERE organization_id = $organization AND trigger_id = $trigger;
            """;
        Add(update, "$count", (int)Math.Min(count, int.MaxValue));
        Add(update, "$first", Timestamp(first));
        Add(update, "$last", Timestamp(last));
        Add(update, "$now", Timestamp(now));
        Add(update, "$organization", trigger.OrganizationId);
        Add(update, "$trigger", trigger.TriggerId);
        update.ExecuteNonQuery();
    }

    private static void AdvanceTriggerWithoutFire(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RuleTriggerRecord trigger,
        DateTimeOffset nextDue,
        DateTimeOffset now)
    {
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE triggers
            SET next_due_at = $nextDue,
                updated_at = $now
            WHERE organization_id = $organization AND trigger_id = $trigger;
            """;
        Add(update, "$nextDue", Timestamp(nextDue));
        Add(update, "$now", Timestamp(now));
        Add(update, "$organization", trigger.OrganizationId);
        Add(update, "$trigger", trigger.TriggerId);
        update.ExecuteNonQuery();
    }
}
