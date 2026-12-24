using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private static RuleRunRecord? ReadRuleRunForOrganization(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string ruleRunId,
        bool includeActions)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {RuleRunColumns}
            FROM rule_runs
            WHERE organization_id = $organization AND rule_run_id = $run;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$run", ruleRunId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return null;
        }

        var record = ReadRuleRun(
            reader,
            includeActions
                ? ReadRuleRunActions(
                    connection, transaction, organizationId, ruleRunId)
                : []);
        reader.Close();
        return record;
    }

    private static RuleRunRecord? ReadRuleRun(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string ruleRunId,
        bool includeActions)
    {
        string organizationId;
        RuleRunRecord record;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"""
                SELECT {RuleRunColumns}
                FROM rule_runs
                WHERE rule_run_id = $run;
                """;
            Add(command, "$run", ruleRunId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            organizationId = reader.GetString(1);
            record = ReadRuleRun(reader, []);
        }

        return includeActions
            ? record with
            {
                Actions = ReadRuleRunActions(connection, transaction, organizationId, ruleRunId),
            }
            : record;
    }

    private static IReadOnlyList<RuleRunActionRecord> ReadRuleRunActions(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string ruleRunId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT rule_run_action_id, rule_run_id, action_index, action_kind,
                   status, target_type, target_id, result_code, result_json,
                   created_at, updated_at
            FROM rule_run_actions
            WHERE organization_id = $organization AND rule_run_id = $run
            ORDER BY action_index;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$run", ruleRunId);
        using var reader = command.ExecuteReader();
        var actions = new List<RuleRunActionRecord>();
        while (reader.Read())
        {
            actions.Add(new RuleRunActionRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.GetString(8),
                ParseTimestamp(reader.GetString(9)),
                ParseTimestamp(reader.GetString(10))));
        }

        return actions;
    }

    private static RuleRunRecord ReadRuleRun(
        SqliteDataReader reader,
        IReadOnlyList<RuleRunActionRecord> actions) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetInt64(6),
            reader.GetString(7),
            ParseTimestamp(reader.GetString(8)),
            reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.GetString(11),
            reader.GetInt32(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.GetString(14),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            reader.IsDBNull(17) ? null : ParseTimestamp(reader.GetString(17)),
            reader.IsDBNull(18) ? null : reader.GetString(18),
            ParseTimestamp(reader.GetString(19)),
            ParseTimestamp(reader.GetString(20)),
            actions);
}
