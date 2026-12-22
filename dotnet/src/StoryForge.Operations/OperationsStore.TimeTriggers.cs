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

    public RelativeReferenceResolution? ResolveRelativeReference(
        string organizationId,
        RuleRecord rule)
    {
        ArgumentNullException.ThrowIfNull(rule);
        var definition = rule.Trigger.Definition;
        if (!RuleTimeSchedules.IsRelative(definition))
        {
            return null;
        }

        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            return ResolveRelativeReference(
                connection,
                null,
                organizationId,
                definition,
                rule.Actions,
                rule.Conditions);
        }
    }

    public RuleTriggerRecord? SetTriggerRuntimeSettings(
        string organizationId,
        string triggerId,
        TriggerRuntimeSettingsInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadTriggerById(connection, transaction, organizationId, triggerId);
            if (current is null)
            {
                return null;
            }

            if (!string.Equals(current.Kind, RuleTriggerKinds.Time, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    "Runtime schedule settings apply only to time triggers.",
                    "operations.trigger-invalid");
            }

            EnsureUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var policy = current.CatchUpPolicy;
            if (input.CatchUpPolicy is not null)
            {
                var clean = input.CatchUpPolicy.Trim();
                if (!TriggerCatchUpPolicies.IsValid(clean))
                {
                    throw new OperationsValidationException(
                        "catchUpPolicy must be latest, skip or all.",
                        "operations.trigger-invalid");
                }

                policy = clean;
            }

            var limit = current.CatchUpLimit;
            if (input.CatchUpLimit is not null)
            {
                if (input.CatchUpLimit < 1 || input.CatchUpLimit > 100)
                {
                    throw new OperationsValidationException(
                        "catchUpLimit must be between 1 and 100.",
                        "operations.trigger-invalid");
                }

                limit = input.CatchUpLimit.Value;
            }

            var maxAttempts = current.RetryMaxAttempts;
            if (input.RetryMaxAttempts is not null)
            {
                if (input.RetryMaxAttempts < 1 || input.RetryMaxAttempts > 10)
                {
                    throw new OperationsValidationException(
                        "retryMaxAttempts must be between 1 and 10.",
                        "operations.trigger-invalid");
                }

                maxAttempts = input.RetryMaxAttempts.Value;
            }

            var baseSeconds = current.RetryBaseSeconds;
            if (input.RetryBaseSeconds is not null)
            {
                if (input.RetryBaseSeconds < 1 || input.RetryBaseSeconds > 300)
                {
                    throw new OperationsValidationException(
                        "retryBaseSeconds must be between 1 and 300.",
                        "operations.trigger-invalid");
                }

                baseSeconds = input.RetryBaseSeconds.Value;
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE triggers
                    SET catch_up_policy = $policy,
                        catch_up_limit = $limit,
                        retry_max_attempts = $attempts,
                        retry_base_seconds = $base,
                        updated_at = $updated
                    WHERE organization_id = $organization AND trigger_id = $trigger;
                    """;
                Add(update, "$policy", policy);
                Add(update, "$limit", limit);
                Add(update, "$attempts", maxAttempts);
                Add(update, "$base", baseSeconds);
                Add(update, "$updated", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$trigger", triggerId);
                update.ExecuteNonQuery();
            }

            var updated = ReadTriggerById(connection, transaction, organizationId, triggerId);
            transaction.Commit();
            return updated;
        }
    }

    public RuleTriggerRecord? RetryTimeTrigger(
        string organizationId,
        string triggerId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadTriggerById(connection, transaction, organizationId, triggerId);
            if (current is null)
            {
                return null;
            }

            if (!string.Equals(current.Kind, RuleTriggerKinds.Time, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    "Only a time trigger can be retried.",
                    "operations.trigger-invalid");
            }

            if (!string.Equals(current.Status, TriggerStatuses.Failed, StringComparison.Ordinal))
            {
                return null;
            }

            if (current.ClaimedScheduledFor is null)
            {
                var parts = LoadRuleVersionParts(
                    connection, transaction, organizationId, current.RuleId, current.RuleVersion);
                InitializeTriggerSchedule(
                    connection,
                    transaction,
                    organizationId,
                    current.TriggerId,
                    current.RuleId,
                    current.RuleVersion,
                    parts.Definition,
                    parts.Actions,
                    parts.Conditions,
                    enabled: true,
                    now);
            }
            else
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE triggers
                    SET next_due_at = $now,
                        updated_at = $now
                    WHERE organization_id = $organization AND trigger_id = $trigger
                      AND status = 'failed';
                    """;
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$trigger", triggerId);
                update.ExecuteNonQuery();
            }

            var updated = ReadTriggerById(connection, transaction, organizationId, triggerId);
            transaction.Commit();
            return updated;
        }
    }

    public void RestoreTriggerRuntimeState(
        string organizationId,
        string triggerId,
        RuleTriggerRecord previous)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE triggers
                SET enabled = $enabled,
                    status = $status,
                    next_due_at = $nextDue,
                    last_fired_at = $lastFired,
                    catch_up_policy = $policy,
                    catch_up_limit = $limit,
                    retry_max_attempts = $attempts,
                    retry_base_seconds = $base,
                    claimed_by = $claimedBy,
                    claimed_at = $claimedAt,
                    claimed_scheduled_for = $claimedSlot,
                    lease_token = $leaseToken,
                    lease_expires_at = $leaseExpires,
                    attempt_count = $attemptCount,
                    failure_code = $failure,
                    last_outcome = $outcome,
                    scheduled_reference_at = $referenceAt,
                    last_skipped_count = $skippedCount,
                    last_skipped_first_for = $skippedFirst,
                    last_skipped_last_for = $skippedLast,
                    catch_up_remaining = $remaining,
                    updated_at = $updated
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(command, "$enabled", previous.Enabled ? 1 : 0);
            Add(command, "$status", previous.Status);
            Add(command, "$nextDue", previous.NextDueAt is { } due ? Timestamp(due) : null);
            Add(command, "$lastFired",
                previous.LastFiredAt is { } fired ? Timestamp(fired) : null);
            Add(command, "$policy", previous.CatchUpPolicy);
            Add(command, "$limit", previous.CatchUpLimit);
            Add(command, "$attempts", previous.RetryMaxAttempts);
            Add(command, "$base", previous.RetryBaseSeconds);
            Add(command, "$claimedBy", previous.ClaimedBy);
            Add(command, "$claimedAt",
                previous.ClaimedAt is { } claimedAt ? Timestamp(claimedAt) : null);
            Add(command, "$claimedSlot",
                previous.ClaimedScheduledFor is { } slot ? Timestamp(slot) : null);
            Add(command, "$leaseToken", previous.LeaseToken);
            Add(command, "$leaseExpires",
                previous.LeaseExpiresAt is { } expires ? Timestamp(expires) : null);
            Add(command, "$attemptCount", previous.AttemptCount);
            Add(command, "$failure", previous.FailureCode);
            Add(command, "$outcome", previous.LastOutcome);
            Add(command, "$referenceAt",
                previous.ScheduledReferenceAt is { } reference ? Timestamp(reference) : null);
            Add(command, "$skippedCount", previous.LastSkippedCount);
            Add(command, "$skippedFirst",
                previous.LastSkippedFirstFor is { } first ? Timestamp(first) : null);
            Add(command, "$skippedLast",
                previous.LastSkippedLastFor is { } last ? Timestamp(last) : null);
            Add(command, "$remaining", previous.CatchUpRemaining);
            Add(command, "$updated", Timestamp(previous.UpdatedAt));
            Add(command, "$organization", organizationId);
            Add(command, "$trigger", triggerId);
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<ClaimedTimeTriggerRecord> ClaimDueTimeTriggers(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20)
    {
        RequireIdentifier(leaseOwner, "leaseOwner");
        var bounded = Math.Clamp(limit, 1, 100);
        var claimed = new List<ClaimedTimeTriggerRecord>();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var candidates = new List<(string OrganizationId, string TriggerId)>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = """
                    SELECT organization_id, trigger_id
                    FROM triggers
                    WHERE kind = 'time'
                      AND enabled = 1
                      AND (
                        (status IN ('scheduled', 'failed')
                         AND next_due_at IS NOT NULL AND next_due_at <= $now)
                        OR (status IN ('due', 'running')
                            AND lease_expires_at IS NOT NULL
                            AND lease_expires_at <= $now))
                    ORDER BY CASE WHEN status IN ('due', 'running')
                        THEN claimed_scheduled_for ELSE next_due_at END,
                        organization_id, trigger_id
                    LIMIT $limit;
                    """;
                Add(select, "$now", Timestamp(now));
                Add(select, "$limit", bounded);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    candidates.Add((reader.GetString(0), reader.GetString(1)));
                }
            }

            foreach (var candidate in candidates)
            {
                var trigger = ReadTriggerById(
                    connection, transaction, candidate.OrganizationId, candidate.TriggerId);
                if (trigger is null
                    || !trigger.Enabled
                    || !string.Equals(trigger.Kind, RuleTriggerKinds.Time, StringComparison.Ordinal))
                {
                    continue;
                }

                if (trigger.Status is TriggerStatuses.Due or TriggerStatuses.Running)
                {
                    if (trigger.LeaseExpiresAt is null || trigger.LeaseExpiresAt > now)
                    {
                        continue;
                    }

                    if (trigger.ClaimedScheduledFor is null)
                    {
                        ResetOrphanTrigger(connection, transaction, trigger, now);
                        continue;
                    }

                    var reclaimed = ReclaimExistingSlot(
                        connection,
                        transaction,
                        trigger,
                        trigger.ClaimedScheduledFor.Value,
                        leaseOwner,
                        leaseExpiresAt,
                        now,
                        isRetry: false);
                    if (reclaimed is not null)
                    {
                        claimed.Add(reclaimed);
                    }

                    continue;
                }

                if (trigger.NextDueAt is null || trigger.NextDueAt > now)
                {
                    continue;
                }

                if (string.Equals(trigger.Status, TriggerStatuses.Failed, StringComparison.Ordinal)
                    && trigger.ClaimedScheduledFor is not null)
                {
                    var retried = ReclaimExistingSlot(
                        connection,
                        transaction,
                        trigger,
                        trigger.ClaimedScheduledFor.Value,
                        leaseOwner,
                        leaseExpiresAt,
                        now,
                        isRetry: true);
                    if (retried is not null)
                    {
                        claimed.Add(retried);
                    }

                    continue;
                }

                var next = ClaimNewSlot(
                    connection,
                    transaction,
                    trigger,
                    leaseOwner,
                    leaseExpiresAt,
                    now);
                if (next is not null)
                {
                    claimed.Add(next);
                }
            }

            transaction.Commit();
        }

        return claimed;
    }

    public bool StartClaimedTimeTrigger(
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
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE triggers
                SET status = 'running', updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger
                  AND kind = 'time' AND enabled = 1 AND status = 'due'
                  AND lease_token = $token AND lease_expires_at > $now;
                """;
            Add(command, "$now", Timestamp(now));
            Add(command, "$organization", organizationId);
            Add(command, "$trigger", triggerId);
            Add(command, "$token", leaseToken);
            return command.ExecuteNonQuery() == 1;
        }
    }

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

    public TriggerFireRecord? GetTriggerFire(string organizationId, string triggerId, DateTimeOffset scheduledFor)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(triggerId, "triggerId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadTriggerFire(
                connection, null, triggerId, RuleTimeSchedules.Canonical(scheduledFor));
        }
    }

    private ClaimedTimeTriggerRecord? ClaimNewSlot(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RuleTriggerRecord trigger,
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now)
    {
        var definition = trigger.Definition;
        var policy = trigger.CatchUpPolicy;
        var remaining = 0;
        DateTimeOffset slot;
        DateTimeOffset? nextDue;
        if (!RuleTimeSchedules.IsRecurring(definition))
        {
            slot = trigger.NextDueAt!.Value;
            nextDue = null;
        }
        else if (trigger.CatchUpRemaining > 0)
        {
            slot = trigger.NextDueAt!.Value;
            remaining = Math.Max(0, trigger.CatchUpRemaining - 1);
            nextDue = remaining > 0
                ? RuleTimeSchedules.NextRecurringSlot(definition, slot)
                : NextFutureSlot(definition, slot, now);
        }
        else
        {
            var limit = Math.Clamp(trigger.CatchUpLimit, 1, 100);
            var plan = PlanDueSlots(definition, trigger.NextDueAt!.Value, now, limit);
            if (plan is null)
            {
                return null;
            }

            if (string.Equals(policy, TriggerCatchUpPolicies.Skip, StringComparison.Ordinal))
            {
                RecordSkippedSlotRange(
                    connection,
                    transaction,
                    trigger,
                    policy,
                    plan.First,
                    plan.Latest,
                    plan.TotalCount,
                    now);
                AdvanceTriggerWithoutFire(
                    connection,
                    transaction,
                    trigger,
                    NextFutureSlot(definition, plan.Latest, now)!.Value,
                    now);
                return null;
            }

            if (string.Equals(policy, TriggerCatchUpPolicies.All, StringComparison.Ordinal))
            {
                var evaluate = (int)Math.Min(plan.TotalCount, limit);
                if (plan.TotalCount > evaluate)
                {
                    var lastEvaluated = plan.Oldest[evaluate - 1];
                    var firstSkipped =
                        RuleTimeSchedules.NextRecurringSlot(definition, lastEvaluated)!.Value;
                    RecordSkippedSlotRange(
                        connection,
                        transaction,
                        trigger,
                        policy,
                        firstSkipped,
                        plan.Latest,
                        plan.TotalCount - evaluate,
                        now);
                }

                slot = plan.Oldest[0];
                remaining = evaluate - 1;
                nextDue = evaluate > 1
                    ? plan.Oldest[1]
                    : NextFutureSlot(definition, plan.Latest, now);
            }
            else
            {
                if (plan.TotalCount > 1)
                {
                    RecordSkippedSlotRange(
                        connection,
                        transaction,
                        trigger,
                        policy,
                        plan.First,
                        plan.Previous!.Value,
                        plan.TotalCount - 1,
                        now);
                }

                slot = plan.Latest;
                nextDue = RuleTimeSchedules.NextRecurringSlot(definition, slot);
            }
        }
        var canonical = RuleTimeSchedules.Canonical(slot);
        var existingFire = ReadTriggerFire(connection, transaction, trigger.TriggerId, canonical);
        if (existingFire is not null
            && !string.Equals(existingFire.Status, "claimed", StringComparison.Ordinal))
        {
            FinalizeExistingFire(
                connection, transaction, trigger, existingFire, nextDue, now);
            return null;
        }

        var parts = LoadRuleVersionParts(
            connection, transaction, trigger.OrganizationId, trigger.RuleId, trigger.RuleVersion);
        var token = Guid.NewGuid().ToString("N");
        var runId = OperationsIds.NewRuleRun();
        var runKey = $"trigger:{trigger.TriggerId}:{canonical}";
        using (var insertRun = connection.CreateCommand())
        {
            insertRun.Transaction = transaction;
            insertRun.CommandText = """
                INSERT INTO rule_runs (
                    rule_run_id, organization_id, rule_id, rule_version,
                    trigger_id, event_id, event_sequence, trigger_or_event_key,
                    state_read_at, status, outcome, action_results_json,
                    attempt_count, failure_code, automation_identity_id,
                    claim_owner, lease_token, lease_expires_at,
                    exception_work_item_id, created_at, updated_at)
                VALUES (
                    $run, $organization, $rule, $version,
                    $trigger, NULL, NULL, $key,
                    $now, 'running', NULL, '[]',
                    1, NULL, $identity,
                    $owner, $token, $expires,
                    NULL, $now, $now)
                ON CONFLICT (organization_id, rule_id, rule_version, trigger_or_event_key)
                DO NOTHING;
                """;
            Add(insertRun, "$run", runId);
            Add(insertRun, "$organization", trigger.OrganizationId);
            Add(insertRun, "$rule", trigger.RuleId);
            Add(insertRun, "$version", trigger.RuleVersion);
            Add(insertRun, "$trigger", trigger.TriggerId);
            Add(insertRun, "$key", runKey);
            Add(insertRun, "$now", Timestamp(now));
            Add(insertRun, "$identity", parts.AutomationIdentityId);
            Add(insertRun, "$owner", leaseOwner);
            Add(insertRun, "$token", token);
            Add(insertRun, "$expires", Timestamp(leaseExpiresAt));
            insertRun.ExecuteNonQuery();
        }

        var run = ReadRuleRunByKey(
            connection, transaction, trigger.OrganizationId, trigger.RuleId,
            trigger.RuleVersion, runKey);
        if (run is null)
        {
            return null;
        }

        if (run.Status is RuleRunStatuses.Succeeded or RuleRunStatuses.NotMatched
            or RuleRunStatuses.Failed)
        {
            var fireExisting = ReadTriggerFire(connection, transaction, trigger.TriggerId, canonical);
            if (fireExisting is not null)
            {
                FinalizeExistingFire(
                    connection, transaction, trigger, fireExisting, nextDue, now);
                return null;
            }
        }

        using (var insertFire = connection.CreateCommand())
        {
            insertFire.Transaction = transaction;
            insertFire.CommandText = """
                INSERT INTO trigger_fires (
                    trigger_fire_id, organization_id, trigger_id, scheduled_for,
                    status, rule_run_id, lease_token, failure_code, outcome,
                    created_at, updated_at)
                VALUES (
                    $fire, $organization, $trigger, $slot,
                    'claimed', $run, $token, NULL, NULL, $now, $now);
                """;
            Add(insertFire, "$fire", OperationsIds.NewTriggerFire());
            Add(insertFire, "$organization", trigger.OrganizationId);
            Add(insertFire, "$trigger", trigger.TriggerId);
            Add(insertFire, "$slot", canonical);
            Add(insertFire, "$run", run.RuleRunId);
            Add(insertFire, "$token", token);
            Add(insertFire, "$now", Timestamp(now));
            insertFire.ExecuteNonQuery();
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE triggers
                SET status = 'due',
                    next_due_at = $nextDue,
                    claimed_by = $owner,
                    claimed_at = $now,
                    claimed_scheduled_for = $slot,
                    lease_token = $token,
                    lease_expires_at = $expires,
                    attempt_count = 0,
                    failure_code = NULL,
                    catch_up_remaining = $remaining,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger
                  AND enabled = 1 AND status IN ('scheduled', 'failed');
                """;
            Add(update, "$nextDue", nextDue is { } due ? Timestamp(due) : null);
            Add(update, "$owner", leaseOwner);
            Add(update, "$now", Timestamp(now));
            Add(update, "$slot", canonical);
            Add(update, "$token", token);
            Add(update, "$expires", Timestamp(leaseExpiresAt));
            Add(update, "$remaining", remaining);
            Add(update, "$organization", trigger.OrganizationId);
            Add(update, "$trigger", trigger.TriggerId);
            if (update.ExecuteNonQuery() != 1)
            {
                transaction.Rollback();
                return null;
            }
        }

        var updatedTrigger = ReadTriggerById(
            connection, transaction, trigger.OrganizationId, trigger.TriggerId);
        var claimedRun = ReadRuleRun(connection, transaction, run.RuleRunId, includeActions: false);
        return updatedTrigger is null || claimedRun is null
            ? null
            : new ClaimedTimeTriggerRecord(claimedRun, updatedTrigger);
    }

    private ClaimedTimeTriggerRecord? ReclaimExistingSlot(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RuleTriggerRecord trigger,
        DateTimeOffset slot,
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        bool isRetry)
    {
        var canonical = RuleTimeSchedules.Canonical(slot);
        var fire = ReadTriggerFire(connection, transaction, trigger.TriggerId, canonical);
        var runKey = $"trigger:{trigger.TriggerId}:{canonical}";
        var run = fire?.RuleRunId is not null
            ? ReadRuleRun(connection, transaction, fire.RuleRunId, includeActions: false)
            : ReadRuleRunByKey(
                connection, transaction, trigger.OrganizationId, trigger.RuleId,
                trigger.RuleVersion, runKey);
        if (run is null)
        {
            ResetOrphanTrigger(connection, transaction, trigger, now);
            return null;
        }

        if (run.Status is RuleRunStatuses.Succeeded or RuleRunStatuses.NotMatched)
        {
            if (fire is null)
            {
                fire = InsertFireForRun(
                    connection, transaction, trigger, canonical, run, now);
            }

            if (string.Equals(run.Outcome, "reference_skipped", StringComparison.Ordinal)
                && run.FailureCode is not null)
            {
                FinalizeReferenceSkipInTransaction(
                    connection, transaction, trigger, fire, run.FailureCode, now);
            }
            else
            {
                FinalizeSuccessInTransaction(
                    connection, transaction, trigger, fire, run, now);
            }

            return null;
        }

        if (string.Equals(run.Status, RuleRunStatuses.Failed, StringComparison.Ordinal)
            && !isRetry)
        {
            if (fire is null)
            {
                fire = InsertFireForRun(
                    connection, transaction, trigger, canonical, run, now);
            }

            var runFailure = run.FailureCode ?? "action.failed";
            if (string.Equals(runFailure, "reference.missing", StringComparison.Ordinal)
                || string.Equals(runFailure, "reference.changed", StringComparison.Ordinal))
            {
                FinalizeReferenceSkipInTransaction(
                    connection, transaction, trigger, fire, runFailure, now);
                return null;
            }

            FinalizeFailureInTransaction(
                connection,
                transaction,
                trigger,
                fire,
                run,
                run.FailureCode ?? "action.failed",
                retryable: !string.Equals(run.FailureCode, "action.denied", StringComparison.Ordinal),
                now);
            return null;
        }

        var token = Guid.NewGuid().ToString("N");
        using (var updateRun = connection.CreateCommand())
        {
            updateRun.Transaction = transaction;
            updateRun.CommandText = """
                UPDATE rule_runs
                SET status = 'running',
                    outcome = NULL,
                    failure_code = NULL,
                    claim_owner = $owner,
                    lease_token = $token,
                    lease_expires_at = $expires,
                    attempt_count = attempt_count + 1,
                    updated_at = $now
                WHERE organization_id = $organization AND rule_run_id = $run
                  AND status IN ('running', 'pending', 'failed');
                """;
            Add(updateRun, "$owner", leaseOwner);
            Add(updateRun, "$token", token);
            Add(updateRun, "$expires", Timestamp(leaseExpiresAt));
            Add(updateRun, "$now", Timestamp(now));
            Add(updateRun, "$organization", trigger.OrganizationId);
            Add(updateRun, "$run", run.RuleRunId);
            updateRun.ExecuteNonQuery();
        }

        if (fire is null)
        {
            fire = InsertFireForRun(connection, transaction, trigger, canonical, run, now);
        }

        using (var updateFire = connection.CreateCommand())
        {
            updateFire.Transaction = transaction;
            updateFire.CommandText = """
                UPDATE trigger_fires
                SET status = 'claimed', lease_token = $token, updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger
                  AND scheduled_for = $slot;
                """;
            Add(updateFire, "$token", token);
            Add(updateFire, "$now", Timestamp(now));
            Add(updateFire, "$organization", trigger.OrganizationId);
            Add(updateFire, "$trigger", trigger.TriggerId);
            Add(updateFire, "$slot", canonical);
            updateFire.ExecuteNonQuery();
        }

        using (var updateTrigger = connection.CreateCommand())
        {
            updateTrigger.Transaction = transaction;
            updateTrigger.CommandText = """
                UPDATE triggers
                SET status = 'due',
                    next_due_at = NULL,
                    claimed_by = $owner,
                    claimed_at = $now,
                    lease_token = $token,
                    lease_expires_at = $expires,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger
                  AND status IN ('due', 'running', 'failed');
                """;
            Add(updateTrigger, "$owner", leaseOwner);
            Add(updateTrigger, "$now", Timestamp(now));
            Add(updateTrigger, "$token", token);
            Add(updateTrigger, "$expires", Timestamp(leaseExpiresAt));
            Add(updateTrigger, "$organization", trigger.OrganizationId);
            Add(updateTrigger, "$trigger", trigger.TriggerId);
            if (updateTrigger.ExecuteNonQuery() != 1)
            {
                transaction.Rollback();
                return null;
            }
        }

        var updated = ReadTriggerById(
            connection, transaction, trigger.OrganizationId, trigger.TriggerId);
        var claimedRun = ReadRuleRun(connection, transaction, run.RuleRunId, includeActions: false);
        return updated is null || claimedRun is null
            ? null
            : new ClaimedTimeTriggerRecord(claimedRun, updated);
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

    private static void ResetOrphanTrigger(
        SqliteConnection connection,
        SqliteTransaction transaction,
        RuleTriggerRecord trigger,
        DateTimeOffset now)
    {
        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE triggers
            SET status = CASE WHEN enabled = 1 THEN 'scheduled' ELSE 'disabled' END,
                claimed_by = NULL,
                claimed_at = NULL,
                claimed_scheduled_for = NULL,
                lease_token = NULL,
                lease_expires_at = NULL,
                updated_at = $now
            WHERE organization_id = $organization AND trigger_id = $trigger;
            """;
        Add(update, "$now", Timestamp(now));
        Add(update, "$organization", trigger.OrganizationId);
        Add(update, "$trigger", trigger.TriggerId);
        update.ExecuteNonQuery();
    }

    private static DateTimeOffset? NextFutureSlot(
        RuleTriggerDefinition definition,
        DateTimeOffset from,
        DateTimeOffset now)
    {
        if (definition.IntervalSeconds is null)
        {
            return RuleTimeSchedules.IsRecurring(definition)
                ? RuleTimeSchedules.NextWeekly(now, definition, inclusive: false)
                : null;
        }

        var interval = definition.IntervalSeconds.Value;
        var start = from.ToUniversalTime();
        if (start > now)
        {
            return start;
        }

        var steps = (long)Math.Floor((now - start).TotalSeconds / interval) + 1;
        return start.AddSeconds(steps * interval);
    }

    private sealed record DueSlotPlan(
        DateTimeOffset First,
        DateTimeOffset Latest,
        DateTimeOffset? Previous,
        long TotalCount,
        IReadOnlyList<DateTimeOffset> Oldest);

    private static DueSlotPlan? PlanDueSlots(
        RuleTriggerDefinition definition,
        DateTimeOffset firstDue,
        DateTimeOffset now,
        int oldestLimit)
    {
        var first = firstDue.ToUniversalTime();
        if (first > now)
        {
            return null;
        }

        if (definition.IntervalSeconds is { } interval)
        {
            var intervalTicks = TimeSpan.FromSeconds(interval).Ticks;
            var total = (now - first).Ticks / intervalTicks + 1;
            var latest = first.AddTicks(intervalTicks * (total - 1));
            var previous = total > 1
                ? latest.Subtract(TimeSpan.FromSeconds(interval))
                : (DateTimeOffset?)null;
            var oldestCount = (int)Math.Min(total, Math.Max(0, oldestLimit));
            var oldest = new List<DateTimeOffset>(oldestCount);
            for (var index = 0; index < oldestCount; index++)
            {
                oldest.Add(first.AddTicks(intervalTicks * index));
            }

            return new DueSlotPlan(first, latest, previous, total, oldest);
        }

        long weeklyCount = 0;
        var weeklyOldest = new List<DateTimeOffset>();
        DateTimeOffset? weeklyLatest = null;
        DateTimeOffset? previousWeekly = null;
        DateTimeOffset? current = first;
        while (current is not null && current.Value <= now)
        {
            weeklyCount++;
            if (weeklyOldest.Count < oldestLimit)
            {
                weeklyOldest.Add(current.Value);
            }

            previousWeekly = weeklyLatest;
            weeklyLatest = current.Value;
            current = RuleTimeSchedules.NextRecurringSlot(definition, current.Value);
        }

        return weeklyLatest is null || weeklyCount == 0
            ? null
            : new DueSlotPlan(
                first,
                weeklyLatest.Value,
                weeklyCount > 1 ? previousWeekly : null,
                weeklyCount,
                weeklyOldest);
    }

    private static RelativeReferenceResolution? ResolveRelativeReference(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        RuleTriggerDefinition definition,
        IReadOnlyList<RuleActionDefinition> actions,
        IReadOnlyList<RuleConditionDefinition> conditions)
    {
        if (definition.Reference is null)
        {
            return null;
        }

        if (!TryResolveRelativeTarget(
                organizationId,
                definition,
                actions,
                conditions,
                out var subjectType,
                out var targetId))
        {
            return null;
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        if (string.Equals(subjectType, "work_item", StringComparison.Ordinal))
        {
            command.CommandText = """
                SELECT operation_id, due_at FROM work_items
                WHERE organization_id = $organization AND work_item_id = $id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", targetId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            DateTimeOffset? instant = null;
            if (!reader.IsDBNull(1))
            {
                instant = ParseTimestamp(reader.GetString(1));
            }

            return new RelativeReferenceResolution(
                instant,
                "work_item",
                targetId,
                reader.IsDBNull(0) ? null : reader.GetString(0));
        }

        command.CommandText = """
            SELECT operation_id, due_at, service_window_start, service_window_end
            FROM commitments
            WHERE organization_id = $organization AND commitment_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", targetId);
        using (var reader = command.ExecuteReader())
        {
            if (!reader.Read())
            {
                return null;
            }

            var column = definition.Reference switch
            {
                "commitment.service_window_start" => 2,
                "commitment.service_window_end" => 3,
                _ => 1,
            };
            DateTimeOffset? instant = reader.IsDBNull(column)
                ? null
                : ParseTimestamp(reader.GetString(column));
            return new RelativeReferenceResolution(
                instant,
                "commitment",
                targetId,
                reader.IsDBNull(0) ? null : reader.GetString(0));
        }
    }

    private static bool TryResolveRelativeTarget(
        string organizationId,
        RuleTriggerDefinition definition,
        IReadOnlyList<RuleActionDefinition> actions,
        IReadOnlyList<RuleConditionDefinition> conditions,
        out string subjectType,
        out string targetId)
    {
        subjectType = definition.Reference!.StartsWith("work_item.", StringComparison.Ordinal)
            ? "work_item"
            : "commitment";
        targetId = definition.ReferenceId ?? string.Empty;
        if (!string.IsNullOrWhiteSpace(targetId))
        {
            return true;
        }

        var key = subjectType == "work_item" ? "workItemId" : "commitmentId";
        foreach (var action in actions)
        {
            if (action.Target is not null
                && action.Target.TryGetValue(key, out var value)
                && value.ValueKind == JsonValueKind.String
                && !string.IsNullOrWhiteSpace(value.GetString()))
            {
                targetId = value.GetString()!.Trim();
                return true;
            }
        }

        var path = $"{subjectType}.id";
        foreach (var condition in conditions)
        {
            if (string.Equals(condition.Path, path, StringComparison.Ordinal)
                && string.Equals(condition.Operator, "==", StringComparison.Ordinal)
                && condition.Value is { ValueKind: JsonValueKind.String } value
                && !string.IsNullOrWhiteSpace(value.GetString()))
            {
                targetId = value.GetString()!.Trim();
                return true;
            }
        }

        targetId = string.Empty;
        return false;
    }

    private static void InitializeTriggerSchedule(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string triggerId,
        string ruleId,
        int ruleVersion,
        RuleTriggerDefinition definition,
        IReadOnlyList<RuleActionDefinition> actions,
        IReadOnlyList<RuleConditionDefinition> conditions,
        bool enabled,
        DateTimeOffset now)
    {
        if (!string.Equals(definition.Kind, RuleTriggerKinds.Time, StringComparison.Ordinal))
        {
            using var eventUpdate = connection.CreateCommand();
            eventUpdate.Transaction = transaction;
            eventUpdate.CommandText = """
                UPDATE triggers
                SET status = $status,
                    next_due_at = NULL,
                    lease_token = NULL,
                    lease_expires_at = NULL,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(eventUpdate, "$status",
                enabled ? TriggerStatuses.Scheduled : TriggerStatuses.Disabled);
            Add(eventUpdate, "$now", Timestamp(now));
            Add(eventUpdate, "$organization", organizationId);
            Add(eventUpdate, "$trigger", triggerId);
            eventUpdate.ExecuteNonQuery();
            return;
        }

        if (!enabled)
        {
            using var disable = connection.CreateCommand();
            disable.Transaction = transaction;
            disable.CommandText = """
                UPDATE triggers
                SET status = 'disabled',
                    next_due_at = NULL,
                    claimed_by = NULL,
                    claimed_at = NULL,
                    claimed_scheduled_for = NULL,
                    lease_token = NULL,
                    lease_expires_at = NULL,
                    catch_up_remaining = 0,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(disable, "$now", Timestamp(now));
            Add(disable, "$organization", organizationId);
            Add(disable, "$trigger", triggerId);
            disable.ExecuteNonQuery();
            return;
        }

        DateTimeOffset? nextDue;
        DateTimeOffset? referenceAt = null;
        string? failureCode = null;
        if (RuleTimeSchedules.IsRelative(definition))
        {
            var resolved = ResolveRelativeReference(
                connection, transaction, organizationId, definition, actions, conditions);
            if (resolved?.Instant is { } instant)
            {
                referenceAt = instant;
                nextDue = instant.AddSeconds(definition.OffsetSeconds!.Value);
            }
            else
            {
                nextDue = null;
                failureCode = "reference.missing";
            }
        }
        else
        {
            nextDue = RuleTimeSchedules.InitialDue(definition, now);
            if (nextDue is null)
            {
                failureCode = "schedule.invalid";
            }
        }

        using (var update = connection.CreateCommand())
        {
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE triggers
                SET status = $status,
                    next_due_at = $nextDue,
                    scheduled_reference_at = $referenceAt,
                    last_outcome = $outcome,
                    failure_code = $failure,
                    attempt_count = 0,
                    claimed_by = NULL,
                    claimed_at = NULL,
                    claimed_scheduled_for = NULL,
                    lease_token = NULL,
                    lease_expires_at = NULL,
                    catch_up_remaining = 0,
                    updated_at = $now
                WHERE organization_id = $organization AND trigger_id = $trigger;
                """;
            Add(update, "$status",
                failureCode is null ? TriggerStatuses.Scheduled : TriggerStatuses.Failed);
            Add(update, "$nextDue", nextDue is { } due ? Timestamp(due) : null);
            Add(update, "$referenceAt",
                referenceAt is { } reference ? Timestamp(reference) : null);
            Add(update, "$outcome", failureCode is null ? null : "failed");
            Add(update, "$failure", failureCode);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$trigger", triggerId);
            update.ExecuteNonQuery();
        }

        if (failureCode is not null)
        {
            InsertBusinessEvent(
                connection,
                transaction,
                organizationId,
                "trigger.failed",
                "trigger",
                triggerId,
                BusinessEventSources.Internal,
                null,
                $"trigger:{triggerId}:{RuleTimeSchedules.Canonical(now)}:trigger.failed",
                JsonSerializer.Serialize(
                    new Dictionary<string, object?> { ["reasonCode"] = failureCode },
                    OperationsJson.Options),
                now,
                now);
        }
    }

    private static RuleTriggerRecord? ReadTriggerById(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string triggerId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {TriggerColumns}, v.trigger_json
            FROM triggers t
            JOIN rule_versions v
              ON v.organization_id = t.organization_id
             AND v.rule_id = t.rule_id
             AND v.version = t.rule_version
            WHERE t.organization_id = $organization AND t.trigger_id = $trigger;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$trigger", triggerId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadTriggerRecord(reader) : null;
    }

    private static TriggerFireRecord? ReadTriggerFire(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string triggerId,
        string canonicalScheduledFor)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT trigger_fire_id, organization_id, trigger_id, scheduled_for,
                   status, rule_run_id, lease_token, failure_code, outcome,
                   created_at, updated_at
            FROM trigger_fires
            WHERE trigger_id = $trigger AND scheduled_for = $slot;
            """;
        Add(command, "$trigger", triggerId);
        Add(command, "$slot", canonicalScheduledFor);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new TriggerFireRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)));
    }

    private static TriggerFireRecord? FindFireByRunOrSlot(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        RuleTriggerRecord trigger,
        string? runId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT trigger_fire_id, organization_id, trigger_id, scheduled_for,
                   status, rule_run_id, lease_token, failure_code, outcome,
                   created_at, updated_at
            FROM trigger_fires
            WHERE organization_id = $organization AND trigger_id = $trigger
              AND ($run IS NULL OR rule_run_id = $run)
              AND ($slot IS NULL OR scheduled_for = $slot)
            ORDER BY created_at DESC
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$trigger", trigger.TriggerId);
        Add(command, "$run", runId);
        Add(command, "$slot", trigger.ClaimedScheduledFor is { } claimed
            ? RuleTimeSchedules.Canonical(claimed)
            : null);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        return new TriggerFireRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)));
    }

    private static RuleRunRecord? ReadRuleRunByKey(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string ruleId,
        int ruleVersion,
        string triggerOrEventKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT rule_run_id FROM rule_runs
            WHERE organization_id = $organization AND rule_id = $rule
              AND rule_version = $version AND trigger_or_event_key = $key;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$rule", ruleId);
        Add(command, "$version", ruleVersion);
        Add(command, "$key", triggerOrEventKey);
        var runId = command.ExecuteScalar() as string;
        return runId is null
            ? null
            : ReadRuleRun(connection, transaction, runId, includeActions: false);
    }

    private readonly record struct RuleVersionParts(
        RuleTriggerDefinition Definition,
        IReadOnlyList<RuleActionDefinition> Actions,
        IReadOnlyList<RuleConditionDefinition> Conditions,
        string AutomationIdentityId);

    private static RuleVersionParts LoadRuleVersionParts(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string ruleId,
        int ruleVersion)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT trigger_json, conditions_json, actions_json,
                   automation_identity_id
            FROM rule_versions
            WHERE organization_id = $organization AND rule_id = $rule
              AND version = $version;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$rule", ruleId);
        Add(command, "$version", ruleVersion);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            throw new OperationsConflictException("The pinned rule version is missing.");
        }

        var definition = JsonSerializer.Deserialize<RuleTriggerDefinition>(
                reader.GetString(0), RuleJson.Options)
            ?? throw new OperationsConflictException("The pinned rule trigger is invalid.");
        var conditions = JsonSerializer.Deserialize<List<RuleConditionDefinition>>(
                reader.GetString(1), RuleJson.Options)
            ?? [];
        var actions = JsonSerializer.Deserialize<List<RuleActionDefinition>>(
                reader.GetString(2), RuleJson.Options)
            ?? [];
        return new RuleVersionParts(
            definition, actions, conditions, reader.GetString(3));
    }
}
