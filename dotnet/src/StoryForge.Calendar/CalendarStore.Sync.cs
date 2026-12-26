using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    private const string BindingColumns =
        """
        binding_id, organization_id, connection_id, calendar_id, direction, status,
        external_calendar_id, sync_token, channel_metadata_json, last_success_at,
        last_error_code, version, created_at, updated_at
        """;

    private const string MappingColumns =
        """
        mapping_id, organization_id, binding_id, event_id, external_calendar_id,
        external_event_id, ical_uid, external_etag, external_updated_at,
        last_synced_local_version, last_synced_hash, local_tombstone_at,
        external_tombstone_at, created_at, updated_at
        """;

    private const string ConflictColumns =
        """
        conflict_id, organization_id, connection_id, binding_id, event_id, fields_json,
        local_version, local_hash, external_etag, external_hash, state, version,
        created_at, updated_at, resolved_at
        """;

    private const string OutboxColumns =
        """
        outbox_id, organization_id, connection_id, binding_id, event_id, event_version,
        operation, idempotency_key, status, attempts, lease_owner, lease_expires_at,
        next_attempt_at, last_error_code, external_event_id, created_at, updated_at,
        completed_at
        """;

    public CalendarSyncBindingRecord CreateBinding(CalendarSyncBindingRecord binding)
    {
        ArgumentNullException.ThrowIfNull(binding);
        var normalized = ValidateBinding(binding);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var connectionRecord = ReadConnection(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.ConnectionId)
                ?? throw new CalendarNotFoundException("Connection was not found.");
            if (connectionRecord.Status != CalendarConnectionStatus.Connected)
            {
                throw Invalid("Only a connected calendar connection can be bound.");
            }

            var calendar = ReadCalendar(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.CalendarId)
                ?? throw new CalendarNotFoundException("Calendar was not found.");
            if (calendar.Status != CalendarStatus.Active)
            {
                throw Invalid("An archived calendar cannot be bound.");
            }

            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO platform_sync_bindings (
                        binding_id, organization_id, connection_id, calendar_id, direction,
                        status, external_calendar_id, sync_token, channel_metadata_json,
                        last_success_at, last_error_code, version, created_at, updated_at)
                    VALUES (
                        $id, $organization, $connection, $calendar, $direction,
                        $status, $external_calendar, $sync_token, $channel_metadata,
                        $last_success, $last_error, $version, $created, $updated);
                    """;
                AddBindingParameters(insert, normalized);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "The connection is already bound to this calendar.",
                    "calendar.binding.conflict");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarSyncBindingRecord? GetBinding(string organizationId, string bindingId)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadBinding(connection, null, organizationId, bindingId);
        }
    }

    public IReadOnlyList<CalendarSyncBindingRecord> ListBindings(
        string organizationId,
        string? calendarId = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        if (calendarId is not null)
        {
            calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        }

        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {BindingColumns}
                FROM platform_sync_bindings
                WHERE organization_id = $organization
                  AND ($calendar IS NULL OR calendar_id = $calendar)
                ORDER BY created_at, binding_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$calendar", calendarId);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarSyncBindingRecord>();
            while (reader.Read())
            {
                rows.Add(ReadBinding(reader));
            }

            return rows;
        }
    }

    public bool DeleteBinding(string organizationId, string bindingId)
    {
        organizationId = RequireOrganization(organizationId);
        bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var existing = ReadBinding(connection, transaction, organizationId, bindingId);
            if (existing is null)
            {
                transaction.Commit();
                return false;
            }

            using (var outbox = connection.CreateCommand())
            {
                outbox.Transaction = transaction;
                outbox.CommandText = """
                    DELETE FROM platform_sync_outbox
                    WHERE organization_id = $organization AND binding_id = $binding;
                    """;
                Add(outbox, "$organization", organizationId);
                Add(outbox, "$binding", bindingId);
                outbox.ExecuteNonQuery();
            }

            using (var conflicts = connection.CreateCommand())
            {
                conflicts.Transaction = transaction;
                conflicts.CommandText = """
                    DELETE FROM platform_sync_conflicts
                    WHERE organization_id = $organization
                      AND binding_id = $binding
                      AND state = 'open';
                    """;
                Add(conflicts, "$organization", organizationId);
                Add(conflicts, "$binding", bindingId);
                conflicts.ExecuteNonQuery();
            }

            using (var mappings = connection.CreateCommand())
            {
                mappings.Transaction = transaction;
                mappings.CommandText = """
                    DELETE FROM platform_sync_mappings
                    WHERE organization_id = $organization
                      AND binding_id = $binding
                      AND local_tombstone_at IS NULL
                      AND external_tombstone_at IS NULL;
                    """;
                Add(mappings, "$organization", organizationId);
                Add(mappings, "$binding", bindingId);
                mappings.ExecuteNonQuery();
            }

            using (var delete = connection.CreateCommand())
            {
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM platform_sync_bindings
                    WHERE organization_id = $organization AND binding_id = $id;
                    """;
                Add(delete, "$organization", organizationId);
                Add(delete, "$id", bindingId);
                delete.ExecuteNonQuery();
            }

            transaction.Commit();
            return true;
        }
    }

    public CalendarSyncMappingRecord CreateMapping(CalendarSyncMappingRecord mapping)
    {
        ArgumentNullException.ThrowIfNull(mapping);
        var normalized = ValidateMapping(mapping);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var binding = ReadBinding(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.BindingId)
                ?? throw new CalendarNotFoundException("Binding was not found.");
            if (!string.Equals(
                    binding.ExternalCalendarId,
                    normalized.ExternalCalendarId,
                    StringComparison.Ordinal))
            {
                throw Invalid("mapping.externalCalendarId must match the binding.");
            }

            RequireEventInBindingCalendar(
                connection,
                transaction,
                normalized.OrganizationId,
                binding,
                normalized.EventId);

            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO platform_sync_mappings (
                        mapping_id, organization_id, binding_id, event_id,
                        external_calendar_id, external_event_id, ical_uid,
                        external_etag, external_updated_at, last_synced_local_version,
                        last_synced_hash, local_tombstone_at, external_tombstone_at,
                        created_at, updated_at)
                    VALUES (
                        $id, $organization, $binding, $event,
                        $external_calendar, $external_event, $ical_uid,
                        $etag, $external_updated, $local_version,
                        $synced_hash, $local_tombstone, $external_tombstone,
                        $created, $updated);
                    """;
                AddMappingParameters(insert, normalized);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "A mapping already exists for this binding and event.",
                    "calendar.mapping.conflict");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarSyncMappingRecord? GetMapping(string organizationId, string mappingId)
    {
        organizationId = RequireOrganization(organizationId);
        mappingId = CalendarValidation.RequireId(mappingId, "mappingId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadMapping(connection, null, organizationId, mappingId);
        }
    }

    public IReadOnlyList<CalendarSyncMappingRecord> ListMappings(
        string organizationId,
        string? bindingId = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        if (bindingId is not null)
        {
            bindingId = CalendarValidation.RequireId(bindingId, "bindingId");
        }

        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {MappingColumns}
                FROM platform_sync_mappings
                WHERE organization_id = $organization
                  AND ($binding IS NULL OR binding_id = $binding)
                ORDER BY created_at, mapping_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$binding", bindingId);
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarSyncMappingRecord>();
            while (reader.Read())
            {
                rows.Add(ReadMapping(reader));
            }

            return rows;
        }
    }

    public CalendarSyncMappingRecord SetMappingTombstone(
        string organizationId,
        string mappingId,
        bool local,
        DateTimeOffset at)
    {
        organizationId = RequireOrganization(organizationId);
        mappingId = CalendarValidation.RequireId(mappingId, "mappingId");
        var tombstoneAt = at.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadMapping(connection, transaction, organizationId, mappingId)
                ?? throw new CalendarNotFoundException("Mapping was not found.");
            var updated = ValidateMapping(current with
            {
                LocalTombstoneAt = local ? tombstoneAt : current.LocalTombstoneAt,
                ExternalTombstoneAt = local ? current.ExternalTombstoneAt : tombstoneAt,
                UpdatedAt = tombstoneAt,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_mappings
                    SET local_tombstone_at = $local_tombstone,
                        external_tombstone_at = $external_tombstone,
                        updated_at = $updated
                    WHERE organization_id = $organization
                      AND mapping_id = $id
                      AND updated_at = $expected;
                    """;
                Add(update, "$local_tombstone", updated.LocalTombstoneAt is null
                    ? null
                    : Timestamp(updated.LocalTombstoneAt.Value));
                Add(update, "$external_tombstone", updated.ExternalTombstoneAt is null
                    ? null
                    : Timestamp(updated.ExternalTombstoneAt.Value));
                Add(update, "$updated", Timestamp(updated.UpdatedAt));
                Add(update, "$organization", organizationId);
                Add(update, "$id", mappingId);
                Add(update, "$expected", Timestamp(current.UpdatedAt));
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The mapping changed since it was read.",
                        "calendar.mapping.version-conflict");
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    public CalendarSyncConflictRecord CreateConflict(CalendarSyncConflictRecord conflict)
    {
        ArgumentNullException.ThrowIfNull(conflict);
        var normalized = ValidateConflict(conflict);
        if (normalized.State != CalendarSyncConflictState.Open
            || normalized.ResolvedAt is not null)
        {
            throw Invalid("A new conflict must be open and unresolved.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var binding = ReadBinding(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.BindingId)
                ?? throw new CalendarNotFoundException("Binding was not found.");
            if (!string.Equals(
                    binding.ConnectionId,
                    normalized.ConnectionId,
                    StringComparison.Ordinal))
            {
                throw Invalid("conflict.connectionId must match the binding.");
            }

            RequireEventInBindingCalendar(
                connection,
                transaction,
                normalized.OrganizationId,
                binding,
                normalized.EventId);
            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO platform_sync_conflicts (
                        conflict_id, organization_id, connection_id, binding_id, event_id,
                        fields_json, local_version, local_hash, external_etag,
                        external_hash, state, version, created_at, updated_at, resolved_at)
                    VALUES (
                        $id, $organization, $connection, $binding, $event,
                        $fields, $local_version, $local_hash, $etag,
                        $external_hash, $state, $version, $created, $updated, $resolved);
                    """;
                AddConflictParameters(insert, normalized);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "A conflict with this id already exists.",
                    "calendar.conflict.id-conflict");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarSyncConflictRecord? GetConflict(string organizationId, string conflictId)
    {
        organizationId = RequireOrganization(organizationId);
        conflictId = CalendarValidation.RequireId(conflictId, "conflictId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadConflict(connection, null, organizationId, conflictId);
        }
    }

    public IReadOnlyList<CalendarSyncConflictRecord> ListConflicts(
        string organizationId,
        CalendarSyncConflictState? state = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ConflictColumns}
                FROM platform_sync_conflicts
                WHERE organization_id = $organization
                  AND ($state IS NULL OR state = $state)
                ORDER BY created_at, conflict_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$state", state is null ? null : Token(state.Value));
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarSyncConflictRecord>();
            while (reader.Read())
            {
                rows.Add(ReadConflict(reader));
            }

            return rows;
        }
    }

    public CalendarSyncConflictRecord ResolveConflict(
        string organizationId,
        string conflictId,
        CalendarSyncConflictState resolution,
        int expectedVersion,
        DateTimeOffset at)
    {
        if (resolution is not (CalendarSyncConflictState.ResolvedLocal
            or CalendarSyncConflictState.ResolvedExternal))
        {
            throw Invalid("Conflict resolution must be resolved_local or resolved_external.");
        }

        organizationId = RequireOrganization(organizationId);
        conflictId = CalendarValidation.RequireId(conflictId, "conflictId");
        var resolvedAt = at.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadConflict(connection, transaction, organizationId, conflictId)
                ?? throw new CalendarNotFoundException("Conflict was not found.");
            if (current.Version != expectedVersion)
            {
                throw new CalendarConflictException(
                    "The conflict version does not match the current version.",
                    "calendar.conflict.version-conflict");
            }

            if (current.State != CalendarSyncConflictState.Open)
            {
                throw new CalendarConflictException(
                    "The conflict is already resolved.",
                    "calendar.conflict.already-resolved");
            }

            var updated = ValidateConflict(current with
            {
                State = resolution,
                ResolvedAt = resolvedAt,
                UpdatedAt = resolvedAt,
                Version = current.Version + 1,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_conflicts
                    SET state = $state,
                        resolved_at = $resolved,
                        updated_at = $updated,
                        version = $version
                    WHERE organization_id = $organization
                      AND conflict_id = $id
                      AND state = 'open'
                      AND version = $expected;
                    """;
                Add(update, "$state", Token(updated.State));
                Add(update, "$resolved", Timestamp(resolvedAt));
                Add(update, "$updated", Timestamp(resolvedAt));
                Add(update, "$version", updated.Version);
                Add(update, "$organization", organizationId);
                Add(update, "$id", conflictId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The conflict changed since it was read.",
                        "calendar.conflict.version-conflict");
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    public CalendarSyncOutboxRecord EnqueueOutbox(CalendarSyncOutboxRecord outbox)
    {
        ArgumentNullException.ThrowIfNull(outbox);
        var normalized = ValidateOutbox(outbox);
        if (normalized.Status != CalendarSyncOutboxStatus.Pending
            || normalized.Attempts != 0
            || normalized.LeaseOwner is not null
            || normalized.LeaseExpiresAt is not null
            || normalized.CompletedAt is not null)
        {
            throw Invalid("A new outbox item must be pending with no lease or attempts.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var binding = ReadBinding(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.BindingId)
                ?? throw new CalendarNotFoundException("Binding was not found.");
            if (!string.Equals(
                    binding.ConnectionId,
                    normalized.ConnectionId,
                    StringComparison.Ordinal))
            {
                throw Invalid("outbox.connectionId must match the binding.");
            }

            RequireEventInBindingCalendar(
                connection,
                transaction,
                normalized.OrganizationId,
                binding,
                normalized.EventId);
            using (var existingCommand = connection.CreateCommand())
            {
                existingCommand.Transaction = transaction;
                existingCommand.CommandText = $"""
                    SELECT {OutboxColumns}
                    FROM platform_sync_outbox
                    WHERE binding_id = $binding AND idempotency_key = $key;
                    """;
                Add(existingCommand, "$binding", normalized.BindingId);
                Add(existingCommand, "$key", normalized.IdempotencyKey);
                using var reader = existingCommand.ExecuteReader();
                if (reader.Read())
                {
                    var existing = ReadOutbox(reader);
                    if (!string.Equals(existing.OrganizationId, normalized.OrganizationId, StringComparison.Ordinal)
                        || !string.Equals(existing.EventId, normalized.EventId, StringComparison.Ordinal)
                        || existing.EventVersion != normalized.EventVersion
                        || existing.Operation != normalized.Operation)
                    {
                        throw new CalendarConflictException(
                            "The outbox idempotency key was used with a different request.",
                            "calendar.outbox.idempotency-conflict");
                    }

                    transaction.Commit();
                    return existing;
                }
            }

            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO platform_sync_outbox (
                        outbox_id, organization_id, connection_id, binding_id, event_id,
                        event_version, operation, idempotency_key, status, attempts,
                        lease_owner, lease_expires_at, next_attempt_at, last_error_code,
                        external_event_id, created_at, updated_at, completed_at)
                    VALUES (
                        $id, $organization, $connection, $binding, $event,
                        $event_version, $operation, $key, $status, $attempts,
                        $lease_owner, $lease_expires, $next_attempt, $last_error,
                        $external_event, $created, $updated, $completed);
                    """;
                AddOutboxParameters(insert, normalized);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "An outbox item with this id already exists.",
                    "calendar.outbox.conflict");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarSyncOutboxRecord? GetOutbox(string organizationId, string outboxId)
    {
        organizationId = RequireOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadOutbox(connection, null, organizationId, outboxId);
        }
    }

    public IReadOnlyList<CalendarSyncOutboxRecord> ListOutbox(
        string organizationId,
        CalendarSyncOutboxStatus? status = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {OutboxColumns}
                FROM platform_sync_outbox
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at, outbox_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", status is null ? null : Token(status.Value));
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarSyncOutboxRecord>();
            while (reader.Read())
            {
                rows.Add(ReadOutbox(reader));
            }

            return rows;
        }
    }

    public IReadOnlyList<CalendarSyncOutboxRecord> ClaimDueOutbox(
        string leaseOwner,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        int limit = 20,
        string? organizationId = null,
        string? connectionId = null)
    {
        leaseOwner = CalendarText.RequireId(leaseOwner, "leaseOwner");
        organizationId = string.IsNullOrWhiteSpace(organizationId)
            ? null
            : RequireOrganization(organizationId);
        connectionId = string.IsNullOrWhiteSpace(connectionId)
            ? null
            : CalendarValidation.RequireId(connectionId, "connectionId");
        ArgumentOutOfRangeException.ThrowIfLessThanOrEqual(leaseDuration, TimeSpan.Zero);
        if (leaseDuration > TimeSpan.FromHours(1))
        {
            throw new ArgumentOutOfRangeException(
                nameof(leaseDuration),
                leaseDuration,
                "leaseDuration must be at most one hour.");
        }

        var nowUtc = now.ToUniversalTime();
        var expiresAt = nowUtc.Add(leaseDuration);
        var bounded = Math.Clamp(limit, 1, 100);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var candidates = new List<CalendarSyncOutboxRecord>();
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText = $"""
                    SELECT {OutboxColumns}
                    FROM platform_sync_outbox
                    WHERE ((status = 'pending' AND next_attempt_at <= $now)
                       OR (status = 'dispatching'
                           AND lease_expires_at IS NOT NULL
                           AND lease_expires_at <= $now))
                      AND ($organization IS NULL OR organization_id = $organization)
                      AND ($connection IS NULL OR connection_id = $connection)
                    ORDER BY next_attempt_at, created_at, outbox_id
                    LIMIT $limit;
                    """;
                Add(select, "$now", Timestamp(nowUtc));
                Add(select, "$limit", bounded);
                Add(select, "$organization", organizationId);
                Add(select, "$connection", connectionId);
                using var reader = select.ExecuteReader();
                while (reader.Read())
                {
                    candidates.Add(ReadOutbox(reader));
                }
            }

            var claimed = new List<CalendarSyncOutboxRecord>(candidates.Count);
            foreach (var candidate in candidates)
            {
                using (var update = connection.CreateCommand())
                {
                    update.Transaction = transaction;
                    update.CommandText = """
                        UPDATE platform_sync_outbox
                        SET status = 'dispatching',
                            lease_owner = $owner,
                            lease_expires_at = $expires,
                            attempts = attempts + 1,
                            updated_at = $now
                        WHERE organization_id = $organization
                          AND outbox_id = $outbox
                          AND status = $expected_status;
                        """;
                    Add(update, "$owner", leaseOwner);
                    Add(update, "$expires", Timestamp(expiresAt));
                    Add(update, "$now", Timestamp(nowUtc));
                    Add(update, "$organization", candidate.OrganizationId);
                    Add(update, "$outbox", candidate.OutboxId);
                    Add(update, "$expected_status", Token(candidate.Status));
                    if (update.ExecuteNonQuery() != 1)
                    {
                        throw new CalendarConflictException(
                            "The outbox item changed while it was being claimed.",
                            "calendar.outbox.claim-conflict");
                    }
                }

                claimed.Add(candidate with
                {
                    Status = CalendarSyncOutboxStatus.Dispatching,
                    Attempts = candidate.Attempts + 1,
                    LeaseOwner = leaseOwner,
                    LeaseExpiresAt = expiresAt,
                    UpdatedAt = nowUtc,
                });
            }

            transaction.Commit();
            return claimed;
        }
    }

    public CalendarSyncOutboxRecord? CompleteOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? externalEventId,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var externalId = OptionalExternalId(externalEventId, "externalEventId");
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOutbox(connection, transaction, organizationId, outboxId);
            if (current is null
                || current.Status != CalendarSyncOutboxStatus.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            var updated = ValidateOutbox(current with
            {
                Status = CalendarSyncOutboxStatus.Succeeded,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                LastErrorCode = null,
                ExternalEventId = externalId ?? current.ExternalEventId,
                UpdatedAt = nowUtc,
                CompletedAt = nowUtc,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_outbox
                    SET status = 'succeeded',
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error_code = NULL,
                        external_event_id = $external,
                        updated_at = $updated,
                        completed_at = $completed
                    WHERE organization_id = $organization
                      AND outbox_id = $outbox
                      AND status = 'dispatching'
                      AND lease_owner = $owner;
                    """;
                Add(update, "$external", updated.ExternalEventId);
                Add(update, "$updated", Timestamp(nowUtc));
                Add(update, "$completed", Timestamp(nowUtc));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                Add(update, "$owner", leaseOwner);
                if (update.ExecuteNonQuery() != 1)
                {
                    return null;
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    public CalendarSyncOutboxRecord? FailOutbox(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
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
            if (current is null
                || current.Status != CalendarSyncOutboxStatus.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            var terminal = nextUtc is null;
            var updated = ValidateOutbox(current with
            {
                Status = terminal
                    ? CalendarSyncOutboxStatus.Failed
                    : CalendarSyncOutboxStatus.Pending,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                NextAttemptAt = nextUtc ?? current.NextAttemptAt,
                LastErrorCode = code,
                UpdatedAt = nowUtc,
                CompletedAt = terminal ? nowUtc : null,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_outbox
                    SET status = $status,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        next_attempt_at = $next_attempt,
                        last_error_code = $last_error,
                        updated_at = $updated,
                        completed_at = $completed
                    WHERE organization_id = $organization
                      AND outbox_id = $outbox
                      AND status = 'dispatching'
                      AND lease_owner = $owner;
                    """;
                Add(update, "$status", Token(updated.Status));
                Add(update, "$next_attempt", Timestamp(updated.NextAttemptAt));
                Add(update, "$last_error", updated.LastErrorCode);
                Add(update, "$updated", Timestamp(nowUtc));
                Add(update, "$completed", updated.CompletedAt is null
                    ? null
                    : Timestamp(updated.CompletedAt.Value));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                Add(update, "$owner", leaseOwner);
                if (update.ExecuteNonQuery() != 1)
                {
                    return null;
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    public CalendarSyncOutboxRecord? MarkOutboxUnknown(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string? errorCode,
        DateTimeOffset now)
    {
        organizationId = RequireOrganization(organizationId);
        outboxId = CalendarValidation.RequireId(outboxId, "outboxId");
        leaseOwner = CalendarValidation.RequireId(leaseOwner, "leaseOwner");
        var code = OptionalErrorCode(errorCode);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOutbox(connection, transaction, organizationId, outboxId);
            if (current is null
                || current.Status != CalendarSyncOutboxStatus.Dispatching
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            var updated = ValidateOutbox(current with
            {
                Status = CalendarSyncOutboxStatus.Unknown,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                LastErrorCode = code,
                UpdatedAt = nowUtc,
                CompletedAt = null,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_sync_outbox
                    SET status = 'unknown',
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error_code = $last_error,
                        updated_at = $updated
                    WHERE organization_id = $organization
                      AND outbox_id = $outbox
                      AND status = 'dispatching'
                      AND lease_owner = $owner;
                    """;
                Add(update, "$last_error", updated.LastErrorCode);
                Add(update, "$updated", Timestamp(nowUtc));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                Add(update, "$owner", leaseOwner);
                if (update.ExecuteNonQuery() != 1)
                {
                    return null;
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    private static void RequireEventInBindingCalendar(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        CalendarSyncBindingRecord binding,
        string eventId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT calendar_id FROM platform_events
            WHERE organization_id = $organization AND event_id = $event;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$event", eventId);
        var calendarId = command.ExecuteScalar() as string;
        if (calendarId is null)
        {
            throw new CalendarNotFoundException("Event was not found.");
        }

        if (!string.Equals(calendarId, binding.CalendarId, StringComparison.Ordinal))
        {
            throw Invalid("eventId must belong to the bound calendar.");
        }
    }

    private static CalendarSyncBindingRecord ValidateBinding(CalendarSyncBindingRecord record)
    {
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var calendarId = CalendarValidation.RequireId(record.CalendarId, "calendarId");
        if (!Enum.IsDefined(record.Direction))
        {
            throw Invalid("direction must be outbound or two_way.");
        }

        if (!Enum.IsDefined(record.Status))
        {
            throw Invalid("binding status is not supported.");
        }

        var externalCalendarId = RequireExternalId(record.ExternalCalendarId, "externalCalendarId");
        var syncToken = OptionalOpaqueValue(record.SyncToken, "syncToken");
        var channelMetadata = OptionalJsonObject(record.ChannelMetadataJson, "channelMetadataJson");
        DateTimeOffset? lastSuccess = record.LastSuccessAt?.ToUniversalTime();
        var lastError = OptionalErrorCode(record.LastErrorCode);
        if (record.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        return new CalendarSyncBindingRecord(
            bindingId,
            organizationId,
            connectionId,
            calendarId,
            record.Direction,
            record.Status,
            externalCalendarId,
            syncToken,
            channelMetadata,
            lastSuccess,
            lastError,
            record.Version,
            createdAt,
            updatedAt);
    }

    private static void AddBindingParameters(SqliteCommand command, CalendarSyncBindingRecord record)
    {
        Add(command, "$id", record.BindingId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$connection", record.ConnectionId);
        Add(command, "$calendar", record.CalendarId);
        Add(command, "$direction", Token(record.Direction));
        Add(command, "$status", Token(record.Status));
        Add(command, "$external_calendar", record.ExternalCalendarId);
        Add(command, "$sync_token", record.SyncToken);
        Add(command, "$channel_metadata", record.ChannelMetadataJson);
        Add(command, "$last_success",
            record.LastSuccessAt is null ? null : Timestamp(record.LastSuccessAt.Value));
        Add(command, "$last_error", record.LastErrorCode);
        Add(command, "$version", record.Version);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
    }

    private static CalendarSyncBindingRecord? ReadBinding(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string bindingId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {BindingColumns}
            FROM platform_sync_bindings
            WHERE organization_id = $organization AND binding_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", bindingId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadBinding(reader) : null;
    }

    private static CalendarSyncBindingRecord ReadBinding(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            ParseToken<CalendarSyncBindingDirection>(reader.GetString(4), "direction"),
            ParseToken<CalendarSyncBindingStatus>(reader.GetString(5), "status"),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.GetInt32(11),
            ParseTimestamp(reader.GetString(12)),
            ParseTimestamp(reader.GetString(13)));

    private static CalendarSyncMappingRecord ValidateMapping(CalendarSyncMappingRecord record)
    {
        var mappingId = CalendarValidation.RequireId(record.MappingId, "mappingId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var eventId = CalendarValidation.RequireId(record.EventId, "eventId");
        var externalCalendarId = RequireExternalId(
            record.ExternalCalendarId,
            "externalCalendarId");
        var externalEventId = OptionalExternalId(record.ExternalEventId, "externalEventId");
        var icalUid = RequireOpaqueValue(record.ICalUid, "icalUid", 512);
        var etag = OptionalOpaqueValue(record.ExternalEtag, "externalEtag", 1024);
        DateTimeOffset? externalUpdated = record.ExternalUpdatedAt?.ToUniversalTime();
        if (record.LastSyncedLocalVersion < 0)
        {
            throw Invalid("lastSyncedLocalVersion must not be negative.");
        }

        var syncedHash = OptionalOpaqueValue(record.LastSyncedHash, "lastSyncedHash", 256);
        DateTimeOffset? localTombstone = record.LocalTombstoneAt?.ToUniversalTime();
        DateTimeOffset? externalTombstone = record.ExternalTombstoneAt?.ToUniversalTime();
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        return new CalendarSyncMappingRecord(
            mappingId,
            organizationId,
            bindingId,
            eventId,
            externalCalendarId,
            externalEventId,
            icalUid,
            etag,
            externalUpdated,
            record.LastSyncedLocalVersion,
            syncedHash,
            localTombstone,
            externalTombstone,
            createdAt,
            updatedAt);
    }

    private static void AddMappingParameters(
        SqliteCommand command,
        CalendarSyncMappingRecord record)
    {
        Add(command, "$id", record.MappingId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$binding", record.BindingId);
        Add(command, "$event", record.EventId);
        Add(command, "$external_calendar", record.ExternalCalendarId);
        Add(command, "$external_event", record.ExternalEventId);
        Add(command, "$ical_uid", record.ICalUid);
        Add(command, "$etag", record.ExternalEtag);
        Add(command, "$external_updated", record.ExternalUpdatedAt is null
            ? null
            : Timestamp(record.ExternalUpdatedAt.Value));
        Add(command, "$local_version", record.LastSyncedLocalVersion);
        Add(command, "$synced_hash", record.LastSyncedHash);
        Add(command, "$local_tombstone", record.LocalTombstoneAt is null
            ? null
            : Timestamp(record.LocalTombstoneAt.Value));
        Add(command, "$external_tombstone", record.ExternalTombstoneAt is null
            ? null
            : Timestamp(record.ExternalTombstoneAt.Value));
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
    }

    private static CalendarSyncMappingRecord? ReadMapping(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string mappingId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {MappingColumns}
            FROM platform_sync_mappings
            WHERE organization_id = $organization AND mapping_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", mappingId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadMapping(reader) : null;
    }

    private static CalendarSyncMappingRecord ReadMapping(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.IsDBNull(8) ? null : ParseTimestamp(reader.GetString(8)),
            reader.GetInt32(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)),
            reader.IsDBNull(12) ? null : ParseTimestamp(reader.GetString(12)),
            ParseTimestamp(reader.GetString(13)),
            ParseTimestamp(reader.GetString(14)));

    private static CalendarSyncConflictRecord ValidateConflict(CalendarSyncConflictRecord record)
    {
        var conflictId = CalendarValidation.RequireId(record.ConflictId, "conflictId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var eventId = CalendarValidation.RequireId(record.EventId, "eventId");
        var fields = RequireJsonStringArray(record.FieldsJson, "fieldsJson", 32, 64);
        if (record.LocalVersion < 1)
        {
            throw Invalid("localVersion must be at least 1.");
        }

        var localHash = RequireOpaqueValue(record.LocalHash, "localHash", 256);
        var etag = OptionalOpaqueValue(record.ExternalEtag, "externalEtag", 1024);
        var externalHash = OptionalOpaqueValue(record.ExternalHash, "externalHash", 256);
        if (!Enum.IsDefined(record.State))
        {
            throw Invalid("conflict state is not supported.");
        }

        if (record.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        DateTimeOffset? resolvedAt = record.ResolvedAt?.ToUniversalTime();
        if (record.State == CalendarSyncConflictState.Open && resolvedAt is not null)
        {
            throw Invalid("An open conflict must not set resolvedAt.");
        }

        if (record.State != CalendarSyncConflictState.Open && resolvedAt is null)
        {
            throw Invalid("A resolved conflict requires resolvedAt.");
        }

        return new CalendarSyncConflictRecord(
            conflictId,
            organizationId,
            connectionId,
            bindingId,
            eventId,
            fields,
            record.LocalVersion,
            localHash,
            etag,
            externalHash,
            record.State,
            record.Version,
            createdAt,
            updatedAt,
            resolvedAt);
    }

    private static void AddConflictParameters(
        SqliteCommand command,
        CalendarSyncConflictRecord record)
    {
        Add(command, "$id", record.ConflictId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$connection", record.ConnectionId);
        Add(command, "$binding", record.BindingId);
        Add(command, "$event", record.EventId);
        Add(command, "$fields", record.FieldsJson);
        Add(command, "$local_version", record.LocalVersion);
        Add(command, "$local_hash", record.LocalHash);
        Add(command, "$etag", record.ExternalEtag);
        Add(command, "$external_hash", record.ExternalHash);
        Add(command, "$state", Token(record.State));
        Add(command, "$version", record.Version);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        Add(command, "$resolved", record.ResolvedAt is null
            ? null
            : Timestamp(record.ResolvedAt.Value));
    }

    private static CalendarSyncConflictRecord? ReadConflict(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string conflictId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ConflictColumns}
            FROM platform_sync_conflicts
            WHERE organization_id = $organization AND conflict_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", conflictId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadConflict(reader) : null;
    }

    private static CalendarSyncConflictRecord ReadConflict(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetInt32(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            ParseToken<CalendarSyncConflictState>(reader.GetString(10), "state"),
            reader.GetInt32(11),
            ParseTimestamp(reader.GetString(12)),
            ParseTimestamp(reader.GetString(13)),
            reader.IsDBNull(14) ? null : ParseTimestamp(reader.GetString(14)));

    private static CalendarSyncOutboxRecord ValidateOutbox(CalendarSyncOutboxRecord record)
    {
        var outboxId = CalendarValidation.RequireId(record.OutboxId, "outboxId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var bindingId = CalendarValidation.RequireId(record.BindingId, "bindingId");
        var eventId = CalendarValidation.RequireId(record.EventId, "eventId");
        if (record.EventVersion < 1)
        {
            throw Invalid("eventVersion must be at least 1.");
        }

        if (!Enum.IsDefined(record.Operation))
        {
            throw Invalid("operation must be upsert or delete.");
        }

        var idempotencyKey = RequireIdempotencyKey(record.IdempotencyKey);
        if (!Enum.IsDefined(record.Status))
        {
            throw Invalid("outbox status is not supported.");
        }

        if (record.Attempts < 0)
        {
            throw Invalid("attempts must not be negative.");
        }

        string? leaseOwner = null;
        DateTimeOffset? leaseExpires = null;
        if (record.Status == CalendarSyncOutboxStatus.Dispatching)
        {
            if (string.IsNullOrWhiteSpace(record.LeaseOwner) || record.LeaseExpiresAt is null)
            {
                throw Invalid("A dispatching outbox item requires leaseOwner and leaseExpiresAt.");
            }

            leaseOwner = CalendarValidation.RequireId(record.LeaseOwner, "leaseOwner");
            leaseExpires = record.LeaseExpiresAt.Value.ToUniversalTime();
        }
        else if (record.LeaseOwner is not null || record.LeaseExpiresAt is not null)
        {
            throw Invalid("Only a dispatching outbox item may carry a lease.");
        }

        var nextAttempt = record.NextAttemptAt.ToUniversalTime();
        var lastError = OptionalErrorCode(record.LastErrorCode);
        var externalEventId = OptionalExternalId(record.ExternalEventId, "externalEventId");
        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        DateTimeOffset? completedAt = record.CompletedAt?.ToUniversalTime();
        if (record.Status is CalendarSyncOutboxStatus.Succeeded or CalendarSyncOutboxStatus.Failed)
        {
            if (completedAt is null)
            {
                throw Invalid("A terminal outbox item requires completedAt.");
            }
        }
        else if (completedAt is not null)
        {
            throw Invalid("completedAt is only allowed for succeeded or failed items.");
        }

        return new CalendarSyncOutboxRecord(
            outboxId,
            organizationId,
            connectionId,
            bindingId,
            eventId,
            record.EventVersion,
            record.Operation,
            idempotencyKey,
            record.Status,
            record.Attempts,
            leaseOwner,
            leaseExpires,
            nextAttempt,
            lastError,
            externalEventId,
            createdAt,
            updatedAt,
            completedAt);
    }

    private static void AddOutboxParameters(
        SqliteCommand command,
        CalendarSyncOutboxRecord record)
    {
        Add(command, "$id", record.OutboxId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$connection", record.ConnectionId);
        Add(command, "$binding", record.BindingId);
        Add(command, "$event", record.EventId);
        Add(command, "$event_version", record.EventVersion);
        Add(command, "$operation", Token(record.Operation));
        Add(command, "$key", record.IdempotencyKey);
        Add(command, "$status", Token(record.Status));
        Add(command, "$attempts", record.Attempts);
        Add(command, "$lease_owner", record.LeaseOwner);
        Add(command, "$lease_expires", record.LeaseExpiresAt is null
            ? null
            : Timestamp(record.LeaseExpiresAt.Value));
        Add(command, "$next_attempt", Timestamp(record.NextAttemptAt));
        Add(command, "$last_error", record.LastErrorCode);
        Add(command, "$external_event", record.ExternalEventId);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        Add(command, "$completed", record.CompletedAt is null
            ? null
            : Timestamp(record.CompletedAt.Value));
    }

    private static CalendarSyncOutboxRecord? ReadOutbox(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string outboxId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {OutboxColumns}
            FROM platform_sync_outbox
            WHERE organization_id = $organization AND outbox_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", outboxId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadOutbox(reader) : null;
    }

    private static CalendarSyncOutboxRecord ReadOutbox(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetInt32(5),
            ParseToken<CalendarSyncOutboxOperation>(reader.GetString(6), "operation"),
            reader.GetString(7),
            ParseToken<CalendarSyncOutboxStatus>(reader.GetString(8), "status"),
            reader.GetInt32(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)),
            ParseTimestamp(reader.GetString(12)),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            reader.IsDBNull(14) ? null : reader.GetString(14),
            ParseTimestamp(reader.GetString(15)),
            ParseTimestamp(reader.GetString(16)),
            reader.IsDBNull(17) ? null : ParseTimestamp(reader.GetString(17)));
}
