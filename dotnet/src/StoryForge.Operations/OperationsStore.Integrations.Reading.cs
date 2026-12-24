using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const string ConnectionColumns = """
        organization_id, connection_id, name, adapter_kind, status,
        secret_reference, config_json, version, created_at, updated_at
        """;

    private const string GrantColumns = """
        organization_id, grant_id, connection_id, grantee_type, grantee_id,
        operations_json, status, version, created_at, updated_at
        """;

    private const string EndpointColumns = """
        organization_id, endpoint_id, connection_id, name, mapping_type,
        mapping_config_json, status, max_body_bytes, rate_limit_per_minute,
        replay_window_seconds, version, created_at, updated_at
        """;

    private const string ActionColumns = """
        organization_id, action_id, connection_id, operation, rule_id,
        source_event_id, source_type, source_id, target_json, request_json,
        idempotency_key, status, attempts, timeout_seconds, lease_owner,
        lease_expires_at, next_attempt_at, last_error_code, last_error,
        external_id, external_freshness_at, response_json, exception_work_item_id,
        created_at, updated_at, completed_at
        """;

    private const string ExceptionColumns = """
        organization_id, exception_id, action_id, connection_id, work_item_id,
        status, reason_code, detail, resolution_note, created_at, updated_at,
        resolved_at
        """;

    private static readonly string[] ConnectionConfigKeys =
        ["endpointUrl", "channel", "notificationChannel", "timeoutSeconds"];

    private static readonly string[] EndpointMappingConfigKeys = ["kind", "priority"];

    private static string NormalizeEndpointMappingConfig(JsonElement? config, string mappingType)
    {
        var json = IntegrationValidation.NormalizeSafeConfig(config, EndpointMappingConfigKeys);
        var (priority, kind) = ReadEndpointMappingConfig(json);
        if (mappingType == IntegrationMappingTypes.WorkItemCreate)
        {
            if (!WorkItemPriorities.IsValid(priority) || !OperationsDefinitionValidator.IsSafeToken(kind, 64))
            {
                throw new OperationsValidationException(
                    "mappingConfig priority or kind is invalid.");
            }
        }

        return json;
    }

    private static (string Priority, string Kind) ReadEndpointMappingConfig(string json)
    {
        var priority = WorkItemPriorities.Normal;
        var kind = "task";
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind == JsonValueKind.Object)
            {
                foreach (var property in document.RootElement.EnumerateObject())
                {
                    if (property.Value.ValueKind != JsonValueKind.String)
                    {
                        continue;
                    }

                    var value = property.Value.GetString();
                    if (property.Name == "priority" && !string.IsNullOrWhiteSpace(value))
                    {
                        priority = value.Trim().ToLowerInvariant();
                    }
                    else if (property.Name == "kind" && !string.IsNullOrWhiteSpace(value))
                    {
                        kind = value.Trim().ToLowerInvariant();
                    }
                }
            }
        }
        catch (JsonException)
        {
        }

        return (priority, kind);
    }

    private static string NormalizeActionPayload(JsonElement? payload)
    {
        if (payload is null || payload.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return "{}";
        }

        if (payload.Value.ValueKind != JsonValueKind.Object)
        {
            throw new OperationsValidationException("payload must be a JSON object.");
        }

        var json = payload.Value.GetRawText();
        BusinessEventPayloadValidator.Validate(json);
        return json;
    }

    private static IntegrationConnectionRecord? ReadConnectionById(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string connectionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ConnectionColumns}
            FROM integration_connections
            WHERE organization_id = $organization AND connection_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", connectionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadConnection(reader) : null;
    }

    private static IntegrationConnectionRecord ReadConnection(SqliteDataReader reader) =>
        new(
            reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetString(4), reader.GetString(5),
            reader.GetString(6), reader.GetInt32(7),
            ParseTimestamp(reader.GetString(8)), ParseTimestamp(reader.GetString(9)));

    private static IntegrationGrantRecord? ReadGrantById(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string grantId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {GrantColumns}
            FROM integration_connection_grants
            WHERE organization_id = $organization AND grant_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", grantId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadGrant(reader) : null;
    }

    private static IntegrationGrantRecord ReadGrant(SqliteDataReader reader) =>
        new(
            reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetString(4), reader.GetString(5),
            reader.GetString(6), reader.GetInt32(7),
            ParseTimestamp(reader.GetString(8)), ParseTimestamp(reader.GetString(9)));

    private static IntegrationEndpointRecord? ReadEndpointById(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string endpointId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {EndpointColumns}
            FROM integration_inbound_endpoints
            WHERE organization_id = $organization AND endpoint_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", endpointId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadEndpoint(reader) : null;
    }

    private static IntegrationEndpointRecord ReadEndpoint(SqliteDataReader reader) =>
        new(
            reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetString(4), reader.GetString(5),
            reader.GetString(6), reader.GetInt32(7), reader.GetInt32(8),
            reader.GetInt32(9), reader.GetInt32(10),
            ParseTimestamp(reader.GetString(11)), ParseTimestamp(reader.GetString(12)));

    private static IntegrationActionRecord? ReadActionById(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string actionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ActionColumns}
            FROM integration_action_outbox
            WHERE organization_id = $organization AND action_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", actionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadAction(reader) : null;
    }

    private static IntegrationActionRecord? ReadActionByKey(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string connectionId,
        string idempotencyKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ActionColumns}
            FROM integration_action_outbox
            WHERE organization_id = $organization
              AND connection_id = $connection
              AND idempotency_key = $key;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$connection", connectionId);
        Add(command, "$key", idempotencyKey);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadAction(reader) : null;
    }

    private static IntegrationActionRecord ReadAction(SqliteDataReader reader) =>
        new(
            reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6), reader.GetString(7), reader.GetString(8),
            reader.GetString(9), reader.GetString(10), reader.GetString(11),
            reader.GetInt32(12), reader.GetInt32(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            reader.IsDBNull(15) ? null : ParseTimestamp(reader.GetString(15)),
            reader.IsDBNull(16) ? null : ParseTimestamp(reader.GetString(16)),
            reader.IsDBNull(17) ? null : reader.GetString(17),
            reader.IsDBNull(18) ? null : reader.GetString(18),
            reader.IsDBNull(19) ? null : reader.GetString(19),
            reader.IsDBNull(20) ? null : ParseTimestamp(reader.GetString(20)),
            reader.IsDBNull(21) ? null : reader.GetString(21),
            reader.IsDBNull(22) ? null : reader.GetString(22),
            ParseTimestamp(reader.GetString(23)), ParseTimestamp(reader.GetString(24)),
            reader.IsDBNull(25) ? null : ParseTimestamp(reader.GetString(25)));

    private static IntegrationActionExceptionRecord? ReadExceptionById(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string exceptionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ExceptionColumns}
            FROM integration_action_exceptions
            WHERE organization_id = $organization AND exception_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", exceptionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadException(reader) : null;
    }

    private static IntegrationActionExceptionRecord ReadException(SqliteDataReader reader) =>
        new(
            reader.GetString(0), reader.GetString(1), reader.GetString(2),
            reader.GetString(3), reader.GetString(4), reader.GetString(5),
            reader.GetString(6), reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            ParseTimestamp(reader.GetString(9)), ParseTimestamp(reader.GetString(10)),
            reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)));
}
