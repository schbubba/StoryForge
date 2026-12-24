using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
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
}
