using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const string CalendarRowColumns = """
        calendar_id, organization_id, name, description, time_zone,
        weekly_windows_json, date_overrides_json, dated_exceptions_json,
        closures_json, version, created_at, updated_at
        """;

    public OrganizationTimeZoneRecord GetOrganizationTimeZone(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            return ReadOrganizationTimeZone(connection, null, organizationId)
                ?? new OrganizationTimeZoneRecord(
                    organizationId, OperationsTimeZones.Default, null, null);
        }
    }

    public OrganizationTimeZoneChangeResult SetOrganizationTimeZone(
        string organizationId,
        string? timeZone,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(actor);
        var cleanZone = OperationsTimeZones.RequireIana(timeZone);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var previous = ReadOrganizationTimeZone(connection, transaction, organizationId)
                ?? new OrganizationTimeZoneRecord(
                    organizationId, OperationsTimeZones.Default, null, null);
            if (string.Equals(previous.TimeZone, cleanZone, StringComparison.Ordinal))
            {
                transaction.Commit();
                return new OrganizationTimeZoneChangeResult(previous, previous, false);
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO organization_time_zones (
                        organization_id, time_zone, updated_at, updated_by_user_id)
                    VALUES ($organization, $zone, $updated, $actor)
                    ON CONFLICT(organization_id) DO UPDATE SET
                        time_zone = excluded.time_zone,
                        updated_at = excluded.updated_at,
                        updated_by_user_id = excluded.updated_by_user_id;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$zone", cleanZone);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$actor", actor.Id);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            var current = new OrganizationTimeZoneRecord(
                organizationId, cleanZone, now.ToUniversalTime(), actor.Id);
            return new OrganizationTimeZoneChangeResult(previous, current, true);
        }
    }

    public void RestoreOrganizationTimeZone(
        string organizationId,
        OrganizationTimeZoneRecord previous)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (previous.UpdatedAt is null)
            {
                using var delete = connection.CreateCommand();
                delete.Transaction = transaction;
                delete.CommandText = """
                    DELETE FROM organization_time_zones
                    WHERE organization_id = $organization;
                    """;
                Add(delete, "$organization", organizationId);
                delete.ExecuteNonQuery();
            }
            else
            {
                using var upsert = connection.CreateCommand();
                upsert.Transaction = transaction;
                upsert.CommandText = """
                    INSERT INTO organization_time_zones (
                        organization_id, time_zone, updated_at, updated_by_user_id)
                    VALUES ($organization, $zone, $updated, $actor)
                    ON CONFLICT(organization_id) DO UPDATE SET
                        time_zone = excluded.time_zone,
                        updated_at = excluded.updated_at,
                        updated_by_user_id = excluded.updated_by_user_id;
                    """;
                Add(upsert, "$organization", organizationId);
                Add(upsert, "$zone", previous.TimeZone);
                Add(upsert, "$updated", Timestamp(previous.UpdatedAt.Value));
                Add(upsert, "$actor", previous.UpdatedByUserId);
                upsert.ExecuteNonQuery();
            }

            transaction.Commit();
        }
    }

    public IReadOnlyList<OperationsCalendarRecord> ListCalendars(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {CalendarRowColumns}
                FROM calendars
                WHERE organization_id = $organization
                ORDER BY name COLLATE NOCASE, calendar_id;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<OperationsCalendarRecord>();
            while (reader.Read())
            {
                rows.Add(ReadCalendar(reader));
            }

            return rows;
        }
    }

    public OperationsCalendarRecord? GetCalendar(string organizationId, string calendarId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        lock (_gate)
        {
            using var connection = Open();
            return LoadCalendarRow(connection, null, organizationId, calendarId);
        }
    }

    public OperationsCalendarChangeResult CreateCalendar(
        string organizationId,
        OperationsCalendarWriteInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var name = OperationsCalendarValidation.RequireName(input.Name);
        var description = OperationsCalendarValidation.NormalizeDescription(input.Description);
        var timeZone = OperationsTimeZones.RequireIana(input.TimeZone);
        var weekly = OperationsCalendarValidation.NormalizeWeeklyWindows(input.WeeklyWindows);
        var overrides = OperationsCalendarValidation.NormalizeDateOverrides(input.DateOverrides);
        var exceptions = OperationsCalendarValidation.NormalizeDatedExceptions(input.DatedExceptions);
        var closures = OperationsCalendarValidation.NormalizeClosures(input.Closures);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var calendarId = OperationsIds.NewCalendar();
            var record = new OperationsCalendarRecord(
                calendarId,
                organizationId,
                name,
                description,
                timeZone,
                weekly,
                overrides,
                exceptions,
                closures,
                1,
                now.ToUniversalTime(),
                now.ToUniversalTime());
            InsertCalendarRow(connection, transaction, record);
            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "calendar",
                calendarId,
                "calendar.changed",
                actor,
                "calendar.changed",
                new Dictionary<string, object?>
                {
                    ["calendarId"] = calendarId,
                    ["changeType"] = "created",
                    ["timeZone"] = timeZone,
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new OperationsCalendarChangeResult(
                null, record, ["name", "timeZone", "weeklyWindows"], true);
        }
    }

    public OperationsCalendarChangeResult? UpdateCalendar(
        string organizationId,
        string calendarId,
        OperationsCalendarWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = LoadCalendarRow(connection, transaction, organizationId, calendarId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            var name = input.Name is null
                ? current.Name
                : OperationsCalendarValidation.RequireName(input.Name);
            var description = input.DescriptionSpecified
                ? OperationsCalendarValidation.NormalizeDescription(input.Description)
                : current.Description;
            var timeZone = input.TimeZone is null
                ? current.TimeZone
                : OperationsTimeZones.RequireIana(input.TimeZone);
            var weekly = input.WeeklyWindows is null
                ? current.WeeklyWindows
                : OperationsCalendarValidation.NormalizeWeeklyWindows(input.WeeklyWindows);
            var overrides = input.DateOverrides is null
                ? current.DateOverrides
                : OperationsCalendarValidation.NormalizeDateOverrides(input.DateOverrides);
            var exceptions = input.DatedExceptions is null
                ? current.DatedExceptions
                : OperationsCalendarValidation.NormalizeDatedExceptions(input.DatedExceptions);
            var closures = input.Closures is null
                ? current.Closures
                : OperationsCalendarValidation.NormalizeClosures(input.Closures);
            var changedFields = new List<string>();
            if (!string.Equals(current.Name, name, StringComparison.Ordinal))
            {
                changedFields.Add("name");
            }

            if (!string.Equals(current.Description, description, StringComparison.Ordinal))
            {
                changedFields.Add("description");
            }

            if (!string.Equals(current.TimeZone, timeZone, StringComparison.Ordinal))
            {
                changedFields.Add("timeZone");
            }

            if (!JsonEquals(current.WeeklyWindows, weekly))
            {
                changedFields.Add("weeklyWindows");
            }

            if (!JsonEquals(current.DateOverrides, overrides))
            {
                changedFields.Add("dateOverrides");
            }

            if (!JsonEquals(current.DatedExceptions, exceptions))
            {
                changedFields.Add("datedExceptions");
            }

            if (!JsonEquals(current.Closures, closures))
            {
                changedFields.Add("closures");
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new OperationsCalendarChangeResult(
                    current, current, [], false);
            }

            var updated = current with
            {
                Name = name,
                Description = description,
                TimeZone = timeZone,
                WeeklyWindows = weekly,
                DateOverrides = overrides,
                DatedExceptions = exceptions,
                Closures = closures,
                Version = current.Version + 1,
                UpdatedAt = now.ToUniversalTime(),
            };
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE calendars
                    SET name = $name, description = $description,
                        time_zone = $zone,
                        weekly_windows_json = $weekly,
                        date_overrides_json = $overrides,
                        dated_exceptions_json = $exceptions,
                        closures_json = $closures,
                        version = $version, updated_at = $updated
                    WHERE organization_id = $organization AND calendar_id = $calendar;
                    """;
                Add(command, "$name", updated.Name);
                Add(command, "$description", updated.Description);
                Add(command, "$zone", updated.TimeZone);
                Add(command, "$weekly", JsonSerializer.Serialize(
                    updated.WeeklyWindows, OperationsJson.Options));
                Add(command, "$overrides", JsonSerializer.Serialize(
                    updated.DateOverrides, OperationsJson.Options));
                Add(command, "$exceptions", JsonSerializer.Serialize(
                    updated.DatedExceptions, OperationsJson.Options));
                Add(command, "$closures", JsonSerializer.Serialize(
                    updated.Closures, OperationsJson.Options));
                Add(command, "$version", updated.Version);
                Add(command, "$updated", Timestamp(updated.UpdatedAt));
                Add(command, "$organization", organizationId);
                Add(command, "$calendar", calendarId);
                command.ExecuteNonQuery();
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "calendar",
                calendarId,
                "calendar.changed",
                actor,
                "calendar.changed",
                new Dictionary<string, object?>
                {
                    ["calendarId"] = calendarId,
                    ["changeType"] = "updated",
                    ["changedFields"] = changedFields,
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new OperationsCalendarChangeResult(
                current, updated, changedFields, true);
        }
    }

    public OperationsCalendarChangeResult? DeleteCalendar(
        string organizationId,
        string calendarId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = LoadCalendarRow(connection, transaction, organizationId, calendarId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (ResourceReferencesCalendar(connection, transaction, organizationId, calendarId))
            {
                throw new OperationsConflictException(
                    "The calendar is in use by a resource and cannot be deleted.");
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM calendars
                    WHERE organization_id = $organization AND calendar_id = $calendar;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$calendar", calendarId);
                command.ExecuteNonQuery();
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "calendar",
                calendarId,
                "calendar.changed",
                actor,
                "calendar.changed",
                new Dictionary<string, object?>
                {
                    ["calendarId"] = calendarId,
                    ["changeType"] = "deleted",
                    ["timeZone"] = current.TimeZone,
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new OperationsCalendarChangeResult(
                current, null, ["deleted"], true);
        }
    }

    public void RestoreCalendar(
        string organizationId,
        OperationsCalendarRecord record)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(record);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            InsertCalendarRow(connection, transaction, record with
            {
                OrganizationId = organizationId,
            });
            transaction.Commit();
        }
    }

    internal static OperationsCalendarRecord? LoadCalendarRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string calendarId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {CalendarRowColumns}
            FROM calendars
            WHERE organization_id = $organization AND calendar_id = $calendar;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$calendar", calendarId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadCalendar(reader) : null;
    }

    private static OrganizationTimeZoneRecord? ReadOrganizationTimeZone(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, time_zone, updated_at, updated_by_user_id
            FROM organization_time_zones
            WHERE organization_id = $organization;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new OrganizationTimeZoneRecord(
                reader.GetString(0),
                reader.GetString(1),
                ParseTimestamp(reader.GetString(2)),
                reader.IsDBNull(3) ? null : reader.GetString(3))
            : null;
    }

    private static OperationsCalendarRecord ReadCalendar(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.IsDBNull(3) ? null : reader.GetString(3),
            reader.GetString(4),
            ReadCalendarJson<OperationsCalendarWeeklyWindow>(reader.GetString(5)),
            ReadCalendarJson<OperationsCalendarDateOverride>(reader.GetString(6)),
            ReadCalendarJson<OperationsCalendarDatedException>(reader.GetString(7)),
            ReadCalendarJson<OperationsCalendarClosure>(reader.GetString(8)),
            reader.GetInt32(9),
            ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)));

    private static IReadOnlyList<T> ReadCalendarJson<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<T[]>(json, OperationsJson.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    public void RemoveCalendarForRollback(string organizationId, string calendarId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(calendarId, "calendarId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM calendars
                WHERE organization_id = $organization AND calendar_id = $calendar;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$calendar", calendarId);
            command.ExecuteNonQuery();
        }
    }

    private static void InsertCalendarRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        OperationsCalendarRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO calendars (
                calendar_id, organization_id, name, description, time_zone,
                weekly_windows_json, date_overrides_json, dated_exceptions_json,
                closures_json, version, created_at, updated_at)
            VALUES (
                $calendar, $organization, $name, $description, $zone,
                $weekly, $overrides, $exceptions, $closures, $version,
                $created, $updated)
            ON CONFLICT(calendar_id) DO UPDATE SET
                organization_id = excluded.organization_id,
                name = excluded.name,
                description = excluded.description,
                time_zone = excluded.time_zone,
                weekly_windows_json = excluded.weekly_windows_json,
                date_overrides_json = excluded.date_overrides_json,
                dated_exceptions_json = excluded.dated_exceptions_json,
                closures_json = excluded.closures_json,
                version = excluded.version,
                created_at = excluded.created_at,
                updated_at = excluded.updated_at;
            """;
        Add(command, "$calendar", record.CalendarId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$name", record.Name);
        Add(command, "$description", record.Description);
        Add(command, "$zone", record.TimeZone);
        Add(command, "$weekly", JsonSerializer.Serialize(record.WeeklyWindows, OperationsJson.Options));
        Add(command, "$overrides", JsonSerializer.Serialize(record.DateOverrides, OperationsJson.Options));
        Add(command, "$exceptions", JsonSerializer.Serialize(record.DatedExceptions, OperationsJson.Options));
        Add(command, "$closures", JsonSerializer.Serialize(record.Closures, OperationsJson.Options));
        Add(command, "$version", record.Version);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        command.ExecuteNonQuery();
    }

    private static bool JsonEquals<T>(T left, T right) =>
        string.Equals(
            JsonSerializer.Serialize(left, OperationsJson.Options),
            JsonSerializer.Serialize(right, OperationsJson.Options),
            StringComparison.Ordinal);

    private static Dictionary<string, OperationsCalendarRecord> LoadAllCalendars(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {CalendarRowColumns}
            FROM calendars
            WHERE organization_id = $organization;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        var result = new Dictionary<string, OperationsCalendarRecord>(StringComparer.Ordinal);
        while (reader.Read())
        {
            var record = ReadCalendar(reader);
            result[record.CalendarId] = record;
        }

        return result;
    }
}
