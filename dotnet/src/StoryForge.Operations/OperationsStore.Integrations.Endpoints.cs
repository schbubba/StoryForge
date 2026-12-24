using Microsoft.Data.Sqlite;
using System.Text.Json;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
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
}
