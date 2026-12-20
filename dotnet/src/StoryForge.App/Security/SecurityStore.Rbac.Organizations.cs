using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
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
                SELECT organization_id, name, description, owner_user_id, status, created_at, updated_at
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

    public OrganizationRecord CreateOrganization(string name, string? description, string ownerUserId)
    {
        var cleanName = name.Trim();
        var cleanDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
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
                        organization_id, name, description, owner_user_id, status, created_at, updated_at)
                    VALUES ($id, $name, $description, $owner, 'active', $now, $now);
                    """;
                Add(insert, "$id", organizationId);
                Add(insert, "$name", cleanName);
                Add(insert, "$description", cleanDescription);
                Add(insert, "$owner", ownerUserId);
                Add(insert, "$now", now);
                insert.ExecuteNonQuery();
            }

            EnsureOwnerAssignment(connection, transaction, organizationId, ownerUserId, now);
            transaction.Commit();
            return new OrganizationRecord(
                organizationId,
                cleanName,
                cleanDescription,
                ownerUserId,
                "active",
                nowValue,
                nowValue);
        }
    }

    public OrganizationRecord? UpdateOrganization(
        string organizationId,
        string name,
        string? description)
    {
        var cleanName = name.Trim();
        var cleanDescription = string.IsNullOrWhiteSpace(description) ? null : description.Trim();
        var nowValue = DateTimeOffset.UtcNow;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE organizations
                SET name = $name, description = $description, updated_at = $updated
                WHERE organization_id = $id AND status != 'removed';
                """;
            Add(command, "$name", cleanName);
            Add(command, "$description", cleanDescription);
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
}
