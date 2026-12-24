using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    /// <summary>Reads whether any resource in an organization references a calendar.</summary>
    private static bool ResourceReferencesCalendar(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string calendarId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM resources
            WHERE organization_id = $organization AND calendar_id = $calendar
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$calendar", calendarId);
        return command.ExecuteScalar() is not null;
    }

    public IReadOnlyList<ResourceRecord> ListResources(
        string organizationId,
        string? status = null)
    {
        RequireOrganization(organizationId);
        var cleanStatus = string.IsNullOrWhiteSpace(status)
            ? null
            : RequireResourceStatus(status);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ResourceColumns}
                FROM resources AS r
                JOIN resource_types AS rt
                  ON rt.organization_id = r.organization_id
                 AND rt.resource_type_id = r.resource_type_id
                WHERE r.organization_id = $organization
                  AND ($status IS NULL OR r.status = $status)
                ORDER BY r.name COLLATE NOCASE, r.resource_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", cleanStatus);
            using var reader = command.ExecuteReader();
            var rows = new List<ResourceRecord>();
            while (reader.Read())
            {
                rows.Add(ReadResource(reader));
            }

            return rows;
        }
    }

    public ResourceRecord? GetResource(string organizationId, string resourceId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        lock (_gate)
        {
            using var connection = Open();
            return LoadResourceRow(connection, null, organizationId, resourceId);
        }
    }

    public ResourceChangeResult CreateResource(
        string organizationId,
        ResourceWriteInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        if (string.IsNullOrWhiteSpace(input.ResourceTypeId))
        {
            throw new OperationsValidationException("resourceTypeId is required.");
        }

        var name = RequireResourceName(input.Name);
        var status = input.Status is null || string.IsNullOrWhiteSpace(input.Status)
            ? OperationsResourceStatuses.Active
            : RequireResourceStatus(input.Status);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var type = LoadResourceTypeRow(
                connection, transaction, organizationId, input.ResourceTypeId!.Trim());
            if (type is null)
            {
                throw new OperationsNotFoundException("resource_type", input.ResourceTypeId);
            }

            var timeZone = input.TimeZone is null || string.IsNullOrWhiteSpace(input.TimeZone)
                ? (ReadOrganizationTimeZone(connection, transaction, organizationId)?.TimeZone
                    ?? OperationsTimeZones.Default)
                : OperationsTimeZones.RequireIana(input.TimeZone);
            var calendarId = NormalizeOptionalId(input.CalendarId, "calendarId");
            if (calendarId is not null
                && LoadCalendarRow(connection, transaction, organizationId, calendarId) is null)
            {
                throw new OperationsNotFoundException("calendar", calendarId);
            }

            var (referenceType, referenceId) = NormalizeReference(
                input.ReferenceType, input.ReferenceId);
            var capacity = input.Capacity ?? type.DefaultCapacity;
            ValidateCapacity(capacity, type);
            var exceptions = NormalizeResourceExceptions(input.Exceptions);
            var weekly = OperationsCalendarValidation.NormalizeWeeklyWindows(input.WeeklyWindows);
            var setup = input.SetupBufferSeconds ?? type.DefaultSetupBufferSeconds;
            var teardown = input.TeardownBufferSeconds ?? type.DefaultTeardownBufferSeconds;
            var minGap = input.MinGapSeconds ?? type.DefaultMinGapSeconds;
            RequireBufferSeconds(setup, "setupBufferSeconds");
            RequireBufferSeconds(teardown, "teardownBufferSeconds");
            RequireMinGapSeconds(minGap, "minGapSeconds");
            var record = new ResourceRecord(
                OperationsIds.NewResource(),
                organizationId,
                type.ResourceTypeId,
                type.Key,
                name,
                NormalizeOptionalText(input.Description, "description", 1000),
                status,
                type.CapacityShape,
                timeZone,
                calendarId,
                referenceType,
                referenceId,
                capacity,
                NormalizeOptionalText(input.Location, "location", 120),
                weekly,
                exceptions,
                setup,
                teardown,
                minGap,
                type.AllowSameOperationOverlap,
                1,
                now.ToUniversalTime(),
                now.ToUniversalTime());
            InsertResourceRow(connection, transaction, record);
            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "resource",
                record.ResourceId,
                "resource.changed",
                actor,
                "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceId"] = record.ResourceId,
                    ["resourceTypeId"] = record.ResourceTypeId,
                    ["changeType"] = "created",
                    ["capacityShape"] = record.CapacityShape,
                    ["changedFields"] = new[] { "name", "resourceTypeId", "capacity" },
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new ResourceChangeResult(null, record, ["created"], true);
        }
    }

    public ResourceChangeResult? UpdateResource(
        string organizationId,
        string resourceId,
        ResourceWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = LoadResourceRow(connection, transaction, organizationId, resourceId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (input.ResourceTypeId is not null
                && !string.Equals(
                    input.ResourceTypeId.Trim(), current.ResourceTypeId, StringComparison.Ordinal))
            {
                throw new OperationsValidationException("resourceTypeId cannot be changed.");
            }

            var type = LoadResourceTypeRow(
                connection, transaction, organizationId, current.ResourceTypeId);
            if (type is null)
            {
                throw new OperationsNotFoundException("resource_type", current.ResourceTypeId);
            }

            var changed = new List<string>();
            var name = current.Name;
            if (input.Name is not null)
            {
                name = RequireResourceName(input.Name);
                if (!string.Equals(name, current.Name, StringComparison.Ordinal))
                {
                    changed.Add("name");
                }
            }

            var description = current.Description;
            if (input.DescriptionSpecified || input.Description is not null)
            {
                description = NormalizeOptionalText(input.Description, "description", 1000);
                if (!string.Equals(description, current.Description, StringComparison.Ordinal))
                {
                    changed.Add("description");
                }
            }

            var status = current.Status;
            if (input.Status is not null && !string.IsNullOrWhiteSpace(input.Status))
            {
                status = RequireResourceStatus(input.Status);
                if (!string.Equals(status, current.Status, StringComparison.Ordinal))
                {
                    changed.Add("status");
                }
            }

            var timeZone = current.TimeZone;
            if (input.TimeZone is not null)
            {
                timeZone = OperationsTimeZones.RequireIana(input.TimeZone);
                if (!string.Equals(timeZone, current.TimeZone, StringComparison.Ordinal))
                {
                    changed.Add("timeZone");
                }
            }

            var calendarId = current.CalendarId;
            if (input.CalendarIdSpecified || input.CalendarId is not null)
            {
                calendarId = NormalizeOptionalId(input.CalendarId, "calendarId");
                if (calendarId is not null
                    && LoadCalendarRow(connection, transaction, organizationId, calendarId) is null)
                {
                    throw new OperationsNotFoundException("calendar", calendarId);
                }

                if (!string.Equals(calendarId, current.CalendarId, StringComparison.Ordinal))
                {
                    changed.Add("calendarId");
                }
            }

            var referenceType = current.ReferenceType;
            var referenceId = current.ReferenceId;
            if (input.ReferenceSpecified
                || input.ReferenceType is not null
                || input.ReferenceId is not null)
            {
                (referenceType, referenceId) = NormalizeReference(
                    input.ReferenceType, input.ReferenceId);
                if (!string.Equals(referenceType, current.ReferenceType, StringComparison.Ordinal))
                {
                    changed.Add("referenceType");
                }

                if (!string.Equals(referenceId, current.ReferenceId, StringComparison.Ordinal))
                {
                    changed.Add("referenceId");
                }
            }

            var capacity = input.Capacity ?? current.Capacity;
            ValidateCapacity(capacity, type);
            if (capacity != current.Capacity)
            {
                changed.Add("capacity");
            }

            var location = current.Location;
            if (input.LocationSpecified || input.Location is not null)
            {
                location = NormalizeOptionalText(input.Location, "location", 120);
                if (!string.Equals(location, current.Location, StringComparison.Ordinal))
                {
                    changed.Add("location");
                }
            }

            var weekly = input.WeeklyWindows is null
                ? current.WeeklyWindows
                : OperationsCalendarValidation.NormalizeWeeklyWindows(input.WeeklyWindows);
            if (!JsonEquals(weekly, current.WeeklyWindows))
            {
                changed.Add("weeklyWindows");
            }

            var exceptions = input.Exceptions is null
                ? current.Exceptions
                : NormalizeResourceExceptions(input.Exceptions);
            if (!JsonEquals(exceptions, current.Exceptions))
            {
                changed.Add("exceptions");
            }

            var setup = input.SetupBufferSeconds ?? current.SetupBufferSeconds;
            var teardown = input.TeardownBufferSeconds ?? current.TeardownBufferSeconds;
            var minGap = input.MinGapSeconds ?? current.MinGapSeconds;
            RequireBufferSeconds(setup, "setupBufferSeconds");
            RequireBufferSeconds(teardown, "teardownBufferSeconds");
            RequireMinGapSeconds(minGap, "minGapSeconds");
            if (setup != current.SetupBufferSeconds)
            {
                changed.Add("setupBufferSeconds");
            }

            if (teardown != current.TeardownBufferSeconds)
            {
                changed.Add("teardownBufferSeconds");
            }

            if (minGap != current.MinGapSeconds)
            {
                changed.Add("minGapSeconds");
            }

            if (changed.Count == 0)
            {
                transaction.Commit();
                return new ResourceChangeResult(current, current, [], false);
            }

            var updated = current with
            {
                Name = name,
                Description = description,
                Status = status,
                TimeZone = timeZone,
                CalendarId = calendarId,
                ReferenceType = referenceType,
                ReferenceId = referenceId,
                Capacity = capacity,
                Location = location,
                WeeklyWindows = weekly,
                Exceptions = exceptions,
                SetupBufferSeconds = setup,
                TeardownBufferSeconds = teardown,
                MinGapSeconds = minGap,
                Version = current.Version + 1,
                UpdatedAt = now.ToUniversalTime(),
            };
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE resources
                    SET name = $name, description = $description, status = $status,
                        time_zone = $zone, calendar_id = $calendar,
                        reference_type = $referenceType, reference_id = $referenceId,
                        capacity = $capacity, location = $location,
                        weekly_windows_json = $weekly, exceptions_json = $exceptions,
                        setup_buffer_seconds = $setup,
                        teardown_buffer_seconds = $teardown,
                        min_gap_seconds = $gap,
                        version = $version, updated_at = $updated
                    WHERE organization_id = $organization AND resource_id = $resource;
                    """;
                Add(command, "$name", updated.Name);
                Add(command, "$description", updated.Description);
                Add(command, "$status", updated.Status);
                Add(command, "$zone", updated.TimeZone);
                Add(command, "$calendar", updated.CalendarId);
                Add(command, "$referenceType", updated.ReferenceType);
                Add(command, "$referenceId", updated.ReferenceId);
                Add(command, "$capacity", updated.Capacity);
                Add(command, "$location", updated.Location);
                Add(command, "$weekly", JsonSerializer.Serialize(
                    updated.WeeklyWindows, OperationsJson.Options));
                Add(command, "$exceptions", JsonSerializer.Serialize(
                    updated.Exceptions, OperationsJson.Options));
                Add(command, "$setup", updated.SetupBufferSeconds);
                Add(command, "$teardown", updated.TeardownBufferSeconds);
                Add(command, "$gap", updated.MinGapSeconds);
                Add(command, "$version", updated.Version);
                Add(command, "$updated", Timestamp(updated.UpdatedAt));
                Add(command, "$organization", organizationId);
                Add(command, "$resource", resourceId);
                command.ExecuteNonQuery();
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "resource",
                resourceId,
                "resource.changed",
                new OperationsActor("system", null),
                "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceId"] = resourceId,
                    ["resourceTypeId"] = updated.ResourceTypeId,
                    ["changeType"] = "updated",
                    ["capacityShape"] = updated.CapacityShape,
                    ["changedFields"] = changed,
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new ResourceChangeResult(current, updated, changed, true);
        }
    }

    public ResourceChangeResult? DeleteResource(
        string organizationId,
        string resourceId,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = LoadResourceRow(connection, transaction, organizationId, resourceId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            using (var inUse = connection.CreateCommand())
            {
                inUse.Transaction = transaction;
                inUse.CommandText = """
                    SELECT 1 FROM reservations
                    WHERE organization_id = $organization AND resource_id = $resource
                    LIMIT 1;
                    """;
                Add(inUse, "$organization", organizationId);
                Add(inUse, "$resource", resourceId);
                if (inUse.ExecuteScalar() is not null)
                {
                    throw new OperationsConflictException(
                        "The resource has reservations and cannot be deleted. Disable it instead.");
                }
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM resources
                    WHERE organization_id = $organization AND resource_id = $resource;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$resource", resourceId);
                command.ExecuteNonQuery();
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "resource",
                resourceId,
                "resource.changed",
                new OperationsActor("system", null),
                "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceId"] = resourceId,
                    ["resourceTypeId"] = current.ResourceTypeId,
                    ["changeType"] = "deleted",
                    ["capacityShape"] = current.CapacityShape,
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new ResourceChangeResult(current, null, ["deleted"], true);
        }
    }

    public void RemoveResourceForRollback(string organizationId, string resourceId)
    {
        RequireOrganization(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            RemoveResourceRow(connection, transaction, organizationId, resourceId);
            transaction.Commit();
        }
    }

    public void RestoreResource(string organizationId, ResourceRecord previous)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            RemoveResourceRow(connection, transaction, organizationId, previous.ResourceId);
            InsertResourceRow(connection, transaction, previous with
            {
                OrganizationId = organizationId,
            });
            transaction.Commit();
        }
    }

    private static void RequireBufferSeconds(int value, string name)
    {
        if (value < 0 || value > 86400)
        {
            throw new OperationsValidationException(
                $"{name} must be between 0 and 86400 seconds.");
        }
    }

    private static void RequireMinGapSeconds(int value, string name)
    {
        if (value < 0 || value > 604800)
        {
            throw new OperationsValidationException(
                $"{name} must be between 0 and 604800 seconds.");
        }
    }

    private static string? NormalizeOptionalId(string? value, string name)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        RequireIdentifier(text, name);
        return text;
    }

    private static (string? Type, string? Id) NormalizeReference(
        string? referenceType,
        string? referenceId)
    {
        var type = referenceType?.Trim();
        var id = referenceId?.Trim();
        if (string.IsNullOrEmpty(type))
        {
            type = null;
        }

        if (string.IsNullOrEmpty(id))
        {
            id = null;
        }

        if (type is null && id is null)
        {
            return (null, null);
        }

        if (type is null || id is null)
        {
            throw new OperationsValidationException(
                "referenceType and referenceId must be provided together.");
        }

        var normalizedType = type.ToLowerInvariant();
        if (!OperationsResourceReferenceTypes.IsValid(normalizedType))
        {
            throw new OperationsValidationException(
                "referenceType must be user, team, agent, equipment, room, vehicle, inventory or external.");
        }

        RequireIdentifier(id, "referenceId");
        return (normalizedType, id);
    }

    private static IReadOnlyList<ResourceExceptionRecord> NormalizeResourceExceptions(
        IReadOnlyList<ResourceExceptionInput>? inputs)
    {
        var source = inputs ?? [];
        if (source.Count > MaxResourceExceptions)
        {
            throw new OperationsValidationException(
                $"exceptions must contain at most {MaxResourceExceptions} entries.");
        }

        var normalized = new List<ResourceExceptionRecord>();
        foreach (var input in source)
        {
            if (input is null)
            {
                throw new OperationsValidationException("exceptions cannot contain null items.");
            }

            var start = input.StartsAt.ToUniversalTime();
            var end = input.EndsAt.ToUniversalTime();
            if (end <= start)
            {
                throw new OperationsValidationException(
                    "exception endsAt must be later than startsAt.");
            }

            if ((end - start).TotalDays > OperationsCalendarResolver.HorizonDays)
            {
                throw new OperationsValidationException("exception is too long.");
            }

            var reason = string.IsNullOrWhiteSpace(input.ReasonCode)
                ? OperationsResourceExceptionReasonCodes.Unavailable
                : input.ReasonCode.Trim().ToLowerInvariant();
            if (!OperationsResourceExceptionReasonCodes.IsValid(reason))
            {
                throw new OperationsValidationException(
                    "exception reasonCode must be vacation, maintenance, closure or unavailable.");
            }

            normalized.Add(new ResourceExceptionRecord(start, end, reason));
        }

        normalized.Sort((left, right) => left.StartsAt.CompareTo(right.StartsAt));
        for (var index = 1; index < normalized.Count; index++)
        {
            if (normalized[index].StartsAt < normalized[index - 1].EndsAt)
            {
                throw new OperationsValidationException("exceptions must not overlap.");
            }
        }

        return normalized.ToArray();
    }

    private static ResourceRecord ReadResource(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetString(8),
            reader.IsDBNull(9) ? null : reader.GetString(9),
            reader.IsDBNull(10) ? null : reader.GetString(10),
            reader.IsDBNull(11) ? null : reader.GetString(11),
            reader.GetInt32(12),
            reader.IsDBNull(13) ? null : reader.GetString(13),
            ReadJsonList<OperationsCalendarWeeklyWindow>(reader.GetString(14)),
            ReadJsonList<ResourceExceptionRecord>(reader.GetString(15)),
            reader.GetInt32(16),
            reader.GetInt32(17),
            reader.GetInt32(18),
            reader.GetInt32(19) == 1,
            reader.GetInt32(20),
            ParseTimestamp(reader.GetString(21)),
            ParseTimestamp(reader.GetString(22)));

    private static IReadOnlyList<T> ReadJsonList<T>(string json)
    {
        try
        {
            return JsonSerializer.Deserialize<List<T>>(json, OperationsJson.Options) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static ResourceRecord? LoadResourceRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string resourceId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ResourceColumns}
            FROM resources AS r
            JOIN resource_types AS rt
              ON rt.organization_id = r.organization_id
             AND rt.resource_type_id = r.resource_type_id
            WHERE r.organization_id = $organization AND r.resource_id = $resource;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$resource", resourceId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadResource(reader) : null;
    }

    private static void InsertResourceRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ResourceRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO resources (
                resource_id, organization_id, resource_type_id, name, description,
                status, time_zone, calendar_id, reference_type, reference_id,
                capacity, location, weekly_windows_json, exceptions_json,
                setup_buffer_seconds, teardown_buffer_seconds, min_gap_seconds,
                allow_same_operation_overlap, version, created_at, updated_at)
            VALUES (
                $id, $organization, $type, $name, $description,
                $status, $zone, $calendar, $referenceType, $referenceId,
                $capacity, $location, $weekly, $exceptions,
                $setup, $teardown, $gap,
                $same, $version, $created, $updated);
            """;
        Add(command, "$id", record.ResourceId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$type", record.ResourceTypeId);
        Add(command, "$name", record.Name);
        Add(command, "$description", record.Description);
        Add(command, "$status", record.Status);
        Add(command, "$zone", record.TimeZone);
        Add(command, "$calendar", record.CalendarId);
        Add(command, "$referenceType", record.ReferenceType);
        Add(command, "$referenceId", record.ReferenceId);
        Add(command, "$capacity", record.Capacity);
        Add(command, "$location", record.Location);
        Add(command, "$weekly", JsonSerializer.Serialize(
            record.WeeklyWindows, OperationsJson.Options));
        Add(command, "$exceptions", JsonSerializer.Serialize(
            record.Exceptions, OperationsJson.Options));
        Add(command, "$setup", record.SetupBufferSeconds);
        Add(command, "$teardown", record.TeardownBufferSeconds);
        Add(command, "$gap", record.MinGapSeconds);
        Add(command, "$same", record.AllowSameOperationOverlap ? 1 : 0);
        Add(command, "$version", record.Version);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        command.ExecuteNonQuery();
    }

    private static void RemoveResourceRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string resourceId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM resources
            WHERE organization_id = $organization AND resource_id = $resource;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$resource", resourceId);
        command.ExecuteNonQuery();
    }
}
