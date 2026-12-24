using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public AutomationIdentityDesignationRecord? GetAutomationIdentityDesignation(
        string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, service_identity_id, designated_by_user_id,
                       designated_at, updated_at
                FROM automation_identity_designations
                WHERE organization_id = $organization;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new AutomationIdentityDesignationRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    ParseTimestamp(reader.GetString(3)),
                    ParseTimestamp(reader.GetString(4)))
                : null;
        }
    }

    public AutomationIdentityDesignationRecord SetAutomationIdentityDesignation(
        string organizationId,
        string serviceIdentityId,
        string? designatedByUserId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(serviceIdentityId, "serviceIdentityId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var existing = ReadAutomationDesignation(
                connection, transaction, organizationId);
            var designatedAt = existing?.DesignatedAt ?? now;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO automation_identity_designations (
                        organization_id, service_identity_id, designated_by_user_id,
                        designated_at, updated_at)
                    VALUES ($organization, $identity, $by, $designated, $updated)
                    ON CONFLICT(organization_id) DO UPDATE SET
                        service_identity_id = excluded.service_identity_id,
                        designated_by_user_id = excluded.designated_by_user_id,
                        designated_at = excluded.designated_at,
                        updated_at = excluded.updated_at;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$identity", serviceIdentityId);
                Add(command, "$by", designatedByUserId);
                Add(command, "$designated", Timestamp(designatedAt));
                Add(command, "$updated", Timestamp(now));
                command.ExecuteNonQuery();
            }

            var record = new AutomationIdentityDesignationRecord(
                organizationId, serviceIdentityId, designatedByUserId, designatedAt, now);
            transaction.Commit();
            return record;
        }
    }

    public bool ClearAutomationIdentityDesignation(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM automation_identity_designations
                WHERE organization_id = $organization;
                """;
            Add(command, "$organization", organizationId);
            return command.ExecuteNonQuery() > 0;
        }
    }

    public void RollbackAutomationIdentityDesignation(
        string organizationId,
        AutomationIdentityDesignationRecord? previous)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (previous is null)
            {
                using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM automation_identity_designations
                    WHERE organization_id = $organization;
                    """;
                Add(delete, "$organization", organizationId);
                delete.ExecuteNonQuery();
            }
            else
            {
                using var restore = connection.CreateCommand();
                restore.Transaction = transaction;
                restore.CommandText = """
                    INSERT INTO automation_identity_designations (
                        organization_id, service_identity_id, designated_by_user_id,
                        designated_at, updated_at)
                    VALUES ($organization, $identity, $by, $designated, $updated)
                    ON CONFLICT(organization_id) DO UPDATE SET
                        service_identity_id = excluded.service_identity_id,
                        designated_by_user_id = excluded.designated_by_user_id,
                        designated_at = excluded.designated_at,
                        updated_at = excluded.updated_at;
                    """;
                Add(restore, "$organization", organizationId);
                Add(restore, "$identity", previous.ServiceIdentityId);
                Add(restore, "$by", previous.DesignatedByUserId);
                Add(restore, "$designated", Timestamp(previous.DesignatedAt));
                Add(restore, "$updated", Timestamp(previous.UpdatedAt));
                restore.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    private static AutomationIdentityDesignationRecord? ReadAutomationDesignation(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, service_identity_id, designated_by_user_id,
                   designated_at, updated_at
            FROM automation_identity_designations
            WHERE organization_id = $organization;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new AutomationIdentityDesignationRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                ParseTimestamp(reader.GetString(3)),
                ParseTimestamp(reader.GetString(4)))
            : null;
    }
}
