using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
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
