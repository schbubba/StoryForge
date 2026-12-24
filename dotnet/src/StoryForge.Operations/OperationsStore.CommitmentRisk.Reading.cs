using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{

    private static Dictionary<string, CommitmentRiskPolicyRecord> LoadRiskPolicies(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, operation_type_key, at_risk_lead_seconds,
                   require_incomplete_work, updated_at
            FROM commitment_risk_policies
            WHERE organization_id = $organization;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, CommitmentRiskPolicyRecord>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var storedKey = reader.GetString(1);
            var record = new CommitmentRiskPolicyRecord(
                reader.GetString(0),
                storedKey == "*" ? null : storedKey,
                reader.GetInt32(2),
                reader.GetInt32(3) == 1,
                ParseTimestamp(reader.GetString(4)));
            result[storedKey] = record;
        }

        return result;
    }

    private static CommitmentRiskPolicyRecord? ReadRiskPolicyRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string storedKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, operation_type_key, at_risk_lead_seconds,
                   require_incomplete_work, updated_at
            FROM commitment_risk_policies
            WHERE organization_id = $organization AND operation_type_key = $typeKey;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", storedKey);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new CommitmentRiskPolicyRecord(
                reader.GetString(0),
                storedKey == "*" ? null : reader.GetString(1),
                reader.GetInt32(2),
                reader.GetInt32(3) == 1,
                ParseTimestamp(reader.GetString(4)))
            : null;
    }

    private static CommitmentRiskPolicyRecord EffectivePolicy(
        IReadOnlyDictionary<string, CommitmentRiskPolicyRecord> policies,
        string organizationId,
        string? operationTypeKey)
    {
        if (operationTypeKey is not null
            && policies.TryGetValue(operationTypeKey, out var specific))
        {
            return specific;
        }

        return policies.TryGetValue("*", out var fallback)
            ? fallback
            : new CommitmentRiskPolicyRecord(
                organizationId, null, 0, false, DateTimeOffset.UnixEpoch);
    }

    private static bool OperationTypeExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string operationTypeKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM operation_type_versions
            WHERE organization_id = $organization AND type_key = $typeKey
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$typeKey", operationTypeKey);
        return command.ExecuteScalar() is not null;
    }

    private static Dictionary<string, string> LoadOperationTypeKeys(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT operation_id, operation_type_key
            FROM operations
            WHERE organization_id = $organization;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            result[reader.GetString(0)] = reader.GetString(1);
        }

        return result;
    }
}
