using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class SecurityStore
{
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
                DELETE FROM organization_agent_revisions
                    WHERE agent_id IN (
                        SELECT agent_id FROM organization_agents
                        WHERE service_identity_id = $id);
                DELETE FROM organization_agents WHERE service_identity_id = $id;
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

    public void DeleteOrganizationForRollback(string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM organization_agent_revisions
                    WHERE agent_id IN (
                        SELECT a.agent_id FROM organization_agents a
                        JOIN service_identities si
                            ON si.service_identity_id = a.service_identity_id
                        WHERE si.organization_id = $org);
                DELETE FROM organization_agents
                    WHERE service_identity_id IN (
                        SELECT service_identity_id FROM service_identities
                        WHERE organization_id = $org);
                DELETE FROM organization_invitations WHERE organization_id = $org;
                DELETE FROM user_active_organizations WHERE organization_id = $org;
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
                DELETE FROM organization_invitations
                    WHERE invited_user_id = $id OR invited_by_user_id = $id;
                DELETE FROM user_active_organizations WHERE user_id = $id;
                DELETE FROM role_assignments
                    WHERE principal_type = 'user' AND principal_id = $id;
                DELETE FROM users WHERE user_id = $id;
                """;
            Add(command, "$id", userId);
            command.ExecuteNonQuery();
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

    public void DeleteOrganizationInvitationForRollback(string invitationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "DELETE FROM organization_invitations WHERE invitation_id = $id;";
            Add(command, "$id", invitationId);
            command.ExecuteNonQuery();
        }
    }

    public void RestoreOrganizationInvitation(
        string invitationId,
        string status,
        DateTimeOffset? respondedAt)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE organization_invitations
                SET status = $status, updated_at = $now, responded_at = $responded
                WHERE invitation_id = $id;
                """;
            Add(command, "$status", status);
            Add(command, "$now", Timestamp(DateTimeOffset.UtcNow));
            Add(command, "$responded", respondedAt);
            Add(command, "$id", invitationId);
            command.ExecuteNonQuery();
        }
    }

    public OrganizationLifecycleSnapshot SnapshotOrganizationLifecycle(string organizationId)
    {
        lock (_gate)
        {
            using var connection = Open();
            var organization = FindOrganization(connection, organizationId)
                ?? throw new KeyNotFoundException($"Organization '{organizationId}' was not found.");
            var invitations = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT invitation_id FROM organization_invitations
                    WHERE organization_id = $org AND status = 'pending';
                    """;
                Add(command, "$org", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    invitations.Add(reader.GetString(0));
                }
            }

            var tokens = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT token_id FROM service_identity_tokens
                    WHERE organization_id = $org AND revoked_at IS NULL;
                    """;
                Add(command, "$org", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    tokens.Add(reader.GetString(0));
                }
            }

            var identities = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT service_identity_id FROM service_identities
                    WHERE organization_id = $org AND status = 'active';
                    """;
                Add(command, "$org", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    identities.Add(reader.GetString(0));
                }
            }

            var disabledIdentities = new List<string>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT service_identity_id FROM service_identities
                    WHERE organization_id = $org AND status = 'disabled';
                    """;
                Add(command, "$org", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    disabledIdentities.Add(reader.GetString(0));
                }
            }

            return new OrganizationLifecycleSnapshot(
                organization,
                invitations,
                tokens,
                identities,
                disabledIdentities);
        }
    }

    public OrganizationRecord? SetOrganizationStatus(string organizationId, string status)
    {
        if (status is not ("active" or "disabled" or "removed"))
        {
            throw new ArgumentException("Unsupported organization status.", nameof(status));
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organization = FindOrganization(connection, organizationId, transaction);
            if (organization is null)
            {
                return null;
            }

            if (string.Equals(organization.Status, "removed", StringComparison.Ordinal))
            {
                throw new InvalidOperationException(
                    "A removed organization cannot change state.");
            }

            var now = Timestamp(DateTimeOffset.UtcNow);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE organizations
                    SET status = $status, updated_at = $now
                    WHERE organization_id = $id AND status != 'removed';
                    """;
                Add(update, "$status", status);
                Add(update, "$now", now);
                Add(update, "$id", organizationId);
                update.ExecuteNonQuery();
            }

            if (status is "disabled" or "removed")
            {
                using var revokeTokens = connection.CreateCommand();
                revokeTokens.Transaction = transaction;
                revokeTokens.CommandText = """
                    UPDATE service_identity_tokens SET revoked_at = $now
                    WHERE organization_id = $org AND revoked_at IS NULL;
                    """;
                Add(revokeTokens, "$now", now);
                Add(revokeTokens, "$org", organizationId);
                revokeTokens.ExecuteNonQuery();
            }

            if (status == "removed")
            {
                using var revokeInvitations = connection.CreateCommand();
                revokeInvitations.Transaction = transaction;
                revokeInvitations.CommandText = """
                    UPDATE organization_invitations
                    SET status = 'revoked', updated_at = $now, responded_at = $now
                    WHERE organization_id = $org AND status = 'pending';
                    """;
                Add(revokeInvitations, "$now", now);
                Add(revokeInvitations, "$org", organizationId);
                revokeInvitations.ExecuteNonQuery();

                using var revokeIdentities = connection.CreateCommand();
                revokeIdentities.Transaction = transaction;
                revokeIdentities.CommandText = """
                    UPDATE service_identities
                    SET status = 'revoked', updated_at = $now,
                        revoked_at = COALESCE(revoked_at, $now)
                    WHERE organization_id = $org AND status != 'revoked';
                    """;
                Add(revokeIdentities, "$now", now);
                Add(revokeIdentities, "$org", organizationId);
                revokeIdentities.ExecuteNonQuery();
            }

            transaction.Commit();
            return FindOrganization(connection, organizationId);
        }
    }

    public void RestoreOrganizationLifecycle(OrganizationLifecycleSnapshot snapshot)
    {
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var restore = connection.CreateCommand())
            {
                restore.Transaction = transaction;
                restore.CommandText = """
                    UPDATE organizations
                    SET name = $name, description = $description, status = $status,
                        updated_at = $updated
                    WHERE organization_id = $id;
                    """;
                Add(restore, "$name", snapshot.Organization.Name);
                Add(restore, "$description", snapshot.Organization.Description);
                Add(restore, "$status", snapshot.Organization.Status);
                Add(restore, "$updated", Timestamp(snapshot.Organization.UpdatedAt));
                Add(restore, "$id", snapshot.Organization.OrganizationId);
                restore.ExecuteNonQuery();
            }

            foreach (var invitationId in snapshot.ActiveInvitationIds)
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText = """
                    UPDATE organization_invitations
                    SET status = 'pending', responded_at = NULL, updated_at = $now
                    WHERE invitation_id = $id AND status = 'revoked';
                    """;
                Add(restore, "$now", Timestamp(DateTimeOffset.UtcNow));
                Add(restore, "$id", invitationId);
                restore.ExecuteNonQuery();
            }

            foreach (var tokenId in snapshot.ActiveServiceTokenIds)
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText =
                    "UPDATE service_identity_tokens SET revoked_at = NULL WHERE token_id = $id;";
                Add(restore, "$id", tokenId);
                restore.ExecuteNonQuery();
            }

            foreach (var identityId in snapshot.ActiveServiceIdentityIds)
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText = """
                    UPDATE service_identities
                    SET status = 'active', revoked_at = NULL, updated_at = $now
                    WHERE service_identity_id = $id;
                    """;
                Add(restore, "$now", Timestamp(DateTimeOffset.UtcNow));
                Add(restore, "$id", identityId);
                restore.ExecuteNonQuery();
            }

            foreach (var identityId in snapshot.DisabledServiceIdentityIds)
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText = """
                    UPDATE service_identities
                    SET status = 'disabled', revoked_at = NULL, updated_at = $now
                    WHERE service_identity_id = $id;
                    """;
                Add(restore, "$now", Timestamp(DateTimeOffset.UtcNow));
                Add(restore, "$id", identityId);
                restore.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }
}
