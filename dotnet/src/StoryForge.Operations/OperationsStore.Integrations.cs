using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record IntegrationActionUnknownResult(
    IntegrationActionRecord Action,
    IntegrationActionExceptionRecord Exception);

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

    public IReadOnlyList<IntegrationConnectionRecord> ListConnections(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ConnectionColumns}
                FROM integration_connections
                WHERE organization_id = $organization
                ORDER BY created_at, connection_id;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var items = new List<IntegrationConnectionRecord>();
            while (reader.Read())
            {
                items.Add(ReadConnection(reader));
            }

            return items;
        }
    }

    public IntegrationConnectionRecord? GetConnection(string organizationId, string connectionId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadConnectionById(connection, null, organizationId, connectionId);
        }
    }

    public IntegrationMutationResult<IntegrationConnectionRecord> CreateConnection(
        string organizationId,
        IntegrationConnectionWriteInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        var name = IntegrationValidation.RequireName(input.Name);
        var adapterKind = input.AdapterKind?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!IntegrationAdapterKinds.IsValid(adapterKind))
        {
            throw new OperationsValidationException(
                "adapterKind must be webhook or signed_webhook.");
        }

        var secretReference = IntegrationValidation.RequireSecretReference(input.SecretReference);
        var status = string.IsNullOrWhiteSpace(input.Status)
            ? IntegrationConnectionStatuses.Active
            : input.Status.Trim().ToLowerInvariant();
        if (!IntegrationConnectionStatuses.IsValid(status))
        {
            throw new OperationsValidationException("status must be active or disabled.");
        }

        var configJson = IntegrationValidation.NormalizeSafeConfig(
            input.Config, ConnectionConfigKeys);
        var id = OperationsIds.NewIntegrationConnection();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO integration_connections (
                        organization_id, connection_id, name, adapter_kind, status,
                        secret_reference, config_json, version, created_at, updated_at)
                    VALUES (
                        $organization, $id, $name, $adapter, $status,
                        $secret, $config, 1, $now, $now);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$id", id);
                Add(insert, "$name", name);
                Add(insert, "$adapter", adapterKind);
                Add(insert, "$status", status);
                Add(insert, "$secret", secretReference);
                Add(insert, "$config", configJson);
                Add(insert, "$now", Timestamp(now));
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                throw new OperationsConflictException(
                    "A connection with this name already exists.",
                    "integration.connection.name-conflict");
            }

            var created = ReadConnectionById(connection, transaction, organizationId, id)!;
            transaction.Commit();
            return new IntegrationMutationResult<IntegrationConnectionRecord>(
                created,
                ["name", "adapterKind", "status", "secretReference", "config"],
                false);
        }
    }

    public IntegrationMutationResult<IntegrationConnectionRecord> UpdateConnection(
        string organizationId,
        string connectionId,
        IntegrationConnectionWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(connectionId, "connectionId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadConnectionById(connection, transaction, organizationId, connectionId)
                ?? throw new OperationsNotFoundException("integration_connection", connectionId);
            if (expectedUpdatedAt is not null && current.UpdatedAt != expectedUpdatedAt)
            {
                throw new OperationsPreconditionFailedException(
                    "The connection changed since it was read.");
            }

            var name = current.Name;
            var adapterKind = current.AdapterKind;
            var status = current.Status;
            var secretReference = current.SecretReference;
            var configJson = current.ConfigJson;
            var changed = new List<string>();
            if (input.Name is not null)
            {
                var value = IntegrationValidation.RequireName(input.Name);
                if (!string.Equals(value, name, StringComparison.Ordinal))
                {
                    name = value;
                    changed.Add("name");
                }
            }

            if (input.AdapterKind is not null)
            {
                var value = input.AdapterKind.Trim().ToLowerInvariant();
                if (!IntegrationAdapterKinds.IsValid(value))
                {
                    throw new OperationsValidationException(
                        "adapterKind must be webhook or signed_webhook.");
                }

                if (!string.Equals(value, adapterKind, StringComparison.Ordinal))
                {
                    adapterKind = value;
                    changed.Add("adapterKind");
                }
            }

            if (input.Status is not null)
            {
                var value = input.Status.Trim().ToLowerInvariant();
                if (!IntegrationConnectionStatuses.IsValid(value))
                {
                    throw new OperationsValidationException("status must be active or disabled.");
                }

                if (!string.Equals(value, status, StringComparison.Ordinal))
                {
                    status = value;
                    changed.Add("status");
                }
            }

            if (input.SecretReference is not null)
            {
                var value = IntegrationValidation.RequireSecretReference(input.SecretReference);
                if (!string.Equals(value, secretReference, StringComparison.Ordinal))
                {
                    secretReference = value;
                    changed.Add("secretReference");
                }
            }

            if (input.Config is not null)
            {
                var value = IntegrationValidation.NormalizeSafeConfig(
                    input.Config, ConnectionConfigKeys);
                if (!string.Equals(value, configJson, StringComparison.Ordinal))
                {
                    configJson = value;
                    changed.Add("config");
                }
            }

            if (changed.Count == 0)
            {
                transaction.Commit();
                return new IntegrationMutationResult<IntegrationConnectionRecord>(
                    current, [], true);
            }

            try
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE integration_connections
                    SET name = $name, adapter_kind = $adapter, status = $status,
                        secret_reference = $secret, config_json = $config,
                        version = version + 1, updated_at = $now
                    WHERE organization_id = $organization AND connection_id = $id;
                    """;
                Add(update, "$name", name);
                Add(update, "$adapter", adapterKind);
                Add(update, "$status", status);
                Add(update, "$secret", secretReference);
                Add(update, "$config", configJson);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$id", connectionId);
                update.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                throw new OperationsConflictException(
                    "A connection with this name already exists.",
                    "integration.connection.name-conflict");
            }

            var updated = ReadConnectionById(connection, transaction, organizationId, connectionId)!;
            transaction.Commit();
            return new IntegrationMutationResult<IntegrationConnectionRecord>(
                updated, changed, false);
        }
    }

    public void DeleteConnectionForRollback(string organizationId, string connectionId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM integration_connections
                WHERE organization_id = $organization AND connection_id = $id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", connectionId);
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<IntegrationGrantRecord> ListGrants(
        string organizationId,
        string? connectionId = null)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {GrantColumns}
                FROM integration_connection_grants
                WHERE organization_id = $organization
                  AND ($connection IS NULL OR connection_id = $connection)
                ORDER BY created_at, grant_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            using var reader = command.ExecuteReader();
            var items = new List<IntegrationGrantRecord>();
            while (reader.Read())
            {
                items.Add(ReadGrant(reader));
            }

            return items;
        }
    }

    public IntegrationGrantRecord? GetGrant(string organizationId, string grantId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(grantId, "grantId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadGrantById(connection, null, organizationId, grantId);
        }
    }

    public IntegrationMutationResult<IntegrationGrantRecord> CreateGrant(
        string organizationId,
        string connectionId,
        IntegrationGrantWriteInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(connectionId, "connectionId");
        ArgumentNullException.ThrowIfNull(input);
        var granteeType = input.GranteeType?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!IntegrationGranteeTypes.IsValid(granteeType))
        {
            throw new OperationsValidationException("granteeType must be endpoint or rule.");
        }

        var granteeId = IntegrationValidation.RequireGranteeId(input.GranteeId);
        var operations = IntegrationValidation.NormalizeOperations(
            input.Operations, IntegrationActionOperations.GrantCatalogue);
        var status = string.IsNullOrWhiteSpace(input.Status)
            ? IntegrationGrantStatuses.Active
            : input.Status.Trim().ToLowerInvariant();
        if (!IntegrationGrantStatuses.IsValid(status))
        {
            throw new OperationsValidationException("status must be active or revoked.");
        }

        var operationsJson = JsonSerializer.Serialize(operations, OperationsJson.Options);
        var id = OperationsIds.NewIntegrationGrant();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (ReadConnectionById(connection, transaction, organizationId, connectionId) is null)
            {
                throw new OperationsNotFoundException("integration_connection", connectionId);
            }

            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO integration_connection_grants (
                        organization_id, grant_id, connection_id, grantee_type,
                        grantee_id, operations_json, status, version, created_at, updated_at)
                    VALUES (
                        $organization, $id, $connection, $granteeType,
                        $granteeId, $operations, $status, 1, $now, $now);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$id", id);
                Add(insert, "$connection", connectionId);
                Add(insert, "$granteeType", granteeType);
                Add(insert, "$granteeId", granteeId);
                Add(insert, "$operations", operationsJson);
                Add(insert, "$status", status);
                Add(insert, "$now", Timestamp(now));
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                throw new OperationsConflictException(
                    "A grant for this connection and grantee already exists.",
                    "integration.grant.conflict");
            }

            var created = ReadGrantById(connection, transaction, organizationId, id)!;
            transaction.Commit();
            return new IntegrationMutationResult<IntegrationGrantRecord>(
                created, ["granteeType", "granteeId", "operations", "status"], false);
        }
    }

    public IntegrationMutationResult<IntegrationGrantRecord> UpdateGrant(
        string organizationId,
        string grantId,
        IntegrationGrantWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(grantId, "grantId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadGrantById(connection, transaction, organizationId, grantId)
                ?? throw new OperationsNotFoundException("integration_grant", grantId);
            if (expectedUpdatedAt is not null && current.UpdatedAt != expectedUpdatedAt)
            {
                throw new OperationsPreconditionFailedException(
                    "The grant changed since it was read.");
            }

            var operationsJson = current.OperationsJson;
            var status = current.Status;
            var changed = new List<string>();
            if (input.Operations is not null)
            {
                var operations = IntegrationValidation.NormalizeOperations(
                    input.Operations, IntegrationActionOperations.GrantCatalogue);
                var value = JsonSerializer.Serialize(operations, OperationsJson.Options);
                if (!string.Equals(value, operationsJson, StringComparison.Ordinal))
                {
                    operationsJson = value;
                    changed.Add("operations");
                }
            }

            if (input.Status is not null)
            {
                var value = input.Status.Trim().ToLowerInvariant();
                if (!IntegrationGrantStatuses.IsValid(value))
                {
                    throw new OperationsValidationException("status must be active or revoked.");
                }

                if (!string.Equals(value, status, StringComparison.Ordinal))
                {
                    status = value;
                    changed.Add("status");
                }
            }

            if (changed.Count == 0)
            {
                transaction.Commit();
                return new IntegrationMutationResult<IntegrationGrantRecord>(
                    current, [], true);
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE integration_connection_grants
                SET operations_json = $operations, status = $status,
                    version = version + 1, updated_at = $now
                WHERE organization_id = $organization AND grant_id = $id;
                """;
            Add(update, "$operations", operationsJson);
            Add(update, "$status", status);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$id", grantId);
            update.ExecuteNonQuery();
            var updated = ReadGrantById(connection, transaction, organizationId, grantId)!;
            transaction.Commit();
            return new IntegrationMutationResult<IntegrationGrantRecord>(updated, changed, false);
        }
    }

    public void DeleteGrantForRollback(string organizationId, string grantId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(grantId, "grantId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM integration_connection_grants
                WHERE organization_id = $organization AND grant_id = $id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", grantId);
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<IntegrationEndpointRecord> ListEndpoints(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {EndpointColumns}
                FROM integration_inbound_endpoints
                WHERE organization_id = $organization
                ORDER BY created_at, endpoint_id;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var items = new List<IntegrationEndpointRecord>();
            while (reader.Read())
            {
                items.Add(ReadEndpoint(reader));
            }

            return items;
        }
    }

    public IntegrationEndpointRecord? GetEndpoint(string organizationId, string endpointId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(endpointId, "endpointId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadEndpointById(connection, null, organizationId, endpointId);
        }
    }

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

    public IntegrationMutationResult<IntegrationEndpointRecord> CreateEndpoint(
        string organizationId,
        IntegrationEndpointWriteInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        var connectionId = input.ConnectionId?.Trim() ?? string.Empty;
        RequireIdentifier(connectionId, "connectionId");
        var name = IntegrationValidation.RequireName(input.Name);
        var mappingType = input.MappingType?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!IntegrationMappingTypes.IsValid(mappingType))
        {
            throw new OperationsValidationException(
                "mappingType must be event.record or work_item.create.");
        }

        var mappingConfigJson = NormalizeEndpointMappingConfig(input.MappingConfig, mappingType);
        var status = string.IsNullOrWhiteSpace(input.Status)
            ? IntegrationEndpointStatuses.Active
            : input.Status.Trim().ToLowerInvariant();
        if (!IntegrationEndpointStatuses.IsValid(status))
        {
            throw new OperationsValidationException("status must be active or disabled.");
        }

        var maxBodyBytes = input.MaxBodyBytes ?? 16384;
        if (maxBodyBytes is < 256 or > 1048576)
        {
            throw new OperationsValidationException(
                "maxBodyBytes must be between 256 and 1048576.");
        }

        var rateLimit = input.RateLimitPerMinute ?? 60;
        if (rateLimit is < 1 or > 600)
        {
            throw new OperationsValidationException(
                "rateLimitPerMinute must be between 1 and 600.");
        }

        var replayWindow = input.ReplayWindowSeconds ?? 300;
        if (replayWindow is < 30 or > 86400)
        {
            throw new OperationsValidationException(
                "replayWindowSeconds must be between 30 and 86400.");
        }

        var id = OperationsIds.NewIntegrationEndpoint();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (ReadConnectionById(connection, transaction, organizationId, connectionId) is null)
            {
                throw new OperationsNotFoundException("integration_connection", connectionId);
            }

            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO integration_inbound_endpoints (
                        organization_id, endpoint_id, connection_id, name, mapping_type,
                        mapping_config_json, status, max_body_bytes, rate_limit_per_minute,
                        replay_window_seconds, version, created_at, updated_at)
                    VALUES (
                        $organization, $id, $connection, $name, $mapping,
                        $mappingConfig, $status, $maxBytes, $rate,
                        $replay, 1, $now, $now);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$id", id);
                Add(insert, "$connection", connectionId);
                Add(insert, "$name", name);
                Add(insert, "$mapping", mappingType);
                Add(insert, "$mappingConfig", mappingConfigJson);
                Add(insert, "$status", status);
                Add(insert, "$maxBytes", maxBodyBytes);
                Add(insert, "$rate", rateLimit);
                Add(insert, "$replay", replayWindow);
                Add(insert, "$now", Timestamp(now));
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                throw new OperationsConflictException(
                    "An endpoint with this name already exists.",
                    "integration.endpoint.name-conflict");
            }

            var created = ReadEndpointById(connection, transaction, organizationId, id)!;
            transaction.Commit();
            return new IntegrationMutationResult<IntegrationEndpointRecord>(
                created,
                ["connectionId", "name", "mappingType", "mappingConfig", "status",
                    "maxBodyBytes", "rateLimitPerMinute", "replayWindowSeconds"],
                false);
        }
    }

    public IntegrationMutationResult<IntegrationEndpointRecord> UpdateEndpoint(
        string organizationId,
        string endpointId,
        IntegrationEndpointWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(endpointId, "endpointId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadEndpointById(connection, transaction, organizationId, endpointId)
                ?? throw new OperationsNotFoundException("integration_endpoint", endpointId);
            if (expectedUpdatedAt is not null && current.UpdatedAt != expectedUpdatedAt)
            {
                throw new OperationsPreconditionFailedException(
                    "The endpoint changed since it was read.");
            }

            var name = current.Name;
            var mappingType = current.MappingType;
            var mappingConfigJson = current.MappingConfigJson;
            var status = current.Status;
            var maxBodyBytes = current.MaxBodyBytes;
            var rateLimit = current.RateLimitPerMinute;
            var replayWindow = current.ReplayWindowSeconds;
            var changed = new List<string>();
            if (input.ConnectionId is not null
                && !string.Equals(input.ConnectionId.Trim(), current.ConnectionId, StringComparison.Ordinal))
            {
                throw new OperationsValidationException(
                    "connectionId cannot be changed on an endpoint.");
            }

            if (input.Name is not null)
            {
                var value = IntegrationValidation.RequireName(input.Name);
                if (!string.Equals(value, name, StringComparison.Ordinal))
                {
                    name = value;
                    changed.Add("name");
                }
            }

            if (input.MappingType is not null)
            {
                var value = input.MappingType.Trim().ToLowerInvariant();
                if (!IntegrationMappingTypes.IsValid(value))
                {
                    throw new OperationsValidationException(
                        "mappingType must be event.record or work_item.create.");
                }

                if (!string.Equals(value, mappingType, StringComparison.Ordinal))
                {
                    mappingType = value;
                    changed.Add("mappingType");
                }
            }

            if (input.MappingConfig is not null)
            {
                var value = NormalizeEndpointMappingConfig(input.MappingConfig, mappingType);
                if (!string.Equals(value, mappingConfigJson, StringComparison.Ordinal))
                {
                    mappingConfigJson = value;
                    changed.Add("mappingConfig");
                }
            }

            if (input.Status is not null)
            {
                var value = input.Status.Trim().ToLowerInvariant();
                if (!IntegrationEndpointStatuses.IsValid(value))
                {
                    throw new OperationsValidationException("status must be active or disabled.");
                }

                if (!string.Equals(value, status, StringComparison.Ordinal))
                {
                    status = value;
                    changed.Add("status");
                }
            }

            if (input.MaxBodyBytes is not null)
            {
                var value = input.MaxBodyBytes.Value;
                if (value is < 256 or > 1048576)
                {
                    throw new OperationsValidationException(
                        "maxBodyBytes must be between 256 and 1048576.");
                }

                if (value != maxBodyBytes)
                {
                    maxBodyBytes = value;
                    changed.Add("maxBodyBytes");
                }
            }

            if (input.RateLimitPerMinute is not null)
            {
                var value = input.RateLimitPerMinute.Value;
                if (value is < 1 or > 600)
                {
                    throw new OperationsValidationException(
                        "rateLimitPerMinute must be between 1 and 600.");
                }

                if (value != rateLimit)
                {
                    rateLimit = value;
                    changed.Add("rateLimitPerMinute");
                }
            }

            if (input.ReplayWindowSeconds is not null)
            {
                var value = input.ReplayWindowSeconds.Value;
                if (value is < 30 or > 86400)
                {
                    throw new OperationsValidationException(
                        "replayWindowSeconds must be between 30 and 86400.");
                }

                if (value != replayWindow)
                {
                    replayWindow = value;
                    changed.Add("replayWindowSeconds");
                }
            }

            if (changed.Count == 0)
            {
                transaction.Commit();
                return new IntegrationMutationResult<IntegrationEndpointRecord>(
                    current, [], true);
            }

            try
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE integration_inbound_endpoints
                    SET name = $name, mapping_type = $mapping,
                        mapping_config_json = $mappingConfig, status = $status,
                        max_body_bytes = $maxBytes, rate_limit_per_minute = $rate,
                        replay_window_seconds = $replay, version = version + 1,
                        updated_at = $now
                    WHERE organization_id = $organization AND endpoint_id = $id;
                    """;
                Add(update, "$name", name);
                Add(update, "$mapping", mappingType);
                Add(update, "$mappingConfig", mappingConfigJson);
                Add(update, "$status", status);
                Add(update, "$maxBytes", maxBodyBytes);
                Add(update, "$rate", rateLimit);
                Add(update, "$replay", replayWindow);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$id", endpointId);
                update.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                throw new OperationsConflictException(
                    "An endpoint with this name already exists.",
                    "integration.endpoint.name-conflict");
            }

            var updated = ReadEndpointById(connection, transaction, organizationId, endpointId)!;
            transaction.Commit();
            return new IntegrationMutationResult<IntegrationEndpointRecord>(updated, changed, false);
        }
    }

    public void DeleteEndpointForRollback(string organizationId, string endpointId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(endpointId, "endpointId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM integration_inbound_endpoints
                WHERE organization_id = $organization AND endpoint_id = $id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", endpointId);
            command.ExecuteNonQuery();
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

    internal List<IntegrationActionRecord> QueueNotificationActionsInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string ruleId,
        string? businessEventId,
        string eventKey,
        string subjectType,
        string subjectId,
        string notificationPayloadJson,
        DateTimeOffset now)
    {
        var queued = new List<IntegrationActionRecord>();
        var connections = new List<IntegrationConnectionRecord>();
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = $"""
                SELECT {ConnectionColumns}
                FROM integration_connections
                WHERE organization_id = $organization AND status = 'active'
                ORDER BY connection_id;
                """;
            Add(select, "$organization", organizationId);
            using var reader = select.ExecuteReader();
            while (reader.Read())
            {
                connections.Add(ReadConnection(reader));
            }
        }

        foreach (var integrationConnection in connections)
        {
            if (!HasActiveGrantInTransaction(
                    connection, transaction, organizationId,
                    integrationConnection.ConnectionId, IntegrationGranteeTypes.Rule,
                    ruleId, IntegrationActionOperations.NotificationDeliver))
            {
                continue;
            }

            var idempotencyKey = $"notif:{eventKey}";
            if (idempotencyKey.Length > 200)
            {
                var hash = Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(eventKey)))
                    .ToLowerInvariant();
                idempotencyKey = $"notif:{hash[..32]}";
            }

            var actionId = OperationsIds.NewIntegrationAction();
            var targetJson = JsonSerializer.Serialize(new Dictionary<string, object?>
            {
                ["subjectType"] = subjectType,
                ["subjectId"] = subjectId,
            }, OperationsJson.Options);
            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT OR IGNORE INTO integration_action_outbox (
                        organization_id, action_id, connection_id, operation, rule_id,
                        source_event_id, source_type, source_id, target_json, request_json,
                        idempotency_key, status, attempts, timeout_seconds,
                        lease_owner, lease_expires_at, next_attempt_at,
                        last_error_code, last_error, external_id, external_freshness_at,
                        response_json, exception_work_item_id, created_at, updated_at,
                        completed_at)
                    VALUES (
                        $organization, $id, $connection, $operation, $rule,
                        $event, 'business_event', $source, $target, $request,
                        $key, 'pending', 0, 15,
                        NULL, NULL, $now,
                        NULL, NULL, NULL, NULL,
                        NULL, NULL, $now, $now, NULL);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$id", actionId);
                Add(insert, "$connection", integrationConnection.ConnectionId);
                Add(insert, "$operation", IntegrationActionOperations.NotificationDeliver);
                Add(insert, "$rule", ruleId);
                Add(insert, "$event", businessEventId);
                Add(insert, "$source", subjectId);
                Add(insert, "$target", targetJson);
                Add(insert, "$request", notificationPayloadJson);
                Add(insert, "$key", idempotencyKey);
                Add(insert, "$now", Timestamp(now));
                if (insert.ExecuteNonQuery() == 1)
                {
                    queued.Add(ReadActionById(
                        connection, transaction, organizationId, actionId)!);
                }
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                throw new OperationsConflictException(
                    "Notification action could not be queued for this grant.",
                    "integration.action.conflict");
            }
        }

        return queued;
    }

    public IntegrationActionEnqueueResult EnqueueIntegrationAction(
        string organizationId,
        IntegrationActionEnqueueInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        var connectionId = input.ConnectionId?.Trim() ?? string.Empty;
        RequireIdentifier(connectionId, "connectionId");
        var operation = input.Operation?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!IntegrationActionOperations.IsValid(operation))
        {
            throw new OperationsValidationException(
                "operation must be notification.deliver or webhook.post.");
        }

        var idempotencyKey = IntegrationValidation.RequireIdempotencyKey(input.IdempotencyKey);
        var ruleId = IntegrationValidation.OptionalSafeToken(input.RuleId, "ruleId", 128);
        var payloadJson = NormalizeActionPayload(input.Payload);
        var actionId = OperationsIds.NewIntegrationAction();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var integrationConnection = ReadConnectionById(
                connection, transaction, organizationId, connectionId)
                ?? throw new OperationsNotFoundException("integration_connection", connectionId);
            if (integrationConnection.Status != IntegrationConnectionStatuses.Active)
            {
                throw new OperationsConflictException(
                    "The connection is disabled.", "integration.connection.disabled");
            }

            var allowed = ruleId is not null
                ? HasActiveGrantInTransaction(
                    connection, transaction, organizationId, connectionId,
                    IntegrationGranteeTypes.Rule, ruleId, operation)
                : HasAnyActiveGrantForOperationInTransaction(
                    connection, transaction, organizationId, connectionId, operation);
            if (!allowed)
            {
                throw new OperationsConflictException(
                    "No active grant allows this operation on this connection.",
                    "integration.grant.required");
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT OR IGNORE INTO integration_action_outbox (
                        organization_id, action_id, connection_id, operation, rule_id,
                        source_event_id, source_type, source_id, target_json, request_json,
                        idempotency_key, status, attempts, timeout_seconds,
                        lease_owner, lease_expires_at, next_attempt_at,
                        last_error_code, last_error, external_id, external_freshness_at,
                        response_json, exception_work_item_id, created_at, updated_at,
                        completed_at)
                    VALUES (
                        $organization, $id, $connection, $operation, $rule,
                        NULL, 'admin', $source, '{}', $request,
                        $key, 'pending', 0, 15,
                        NULL, NULL, $now,
                        NULL, NULL, NULL, NULL,
                        NULL, NULL, $now, $now, NULL);
                    """;
                Add(insert, "$organization", organizationId);
                Add(insert, "$id", actionId);
                Add(insert, "$connection", connectionId);
                Add(insert, "$operation", operation);
                Add(insert, "$rule", ruleId);
                Add(insert, "$source", ruleId ?? connectionId);
                Add(insert, "$request", payloadJson);
                Add(insert, "$key", idempotencyKey);
                Add(insert, "$now", Timestamp(now));
                var created = insert.ExecuteNonQuery() == 1;
                var action = ReadActionByKey(
                    connection, transaction, organizationId, connectionId, idempotencyKey)!;
                transaction.Commit();
                return new IntegrationActionEnqueueResult(action, created);
            }
        }
    }

    public IReadOnlyList<IntegrationActionRecord> ListActions(
        string organizationId,
        string? status = null,
        int limit = 100)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ActionColumns}
                FROM integration_action_outbox
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at DESC, action_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", status);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var items = new List<IntegrationActionRecord>();
            while (reader.Read())
            {
                items.Add(ReadAction(reader));
            }

            return items;
        }
    }

    public IntegrationActionRecord? GetAction(string organizationId, string actionId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(actionId, "actionId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadActionById(connection, null, organizationId, actionId);
        }
    }

    public IReadOnlyList<IntegrationActionRecord> ClaimDueIntegrationActions(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20)
    {
        RequireIdentifier(leaseOwner, "leaseOwner");
        var bounded = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var candidates = new List<IntegrationActionRecord>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"""
                    SELECT {ActionColumns}
                    FROM integration_action_outbox
                    WHERE (status = 'pending'
                           AND (next_attempt_at IS NULL OR next_attempt_at <= $now))
                       OR (status = 'dispatching'
                           AND (lease_expires_at IS NULL OR lease_expires_at <= $now))
                    ORDER BY created_at, action_id
                    LIMIT $limit;
                    """;
                Add(select, "$now", Timestamp(now));
                Add(select, "$limit", bounded);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    candidates.Add(ReadAction(reader));
                }
            }

            var claimed = new List<IntegrationActionRecord>(candidates.Count);
            foreach (var candidate in candidates)
            {
                using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE integration_action_outbox
                        SET status = 'dispatching',
                            lease_owner = $owner,
                            lease_expires_at = $expires,
                            attempts = attempts + 1,
                            updated_at = $now
                        WHERE organization_id = $organization AND action_id = $action
                          AND status IN ('pending', 'dispatching');
                        """;
                    Add(update, "$owner", leaseOwner);
                    Add(update, "$expires", Timestamp(leaseExpiresAt));
                    Add(update, "$now", Timestamp(now));
                    Add(update, "$organization", candidate.OrganizationId);
                    Add(update, "$action", candidate.ActionId);
                    if (update.ExecuteNonQuery() == 1)
                    {
                        claimed.Add(ReadActionById(
                            connection, transaction, candidate.OrganizationId,
                            candidate.ActionId)!);
                    }
                }
            }

            transaction.Commit();
            return claimed;
        }
    }

    public IntegrationActionRecord? SucceedIntegrationAction(
        string organizationId,
        string actionId,
        string leaseOwner,
        string? externalId,
        DateTimeOffset? freshnessAt,
        string responseJson,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(actionId, "actionId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE integration_action_outbox
                SET status = 'succeeded', external_id = $external,
                    external_freshness_at = $freshness, response_json = $response,
                    lease_owner = NULL, lease_expires_at = NULL, next_attempt_at = NULL,
                    last_error_code = NULL, last_error = NULL,
                    updated_at = $now, completed_at = $now
                WHERE organization_id = $organization AND action_id = $action
                  AND status = 'dispatching' AND lease_owner = $owner;
                """;
            Add(update, "$external", externalId);
            Add(update, "$freshness", freshnessAt is null ? null : Timestamp(freshnessAt.Value));
            Add(update, "$response", responseJson);
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$action", actionId);
            Add(update, "$owner", leaseOwner);
            if (update.ExecuteNonQuery() != 1)
            {
                transaction.Commit();
                return null;
            }

            var updated = ReadActionById(connection, transaction, organizationId, actionId)!;
            transaction.Commit();
            return updated;
        }
    }

    public (IntegrationActionRecord Action, bool Final)? FailIntegrationAction(
        string organizationId,
        string actionId,
        string leaseOwner,
        string reasonCode,
        string detail,
        int maxAttempts,
        TimeSpan retryDelay,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(actionId, "actionId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadActionById(connection, transaction, organizationId, actionId);
            if (current is null
                || current.Status != IntegrationActionStatuses.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                transaction.Commit();
                return null;
            }

            var final = current.Attempts >= maxAttempts;
            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE integration_action_outbox
                SET status = $status, last_error_code = $code, last_error = $error,
                    lease_owner = NULL, lease_expires_at = NULL,
                    next_attempt_at = $next, updated_at = $now,
                    completed_at = $completed
                WHERE organization_id = $organization AND action_id = $action;
                """;
            Add(update, "$status", final
                ? IntegrationActionStatuses.Failed
                : IntegrationActionStatuses.Pending);
            Add(update, "$code", reasonCode);
            Add(update, "$error", detail);
            Add(update, "$next", final ? null : Timestamp(now + retryDelay));
            Add(update, "$now", Timestamp(now));
            Add(update, "$completed", final ? Timestamp(now) : null);
            Add(update, "$organization", organizationId);
            Add(update, "$action", actionId);
            update.ExecuteNonQuery();
            var updated = ReadActionById(connection, transaction, organizationId, actionId)!;
            transaction.Commit();
            return (updated, final);
        }
    }

    public IntegrationActionUnknownResult? MarkIntegrationActionUnknown(
        string organizationId,
        string actionId,
        string leaseOwner,
        string reasonCode,
        string detail,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(actionId, "actionId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadActionById(connection, transaction, organizationId, actionId);
            if (current is null
                || current.Status != IntegrationActionStatuses.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                transaction.Commit();
                return null;
            }

            var workItemId = OperationsIds.NewWorkItem();
            using (var insert = connection.CreateCommand())
            {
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
                        'integration_exception', 'Integration action needs review', $detail,
                        'open', 'high',
                        NULL, NULL, NULL,
                        '[]', NULL,
                        NULL, 1, $now,
                        $now, NULL, NULL);
                    """;
                Add(insert, "$id", workItemId);
                Add(insert, "$organization", organizationId);
                Add(insert, "$detail",
                    detail.Length > 1000 ? detail[..1000] : detail);
                Add(insert, "$now", Timestamp(now));
                insert.ExecuteNonQuery();
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE integration_action_outbox
                    SET status = 'unknown', last_error_code = $code, last_error = $error,
                        lease_owner = NULL, lease_expires_at = NULL, next_attempt_at = NULL,
                        exception_work_item_id = $workItem, updated_at = $now,
                        completed_at = $now
                    WHERE organization_id = $organization AND action_id = $action;
                    """;
                Add(update, "$code", reasonCode);
                Add(update, "$error", detail);
                Add(update, "$workItem", workItemId);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$action", actionId);
                update.ExecuteNonQuery();
            }

            var exceptionId = OperationsIds.NewIntegrationException();
            using (var exception = connection.CreateCommand())
            {
                exception.Transaction = transaction;
                exception.CommandText = """
                    INSERT INTO integration_action_exceptions (
                        organization_id, exception_id, action_id, connection_id,
                        work_item_id, status, reason_code, detail, resolution_note,
                        created_at, updated_at, resolved_at)
                    VALUES (
                        $organization, $id, $action, $connection,
                        $workItem, 'open', $code, $detail, NULL,
                        $now, $now, NULL);
                    """;
                Add(exception, "$organization", organizationId);
                Add(exception, "$id", exceptionId);
                Add(exception, "$action", actionId);
                Add(exception, "$connection", current.ConnectionId);
                Add(exception, "$workItem", workItemId);
                Add(exception, "$code", reasonCode);
                Add(exception, "$detail", detail.Length > 1000 ? detail[..1000] : detail);
                Add(exception, "$now", Timestamp(now));
                exception.ExecuteNonQuery();
            }

            var action = ReadActionById(connection, transaction, organizationId, actionId)!;
            var exceptionRow = ReadExceptionById(
                connection, transaction, organizationId, exceptionId)!;
            transaction.Commit();
            return new IntegrationActionUnknownResult(action, exceptionRow);
        }
    }

    public IReadOnlyList<IntegrationActionExceptionRecord> ListExceptions(
        string organizationId,
        string? status = null,
        int limit = 100)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ExceptionColumns}
                FROM integration_action_exceptions
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at DESC, exception_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", status);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var items = new List<IntegrationActionExceptionRecord>();
            while (reader.Read())
            {
                items.Add(ReadException(reader));
            }

            return items;
        }
    }

    public IntegrationActionRecord? RetryFailedIntegrationAction(
        string organizationId,
        string actionId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(actionId, "actionId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadActionById(connection, transaction, organizationId, actionId)
                ?? throw new OperationsNotFoundException("integration_action", actionId);
            if (current.Status == IntegrationActionStatuses.Unknown)
            {
                throw new OperationsConflictException(
                    "An unknown outcome is never retried automatically. Resolve the exception work item.",
                    "integration.action.unknown");
            }

            if (current.Status != IntegrationActionStatuses.Failed)
            {
                throw new OperationsConflictException(
                    "Only failed actions can be retried.",
                    "integration.action.not-failed");
            }

            using var update = connection.CreateCommand();
            update.Transaction = transaction;
            update.CommandText = """
                UPDATE integration_action_outbox
                SET status = 'pending', attempts = 0, next_attempt_at = $now,
                    lease_owner = NULL, lease_expires_at = NULL,
                    last_error_code = NULL, last_error = NULL,
                    updated_at = $now, completed_at = NULL
                WHERE organization_id = $organization AND action_id = $action;
                """;
            Add(update, "$now", Timestamp(now));
            Add(update, "$organization", organizationId);
            Add(update, "$action", actionId);
            update.ExecuteNonQuery();
            var updated = ReadActionById(connection, transaction, organizationId, actionId)!;
            transaction.Commit();
            return updated;
        }
    }

    public IntegrationActionExceptionRecord ResolveIntegrationException(
        string organizationId,
        string exceptionId,
        string? resolutionNote,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(exceptionId, "exceptionId");
        var note = string.IsNullOrWhiteSpace(resolutionNote)
            ? null
            : resolutionNote.Trim();
        if (note is { Length: > 500 } || note?.Any(char.IsControl) == true)
        {
            throw new OperationsValidationException(
                "resolutionNote must be at most 500 printable characters.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadExceptionById(connection, transaction, organizationId, exceptionId)
                ?? throw new OperationsNotFoundException("integration_exception", exceptionId);
            if (current.Status == "resolved")
            {
                transaction.Commit();
                return current;
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE integration_action_exceptions
                    SET status = 'resolved', resolution_note = $note,
                        updated_at = $now, resolved_at = $now
                    WHERE organization_id = $organization AND exception_id = $id;
                    """;
                Add(update, "$note", note);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$id", exceptionId);
                update.ExecuteNonQuery();
            }

            using (var complete = connection.CreateCommand())
            {
                complete.Transaction = transaction;
                complete.CommandText = """
                    UPDATE work_items
                    SET status = 'done', version = version + 1,
                        updated_at = $now, completed_at = $now
                    WHERE organization_id = $organization AND work_item_id = $workItem
                      AND status = 'open';
                    """;
                Add(complete, "$now", Timestamp(now));
                Add(complete, "$organization", organizationId);
                Add(complete, "$workItem", current.WorkItemId);
                complete.ExecuteNonQuery();
            }

            var updated = ReadExceptionById(connection, transaction, organizationId, exceptionId)!;
            transaction.Commit();
            return updated;
        }
    }

    internal static bool HasActiveGrantInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string connectionId,
        string granteeType,
        string granteeId,
        string operation)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT operations_json
            FROM integration_connection_grants
            WHERE organization_id = $organization
              AND connection_id = $connection
              AND grantee_type = $granteeType
              AND grantee_id = $granteeId
              AND status = 'active';
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$connection", connectionId);
        Add(command, "$granteeType", granteeType);
        Add(command, "$granteeId", granteeId);
        var json = command.ExecuteScalar() as string;
        return json is not null && OperationsContains(json, operation);
    }

    private static bool HasAnyActiveGrantForOperationInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string connectionId,
        string operation)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT operations_json
            FROM integration_connection_grants
            WHERE organization_id = $organization
              AND connection_id = $connection
              AND status = 'active';
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$connection", connectionId);
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (OperationsContains(reader.GetString(0), operation))
            {
                return true;
            }
        }

        return false;
    }

    private static bool OperationsContains(string json, string operation)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            if (document.RootElement.ValueKind != JsonValueKind.Array)
            {
                return false;
            }

            return document.RootElement.EnumerateArray()
                .Any(item => item.ValueKind == JsonValueKind.String
                    && string.Equals(item.GetString(), operation, StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return false;
        }
    }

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
