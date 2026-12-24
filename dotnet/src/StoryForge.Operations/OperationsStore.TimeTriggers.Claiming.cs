using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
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
}
