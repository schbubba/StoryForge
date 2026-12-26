using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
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
        var secretReference = string.IsNullOrWhiteSpace(input.SecretReference)
            ? IntegrationSecretReferences.BuildReference(organizationId, id)
            : IntegrationValidation.RequireSecretReference(input.SecretReference);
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
}
