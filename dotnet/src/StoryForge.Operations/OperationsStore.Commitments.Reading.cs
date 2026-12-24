using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const string CommitmentRowColumns = """
        commitment_id, organization_id, operation_id, kind, title,
        due_at, service_window_start, service_window_end, time_zone,
        responsible_party_id, state, created_at, updated_at,
        fulfilled_at, cancelled_at, cancellation_reason_code,
        calendar_id, deadline_kind, deadline_amount, deadline_anchor_at
        """;

    private static CommitmentRecord? ReadCommitmentRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string operationId,
        string commitmentId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {CommitmentRowColumns}
            FROM commitments
            WHERE organization_id = $organization AND operation_id = $operation
              AND commitment_id = $commitment;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$operation", operationId);
        Add(command, "$commitment", commitmentId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadCommitment(reader) : null;
    }

    private static CommitmentRecord ReadCommitment(SqliteDataReader reader)
    {
        var dueAt = reader.IsDBNull(5) ? (DateTimeOffset?)null : ParseTimestamp(reader.GetString(5));
        var kind = reader.GetString(17);
        return new CommitmentRecord(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            dueAt,
            reader.IsDBNull(6) ? null : ParseTimestamp(reader.GetString(6)),
            reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.GetString(10),
            ParseTimestamp(reader.GetString(11)),
            ParseTimestamp(reader.GetString(12)),
            reader.IsDBNull(13) ? null : ParseTimestamp(reader.GetString(13)),
            reader.IsDBNull(14) ? null : ParseTimestamp(reader.GetString(14)),
            reader.IsDBNull(15) ? null : reader.GetString(15),
            reader.IsDBNull(16) ? null : reader.GetString(16),
            kind,
            reader.IsDBNull(18) ? null : reader.GetInt32(18),
            reader.IsDBNull(19) ? null : ParseTimestamp(reader.GetString(19)),
            kind == CommitmentDeadlineKinds.Fixed ? dueAt : null,
            null);
    }
}
