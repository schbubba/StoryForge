using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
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
}
