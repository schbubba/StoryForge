using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
    private const string LocalOrganizationName = "Local organization";

    /// <summary>
    /// Additive RBAC migration. It creates the organization, role assignment,
    /// service identity and additional-user login tables, then bootstraps the
    /// single-user installation as the owner of one default organization. One
    /// transaction makes a failed migration leave the old security database
    /// unchanged; repeated runs are idempotent.
    /// </summary>
    private static void InitializeRbac(SqliteConnection connection)
    {
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                CREATE TABLE IF NOT EXISTS organizations (
                    organization_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    owner_user_id TEXT NOT NULL,
                    status TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS role_assignments (
                    assignment_id TEXT PRIMARY KEY,
                    organization_id TEXT NOT NULL,
                    scope_type TEXT NOT NULL CHECK (scope_type IN ('organization', 'project')),
                    scope_id TEXT NOT NULL,
                    principal_type TEXT NOT NULL CHECK (principal_type IN ('user', 'service')),
                    principal_id TEXT NOT NULL,
                    role_id TEXT NOT NULL CHECK (
                        role_id IN ('owner', 'administrator', 'manager', 'contributor', 'viewer')),
                    assigned_by_user_id TEXT NULL,
                    created_at TEXT NOT NULL,
                    revoked_at TEXT NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS active_role_assignment
                    ON role_assignments (
                        scope_type, scope_id, principal_type, principal_id, role_id)
                    WHERE revoked_at IS NULL;
                CREATE INDEX IF NOT EXISTS role_assignments_principal
                    ON role_assignments (principal_type, principal_id, revoked_at);
                CREATE INDEX IF NOT EXISTS role_assignments_organization
                    ON role_assignments (organization_id, revoked_at);
                CREATE TABLE IF NOT EXISTS service_identities (
                    service_identity_id TEXT PRIMARY KEY,
                    organization_id TEXT NOT NULL,
                    name TEXT NOT NULL,
                    description TEXT NULL,
                    status TEXT NOT NULL,
                    created_by_user_id TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    revoked_at TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS service_identities_organization
                    ON service_identities (organization_id, status);
                CREATE TABLE IF NOT EXISTS service_identity_tokens (
                    token_id TEXT PRIMARY KEY,
                    service_identity_id TEXT NOT NULL,
                    organization_id TEXT NOT NULL,
                    name TEXT NOT NULL,
                    prefix TEXT NOT NULL,
                    hash TEXT NOT NULL UNIQUE,
                    scopes TEXT NOT NULL,
                    created_by_user_id TEXT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NULL,
                    last_used_at TEXT NULL,
                    revoked_at TEXT NULL
                );
                CREATE INDEX IF NOT EXISTS service_identity_tokens_identity
                    ON service_identity_tokens (service_identity_id, revoked_at);
                CREATE TABLE IF NOT EXISTS user_logins (
                    user_id TEXT PRIMARY KEY,
                    login_name TEXT NOT NULL COLLATE NOCASE UNIQUE,
                    salt TEXT NOT NULL,
                    hash TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                """;
            command.ExecuteNonQuery();
        }

        var nowText = Now();
        using (var org = connection.CreateCommand())
        {
            org.Transaction = transaction;
            org.CommandText = """
                INSERT OR IGNORE INTO organizations (
                    organization_id, name, owner_user_id, status, created_at, updated_at)
                VALUES ($id, $name, $owner, 'active', $now, $now);
                """;
            Add(org, "$id", OrganizationIds.LocalOrganization);
            Add(org, "$name", LocalOrganizationName);
            Add(org, "$owner", UserIds.LocalOwner);
            Add(org, "$now", nowText);
            org.ExecuteNonQuery();
        }

        // Every existing organization keeps at least one Owner assignment for
        // its owner. An existing active assignment is left untouched.
        var organizations = new List<(string Id, string OwnerId)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = "SELECT organization_id, owner_user_id FROM organizations;";
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                organizations.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        foreach (var (organizationId, ownerId) in organizations)
        {
            EnsureOwnerAssignment(connection, transaction, organizationId, ownerId, nowText);
        }

        transaction.Commit();
    }

    private static void EnsureOwnerAssignment(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string ownerUserId,
        string now)
    {
        using (var exists = connection.CreateCommand())
        {
            exists.Transaction = transaction;
            exists.CommandText = """
                SELECT COUNT(*) FROM role_assignments
                WHERE organization_id = $org
                  AND scope_type = 'organization'
                  AND scope_id = $org
                  AND principal_type = 'user'
                  AND principal_id = $principal
                  AND role_id = 'owner'
                  AND revoked_at IS NULL;
                """;
            exists.Parameters.AddWithValue("$org", organizationId);
            exists.Parameters.AddWithValue("$principal", ownerUserId);
            if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
            {
                return;
            }
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO role_assignments (
                assignment_id, organization_id, scope_type, scope_id,
                principal_type, principal_id, role_id, assigned_by_user_id,
                created_at, revoked_at)
            VALUES ($id, $org, 'organization', $org, 'user', $principal,
                'owner', $principal, $now, NULL);
            """;
        insert.Parameters.AddWithValue("$id", "ra_" + Guid.NewGuid().ToString("N"));
        insert.Parameters.AddWithValue("$org", organizationId);
        insert.Parameters.AddWithValue("$principal", ownerUserId);
        insert.Parameters.AddWithValue("$now", now);
        insert.ExecuteNonQuery();
    }

    public UserRecord CreateUserAccount(
        string displayName,
        string loginName,
        string salt,
        string hash)
    {
        var cleanName = displayName.Trim();
        var cleanLogin = loginName.Trim();
        var userId = $"user_{Guid.NewGuid():N}";
        var nowValue = DateTimeOffset.UtcNow;
        var now = Timestamp(nowValue);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction();
            try
            {
                using (var ownerName = connection.CreateCommand())
                {
                    ownerName.Transaction = transaction;
                    ownerName.CommandText = "SELECT name FROM owners WHERE id = 1;";
                    if (ownerName.ExecuteScalar() is string reserved
                        && string.Equals(reserved, cleanLogin, StringComparison.OrdinalIgnoreCase))
                    {
                        throw new ArgumentException(
                            "That login name is reserved for the installation owner.",
                            nameof(loginName));
                    }
                }

                using (var insertUser = connection.CreateCommand())
                {
                    insertUser.Transaction = transaction;
                    insertUser.CommandText = """
                        INSERT INTO users (user_id, display_name, status, created_at)
                        VALUES ($id, $name, 'active', $now);
                        """;
                    Add(insertUser, "$id", userId);
                    Add(insertUser, "$name", cleanName);
                    Add(insertUser, "$now", now);
                    insertUser.ExecuteNonQuery();
                }

                using (var insertLogin = connection.CreateCommand())
                {
                    insertLogin.Transaction = transaction;
                    insertLogin.CommandText = """
                        INSERT INTO user_logins (user_id, login_name, salt, hash, created_at, updated_at)
                        VALUES ($id, $login, $salt, $hash, $now, $now);
                        """;
                    Add(insertLogin, "$id", userId);
                    Add(insertLogin, "$login", cleanLogin);
                    Add(insertLogin, "$salt", salt);
                    Add(insertLogin, "$hash", hash);
                    Add(insertLogin, "$now", now);
                    insertLogin.ExecuteNonQuery();
                }

                transaction.Commit();
            }
            catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
            {
                transaction.Rollback();
                throw new ArgumentException(
                    "A user with that login name already exists.",
                    nameof(loginName),
                    exception);
            }

            return new UserRecord(userId, cleanName, "active", nowValue, null);
        }
    }

    public UserLoginRecord? FindUserLogin(string loginName)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT u.user_id, u.display_name, u.status, l.login_name, l.salt, l.hash
                FROM users u
                JOIN user_logins l ON l.user_id = u.user_id
                WHERE l.login_name = $login COLLATE NOCASE;
                """;
            Add(command, "$login", loginName.Trim());
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new UserLoginRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5))
                : null;
        }
    }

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

    public OrganizationRecord? GetOrganization(string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return FindOrganization(connection, organizationId);
        }
    }

    public IReadOnlyList<OrganizationRecord> ListOrganizations()
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, name, owner_user_id, status, created_at, updated_at
                FROM organizations ORDER BY created_at, organization_id;
                """;
            using var reader = command.ExecuteReader();
            var rows = new List<OrganizationRecord>();
            while (reader.Read())
            {
                rows.Add(ReadOrganization(reader));
            }

            return rows;
        }
    }

    public OrganizationRecord CreateOrganization(string name, string ownerUserId)
    {
        var cleanName = name.Trim();
        var organizationId = $"org_{Guid.NewGuid():N}";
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
                    INSERT INTO organizations (
                        organization_id, name, owner_user_id, status, created_at, updated_at)
                    VALUES ($id, $name, $owner, 'active', $now, $now);
                    """;
                Add(insert, "$id", organizationId);
                Add(insert, "$name", cleanName);
                Add(insert, "$owner", ownerUserId);
                Add(insert, "$now", now);
                insert.ExecuteNonQuery();
            }

            EnsureOwnerAssignment(connection, transaction, organizationId, ownerUserId, now);
            transaction.Commit();
            return new OrganizationRecord(
                organizationId,
                cleanName,
                ownerUserId,
                "active",
                nowValue,
                nowValue);
        }
    }

    public OrganizationRecord? UpdateOrganizationName(string organizationId, string name)
    {
        var cleanName = name.Trim();
        var nowValue = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE organizations
                SET name = $name, updated_at = $updated
                WHERE organization_id = $id AND status = 'active';
                """;
            Add(command, "$name", cleanName);
            Add(command, "$updated", Timestamp(nowValue));
            Add(command, "$id", organizationId);
            if (command.ExecuteNonQuery() == 0)
            {
                return null;
            }

            return FindOrganization(connection, organizationId);
        }
    }

    public IReadOnlyList<string> GetActiveOrganizationRoles(
        string organizationId,
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return ReadActiveRoles(
                connection,
                "organization",
                organizationId,
                principalType,
                principalId);
        }
    }

    public IReadOnlyList<string> GetActiveProjectRoles(
        string projectId,
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return ReadActiveRoles(
                connection,
                "project",
                projectId,
                principalType,
                principalId);
        }
    }

    public IReadOnlyList<RoleAssignmentRecord> GetActiveOrganizationAssignments(
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT a.assignment_id, a.organization_id, a.scope_type, a.scope_id,
                    a.principal_type, a.principal_id, a.role_id,
                    a.assigned_by_user_id, a.created_at, a.revoked_at
                FROM role_assignments a
                JOIN organizations o ON o.organization_id = a.organization_id
                WHERE a.scope_type = 'organization'
                  AND a.principal_type = $type
                  AND a.principal_id = $principal
                  AND a.revoked_at IS NULL
                  AND o.status = 'active';
                """;
            Add(command, "$type", principalType);
            Add(command, "$principal", principalId);
            return ReadAssignments(command);
        }
    }

    public IReadOnlyList<RoleAssignmentRecord> GetAllActiveAssignmentsForPrincipal(
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT a.assignment_id, a.organization_id, a.scope_type, a.scope_id,
                    a.principal_type, a.principal_id, a.role_id, a.assigned_by_user_id,
                    a.created_at, a.revoked_at
                FROM role_assignments a
                JOIN organizations o ON o.organization_id = a.organization_id
                WHERE a.principal_type = $type
                  AND a.principal_id = $principal
                  AND a.revoked_at IS NULL
                  AND o.status = 'active';
                """;
            Add(command, "$type", principalType);
            Add(command, "$principal", principalId);
            return ReadAssignments(command);
        }
    }

    public IReadOnlyList<RoleAssignmentRecord> GetActiveProjectAssignments(
        string projectId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return ReadProjectAssignments(connection, projectId);
        }
    }

    public IReadOnlyList<RoleAssignmentRecord> GetActiveProjectAssignmentsForPrincipal(
        string projectId,
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return ReadProjectAssignments(connection, projectId)
                .Where(item =>
                    string.Equals(item.PrincipalType, principalType, StringComparison.Ordinal)
                    && string.Equals(item.PrincipalId, principalId, StringComparison.Ordinal))
                .ToArray();
        }
    }

    public bool HasActiveOrganizationRole(
        string organizationId,
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM role_assignments
                WHERE organization_id = $org
                  AND scope_type = 'organization'
                  AND scope_id = $org
                  AND principal_type = $type
                  AND principal_id = $principal
                  AND revoked_at IS NULL;
                """;
            Add(command, "$org", organizationId);
            Add(command, "$type", principalType);
            Add(command, "$principal", principalId);
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        }
    }

    public bool HasActiveProjectRole(
        string projectId,
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT COUNT(*) FROM role_assignments
                WHERE scope_type = 'project'
                  AND scope_id = $project
                  AND principal_type = $type
                  AND principal_id = $principal
                  AND revoked_at IS NULL;
                """;
            Add(command, "$project", projectId);
            Add(command, "$type", principalType);
            Add(command, "$principal", principalId);
            return Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
        }
    }

    public IReadOnlyList<string> AddOrganizationMemberRoles(
        string organizationId,
        string userId,
        IReadOnlyList<string> roles,
        string? assignedByUserId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText =
                    "SELECT COUNT(*) FROM users WHERE user_id = $id AND status = 'active';";
                Add(exists, "$id", userId);
                if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                {
                    throw new KeyNotFoundException($"User '{userId}' was not found.");
                }
            }

            var now = Timestamp(DateTimeOffset.UtcNow);
            foreach (var role in roles)
            {
                InsertRoleAssignment(
                    connection,
                    transaction,
                    organizationId,
                    "organization",
                    organizationId,
                    RbacPrincipal.UserType,
                    userId,
                    role,
                    assignedByUserId,
                    now);
            }

            transaction.Commit();
            return ReadActiveRoles(
                connection,
                "organization",
                organizationId,
                RbacPrincipal.UserType,
                userId);
        }
    }

    public IReadOnlyList<string> SetOrganizationMemberRoles(
        string organizationId,
        string userId,
        IReadOnlyList<string> roles,
        string? assignedByUserId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organization = FindOrganization(connection, organizationId, transaction)
                ?? throw new KeyNotFoundException($"Organization '{organizationId}' was not found.");
            using (var exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText =
                    "SELECT COUNT(*) FROM users WHERE user_id = $id AND status = 'active';";
                Add(exists, "$id", userId);
                if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                {
                    throw new KeyNotFoundException($"User '{userId}' was not found.");
                }
            }

            if (string.Equals(organization.OwnerUserId, userId, StringComparison.Ordinal)
                && !roles.Contains(RbacRoles.Owner, StringComparer.Ordinal))
            {
                throw new InvalidOperationException(
                    "Transfer organization ownership before changing the owner's role.");
            }

            ReplaceRoleAssignments(
                connection,
                transaction,
                organizationId,
                "organization",
                organizationId,
                RbacPrincipal.UserType,
                userId,
                roles,
                assignedByUserId);
            transaction.Commit();
            return ReadActiveRoles(
                connection,
                "organization",
                organizationId,
                RbacPrincipal.UserType,
                userId);
        }
    }

    public void RemoveOrganizationMember(string organizationId, string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organization = FindOrganization(connection, organizationId, transaction)
                ?? throw new KeyNotFoundException($"Organization '{organizationId}' was not found.");
            if (string.Equals(organization.OwnerUserId, userId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "Transfer organization ownership before removing the owner from the organization.");
            }

            var now = Timestamp(DateTimeOffset.UtcNow);
            using var revoke = connection.CreateCommand();
            revoke.Transaction = transaction;
            revoke.CommandText = """
                UPDATE role_assignments SET revoked_at = $now
                WHERE organization_id = $org
                  AND principal_type = 'user'
                  AND principal_id = $principal
                  AND revoked_at IS NULL;
                """;
            Add(revoke, "$now", now);
            Add(revoke, "$org", organizationId);
            Add(revoke, "$principal", userId);
            revoke.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public IReadOnlyList<OrganizationMemberRecord> GetOrganizationMembers(string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            var organization = FindOrganization(connection, organizationId);
            if (organization is null)
            {
                return [];
            }

            var assignments = new List<(string UserId, string Role)>();
            using (var read = connection.CreateCommand())
            {
                read.CommandText = """
                    SELECT principal_id, role_id FROM role_assignments
                    WHERE organization_id = $org
                      AND scope_type = 'organization'
                      AND scope_id = $org
                      AND principal_type = 'user'
                      AND revoked_at IS NULL
                    ORDER BY role_id;
                    """;
                Add(read, "$org", organizationId);
                using var reader = read.ExecuteReader();
                while (reader.Read())
                {
                    assignments.Add((reader.GetString(0), reader.GetString(1)));
                }
            }

            var rolesByUser = assignments
                .GroupBy(item => item.UserId, StringComparer.Ordinal)
                .ToDictionary(
                    group => group.Key,
                    group => group.Select(item => item.Role).ToList(),
                    StringComparer.Ordinal);
            if (!rolesByUser.ContainsKey(organization.OwnerUserId))
            {
                rolesByUser[organization.OwnerUserId] = [RbacRoles.Owner];
            }
            else if (!rolesByUser[organization.OwnerUserId].Contains(RbacRoles.Owner, StringComparer.Ordinal))
            {
                rolesByUser[organization.OwnerUserId].Insert(0, RbacRoles.Owner);
            }

            var members = new List<OrganizationMemberRecord>();
            foreach (var (userId, roles) in rolesByUser)
            {
                var user = GetUser(userId);
                if (user is null)
                {
                    continue;
                }

                var login = FindLoginName(connection, userId);
                members.Add(new OrganizationMemberRecord(
                    organizationId,
                    userId,
                    user.DisplayName,
                    user.Status,
                    roles.OrderBy(RoleOrder).ToArray(),
                    string.Equals(organization.OwnerUserId, userId, StringComparison.Ordinal),
                    login));
            }

            return members
                .OrderByDescending(member => member.IsOwner)
                .ThenBy(member => member.DisplayName, StringComparer.OrdinalIgnoreCase)
                .ToArray();
        }
    }

    public IReadOnlyList<string> SetProjectRoleAssignments(
        string organizationId,
        string projectId,
        string principalType,
        string principalId,
        IReadOnlyList<string> roles,
        string? assignedByUserId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            ReplaceRoleAssignments(
                connection,
                transaction,
                organizationId,
                "project",
                projectId,
                principalType,
                principalId,
                roles,
                assignedByUserId);
            transaction.Commit();
            return ReadActiveRoles(
                connection,
                "project",
                projectId,
                principalType,
                principalId);
        }
    }

    public void RemoveProjectRoleAssignments(
        string projectId,
        string principalType,
        string principalId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var now = Timestamp(DateTimeOffset.UtcNow);
            using var revoke = connection.CreateCommand();
            revoke.Transaction = transaction;
            revoke.CommandText = """
                UPDATE role_assignments SET revoked_at = $now
                WHERE scope_type = 'project'
                  AND scope_id = $project
                  AND principal_type = $type
                  AND principal_id = $principal
                  AND revoked_at IS NULL;
                """;
            Add(revoke, "$now", now);
            Add(revoke, "$project", projectId);
            Add(revoke, "$type", principalType);
            Add(revoke, "$principal", principalId);
            revoke.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public OrganizationRecord TransferOrganizationOwner(
        string organizationId,
        string newOwnerUserId,
        string previousOwnerRole,
        string? assignedByUserId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organization = FindOrganization(connection, organizationId, transaction)
                ?? throw new KeyNotFoundException($"Organization '{organizationId}' was not found.");
            using (var exists = connection.CreateCommand())
            {
                exists.Transaction = transaction;
                exists.CommandText =
                    "SELECT COUNT(*) FROM users WHERE user_id = $id AND status = 'active';";
                Add(exists, "$id", newOwnerUserId);
                if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                {
                    throw new KeyNotFoundException($"User '{newOwnerUserId}' was not found.");
                }
            }

            if (!RbacRoles.TryNormalize(previousOwnerRole, out var normalizedPrevious)
                || normalizedPrevious == RbacRoles.Owner)
            {
                throw new ArgumentException(
                    "previousOwnerRole must be a non-owner built-in role.");
            }

            var now = Timestamp(DateTimeOffset.UtcNow);
            var previousOwner = organization.OwnerUserId;
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE organizations
                    SET owner_user_id = $owner, updated_at = $now
                    WHERE organization_id = $id AND status = 'active';
                    """;
                Add(update, "$owner", newOwnerUserId);
                Add(update, "$now", now);
                Add(update, "$id", organizationId);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new KeyNotFoundException(
                        $"Organization '{organizationId}' was not found.");
                }
            }

            EnsureOwnerAssignment(
                connection,
                transaction,
                organizationId,
                newOwnerUserId,
                now);
            if (!string.Equals(previousOwner, newOwnerUserId, StringComparison.Ordinal))
            {
                using (var revoke = connection.CreateCommand())
                {
                    revoke.Transaction = transaction;
                    revoke.CommandText = """
                        UPDATE role_assignments SET revoked_at = $now
                        WHERE organization_id = $org
                          AND scope_type = 'organization'
                          AND scope_id = $org
                          AND principal_type = 'user'
                          AND principal_id = $principal
                          AND role_id = 'owner'
                          AND revoked_at IS NULL;
                        """;
                    Add(revoke, "$now", now);
                    Add(revoke, "$org", organizationId);
                    Add(revoke, "$principal", previousOwner);
                    revoke.ExecuteNonQuery();
                }

                InsertRoleAssignment(
                    connection,
                    transaction,
                    organizationId,
                    "organization",
                    organizationId,
                    RbacPrincipal.UserType,
                    previousOwner,
                    normalizedPrevious,
                    assignedByUserId,
                    now);
            }

            transaction.Commit();
            return FindOrganization(connection, organizationId)!;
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

    public void RestoreServiceIdentityToken(string tokenId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE service_identity_tokens SET revoked_at = NULL WHERE token_id = $id;";
            Add(command, "$id", tokenId);
            command.ExecuteNonQuery();
        }
    }

    public void DeleteServiceIdentityForRollback(string serviceIdentityId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM service_identity_tokens WHERE service_identity_id = $id;
                DELETE FROM role_assignments
                    WHERE principal_type = 'service' AND principal_id = $id;
                DELETE FROM service_identities WHERE service_identity_id = $id;
                """;
            Add(command, "$id", serviceIdentityId);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public UserRecord? GetUserById(string userId) => GetUser(userId);

    public void DeleteOrganizationForRollback(string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM role_assignments WHERE organization_id = $org;
                DELETE FROM organizations WHERE organization_id = $org;
                """;
            Add(command, "$org", organizationId);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void DeleteUserForRollback(string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM user_logins WHERE user_id = $id;
                DELETE FROM user_preferences WHERE user_id = $id;
                DELETE FROM sessions WHERE user_id = $id;
                DELETE FROM api_tokens WHERE user_id = $id;
                DELETE FROM pairing_codes WHERE user_id = $id;
                DELETE FROM role_assignments
                    WHERE principal_type = 'user' AND principal_id = $id;
                DELETE FROM users WHERE user_id = $id;
                """;
            Add(command, "$id", userId);
            command.ExecuteNonQuery();
            transaction.Commit();
        }
    }

    public void RestoreOrganizationOwner(
        string organizationId,
        string previousOwnerUserId,
        IReadOnlyList<string> previousOwnerRoles,
        string newOwnerUserId,
        IReadOnlyList<string> newOwnerRoles)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE organizations
                    SET owner_user_id = $owner, updated_at = $now
                    WHERE organization_id = $id;
                    """;
                Add(update, "$owner", previousOwnerUserId);
                Add(update, "$now", Timestamp(DateTimeOffset.UtcNow));
                Add(update, "$id", organizationId);
                update.ExecuteNonQuery();
            }

            var restoredPrevious = previousOwnerRoles.Count == 0
                ? new[] { RbacRoles.Owner }
                : previousOwnerRoles;
            ReplaceRoleAssignments(
                connection,
                transaction,
                organizationId,
                "organization",
                organizationId,
                RbacPrincipal.UserType,
                previousOwnerUserId,
                restoredPrevious,
                previousOwnerUserId);
            ReplaceRoleAssignments(
                connection,
                transaction,
                organizationId,
                "organization",
                organizationId,
                RbacPrincipal.UserType,
                newOwnerUserId,
                newOwnerRoles,
                previousOwnerUserId);
            transaction.Commit();
        }
    }

    public void RestoreServiceIdentityStatus(
        string organizationId,
        string serviceIdentityId,
        string status,
        DateTimeOffset? revokedAt)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE service_identities
                SET status = $status, revoked_at = $revoked, updated_at = $now
                WHERE organization_id = $org AND service_identity_id = $id;
                """;
            Add(command, "$status", status);
            Add(command, "$revoked", revokedAt);
            Add(command, "$now", Timestamp(DateTimeOffset.UtcNow));
            Add(command, "$org", organizationId);
            Add(command, "$id", serviceIdentityId);
            command.ExecuteNonQuery();
        }
    }

    public void DeleteServiceTokenForRollback(string tokenId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = "DELETE FROM service_identity_tokens WHERE token_id = $id;";
            Add(command, "$id", tokenId);
            command.ExecuteNonQuery();
        }
    }

    public UserLoginRecord? FindUserLoginByUserId(string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT u.user_id, u.display_name, u.status, l.login_name, l.salt, l.hash
                FROM users u
                JOIN user_logins l ON l.user_id = u.user_id
                WHERE u.user_id = $id;
                """;
            Add(command, "$id", userId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new UserLoginRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4),
                    reader.GetString(5))
                : null;
        }
    }

    public void ChangeUserPassword(
        string userId,
        string salt,
        string hash,
        string? keepIdHash)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE user_logins
                    SET salt = $salt, hash = $hash, updated_at = $now
                    WHERE user_id = $user;
                    """;
                Add(update, "$salt", salt);
                Add(update, "$hash", hash);
                Add(update, "$now", Timestamp(DateTimeOffset.UtcNow));
                Add(update, "$user", userId);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new KeyNotFoundException($"User '{userId}' was not found.");
                }
            }

            using (var revoke = connection.CreateCommand())
            {
                revoke.Transaction = transaction;
                revoke.CommandText = """
                    UPDATE sessions SET revoked_at = $now
                    WHERE user_id = $user AND revoked_at IS NULL
                      AND ($keep IS NULL OR id_hash <> $keep);
                    """;
                Add(revoke, "$now", Timestamp(DateTimeOffset.UtcNow));
                Add(revoke, "$user", userId);
                Add(revoke, "$keep", keepIdHash);
                revoke.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public void RestoreUserCredentials(
        string userId,
        string salt,
        string hash,
        IReadOnlyList<string> activeSessionIdHashes)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE user_logins SET salt = $salt, hash = $hash
                    WHERE user_id = $user;
                    """;
                Add(update, "$salt", salt);
                Add(update, "$hash", hash);
                Add(update, "$user", userId);
                update.ExecuteNonQuery();
            }

            foreach (var id in activeSessionIdHashes)
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText =
                    "UPDATE sessions SET revoked_at = NULL WHERE id_hash = $id;";
                Add(restore, "$id", id);
                restore.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public string? GetUserLoginName(string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return FindLoginName(connection, userId);
        }
    }

    private static void ReplaceRoleAssignments(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string scopeType,
        string scopeId,
        string principalType,
        string principalId,
        IReadOnlyList<string> roles,
        string? assignedByUserId)
    {
        var now = Timestamp(DateTimeOffset.UtcNow);
        var existing = new List<(string AssignmentId, string RoleId)>();
        using (var read = connection.CreateCommand())
        {
            read.Transaction = transaction;
            read.CommandText = """
                SELECT assignment_id, role_id FROM role_assignments
                WHERE scope_type = $scopeType
                  AND scope_id = $scope
                  AND principal_type = $type
                  AND principal_id = $principal
                  AND revoked_at IS NULL;
                """;
            Add(read, "$scopeType", scopeType);
            Add(read, "$scope", scopeId);
            Add(read, "$type", principalType);
            Add(read, "$principal", principalId);
            using var reader = read.ExecuteReader();
            while (reader.Read())
            {
                existing.Add((reader.GetString(0), reader.GetString(1)));
            }
        }

        foreach (var (assignmentId, roleId) in existing)
        {
            if (roles.Contains(roleId, StringComparer.Ordinal))
            {
                continue;
            }

            using var revoke = connection.CreateCommand();
            revoke.Transaction = transaction;
            revoke.CommandText =
                "UPDATE role_assignments SET revoked_at = $now WHERE assignment_id = $id;";
            Add(revoke, "$now", now);
            Add(revoke, "$id", assignmentId);
            revoke.ExecuteNonQuery();
        }

        foreach (var role in roles)
        {
            if (existing.Any(item =>
                    string.Equals(item.RoleId, role, StringComparison.Ordinal)))
            {
                continue;
            }

            InsertRoleAssignment(
                connection,
                transaction,
                organizationId,
                scopeType,
                scopeId,
                principalType,
                principalId,
                role,
                assignedByUserId,
                now);
        }
    }

    private static void InsertRoleAssignment(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string scopeType,
        string scopeId,
        string principalType,
        string principalId,
        string roleId,
        string? assignedByUserId,
        string now)
    {
        using (var exists = connection.CreateCommand())
        {
            exists.Transaction = transaction;
            exists.CommandText = """
                SELECT COUNT(*) FROM role_assignments
                WHERE scope_type = $scopeType
                  AND scope_id = $scope
                  AND principal_type = $type
                  AND principal_id = $principal
                  AND role_id = $role
                  AND revoked_at IS NULL;
                """;
            Add(exists, "$scopeType", scopeType);
            Add(exists, "$scope", scopeId);
            Add(exists, "$type", principalType);
            Add(exists, "$principal", principalId);
            Add(exists, "$role", roleId);
            if (Convert.ToInt64(exists.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
            {
                return;
            }
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO role_assignments (
                assignment_id, organization_id, scope_type, scope_id,
                principal_type, principal_id, role_id, assigned_by_user_id,
                created_at, revoked_at)
            VALUES ($id, $org, $scopeType, $scope, $type, $principal, $role,
                $assignedBy, $now, NULL);
            """;
        Add(insert, "$id", "ra_" + Guid.NewGuid().ToString("N"));
        Add(insert, "$org", organizationId);
        Add(insert, "$scopeType", scopeType);
        Add(insert, "$scope", scopeId);
        Add(insert, "$type", principalType);
        Add(insert, "$principal", principalId);
        Add(insert, "$role", roleId);
        Add(insert, "$assignedBy", assignedByUserId);
        Add(insert, "$now", now);
        insert.ExecuteNonQuery();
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

    private static OrganizationRecord? FindOrganization(
        SqliteConnection connection,
        string organizationId,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, name, owner_user_id, status, created_at, updated_at
            FROM organizations WHERE organization_id = $id;
            """;
        Add(command, "$id", organizationId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadOrganization(reader) : null;
    }

    private static OrganizationRecord ReadOrganization(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            Parse(reader.GetString(4)),
            Parse(reader.GetString(5)));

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

    private static IReadOnlyList<string> ReadActiveRoles(
        SqliteConnection connection,
        string scopeType,
        string scopeId,
        string principalType,
        string principalId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT role_id FROM role_assignments
            WHERE scope_type = $scopeType
              AND scope_id = $scope
              AND principal_type = $type
              AND principal_id = $principal
              AND revoked_at IS NULL;
            """;
        Add(command, "$scopeType", scopeType);
        Add(command, "$scope", scopeId);
        Add(command, "$type", principalType);
        Add(command, "$principal", principalId);
        using var reader = command.ExecuteReader();
        var roles = new List<string>();
        while (reader.Read())
        {
            roles.Add(reader.GetString(0));
        }

        return roles.OrderBy(RoleOrder).ToArray();
    }

    private static IReadOnlyList<RoleAssignmentRecord> ReadProjectAssignments(
        SqliteConnection connection,
        string projectId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT assignment_id, organization_id, scope_type, scope_id,
                principal_type, principal_id, role_id, assigned_by_user_id,
                created_at, revoked_at
            FROM role_assignments
            WHERE scope_type = 'project'
              AND scope_id = $project
              AND revoked_at IS NULL
            ORDER BY principal_type, principal_id, role_id;
            """;
        Add(command, "$project", projectId);
        return ReadAssignments(command);
    }

    private static IReadOnlyList<RoleAssignmentRecord> ReadAssignments(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var rows = new List<RoleAssignmentRecord>();
        while (reader.Read())
        {
            rows.Add(new RoleAssignmentRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                Parse(reader.GetString(8)),
                reader.IsDBNull(9) ? null : Parse(reader.GetString(9))));
        }

        return rows;
    }

    private static string? FindLoginName(SqliteConnection connection, string userId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT login_name FROM user_logins WHERE user_id = $id;";
        Add(command, "$id", userId);
        return command.ExecuteScalar() as string;
    }

    private static int RoleOrder(string role) => role switch
    {
        RbacRoles.Owner => 0,
        RbacRoles.Administrator => 1,
        RbacRoles.Manager => 2,
        RbacRoles.Contributor => 3,
        RbacRoles.Viewer => 4,
        _ => 5,
    };

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);
}
