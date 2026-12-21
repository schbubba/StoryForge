using System.Globalization;
using System.Text.Json;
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
                    description TEXT NULL,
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
                CREATE TABLE IF NOT EXISTS organization_invitations (
                    invitation_id TEXT PRIMARY KEY,
                    organization_id TEXT NOT NULL,
                    invited_user_id TEXT NOT NULL,
                    invited_by_user_id TEXT NULL,
                    roles_json TEXT NOT NULL,
                    status TEXT NOT NULL CHECK (
                        status IN ('pending', 'accepted', 'rejected', 'revoked')),
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL,
                    responded_at TEXT NULL
                );
                CREATE UNIQUE INDEX IF NOT EXISTS active_organization_invitation
                    ON organization_invitations (organization_id, invited_user_id)
                    WHERE status = 'pending';
                CREATE INDEX IF NOT EXISTS organization_invitations_user
                    ON organization_invitations (invited_user_id, status);
                CREATE TABLE IF NOT EXISTS user_active_organizations (
                    user_id TEXT PRIMARY KEY,
                    organization_id TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE TABLE IF NOT EXISTS organization_agents (
                    agent_id TEXT PRIMARY KEY,
                    service_identity_id TEXT NOT NULL UNIQUE
                        REFERENCES service_identities(service_identity_id),
                    current_instruction_revision INTEGER NOT NULL CHECK (
                        current_instruction_revision > 0)
                );
                CREATE TABLE IF NOT EXISTS organization_agent_revisions (
                    agent_id TEXT NOT NULL
                        REFERENCES organization_agents(agent_id),
                    revision INTEGER NOT NULL CHECK (revision > 0),
                    instructions TEXT NOT NULL,
                    instructions_sha256 TEXT NOT NULL,
                    created_by_user_id TEXT NULL,
                    created_at TEXT NOT NULL,
                    PRIMARY KEY (agent_id, revision)
                );
                CREATE INDEX IF NOT EXISTS organization_agent_revisions_agent
                    ON organization_agent_revisions (agent_id, revision);
                """;
            command.ExecuteNonQuery();
            EnsureOrganizationColumns(connection, transaction);
        }

        var nowText = Now();
        using (var org = connection.CreateCommand())
        {
            org.Transaction = transaction;
            org.CommandText = """
                INSERT OR IGNORE INTO organizations (
                    organization_id, name, description, owner_user_id, status, created_at, updated_at)
                VALUES ($id, $name, NULL, $owner, 'active', $now, $now);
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

    private static void EnsureOrganizationColumns(
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
        using (var info = connection.CreateCommand())
        {
            info.Transaction = transaction;
            info.CommandText = "PRAGMA table_info(organizations)";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                columns.Add(reader.GetString(1));
            }
        }

        if (columns.Contains("description"))
        {
            return;
        }

        using var alter = connection.CreateCommand();
        alter.Transaction = transaction;
        alter.CommandText = "ALTER TABLE organizations ADD COLUMN description TEXT NULL";
        alter.ExecuteNonQuery();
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

    private static OrganizationRecord? FindOrganization(
        SqliteConnection connection,
        string organizationId,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, name, description, owner_user_id, status, created_at, updated_at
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
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            Parse(reader.GetString(5)),
            Parse(reader.GetString(6)));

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
