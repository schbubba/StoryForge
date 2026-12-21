using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
    public IReadOnlyList<ServiceIdentityRecord> ListServiceIdentities(string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT service_identity_id, organization_id, name, description,
                    status, created_by_user_id, created_at, updated_at
                FROM service_identities
                WHERE organization_id = $org
                ORDER BY created_at, service_identity_id;
                """;
            Add(command, "$org", organizationId);
            using var reader = command.ExecuteReader();
            var identities = new List<ServiceIdentityRecord>();
            while (reader.Read())
            {
                identities.Add(ReadServiceIdentity(reader));
            }

            return identities
                .Select(identity => identity with
                {
                    OrganizationRoles = ReadActiveRoles(
                        connection,
                        "organization",
                        organizationId,
                        RbacPrincipal.ServiceType,
                        identity.ServiceIdentityId),
                })
                .ToArray();
        }
    }

    public ServiceIdentityRecord? GetServiceIdentity(string organizationId, string serviceIdentityId)
    {
        lock (_gate)
        {
            using var connection = Open();
            var identity = FindServiceIdentity(connection, organizationId, serviceIdentityId);
            return identity is null
                ? null
                : identity with
                {
                    OrganizationRoles = ReadActiveRoles(
                        connection,
                        "organization",
                        organizationId,
                        RbacPrincipal.ServiceType,
                        identity.ServiceIdentityId),
                };
        }
    }

    public ServiceIdentityRecord? GetServiceIdentityById(string serviceIdentityId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT service_identity_id, organization_id, name, description,
                    status, created_by_user_id, created_at, updated_at
                FROM service_identities WHERE service_identity_id = $id;
                """;
            Add(command, "$id", serviceIdentityId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            var identity = ReadServiceIdentity(reader);
            reader.Close();
            return identity with
            {
                OrganizationRoles = ReadActiveRoles(
                    connection,
                    "organization",
                    identity.OrganizationId,
                    RbacPrincipal.ServiceType,
                    identity.ServiceIdentityId),
            };
        }
    }

    public IReadOnlyList<string> SetServiceIdentityRoles(
        string organizationId,
        string serviceIdentityId,
        IReadOnlyList<string> roles,
        string? assignedByUserId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (FindServiceIdentity(connection, organizationId, serviceIdentityId, transaction) is null)
            {
                throw new KeyNotFoundException(
                    $"Service identity '{serviceIdentityId}' was not found.");
            }

            ReplaceRoleAssignments(
                connection,
                transaction,
                organizationId,
                "organization",
                organizationId,
                RbacPrincipal.ServiceType,
                serviceIdentityId,
                roles,
                assignedByUserId);
            transaction.Commit();
            return ReadActiveRoles(
                connection,
                "organization",
                organizationId,
                RbacPrincipal.ServiceType,
                serviceIdentityId);
        }
    }

    public ServiceIdentityRecord CreateServiceIdentity(
        string organizationId,
        string name,
        string? description,
        IReadOnlyList<string> roles,
        string? createdByUserId,
        string tokenId,
        string tokenPrefix,
        string tokenHash,
        string[] scopes,
        DateTimeOffset? expiresAt,
        string? tokenName = null)
    {
        AgentTokenRules.RejectForNonAgent(scopes);
        var serviceIdentityId = $"svc_{Guid.NewGuid():N}";
        var nowValue = DateTimeOffset.UtcNow;
        var now = Timestamp(nowValue);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO service_identities (
                        service_identity_id, organization_id, name, description,
                        status, created_by_user_id, created_at, updated_at)
                    VALUES ($id, $org, $name, $description, 'active', $by, $now, $now);
                    """;
                Add(insert, "$id", serviceIdentityId);
                Add(insert, "$org", organizationId);
                Add(insert, "$name", name);
                Add(insert, "$description", description);
                Add(insert, "$by", createdByUserId);
                Add(insert, "$now", now);
                insert.ExecuteNonQuery();
            }

            foreach (var role in roles)
            {
                InsertRoleAssignment(
                    connection,
                    transaction,
                    organizationId,
                    "organization",
                    organizationId,
                    RbacPrincipal.ServiceType,
                    serviceIdentityId,
                    role,
                    createdByUserId,
                    now);
            }

            InsertServiceToken(
                connection,
                transaction,
                serviceIdentityId,
                organizationId,
                tokenId,
                tokenName ?? name,
                tokenPrefix,
                tokenHash,
                scopes,
                createdByUserId,
                now,
                expiresAt);
            transaction.Commit();
            return new ServiceIdentityRecord(
                serviceIdentityId,
                organizationId,
                name,
                description,
                "active",
                createdByUserId,
                nowValue,
                nowValue,
                roles.OrderBy(RoleOrder).ToArray());
        }
    }

    public ServiceIdentityTokenRecord CreateServiceIdentityToken(
        string organizationId,
        string serviceIdentityId,
        string tokenId,
        string tokenName,
        string tokenPrefix,
        string tokenHash,
        string[] scopes,
        string? createdByUserId,
        DateTimeOffset? expiresAt,
        bool revokeExisting)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var identity = FindServiceIdentity(connection, organizationId, serviceIdentityId, transaction)
                ?? throw new KeyNotFoundException(
                    $"Service identity '{serviceIdentityId}' was not found.");
            if (identity.Status != "active")
            {
                throw new InvalidOperationException(
                    $"Service identity '{serviceIdentityId}' is {identity.Status}, so it cannot receive a token.");
            }

            if (GetAgentIdForServiceIdentity(connection, serviceIdentityId, transaction) is not null)
            {
                if (!revokeExisting)
                {
                    throw new InvalidOperationException(
                        "Agent tokens must replace the previous active token.");
                }

                scopes = AgentTokenRules.Validate(scopes);
            }
            else
            {
                AgentTokenRules.RejectForNonAgent(scopes);
            }

            var nowValue = DateTimeOffset.UtcNow;
            var now = Timestamp(nowValue);
            if (revokeExisting)
            {
                RevokeServiceTokens(connection, transaction, serviceIdentityId, now);
            }

            InsertServiceToken(
                connection,
                transaction,
                serviceIdentityId,
                organizationId,
                tokenId,
                tokenName,
                tokenPrefix,
                tokenHash,
                scopes,
                createdByUserId,
                now,
                expiresAt);
            transaction.Commit();
            return new ServiceIdentityTokenRecord(
                tokenId,
                serviceIdentityId,
                organizationId,
                tokenName,
                tokenPrefix,
                scopes,
                createdByUserId,
                nowValue,
                expiresAt,
                null,
                null);
        }
    }

    public ServiceIdentityTokenRecord? FindServiceToken(string hash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT token_id, service_identity_id, organization_id, name, prefix,
                    scopes, created_by_user_id, created_at, expires_at,
                    last_used_at, revoked_at
                FROM service_identity_tokens WHERE hash = $hash;
                """;
            Add(command, "$hash", hash);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadServiceToken(reader) : null;
        }
    }

    public void MarkServiceTokenUsed(string tokenId, DateTimeOffset now)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE service_identity_tokens SET last_used_at = $now WHERE token_id = $id;";
            Add(command, "$now", now);
            Add(command, "$id", tokenId);
            command.ExecuteNonQuery();
        }
    }

    public IReadOnlyList<ServiceIdentityTokenRecord> ListServiceIdentityTokens(
        string serviceIdentityId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT token_id, service_identity_id, organization_id, name, prefix,
                    scopes, created_by_user_id, created_at, expires_at,
                    last_used_at, revoked_at
                FROM service_identity_tokens
                WHERE service_identity_id = $id
                ORDER BY created_at DESC, token_id;
                """;
            Add(command, "$id", serviceIdentityId);
            using var reader = command.ExecuteReader();
            var rows = new List<ServiceIdentityTokenRecord>();
            while (reader.Read())
            {
                rows.Add(ReadServiceToken(reader));
            }

            return rows;
        }
    }

    public ServiceIdentityRecord? UpdateServiceIdentity(
        string organizationId,
        string serviceIdentityId,
        string name,
        string? description)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE service_identities
                SET name = $name, description = $description, updated_at = $updated
                WHERE organization_id = $org
                  AND service_identity_id = $id
                  AND status = 'active';
                """;
            Add(command, "$name", name);
            Add(command, "$description", description);
            Add(command, "$updated", Timestamp(DateTimeOffset.UtcNow));
            Add(command, "$org", organizationId);
            Add(command, "$id", serviceIdentityId);
            return command.ExecuteNonQuery() == 0
                ? null
                : GetServiceIdentity(organizationId, serviceIdentityId);
        }
    }

    public bool SetServiceIdentityStatus(
        string organizationId,
        string serviceIdentityId,
        string status,
        bool revokeTokens)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (GetAgentIdForServiceIdentity(connection, serviceIdentityId, transaction) is not null)
            {
                if (status is not ("active" or "disabled" or "revoked"))
                {
                    throw new ArgumentException("Unsupported agent status.", nameof(status));
                }

                revokeTokens = string.Equals(status, "revoked", StringComparison.Ordinal);
            }

            var now = Timestamp(DateTimeOffset.UtcNow);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE service_identities
                SET status = $status, updated_at = $now,
                    revoked_at = CASE WHEN $status = 'revoked' THEN COALESCE(revoked_at, $now) ELSE revoked_at END
                WHERE organization_id = $org
                  AND service_identity_id = $id
                  AND status != 'revoked';
                """;
            Add(command, "$status", status);
            Add(command, "$now", now);
            Add(command, "$org", organizationId);
            Add(command, "$id", serviceIdentityId);
            var changed = command.ExecuteNonQuery() > 0;
            if (changed && revokeTokens)
            {
                RevokeServiceTokens(connection, transaction, serviceIdentityId, now);
            }

            transaction.Commit();
            return changed;
        }
    }

    private static void InsertServiceToken(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string serviceIdentityId,
        string organizationId,
        string tokenId,
        string name,
        string prefix,
        string hash,
        string[] scopes,
        string? createdByUserId,
        string now,
        DateTimeOffset? expiresAt)
    {
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO service_identity_tokens (
                token_id, service_identity_id, organization_id, name, prefix,
                hash, scopes, created_by_user_id, created_at, expires_at)
            VALUES ($id, $service, $org, $name, $prefix, $hash, $scopes,
                $by, $now, $expires);
            """;
        Add(insert, "$id", tokenId);
        Add(insert, "$service", serviceIdentityId);
        Add(insert, "$org", organizationId);
        Add(insert, "$name", name);
        Add(insert, "$prefix", prefix);
        Add(insert, "$hash", hash);
        Add(insert, "$scopes", string.Join(' ', scopes));
        Add(insert, "$by", createdByUserId);
        Add(insert, "$now", now);
        Add(insert, "$expires", expiresAt is null ? null : Timestamp(expiresAt.Value));
        insert.ExecuteNonQuery();
    }

    private static void RevokeServiceTokens(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string serviceIdentityId,
        string now)
    {
        using var revoke = connection.CreateCommand();
        revoke.Transaction = transaction;
        revoke.CommandText = """
            UPDATE service_identity_tokens SET revoked_at = $now
            WHERE service_identity_id = $service AND revoked_at IS NULL;
            """;
        Add(revoke, "$now", now);
        Add(revoke, "$service", serviceIdentityId);
        revoke.ExecuteNonQuery();
    }

    private static ServiceIdentityRecord ReadServiceIdentity(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            Parse(reader.GetString(6)),
            Parse(reader.GetString(7)),
            []);

    private static ServiceIdentityRecord? FindServiceIdentity(
        SqliteConnection connection,
        string organizationId,
        string serviceIdentityId,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT service_identity_id, organization_id, name, description,
                status, created_by_user_id, created_at, updated_at
            FROM service_identities
            WHERE organization_id = $org AND service_identity_id = $id;
            """;
        Add(command, "$org", organizationId);
        Add(command, "$id", serviceIdentityId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadServiceIdentity(reader) : null;
    }

    private static ServiceIdentityTokenRecord ReadServiceToken(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5).Split(' ', StringSplitOptions.RemoveEmptyEntries),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            Parse(reader.GetString(7)),
            reader.IsDBNull(8) ? null : Parse(reader.GetString(8)),
            reader.IsDBNull(9) ? null : Parse(reader.GetString(9)),
            reader.IsDBNull(10) ? null : Parse(reader.GetString(10)));
}
