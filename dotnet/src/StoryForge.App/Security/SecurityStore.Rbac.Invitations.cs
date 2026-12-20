using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
    public IReadOnlyList<OrganizationInvitationRecord> ListOrganizationInvitations(
        string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT i.invitation_id, i.organization_id, o.name, i.invited_user_id,
                    i.invited_by_user_id, i.roles_json, i.status, i.created_at,
                    i.updated_at, i.responded_at, u.display_name,
                    COALESCE(l.login_name, '')
                FROM organization_invitations i
                JOIN organizations o ON o.organization_id = i.organization_id
                JOIN users u ON u.user_id = i.invited_user_id
                LEFT JOIN user_logins l ON l.user_id = i.invited_user_id
                WHERE i.organization_id = $org
                ORDER BY i.created_at DESC, i.invitation_id;
                """;
            Add(command, "$org", organizationId);
            return ReadInvitations(command);
        }
    }

    public IReadOnlyList<OrganizationInvitationRecord> ListPendingInvitationsForUser(
        string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT i.invitation_id, i.organization_id, o.name, i.invited_user_id,
                    i.invited_by_user_id, i.roles_json, i.status, i.created_at,
                    i.updated_at, i.responded_at, u.display_name,
                    COALESCE(l.login_name, '')
                FROM organization_invitations i
                JOIN organizations o ON o.organization_id = i.organization_id
                JOIN users u ON u.user_id = i.invited_user_id
                LEFT JOIN user_logins l ON l.user_id = i.invited_user_id
                WHERE i.invited_user_id = $user
                  AND i.status = 'pending'
                  AND o.status = 'active'
                ORDER BY i.created_at DESC, i.invitation_id;
                """;
            Add(command, "$user", userId);
            return ReadInvitations(command);
        }
    }

    public OrganizationInvitationRecord? FindOrganizationInvitation(string invitationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            return FindInvitation(connection, invitationId);
        }
    }

    public OrganizationInvitationRecord CreateOrganizationInvitation(
        string organizationId,
        string invitedUserId,
        IReadOnlyList<string> roles,
        string? invitedByUserId)
    {
        var nowValue = DateTimeOffset.UtcNow;
        var now = Timestamp(nowValue);
        var invitationId = $"inv_{Guid.NewGuid():N}";
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organization = FindOrganization(connection, organizationId, transaction)
                ?? throw new KeyNotFoundException($"Organization '{organizationId}' was not found.");
            if (!string.Equals(organization.Status, "active", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Organization '{organizationId}' is {organization.Status} and cannot receive invitations.");
            }

            string invitedDisplayName;
            string invitedLoginName;
            using (var user = connection.CreateCommand())
            {
                user.Transaction = transaction;
                user.CommandText = """
                    SELECT u.display_name, COALESCE(l.login_name, '')
                    FROM users u
                    LEFT JOIN user_logins l ON l.user_id = u.user_id
                    WHERE u.user_id = $id AND u.status = 'active';
                    """;
                Add(user, "$id", invitedUserId);
                using var reader = user.ExecuteReader();
                if (!reader.Read())
                {
                    throw new KeyNotFoundException($"User '{invitedUserId}' was not found.");
                }

                invitedDisplayName = reader.GetString(0);
                invitedLoginName = reader.GetString(1);
            }

            if (string.Equals(organization.OwnerUserId, invitedUserId, StringComparison.Ordinal))
            {
                throw new InvalidOperationException("That user is already a member of this organization.");
            }

            using (var member = connection.CreateCommand())
            {
                member.Transaction = transaction;
                member.CommandText = """
                    SELECT COUNT(*) FROM role_assignments
                    WHERE organization_id = $org
                      AND scope_type = 'organization'
                      AND principal_type = 'user'
                      AND principal_id = $user
                      AND revoked_at IS NULL;
                    """;
                Add(member, "$org", organizationId);
                Add(member, "$user", invitedUserId);
                if (Convert.ToInt64(member.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                {
                    throw new InvalidOperationException(
                        "That user is already a member of this organization.");
                }
            }

            using (var pending = connection.CreateCommand())
            {
                pending.Transaction = transaction;
                pending.CommandText = """
                    SELECT COUNT(*) FROM organization_invitations
                    WHERE organization_id = $org
                      AND invited_user_id = $user
                      AND status = 'pending';
                    """;
                Add(pending, "$org", organizationId);
                Add(pending, "$user", invitedUserId);
                if (Convert.ToInt64(pending.ExecuteScalar(), CultureInfo.InvariantCulture) > 0)
                {
                    throw new InvalidOperationException(
                        "A pending invitation already exists for that user.");
                }
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO organization_invitations (
                        invitation_id, organization_id, invited_user_id,
                        invited_by_user_id, roles_json, status, created_at, updated_at)
                    VALUES ($id, $org, $user, $by, $roles, 'pending', $now, $now);
                    """;
                Add(insert, "$id", invitationId);
                Add(insert, "$org", organizationId);
                Add(insert, "$user", invitedUserId);
                Add(insert, "$by", invitedByUserId);
                Add(insert, "$roles", JsonSerializer.Serialize(roles));
                Add(insert, "$now", now);
                insert.ExecuteNonQuery();
            }

            transaction.Commit();
            return new OrganizationInvitationRecord(
                invitationId,
                organizationId,
                organization.Name,
                invitedUserId,
                invitedByUserId ?? string.Empty,
                roles.ToArray(),
                "pending",
                nowValue,
                nowValue,
                null,
                invitedDisplayName,
                invitedLoginName);
        }
    }

    public OrganizationInvitationRecord? RevokeOrganizationInvitation(
        string organizationId,
        string invitationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var invitation = FindInvitation(connection, invitationId, transaction);
            if (invitation is null
                || !string.Equals(invitation.OrganizationId, organizationId, StringComparison.Ordinal))
            {
                return null;
            }

            if (!string.Equals(invitation.Status, "pending", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Invitation '{invitationId}' is {invitation.Status}.");
            }

            var nowValue = DateTimeOffset.UtcNow;
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE organization_invitations
                    SET status = 'revoked', updated_at = $now, responded_at = $now
                    WHERE invitation_id = $id AND status = 'pending';
                    """;
                Add(update, "$now", Timestamp(nowValue));
                Add(update, "$id", invitationId);
                update.ExecuteNonQuery();
            }

            transaction.Commit();
            return invitation with
            {
                Status = "revoked",
                UpdatedAt = nowValue,
                RespondedAt = nowValue,
            };
        }
    }

    public OrganizationInvitationRecord? AcceptOrganizationInvitation(
        string invitationId,
        string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var invitation = FindInvitation(connection, invitationId, transaction);
            if (invitation is null
                || !string.Equals(invitation.InvitedUserId, userId, StringComparison.Ordinal))
            {
                return null;
            }

            if (!string.Equals(invitation.Status, "pending", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Invitation '{invitationId}' is {invitation.Status}.");
            }

            var organization = FindOrganization(connection, invitation.OrganizationId, transaction);
            if (organization is null
                || !string.Equals(organization.Status, "active", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "The organization is not active, so the invitation cannot be accepted.");
            }

            using (var user = connection.CreateCommand())
            {
                user.Transaction = transaction;
                user.CommandText =
                    "SELECT COUNT(*) FROM users WHERE user_id = $id AND status = 'active';";
                Add(user, "$id", userId);
                if (Convert.ToInt64(user.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
                {
                    throw new InvalidOperationException(
                        "The invited user is not active.");
                }
            }

            var nowValue = DateTimeOffset.UtcNow;
            var now = Timestamp(nowValue);
            foreach (var role in invitation.Roles)
            {
                InsertRoleAssignment(
                    connection,
                    transaction,
                    invitation.OrganizationId,
                    "organization",
                    invitation.OrganizationId,
                    RbacPrincipal.UserType,
                    userId,
                    role,
                    userId,
                    now);
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE organization_invitations
                    SET status = 'accepted', updated_at = $now, responded_at = $now
                    WHERE invitation_id = $id AND status = 'pending';
                    """;
                Add(update, "$now", now);
                Add(update, "$id", invitationId);
                update.ExecuteNonQuery();
            }

            transaction.Commit();
            return invitation with
            {
                Status = "accepted",
                UpdatedAt = nowValue,
                RespondedAt = nowValue,
            };
        }
    }

    public OrganizationInvitationRecord? RejectOrganizationInvitation(
        string invitationId,
        string userId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var invitation = FindInvitation(connection, invitationId, transaction);
            if (invitation is null
                || !string.Equals(invitation.InvitedUserId, userId, StringComparison.Ordinal))
            {
                return null;
            }

            if (!string.Equals(invitation.Status, "pending", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    $"Invitation '{invitationId}' is {invitation.Status}.");
            }

            var nowValue = DateTimeOffset.UtcNow;
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE organization_invitations
                    SET status = 'rejected', updated_at = $now, responded_at = $now
                    WHERE invitation_id = $id AND status = 'pending';
                    """;
                Add(update, "$now", Timestamp(nowValue));
                Add(update, "$id", invitationId);
                update.ExecuteNonQuery();
            }

            transaction.Commit();
            return invitation with
            {
                Status = "rejected",
                UpdatedAt = nowValue,
                RespondedAt = nowValue,
            };
        }
    }

    private static OrganizationInvitationRecord? FindInvitation(
        SqliteConnection connection,
        string invitationId,
        SqliteTransaction? transaction = null)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT i.invitation_id, i.organization_id, o.name, i.invited_user_id,
                i.invited_by_user_id, i.roles_json, i.status, i.created_at,
                i.updated_at, i.responded_at, u.display_name,
                COALESCE(l.login_name, '')
            FROM organization_invitations i
            JOIN organizations o ON o.organization_id = i.organization_id
            JOIN users u ON u.user_id = i.invited_user_id
            LEFT JOIN user_logins l ON l.user_id = i.invited_user_id
            WHERE i.invitation_id = $id;
            """;
        Add(command, "$id", invitationId);
        var rows = ReadInvitations(command);
        return rows.Count == 0 ? null : rows[0];
    }

    private static IReadOnlyList<OrganizationInvitationRecord> ReadInvitations(
        SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var rows = new List<OrganizationInvitationRecord>();
        while (reader.Read())
        {
            var roles = JsonSerializer.Deserialize<string[]>(reader.GetString(5)) ?? [];
            rows.Add(new OrganizationInvitationRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? string.Empty : reader.GetString(4),
                roles,
                reader.GetString(6),
                Parse(reader.GetString(7)),
                Parse(reader.GetString(8)),
                reader.IsDBNull(9) ? null : Parse(reader.GetString(9)),
                reader.GetString(10),
                reader.GetString(11)));
        }

        return rows;
    }
}
