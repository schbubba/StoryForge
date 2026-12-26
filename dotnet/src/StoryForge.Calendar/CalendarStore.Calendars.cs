using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    private const string CalendarColumns =
        """
        calendar_id, organization_id, scope, owner_user_id, project_id,
        name, description, time_zone, status, version, created_at, updated_at
        """;

    public CalendarRecord CreateCalendar(CalendarRecord calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        var normalized = CalendarValidation.ValidateCalendar(calendar);
        if (normalized.Version != 1)
        {
            throw Invalid("A new calendar must start at version 1.");
        }

        RequireDirectoryCalendar(normalized);
        lock (_gate)
        {
            using var connection = Open();
            try
            {
                using var insert = connection.CreateCommand();
                insert.CommandText = """
                    INSERT INTO platform_calendars (
                        calendar_id, organization_id, scope, owner_user_id, project_id,
                        name, description, time_zone, status, version, created_at, updated_at)
                    VALUES (
                        $id, $organization, $scope, $owner, $project,
                        $name, $description, $time_zone, $status, $version, $created, $updated);
                    """;
                Add(insert, "$id", normalized.CalendarId);
                Add(insert, "$organization", normalized.OrganizationId);
                Add(insert, "$scope", ScopeToken(normalized.Scope));
                Add(insert, "$owner", normalized.OwnerUserId);
                Add(insert, "$project", normalized.ProjectId);
                Add(insert, "$name", normalized.Name);
                Add(insert, "$description", normalized.Description);
                Add(insert, "$time_zone", normalized.TimeZone);
                Add(insert, "$status", Token(normalized.Status));
                Add(insert, "$version", normalized.Version);
                Add(insert, "$created", Timestamp(normalized.CreatedAt));
                Add(insert, "$updated", Timestamp(normalized.UpdatedAt));
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "A calendar with this id already exists.",
                    "calendar.calendar.id-conflict");
            }

            return normalized;
        }
    }

    public CalendarRecord? GetCalendar(string organizationId, string calendarId)
    {
        organizationId = RequireOrganization(organizationId);
        calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadCalendar(connection, null, organizationId, calendarId);
        }
    }

    public IReadOnlyList<CalendarRecord> ListCalendars(
        string organizationId,
        CalendarScope? scope = null,
        CalendarStatus? status = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {CalendarColumns}
                FROM platform_calendars
                WHERE organization_id = $organization
                  AND ($scope IS NULL OR scope = $scope)
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at, calendar_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$scope", scope is null ? null : ScopeToken(scope.Value));
            Add(command, "$status", status is null ? null : Token(status.Value));
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarRecord>();
            while (reader.Read())
            {
                rows.Add(ReadCalendar(reader));
            }

            return rows;
        }
    }

    public CalendarRecord UpdateCalendar(CalendarRecord calendar)
    {
        ArgumentNullException.ThrowIfNull(calendar);
        var normalized = CalendarValidation.ValidateCalendar(calendar);
        RequireDirectoryCalendar(normalized);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadCalendar(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.CalendarId)
                ?? throw new CalendarNotFoundException("Calendar was not found.");
            if (current.Status == CalendarStatus.Archived)
            {
                throw Invalid("An archived calendar cannot be changed.");
            }

            if (normalized.Version != current.Version + 1)
            {
                throw new CalendarConflictException(
                    "The calendar version does not match the current version.",
                    "calendar.calendar.version-conflict");
            }

            if (normalized.Scope != current.Scope
                || !string.Equals(normalized.OwnerUserId, current.OwnerUserId, StringComparison.Ordinal)
                || !string.Equals(normalized.ProjectId, current.ProjectId, StringComparison.Ordinal))
            {
                throw Invalid("calendar scope, ownerUserId and projectId cannot change.");
            }

            if (normalized.Status != current.Status)
            {
                throw Invalid("Use archive or unarchive to change calendar status.");
            }

            if (normalized.CreatedAt != current.CreatedAt)
            {
                throw Invalid("createdAt cannot change.");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_calendars
                    SET scope = $scope,
                        owner_user_id = $owner,
                        project_id = $project,
                        name = $name,
                        description = $description,
                        time_zone = $time_zone,
                        status = $status,
                        version = $version,
                        updated_at = $updated
                    WHERE calendar_id = $id
                      AND organization_id = $organization
                      AND version = $expected;
                    """;
                Add(update, "$scope", ScopeToken(normalized.Scope));
                Add(update, "$owner", normalized.OwnerUserId);
                Add(update, "$project", normalized.ProjectId);
                Add(update, "$name", normalized.Name);
                Add(update, "$description", normalized.Description);
                Add(update, "$time_zone", normalized.TimeZone);
                Add(update, "$status", Token(normalized.Status));
                Add(update, "$version", normalized.Version);
                Add(update, "$updated", Timestamp(normalized.UpdatedAt));
                Add(update, "$id", normalized.CalendarId);
                Add(update, "$organization", normalized.OrganizationId);
                Add(update, "$expected", current.Version);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The calendar changed since it was read.",
                        "calendar.calendar.version-conflict");
                }
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarRecord ArchiveCalendar(
        string organizationId,
        string calendarId,
        int expectedVersion,
        DateTimeOffset at,
        Action? beforeCommit = null)
    {
        organizationId = RequireOrganization(organizationId);
        calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadCalendar(connection, transaction, organizationId, calendarId)
                ?? throw new CalendarNotFoundException("Calendar was not found.");
            if (current.Version != expectedVersion)
            {
                throw new CalendarConflictException(
                    "The calendar version does not match the current version.",
                    "calendar.calendar.version-conflict");
            }

            if (current.Status == CalendarStatus.Archived)
            {
                transaction.Commit();
                return current;
            }

            var updatedAt = at.ToUniversalTime();
            var updated = CalendarValidation.ValidateCalendar(current with
            {
                Status = CalendarStatus.Archived,
                Version = current.Version + 1,
                UpdatedAt = updatedAt,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_calendars
                    SET status = 'archived', version = $version, updated_at = $updated
                    WHERE calendar_id = $id
                      AND organization_id = $organization
                      AND version = $expected;
                    """;
                Add(update, "$version", updated.Version);
                Add(update, "$updated", Timestamp(updatedAt));
                Add(update, "$id", calendarId);
                Add(update, "$organization", organizationId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The calendar changed since it was read.",
                        "calendar.calendar.version-conflict");
                }
            }

            RevokeActiveFeeds(connection, transaction, organizationId, calendarId, updatedAt);
            beforeCommit?.Invoke();
            transaction.Commit();
            return updated;
        }
    }

    public CalendarRecord UnarchiveCalendar(
        string organizationId,
        string calendarId,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = RequireOrganization(organizationId);
        calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadCalendar(connection, transaction, organizationId, calendarId)
                ?? throw new CalendarNotFoundException("Calendar was not found.");
            if (current.Version != expectedVersion)
            {
                throw new CalendarConflictException(
                    "The calendar version does not match the current version.",
                    "calendar.calendar.version-conflict");
            }

            if (current.Status == CalendarStatus.Active)
            {
                transaction.Commit();
                return current;
            }

            var updatedAt = at.ToUniversalTime();
            var updated = CalendarValidation.ValidateCalendar(current with
            {
                Status = CalendarStatus.Active,
                Version = current.Version + 1,
                UpdatedAt = updatedAt,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_calendars
                    SET status = 'active', version = $version, updated_at = $updated
                    WHERE calendar_id = $id
                      AND organization_id = $organization
                      AND version = $expected;
                    """;
                Add(update, "$version", updated.Version);
                Add(update, "$updated", Timestamp(updatedAt));
                Add(update, "$id", calendarId);
                Add(update, "$organization", organizationId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The calendar changed since it was read.",
                        "calendar.calendar.version-conflict");
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    /// <summary>
    /// Permanently deletes a calendar. Its active feeds become revoked rows for
    /// the normal retention window; the calendar's events and bindings are
    /// removed.
    /// </summary>
    public bool DeleteCalendar(
        string organizationId,
        string calendarId,
        DateTimeOffset at,
        Action? beforeCommit = null)
    {
        organizationId = RequireOrganization(organizationId);
        calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        var updatedAt = at.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadCalendar(connection, transaction, organizationId, calendarId);
            if (current is null)
            {
                return false;
            }

            RevokeActiveFeeds(connection, transaction, organizationId, calendarId, updatedAt);
            ExecuteForCalendar(
                connection,
                transaction,
                organizationId,
                calendarId,
                "DELETE FROM platform_sync_outbox WHERE organization_id = $organization AND binding_id IN (SELECT binding_id FROM platform_sync_bindings WHERE organization_id = $organization AND calendar_id = $calendar);");
            ExecuteForCalendar(
                connection,
                transaction,
                organizationId,
                calendarId,
                "DELETE FROM platform_sync_conflicts WHERE organization_id = $organization AND state = 'open' AND binding_id IN (SELECT binding_id FROM platform_sync_bindings WHERE organization_id = $organization AND calendar_id = $calendar);");
            ExecuteForCalendar(
                connection,
                transaction,
                organizationId,
                calendarId,
                "DELETE FROM platform_sync_mappings WHERE organization_id = $organization AND local_tombstone_at IS NULL AND external_tombstone_at IS NULL AND binding_id IN (SELECT binding_id FROM platform_sync_bindings WHERE organization_id = $organization AND calendar_id = $calendar);");
            ExecuteForCalendar(
                connection,
                transaction,
                organizationId,
                calendarId,
                "DELETE FROM platform_event_reminders WHERE organization_id = $organization AND event_id IN (SELECT event_id FROM platform_events WHERE organization_id = $organization AND calendar_id = $calendar);");
            ExecuteForCalendar(
                connection,
                transaction,
                organizationId,
                calendarId,
                "DELETE FROM platform_event_participants WHERE organization_id = $organization AND event_id IN (SELECT event_id FROM platform_events WHERE organization_id = $organization AND calendar_id = $calendar);");
            ExecuteForCalendar(
                connection,
                transaction,
                organizationId,
                calendarId,
                "DELETE FROM platform_event_occurrences WHERE organization_id = $organization AND event_id IN (SELECT event_id FROM platform_events WHERE organization_id = $organization AND calendar_id = $calendar);");
            ExecuteForCalendar(
                connection,
                transaction,
                organizationId,
                calendarId,
                "DELETE FROM platform_events WHERE organization_id = $organization AND calendar_id = $calendar;");
            ExecuteForCalendar(
                connection,
                transaction,
                organizationId,
                calendarId,
                "DELETE FROM platform_sync_bindings WHERE organization_id = $organization AND calendar_id = $calendar;");
            ExecuteForCalendar(
                connection,
                transaction,
                organizationId,
                calendarId,
                "DELETE FROM platform_calendars WHERE organization_id = $organization AND calendar_id = $calendar;");
            beforeCommit?.Invoke();
            transaction.Commit();
            return true;
        }
    }

    private void RevokeActiveFeeds(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string calendarId,
        DateTimeOffset at)
    {
        using var revoke = connection.CreateCommand();
        revoke.Transaction = transaction;
        revoke.CommandText = """
            UPDATE platform_feeds
            SET status = 'revoked', revoked_at = $now, updated_at = $now,
                version = version + 1
            WHERE organization_id = $organization
              AND calendar_id = $calendar
              AND status = 'active';
            """;
        Add(revoke, "$now", Timestamp(at));
        Add(revoke, "$organization", organizationId);
        Add(revoke, "$calendar", calendarId);
        revoke.ExecuteNonQuery();
    }

    private static void ExecuteForCalendar(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string calendarId,
        string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        Add(command, "$organization", organizationId);
        Add(command, "$calendar", calendarId);
        command.ExecuteNonQuery();
    }

    private static CalendarRecord? ReadCalendar(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string calendarId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {CalendarColumns}
            FROM platform_calendars
            WHERE organization_id = $organization AND calendar_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", calendarId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadCalendar(reader) : null;
    }

    private static CalendarRecord ReadCalendar(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            ParseToken<CalendarScope>(reader.GetString(2), "scope"),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetString(7),
            ParseToken<CalendarStatus>(reader.GetString(8), "status"),
            reader.GetInt32(9),
            ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)));
}
