namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    public CalendarConnectionRecord UpdateConnection(
        CalendarConnectionRecord connection,
        int expectedVersion,
        DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var updatedAt = at.ToUniversalTime();
        var normalized = ValidateConnection(connection with
        {
            UpdatedAt = updatedAt,
            Version = expectedVersion + 1,
        });
        if (normalized.Status == CalendarConnectionStatus.Revoked)
        {
            throw Invalid("Use RevokeConnection to revoke a connection.");
        }

        lock (_gate)
        {
            using var connectionHandle = Open();
            using var transaction = connectionHandle.BeginTransaction(deferred: false);
            var current = ReadConnection(
                connectionHandle,
                transaction,
                normalized.OrganizationId,
                normalized.ConnectionId)
                ?? throw new CalendarNotFoundException("Connection was not found.");
            if (current.Version != expectedVersion)
            {
                throw new CalendarConflictException(
                    "The connection version does not match the current version.",
                    "calendar.connection.version-conflict");
            }

            if (current.Status == CalendarConnectionStatus.Revoked)
            {
                throw new CalendarConflictException(
                    "A revoked connection cannot be changed.",
                    "calendar.connection.revoked");
            }

            if (current.OwnerType != normalized.OwnerType
                || !string.Equals(current.OwnerUserId, normalized.OwnerUserId, StringComparison.Ordinal)
                || !string.Equals(current.Provider, normalized.Provider, StringComparison.Ordinal)
                || current.CreatedAt != normalized.CreatedAt)
            {
                throw Invalid("connection ownership, provider and createdAt cannot change.");
            }

            using (var update = connectionHandle.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_connections
                    SET status = $status,
                        secret_reference = $secret_reference,
                        granted_scopes_json = $scopes,
                        account_label = $label,
                        version = $version,
                        updated_at = $updated
                    WHERE organization_id = $organization
                      AND connection_id = $id
                      AND version = $expected;
                    """;
                Add(update, "$status", Token(normalized.Status));
                Add(update, "$secret_reference", normalized.SecretReference);
                Add(update, "$scopes", normalized.GrantedScopesJson);
                Add(update, "$label", normalized.AccountLabel);
                Add(update, "$version", normalized.Version);
                Add(update, "$updated", Timestamp(updatedAt));
                Add(update, "$organization", normalized.OrganizationId);
                Add(update, "$id", normalized.ConnectionId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new CalendarConflictException(
                        "The connection changed since it was read.",
                        "calendar.connection.version-conflict");
                }
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarConnectionRecord RestoreConnectionForRollback(CalendarConnectionRecord connection)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var normalized = ValidateConnection(connection);
        lock (_gate)
        {
            using var handle = Open();
            using var command = handle.CreateCommand();
            command.CommandText = """
                UPDATE platform_connections
                SET status = $status,
                    secret_reference = $secret_reference,
                    granted_scopes_json = $scopes,
                    account_label = $label,
                    version = $version,
                    updated_at = $updated,
                    revoked_at = $revoked
                WHERE organization_id = $organization AND connection_id = $id;
                """;
            Add(command, "$status", Token(normalized.Status));
            Add(command, "$secret_reference", normalized.SecretReference);
            Add(command, "$scopes", normalized.GrantedScopesJson);
            Add(command, "$label", normalized.AccountLabel);
            Add(command, "$version", normalized.Version);
            Add(command, "$updated", Timestamp(normalized.UpdatedAt));
            Add(command, "$revoked", normalized.RevokedAt is null
                ? null
                : Timestamp(normalized.RevokedAt.Value));
            Add(command, "$organization", normalized.OrganizationId);
            Add(command, "$id", normalized.ConnectionId);
            command.ExecuteNonQuery();
            return normalized;
        }
    }
}
