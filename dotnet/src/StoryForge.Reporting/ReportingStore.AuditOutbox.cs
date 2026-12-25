using System.Security.Cryptography;
using System.Text;
using Microsoft.Data.Sqlite;
using StoryForge.Reporting.Audit;

namespace StoryForge.Reporting;

public sealed partial class ReportingStore
{
    /// <summary>Lists the oldest pending generation audit events for delivery.</summary>
    public IReadOnlyList<ReportGenerationAuditOutboxRecord> ListPendingGenerationAudits(
        int limit = 100)
    {
        RequireListLimit(limit);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT organization_id, event_id, generation_id, event_type, action,
                       outcome, metadata_json, occurred_at, created_at
                FROM report_generation_audit_outbox
                ORDER BY created_at, organization_id, event_id
                LIMIT $limit;
                """;
            Add(command, "$limit", limit);
            using var reader = command.ExecuteReader();
            var rows = new List<ReportGenerationAuditOutboxRecord>();
            while (reader.Read())
            {
                rows.Add(new ReportGenerationAuditOutboxRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5),
                    reader.GetString(6),
                    ParseTimestamp(reader.GetString(7)),
                    ParseTimestamp(reader.GetString(8))));
            }

            return rows;
        }
    }

    /// <summary>Removes a delivered generation audit event from the durable outbox.</summary>
    public bool DeleteGenerationAudit(string organizationId, string eventId)
    {
        RequireOrganization(organizationId);
        RequireSafeText(eventId, 64, nameof(eventId));
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var delete = connection.CreateCommand();
            delete.Transaction = transaction;
            delete.CommandText =
                """
                DELETE FROM report_generation_audit_outbox
                WHERE organization_id = $organization AND event_id = $event;
                """;
            Add(delete, "$organization", organizationId);
            Add(delete, "$event", eventId);
            var changed = delete.ExecuteNonQuery() == 1;
            transaction.Commit();
            return changed;
        }
    }

    internal static void InsertGenerationAuditWithin(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string generationId,
        ReportGenerationAuditRequest request,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(request);
        var metadataJson = NormalizeAuditMetadata(
            organizationId,
            generationId,
            request);
        var timestamp = Timestamp(now)!;
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText =
            """
            INSERT INTO report_generation_audit_outbox (
                organization_id, event_id, generation_id, event_type, action,
                outcome, metadata_json, occurred_at, created_at)
            VALUES (
                $organization, $event, $generation, $eventType, $action,
                $outcome, $metadata, $occurred, $created);
            """;
        Add(insert, "$organization", organizationId);
        Add(insert, "$event", AuditEventId(generationId, request.EventType));
        Add(insert, "$generation", generationId);
        Add(insert, "$eventType", request.EventType);
        Add(insert, "$action", request.Action);
        Add(insert, "$outcome", request.Outcome);
        Add(insert, "$metadata", metadataJson);
        Add(insert, "$occurred", timestamp);
        Add(insert, "$created", timestamp);
        insert.ExecuteNonQuery();
    }

    private static string NormalizeAuditMetadata(
        string organizationId,
        string generationId,
        ReportGenerationAuditRequest request)
    {
        var normalized = ReportingAuditContract.Validate(new ReportingAuditEvent(
            request.EventType,
            organizationId,
            request.Action,
            "report_generation",
            generationId,
            request.Metadata));
        return normalized.GetRawText();
    }

    private static string AuditEventId(string generationId, string eventType)
    {
        var digest = SHA256.HashData(Encoding.UTF8.GetBytes(
            $"reporting-audit:{eventType}:{generationId}"));
        return "aud_" + Convert.ToHexString(digest).ToLowerInvariant()[..32];
    }
}
