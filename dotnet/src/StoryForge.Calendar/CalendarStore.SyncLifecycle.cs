namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    public IReadOnlyList<CalendarSyncBindingRecord> ListBindingsForConnection(
        string organizationId,
        string connectionId,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = CalendarValidation.RequireId(connectionId, "connectionId");
        return ListBindings(organizationId, calendarId: null, limit: limit)
            .Where(binding => string.Equals(binding.ConnectionId, connectionId, StringComparison.Ordinal))
            .ToArray();
    }

    public CalendarSyncBindingRecord UpdateBinding(
        CalendarSyncBindingRecord binding,
        int expectedVersion,
        DateTimeOffset at)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var updatedAt = at.ToUniversalTime();
        var normalized = ValidateBinding(binding with
        {
            UpdatedAt = updatedAt,
            Version = expectedVersion + 1,
        });
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadBinding(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.BindingId)
                ?? throw new CalendarNotFoundException("Binding was not found.");
            if (current.Version != expectedVersion)
            {
                throw new CalendarConflictException(
                    "The binding version does not match the current version.",
                    "calendar.binding.version-conflict");
            }

            if (!string.Equals(current.ConnectionId, normalized.ConnectionId, StringComparison.Ordinal)
                || !string.Equals(current.CalendarId, normalized.CalendarId, StringComparison.Ordinal)
                || current.CreatedAt != normalized.CreatedAt)
            {
                throw Invalid("binding connection, calendar and createdAt cannot change.");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_bindings
                    SET direction = $direction,
                        status = $status,
                        external_calendar_id = $external_calendar,
                        sync_token = $sync_token,
                        channel_metadata_json = $channel_metadata,
                        last_success_at = $last_success,
                        last_error_code = $last_error,
                        version = $version,
                        updated_at = $updated
                    WHERE organization_id = $organization
                      AND binding_id = $id
                      AND version = $expected;
                    """;
                Add(update, "$direction", Token(normalized.Direction));
                Add(update, "$status", Token(normalized.Status));
                Add(update, "$external_calendar", normalized.ExternalCalendarId);
                Add(update, "$sync_token", normalized.SyncToken);
                Add(update, "$channel_metadata", normalized.ChannelMetadataJson);
                Add(update, "$last_success", normalized.LastSuccessAt is null
                    ? null
                    : Timestamp(normalized.LastSuccessAt.Value));
                Add(update, "$last_error", normalized.LastErrorCode);
                Add(update, "$version", normalized.Version);
                Add(update, "$updated", Timestamp(updatedAt));
                Add(update, "$organization", normalized.OrganizationId);
                Add(update, "$id", normalized.BindingId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new CalendarConflictException(
                        "The binding changed since it was read.",
                        "calendar.binding.version-conflict");
                }
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarSyncBindingRecord RestoreBindingForRollback(CalendarSyncBindingRecord binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var normalized = ValidateBinding(binding);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE platform_sync_bindings
                SET direction = $direction,
                    status = $status,
                    sync_token = $sync_token,
                    channel_metadata_json = $channel_metadata,
                    last_success_at = $last_success,
                    last_error_code = $last_error,
                    version = $version,
                    updated_at = $updated
                WHERE organization_id = $organization AND binding_id = $id;
                """;
            Add(command, "$direction", Token(normalized.Direction));
            Add(command, "$status", Token(normalized.Status));
            Add(command, "$sync_token", normalized.SyncToken);
            Add(command, "$channel_metadata", normalized.ChannelMetadataJson);
            Add(command, "$last_success", normalized.LastSuccessAt is null
                ? null
                : Timestamp(normalized.LastSuccessAt.Value));
            Add(command, "$last_error", normalized.LastErrorCode);
            Add(command, "$version", normalized.Version);
            Add(command, "$updated", Timestamp(normalized.UpdatedAt));
            Add(command, "$organization", normalized.OrganizationId);
            Add(command, "$id", normalized.BindingId);
            command.ExecuteNonQuery();
            return normalized;
        }
    }

    public CalendarSyncMappingRecord? GetMappingForEvent(
        string organizationId,
        string bindingId,
        string eventId)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        eventId = CalendarValidation.RequireId(eventId, "eventId");
        return ListMappings(organizationId, bindingId, limit: 500)
            .FirstOrDefault(mapping => string.Equals(mapping.EventId, eventId, StringComparison.Ordinal));
    }

    public CalendarSyncMappingRecord? GetMappingByExternalEvent(
        string organizationId,
        string bindingId,
        string externalEventId)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        var external = RequireExternalId(externalEventId, "externalEventId");
        return ListMappings(organizationId, bindingId, limit: 500)
            .FirstOrDefault(mapping => string.Equals(
                mapping.ExternalEventId,
                external,
                StringComparison.Ordinal));
    }

    public CalendarSyncMappingRecord UpdateMapping(
        CalendarSyncMappingRecord mapping,
        DateTimeOffset expectedUpdatedAt)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var normalized = ValidateMapping(mapping);
        var expected = expectedUpdatedAt.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadMapping(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.MappingId)
                ?? throw new CalendarNotFoundException("Mapping was not found.");
            if (current.UpdatedAt != expected)
            {
                throw new CalendarConflictException(
                    "The mapping changed since it was read.",
                    "calendar.mapping.version-conflict");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_mappings
                    SET external_event_id = $external_event,
                        ical_uid = $ical_uid,
                        external_etag = $etag,
                        external_updated_at = $external_updated,
                        last_synced_local_version = $local_version,
                        last_synced_hash = $synced_hash,
                        local_tombstone_at = $local_tombstone,
                        external_tombstone_at = $external_tombstone,
                        updated_at = $updated
                    WHERE organization_id = $organization
                      AND mapping_id = $id
                      AND updated_at = $expected;
                    """;
                Add(update, "$external_event", normalized.ExternalEventId);
                Add(update, "$ical_uid", normalized.ICalUid);
                Add(update, "$etag", normalized.ExternalEtag);
                Add(update, "$external_updated", normalized.ExternalUpdatedAt is null
                    ? null
                    : Timestamp(normalized.ExternalUpdatedAt.Value));
                Add(update, "$local_version", normalized.LastSyncedLocalVersion);
                Add(update, "$synced_hash", normalized.LastSyncedHash);
                Add(update, "$local_tombstone", normalized.LocalTombstoneAt is null
                    ? null
                    : Timestamp(normalized.LocalTombstoneAt.Value));
                Add(update, "$external_tombstone", normalized.ExternalTombstoneAt is null
                    ? null
                    : Timestamp(normalized.ExternalTombstoneAt.Value));
                Add(update, "$updated", Timestamp(normalized.UpdatedAt));
                Add(update, "$organization", normalized.OrganizationId);
                Add(update, "$id", normalized.MappingId);
                Add(update, "$expected", Timestamp(expected));
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new CalendarConflictException(
                        "The mapping changed since it was read.",
                        "calendar.mapping.version-conflict");
                }
            }

            transaction.Commit();
            return normalized;
        }
    }

    public int StopOutboxForConnection(
        string organizationId,
        string connectionId,
        string? errorCode,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = CalendarValidation.RequireId(connectionId, "connectionId");
        var code = OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE platform_sync_outbox
                SET status = 'failed',
                    lease_owner = NULL,
                    lease_expires_at = NULL,
                    last_error_code = $error,
                    updated_at = $now,
                    completed_at = $now
                WHERE organization_id = $organization
                  AND connection_id = $connection
                  AND status = 'pending';
                """;
            Add(command, "$error", code);
            Add(command, "$now", Timestamp(nowUtc));
            Add(command, "$organization", organizationId);
            Add(command, "$connection", connectionId);
            return command.ExecuteNonQuery();
        }
    }

    public CalendarSyncOutboxRecord? ResolveUnknownOutbox(
        string organizationId,
        string outboxId,
        bool succeeded,
        string? externalEventId,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        var external = OptionalExternalId(externalEventId, "externalEventId");
        var code = OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        var nextUtc = nextAttemptAt?.ToUniversalTime();
        if (nextUtc is not null && nextUtc < nowUtc)
        {
            throw Invalid("nextAttemptAt must not be earlier than now.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOutbox(connection, transaction, organizationId, outboxId);
            if (current is null || current.Status != CalendarSyncOutboxStatus.Unknown)
            {
                return null;
            }

            var updated = ValidateOutbox(current with
            {
                Status = succeeded
                    ? CalendarSyncOutboxStatus.Succeeded
                    : nextUtc is not null
                        ? CalendarSyncOutboxStatus.Pending
                        : CalendarSyncOutboxStatus.Failed,
                NextAttemptAt = nextUtc ?? current.NextAttemptAt,
                LastErrorCode = succeeded ? null : code,
                ExternalEventId = succeeded ? external ?? current.ExternalEventId : current.ExternalEventId,
                UpdatedAt = nowUtc,
                CompletedAt = succeeded || nextUtc is null ? nowUtc : null,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_outbox
                    SET status = $status,
                        next_attempt_at = $next_attempt,
                        last_error_code = $last_error,
                        external_event_id = $external,
                        updated_at = $updated,
                        completed_at = $completed
                    WHERE organization_id = $organization
                      AND outbox_id = $outbox
                      AND status = 'unknown';
                    """;
                Add(update, "$status", Token(updated.Status));
                Add(update, "$next_attempt", Timestamp(updated.NextAttemptAt));
                Add(update, "$last_error", updated.LastErrorCode);
                Add(update, "$external", updated.ExternalEventId);
                Add(update, "$updated", Timestamp(nowUtc));
                Add(update, "$completed", updated.CompletedAt is null
                    ? null
                    : Timestamp(updated.CompletedAt.Value));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                if (update.ExecuteNonQuery() != 1)
                {
                    return null;
                }
            }

            transaction.Commit();
            return updated;
        }
    }
}
