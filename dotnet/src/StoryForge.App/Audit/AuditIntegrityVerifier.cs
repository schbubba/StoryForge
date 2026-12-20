using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.App.Audit;

/// <summary>
/// Verifies the append-only audit hash chain and its head checkpoint. The store
/// keeps the write path; this unit only reads rows and recomputes hashes.
/// </summary>
internal static class AuditIntegrityVerifier
{
    public static AuditIntegrityReport VerifyFile(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = Path.GetFullPath(databasePath),
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        return VerifyConnection(connection);
    }

    public static AuditIntegrityReport VerifyConnection(SqliteConnection connection)
    {
        var anchor = ReadAnchor(connection, null);
        var previous = anchor.Hash;
        var expectedSequence = anchor.Sequence + 1;
        long checkedCount = 0;
        long first = 0;
        long last = anchor.Sequence;
        string? failure = null;

        using var command = connection.CreateCommand();
        command.CommandText =
            AuditStore.SelectColumns + " FROM audit_events ORDER BY sequence ASC";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            var row = AuditStore.ReadRow(reader);
            checkedCount++;
            if (first == 0)
            {
                first = row.Sequence;
            }

            last = row.Sequence;
            if (row.Sequence != expectedSequence)
            {
                failure = $"Expected sequence {expectedSequence} but found {row.Sequence}.";
                break;
            }

            if (!string.Equals(row.PreviousHash, previous, StringComparison.Ordinal))
            {
                failure = $"Previous hash mismatch at sequence {row.Sequence}.";
                break;
            }

            var computed = ComputeHash(row);
            if (!string.Equals(computed, row.Hash, StringComparison.Ordinal))
            {
                failure = $"Hash mismatch at sequence {row.Sequence}.";
                break;
            }

            previous = row.Hash;
            expectedSequence++;
        }

        if (failure is null)
        {
            var head = ReadHead(connection, null);
            if (checkedCount == 0
                && (head.Sequence != anchor.Sequence
                    || !string.Equals(head.Hash, anchor.Hash, StringComparison.Ordinal)))
            {
                failure = "The audit event log head does not match the anchor.";
            }
            else if (checkedCount > 0
                && (last != head.Sequence
                    || !string.Equals(previous, head.Hash, StringComparison.Ordinal)))
            {
                failure = $"The audit event log was truncated or tampered: head checkpoint mismatch after sequence {last}.";
            }
        }

        return new AuditIntegrityReport(
            failure is null,
            checkedCount,
            first,
            last,
            anchor.Sequence,
            anchor.Hash,
            failure,
            DateTimeOffset.UtcNow);
    }

    internal static (long Sequence, string Hash) ReadAnchor(
        SqliteConnection connection,
        SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }

        command.CommandText =
            "SELECT anchor_sequence, anchor_hash FROM audit_control WHERE id = 1";
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetInt64(0), reader.GetString(1))
            : (0, AuditStore.GenesisHash);
    }

    private static (long Sequence, string Hash) ReadHead(
        SqliteConnection connection,
        SqliteTransaction? transaction)
    {
        using var command = connection.CreateCommand();
        if (transaction is not null)
        {
            command.Transaction = transaction;
        }

        command.CommandText =
            "SELECT head_sequence, head_hash FROM audit_control WHERE id = 1";
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetInt64(0), reader.GetString(1))
            : (0, AuditStore.GenesisHash);
    }

    internal static string ComputeHash(AuditStoredRow row)
    {
        var canonical = new AuditCanonicalEvent(
            row.Sequence,
            row.EventId,
            row.SchemaVersion,
            row.EventType,
            row.Category,
            row.OccurredAt,
            row.RecordedAt,
            row.Outcome,
            row.Severity,
            row.ActorType,
            row.ActorId,
            row.ActorName,
            row.DelegationJson,
            row.TargetType,
            row.TargetId,
            row.Action,
            row.Reason,
            row.MetadataJson,
            row.SourceService,
            row.SourceHost,
            row.SourceClient,
            row.SourceSessionId,
            row.SourceRequestId,
            row.SourceCorrelationId,
            row.SourceRemoteAddress,
            row.PreviousHash);
        var bytes = Encoding.UTF8.GetBytes(
            JsonSerializer.Serialize(canonical, AuditContract.Json));
        return Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
