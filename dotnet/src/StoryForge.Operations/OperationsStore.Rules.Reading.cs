using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private static void InsertRuleRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string ruleId,
        string? ownerUserId,
        string name,
        string? description,
        string status,
        int currentVersion,
        DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO rules (
                rule_id, organization_id, owner_user_id, name, description,
                status, current_version, created_at, updated_at)
            VALUES (
                $rule, $organization, $owner, $name, $description,
                $status, $version, $now, $now);
            """;
        Add(command, "$rule", ruleId);
        Add(command, "$organization", organizationId);
        Add(command, "$owner", ownerUserId);
        Add(command, "$name", name);
        Add(command, "$description", description);
        Add(command, "$status", status);
        Add(command, "$version", currentVersion);
        Add(command, "$now", Timestamp(now));
        command.ExecuteNonQuery();
    }

    private static void InsertRuleVersionRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string ruleId,
        int version,
        string name,
        string? description,
        RuleDraft normalized,
        DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO rule_versions (
                organization_id, rule_id, version, name, description,
                trigger_json, conditions_json, actions_json,
                automation_identity_id, catalogue_version, created_at)
            VALUES (
                $organization, $rule, $version, $name, $description,
                $trigger, $conditions, $actions, $identity, $catalogue, $now);
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$rule", ruleId);
        Add(command, "$version", version);
        Add(command, "$name", name);
        Add(command, "$description", description);
        Add(command, "$trigger", JsonSerializer.Serialize(
            normalized.Trigger, OperationsJson.Options));
        Add(command, "$conditions", JsonSerializer.Serialize(
            normalized.Conditions ?? [], OperationsJson.Options));
        Add(command, "$actions", JsonSerializer.Serialize(
            normalized.Actions ?? [], OperationsJson.Options));
        Add(command, "$identity", normalized.AutomationIdentityId);
        Add(command, "$catalogue", normalized.CatalogueVersion);
        Add(command, "$now", Timestamp(now));
        command.ExecuteNonQuery();
    }

    private static void InsertTriggerRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string triggerId,
        string organizationId,
        string ruleId,
        int ruleVersion,
        string kind,
        bool enabled,
        DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO triggers (
                trigger_id, organization_id, rule_id, rule_version, kind,
                enabled, status, created_at, updated_at)
            VALUES (
                $trigger, $organization, $rule, $version, $kind,
                $enabled, $status, $now, $now);
            """;
        Add(command, "$trigger", triggerId);
        Add(command, "$organization", organizationId);
        Add(command, "$rule", ruleId);
        Add(command, "$version", ruleVersion);
        Add(command, "$kind", kind);
        Add(command, "$enabled", enabled ? 1 : 0);
        Add(command, "$status", enabled ? TriggerStatuses.Scheduled : TriggerStatuses.Disabled);
        Add(command, "$now", Timestamp(now));
        command.ExecuteNonQuery();
    }

    private static RuleRecord? ReadRule(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string ruleId,
        int? version)
    {
        var rule = ReadRuleRow(connection, transaction, organizationId, ruleId);
        if (rule is null)
        {
            return null;
        }

        var selectedVersion = version ?? rule.Value.CurrentVersion;
        RuleVersionData? versionRow = null;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT version, name, description, trigger_json,
                       conditions_json, actions_json, automation_identity_id,
                       catalogue_version, created_at
                FROM rule_versions
                WHERE organization_id = $organization AND rule_id = $rule
                  AND version = $version;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$rule", ruleId);
            Add(command, "$version", selectedVersion);
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                versionRow = new RuleVersionData(
                    reader.GetInt32(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    reader.GetString(7),
                    ParseTimestamp(reader.GetString(8)));
            }
        }

        if (versionRow is null)
        {
            return null;
        }

        var trigger = ReadTriggerRow(
            connection, transaction, organizationId, ruleId, selectedVersion, versionRow.Value);
        if (trigger is null)
        {
            return null;
        }

        var triggerDefinition = ParseTrigger(versionRow.Value.TriggerJson);
        var conditions = ParseConditions(versionRow.Value.ConditionsJson);
        var actions = ParseActions(versionRow.Value.ActionsJson);
        return new RuleRecord(
            rule.Value.RuleId,
            organizationId,
            rule.Value.OwnerUserId,
            versionRow.Value.Name,
            versionRow.Value.Description,
            rule.Value.Status,
            rule.Value.CurrentVersion,
            versionRow.Value.Version,
            trigger with { Definition = triggerDefinition },
            conditions,
            actions,
            versionRow.Value.AutomationIdentityId,
            versionRow.Value.CatalogueVersion,
            versionRow.Value.CreatedAt,
            rule.Value.CreatedAt,
            rule.Value.UpdatedAt);
    }

    private static RuleRowData? ReadRuleRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string ruleId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT rule_id, owner_user_id, name, description, status,
                   current_version, created_at, updated_at
            FROM rules
            WHERE organization_id = $organization AND rule_id = $rule;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$rule", ruleId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new RuleRowData(
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                reader.IsDBNull(3) ? null : reader.GetString(3),
                reader.GetString(4),
                reader.GetInt32(5),
                ParseTimestamp(reader.GetString(6)),
                ParseTimestamp(reader.GetString(7)))
            : null;
    }

    private static RuleTriggerRecord? ReadTriggerRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string ruleId,
        int ruleVersion,
        RuleVersionData versionData)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {TriggerColumns}
            FROM triggers t
            WHERE t.organization_id = $organization AND t.rule_id = $rule
              AND t.rule_version = $version;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$rule", ruleId);
        Add(command, "$version", ruleVersion);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? ReadTriggerRecord(reader, ParseTrigger(versionData.TriggerJson))
            : null;
    }

    private static RuleTriggerRecord ReadTriggerRecord(SqliteDataReader reader) =>
        ReadTriggerRecord(reader, ParseTrigger(reader.GetString(28)));

    private static RuleTriggerRecord ReadTriggerRecord(
        SqliteDataReader reader,
        RuleTriggerDefinition definition) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.GetInt64(5) != 0,
            definition,
            ParseTimestamp(reader.GetString(6)),
            ParseTimestamp(reader.GetString(7)),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
            reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)),
            reader.GetString(11),
            reader.GetInt32(12),
            reader.GetInt32(13),
            reader.GetInt32(14),
            reader.GetInt32(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetString(18),
            reader.IsDBNull(19) ? null : ParseTimestamp(reader.GetString(19)),
            reader.IsDBNull(20) ? null : ParseTimestamp(reader.GetString(20)),
            reader.IsDBNull(21) ? null : reader.GetString(21),
            reader.IsDBNull(22) ? null : ParseTimestamp(reader.GetString(22)),
            reader.IsDBNull(23) ? null : ParseTimestamp(reader.GetString(23)),
            reader.GetInt32(24),
            reader.IsDBNull(25) ? null : ParseTimestamp(reader.GetString(25)),
            reader.IsDBNull(26) ? null : ParseTimestamp(reader.GetString(26)),
            reader.GetInt32(27));

    private static RuleTriggerDefinition ParseTrigger(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<RuleTriggerDefinition>(
                    json, RuleJson.Options)
                ?? throw new OperationsValidationException(
                    "Stored rule trigger definition is invalid.");
        }
        catch (JsonException exception)
        {
            throw new OperationsValidationException(
                "Stored rule trigger definition is invalid: " + exception.Message);
        }
    }

    private static IReadOnlyList<RuleConditionDefinition> ParseConditions(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<RuleConditionDefinition>>(
                    json, RuleJson.Options)
                ?? [];
        }
        catch (JsonException exception)
        {
            throw new OperationsValidationException(
                "Stored rule conditions are invalid: " + exception.Message);
        }
    }

    private static IReadOnlyList<RuleActionDefinition> ParseActions(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<RuleActionDefinition>>(
                    json, RuleJson.Options)
                ?? [];
        }
        catch (JsonException exception)
        {
            throw new OperationsValidationException(
                "Stored rule actions are invalid: " + exception.Message);
        }
    }

    private static Func<string, RuleRecordFieldMetadata?> LoadRecordFieldLookup(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId)
    {
        var schemas = new List<string>();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                SELECT schema_json FROM record_type_versions
                WHERE organization_id = $organization
                  AND state IN ('published', 'disabled');
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                schemas.Add(reader.GetString(0));
            }
        }

        var fields = new Dictionary<string, RuleRecordFieldMetadata>(StringComparer.Ordinal);
        foreach (var schemaJson in schemas)
        {
            RecordTypeDefinitionSchema? schema;
            try
            {
                schema = JsonSerializer.Deserialize<RecordTypeDefinitionSchema>(
                    schemaJson, OperationsJson.Options);
            }
            catch (JsonException)
            {
                continue;
            }

            if (schema is null)
            {
                continue;
            }

            foreach (var field in schema.Fields)
            {
                var sensitive = string.Equals(
                        field.Sensitivity, "personal", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(
                        field.Sensitivity, "financial", StringComparison.OrdinalIgnoreCase);
                if (!fields.TryGetValue(field.Name, out var existing))
                {
                    fields[field.Name] = new RuleRecordFieldMetadata(
                        field.Name,
                        sensitive ? (field.Sensitivity ?? "personal") : null,
                        field.Type,
                        field.EnumValues);
                }
                else if (sensitive
                    && !string.Equals(existing.Sensitivity, "personal", StringComparison.OrdinalIgnoreCase)
                    && !string.Equals(existing.Sensitivity, "financial", StringComparison.OrdinalIgnoreCase))
                {
                    fields[field.Name] = new RuleRecordFieldMetadata(
                        field.Name, field.Sensitivity ?? "personal", field.Type,
                        field.EnumValues);
                }
            }
        }

        return fieldName => fields.TryGetValue(fieldName, out var metadata)
            ? metadata
            : null;
    }

    private static void EnsureUpdatedAt(
        DateTimeOffset current,
        DateTimeOffset? expectedUpdatedAt)
    {
        if (expectedUpdatedAt is not null && expectedUpdatedAt.Value != current)
        {
            throw new OperationsPreconditionFailedException(
                "The rule changed since it was read.");
        }
    }

    private readonly record struct RuleRowData(
        string RuleId,
        string? OwnerUserId,
        string Name,
        string? Description,
        string Status,
        int CurrentVersion,
        DateTimeOffset CreatedAt,
        DateTimeOffset UpdatedAt);

    private readonly record struct RuleVersionData(
        int Version,
        string Name,
        string? Description,
        string TriggerJson,
        string ConditionsJson,
        string ActionsJson,
        string AutomationIdentityId,
        string CatalogueVersion,
        DateTimeOffset CreatedAt);
}
