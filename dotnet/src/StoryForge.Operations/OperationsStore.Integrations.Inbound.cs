using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public IntegrationEndpointRecord? FindInboundEndpoint(string endpointId)
    {
        RequireIdentifier(endpointId, "endpointId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {EndpointColumns}
                FROM integration_inbound_endpoints
                WHERE endpoint_id = $id;
                """;
            Add(command, "$id", endpointId);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadEndpoint(reader) : null;
        }
    }

    public int CountInboundRequests(
        string organizationId,
        string endpointId,
        DateTimeOffset since)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(endpointId, "endpointId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*)
                FROM integration_inbound_receipts
                WHERE organization_id = $organization
                  AND endpoint_id = $endpoint
                  AND received_at >= $since;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$endpoint", endpointId);
            Add(command, "$since", Timestamp(since));
            return Convert.ToInt32(command.ExecuteScalar());
        }
    }

    public bool HasInboundReceipt(
        string organizationId,
        string endpointId,
        string providerEventId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(endpointId, "endpointId");
        RequireIdentifier(providerEventId, "providerEventId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadReceiptIdByDedupe(
                connection, null!, organizationId, endpointId, providerEventId) is not null;
        }
    }

    public IntegrationReceiptRecord RecordInboundRejected(
        string organizationId,
        IntegrationEndpointRecord endpoint,
        string? providerEventId,
        string reasonCode,
        string? payloadHash,
        int payloadBytes,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(endpoint);
        var id = OperationsIds.NewIntegrationReceipt();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            InsertReceipt(
                connection, transaction, organizationId, id, endpoint.EndpointId,
                endpoint.ConnectionId, providerEventId, IntegrationReceiptStatuses.Rejected,
                reasonCode, null, payloadHash, payloadBytes, now);
            transaction.Commit();
        }

        return new IntegrationReceiptRecord(
            organizationId, id, endpoint.EndpointId, endpoint.ConnectionId,
            providerEventId, IntegrationReceiptStatuses.Rejected, reasonCode,
            null, payloadHash, payloadBytes, now);
    }

    public IntegrationInboundResult AcceptInboundEvent(
        string organizationId,
        IntegrationEndpointRecord endpoint,
        string providerEventId,
        string payloadHash,
        int payloadBytes,
        string eventType,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(endpoint);
        RequireIdentifier(providerEventId, "providerEventId");
        var dedupeKey = providerEventId;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var existingReceiptId = ReadReceiptIdByDedupe(
                connection, transaction, organizationId, endpoint.EndpointId, dedupeKey);
            if (existingReceiptId is not null)
            {
                var eventKey = $"integration:{endpoint.EndpointId}:{providerEventId}";
                CountBusinessEventDuplicateIfExists(
                    connection, transaction, organizationId, eventKey,
                    "integration.event.received", now);
                transaction.Commit();
                return new IntegrationInboundResult(existingReceiptId, true, string.Empty, null);
            }

            var receiptId = OperationsIds.NewIntegrationReceipt();
            InsertReceipt(
                connection, transaction, organizationId, receiptId, endpoint.EndpointId,
                endpoint.ConnectionId, providerEventId, IntegrationReceiptStatuses.Accepted,
                null, dedupeKey, payloadHash, payloadBytes, now);
            var workItemId = (string?)null;
            if (endpoint.MappingType == IntegrationMappingTypes.WorkItemCreate)
            {
                workItemId = OperationsIds.NewWorkItem();
                var (priority, kind) = ReadEndpointMappingConfig(endpoint.MappingConfigJson);
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO work_items (
                        work_item_id, organization_id, operation_id, queue_id,
                        kind, title, description, status, priority,
                        assignee_type, assignee_id, due_at,
                        completion_criteria_json, blocked_reason_code,
                        cancellation_reason_code, version, created_at,
                        updated_at, completed_at, cancelled_at)
                    VALUES (
                        $id, $organization, NULL, NULL,
                        $kind, $title, NULL, 'open', $priority,
                        NULL, NULL, NULL,
                        '[]', NULL,
                        NULL, 1, $now,
                        $now, NULL, NULL);
                    """;
                Add(insert, "$id", workItemId);
                Add(insert, "$organization", organizationId);
                Add(insert, "$kind", kind);
                Add(insert, "$title", $"Integration event: {eventType}");
                Add(insert, "$priority", priority);
                Add(insert, "$now", Timestamp(now));
                insert.ExecuteNonQuery();
            }

            var safeEventType = OperationsDefinitionValidator.IsSafeToken(eventType, 100)
                ? eventType
                : "unknown";
            var payload = new Dictionary<string, object?>
            {
                ["endpointId"] = endpoint.EndpointId,
                ["providerEventId"] = providerEventId,
                ["eventType"] = safeEventType,
                ["mappingType"] = endpoint.MappingType,
            };
            if (workItemId is not null)
            {
                payload["workItemId"] = workItemId;
            }

            var payloadJson = JsonSerializer.Serialize(payload, OperationsJson.Options);
            var businessEventId = InsertBusinessEvent(
                connection, transaction, organizationId,
                "integration.event.received", "integration_endpoint", endpoint.EndpointId,
                BusinessEventSources.Integration, providerEventId,
                $"integration:{endpoint.EndpointId}:{providerEventId}",
                payloadJson, now);
            transaction.Commit();
            return new IntegrationInboundResult(
                receiptId, false, businessEventId ?? string.Empty, workItemId);
        }
    }

    public IReadOnlyList<IntegrationReceiptRecord> ListReceipts(
        string organizationId,
        string? endpointId = null,
        int limit = 100)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, receipt_id, endpoint_id, connection_id,
                       provider_event_id, status, reason_code, dedupe_key,
                       payload_hash, payload_bytes, received_at
                FROM integration_inbound_receipts
                WHERE organization_id = $organization
                  AND ($endpoint IS NULL OR endpoint_id = $endpoint)
                ORDER BY received_at DESC, receipt_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$endpoint", endpointId);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var items = new List<IntegrationReceiptRecord>();
            while (reader.Read())
            {
                items.Add(new IntegrationReceiptRecord(
                    reader.GetString(0), reader.GetString(1), reader.GetString(2),
                    reader.GetString(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : reader.GetString(7),
                    reader.IsDBNull(8) ? null : reader.GetString(8),
                    reader.GetInt32(9), ParseTimestamp(reader.GetString(10))));
            }

            return items;
        }
    }

    private static void InsertReceipt(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string receiptId,
        string endpointId,
        string connectionId,
        string? providerEventId,
        string status,
        string? reasonCode,
        string? dedupeKey,
        string? payloadHash,
        int payloadBytes,
        DateTimeOffset now)
    {
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO integration_inbound_receipts (
                organization_id, receipt_id, endpoint_id, connection_id,
                provider_event_id, status, reason_code, dedupe_key,
                payload_hash, payload_bytes, received_at)
            VALUES (
                $organization, $id, $endpoint, $connection,
                $provider, $status, $reason, $dedupe,
                $hash, $bytes, $now);
            """;
        Add(insert, "$organization", organizationId);
        Add(insert, "$id", receiptId);
        Add(insert, "$endpoint", endpointId);
        Add(insert, "$connection", connectionId);
        Add(insert, "$provider", providerEventId);
        Add(insert, "$status", status);
        Add(insert, "$reason", reasonCode);
        Add(insert, "$dedupe", dedupeKey);
        Add(insert, "$hash", payloadHash);
        Add(insert, "$bytes", payloadBytes);
        Add(insert, "$now", Timestamp(now));
        insert.ExecuteNonQuery();
    }

    private static string? ReadReceiptIdByDedupe(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string endpointId,
        string dedupeKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT receipt_id FROM integration_inbound_receipts
            WHERE organization_id = $organization
              AND endpoint_id = $endpoint
              AND dedupe_key = $key;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$endpoint", endpointId);
        Add(command, "$key", dedupeKey);
        return command.ExecuteScalar() as string;
    }
}
