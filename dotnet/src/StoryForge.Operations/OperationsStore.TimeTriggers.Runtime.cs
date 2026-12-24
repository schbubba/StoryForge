using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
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
}
