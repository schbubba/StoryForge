using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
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

            if (!string.Equals(organization.OwnerUserId, newOwnerUserId, StringComparison.Ordinal))
            {
                using var membership = connection.CreateCommand();
                membership.Transaction = transaction;
                membership.CommandText = """
                    SELECT COUNT(*) FROM role_assignments
                    WHERE organization_id = $org
                      AND scope_type = 'organization'
                      AND principal_type = 'user'
                      AND principal_id = $principal
                      AND revoked_at IS NULL;
                    """;
                Add(membership, "$org", organizationId);
                Add(membership, "$principal", newOwnerUserId);
                if (Convert.ToInt64(membership.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                {
                    throw new InvalidOperationException(
                        "Transfer ownership to an active organization member.");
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
}
