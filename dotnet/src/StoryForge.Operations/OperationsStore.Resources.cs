using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const int MaxResourceExceptions = 200;
    private const int MaxReservationItems = 16;
    private const int MaxReservationDurationDays = 366;
    private const int MaxAvailabilityRangeDays = 93;
    private const int MaxReservationHoldMinutes = 10080;
    private const int MaxResourceTypeKeyLength = 64;

    private const string ResourceTypeColumns = """
        resource_type_id, organization_id, type_key, name, description,
        capacity_shape, max_capacity, default_capacity,
        allow_same_operation_overlap, default_setup_buffer_seconds,
        default_teardown_buffer_seconds, default_min_gap_seconds,
        version, created_at, updated_at
        """;

    private const string ResourceColumns = """
        r.resource_id, r.organization_id, r.resource_type_id, rt.type_key,
        r.name, r.description, r.status, rt.capacity_shape, r.time_zone,
        r.calendar_id, r.reference_type, r.reference_id, r.capacity, r.location,
        r.weekly_windows_json, r.exceptions_json, r.setup_buffer_seconds,
        r.teardown_buffer_seconds, r.min_gap_seconds,
        r.allow_same_operation_overlap, r.version, r.created_at, r.updated_at
        """;

    private const string ReservationSetColumns = """
        reservation_set_id, organization_id, status, version, operation_id,
        commitment_id, work_item_id, hold_expires_at, created_at, updated_at,
        cancelled_at, fulfilled_at, no_show_at
        """;

    private const string ReservationColumns = """
        reservation_id, organization_id, reservation_set_id, resource_id,
        resource_type_id, operation_id, commitment_id, work_item_id, quantity,
        start_at, end_at, blocked_start_at, blocked_end_at, status, version,
        hold_expires_at, setup_buffer_seconds, teardown_buffer_seconds,
        min_gap_seconds, created_at, updated_at
        """;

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

    public IReadOnlyList<ResourceTypeRecord> ListResourceTypes(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ResourceTypeColumns}
                FROM resource_types
                WHERE organization_id = $organization
                ORDER BY name COLLATE NOCASE, resource_type_id;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            var rows = new List<ResourceTypeRecord>();
            while (reader.Read())
            {
                rows.Add(ReadResourceType(reader));
            }

            return rows;
        }
    }

    public ResourceTypeRecord? GetResourceType(string organizationId, string resourceTypeId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceTypeId, "resourceTypeId");
        lock (_gate)
        {
            using var connection = Open();
            return LoadResourceTypeRow(connection, null, organizationId, resourceTypeId);
        }
    }

    public ResourceTypeChangeResult CreateResourceType(
        string organizationId,
        ResourceTypeWriteInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var key = RequireResourceTypeKey(input.Key);
        var name = RequireResourceName(input.Name);
        var description = NormalizeOptionalText(input.Description, "description", 1000);
        var shape = RequireCapacityShape(input.CapacityShape);
        var maxCapacity = input.MaxCapacity ?? Math.Max(1, input.DefaultCapacity ?? 1);
        RequireMaxCapacity(maxCapacity);
        var defaultCapacity = input.DefaultCapacity ?? Math.Min(1, maxCapacity);
        if (defaultCapacity < 1 || defaultCapacity > maxCapacity)
        {
            throw new OperationsValidationException(
                "defaultCapacity must be between 1 and maxCapacity.");
        }

        var sameOperation = input.AllowSameOperationOverlap ?? false;
        var setup = input.DefaultSetupBufferSeconds ?? 0;
        var teardown = input.DefaultTeardownBufferSeconds ?? 0;
        var minGap = input.DefaultMinGapSeconds ?? 0;
        RequireBufferSeconds(setup, "defaultSetupBufferSeconds");
        RequireBufferSeconds(teardown, "defaultTeardownBufferSeconds");
        RequireMinGapSeconds(minGap, "defaultMinGapSeconds");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            EnsureResourceTypeKeyAvailable(connection, transaction, organizationId, key, null);
            var record = new ResourceTypeRecord(
                OperationsIds.NewResourceType(),
                organizationId,
                key,
                name,
                description,
                shape,
                maxCapacity,
                defaultCapacity,
                sameOperation,
                setup,
                teardown,
                minGap,
                1,
                now.ToUniversalTime(),
                now.ToUniversalTime());
            InsertResourceTypeRow(connection, transaction, record);
            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "resource_type",
                record.ResourceTypeId,
                "resource.changed",
                actor,
                "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceTypeId"] = record.ResourceTypeId,
                    ["changeType"] = "created",
                    ["capacityShape"] = record.CapacityShape,
                    ["changedFields"] = new[] { "key", "name", "capacityShape" },
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new ResourceTypeChangeResult(null, record, ["created"], true);
        }
    }

    public ResourceTypeChangeResult? UpdateResourceType(
        string organizationId,
        string resourceTypeId,
        ResourceTypeWriteInput input,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceTypeId, "resourceTypeId");
        ArgumentNullException.ThrowIfNull(input);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = LoadResourceTypeRow(
                connection, transaction, organizationId, resourceTypeId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (input.Key is not null
                && !string.Equals(
                    RequireResourceTypeKey(input.Key), current.Key, StringComparison.Ordinal))
            {
                throw new OperationsValidationException("key cannot be changed.");
            }

            if (input.CapacityShape is not null
                && !string.Equals(
                    RequireCapacityShape(input.CapacityShape),
                    current.CapacityShape,
                    StringComparison.Ordinal))
            {
                throw new OperationsValidationException("capacityShape cannot be changed.");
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

            var maxCapacity = input.MaxCapacity ?? current.MaxCapacity;
            RequireMaxCapacity(maxCapacity);
            var defaultCapacity = input.DefaultCapacity ?? current.DefaultCapacity;
            if (defaultCapacity < 1 || defaultCapacity > maxCapacity)
            {
                throw new OperationsValidationException(
                    "defaultCapacity must be between 1 and maxCapacity.");
            }

            var setup = input.DefaultSetupBufferSeconds ?? current.DefaultSetupBufferSeconds;
            var teardown = input.DefaultTeardownBufferSeconds ?? current.DefaultTeardownBufferSeconds;
            var minGap = input.DefaultMinGapSeconds ?? current.DefaultMinGapSeconds;
            RequireBufferSeconds(setup, "defaultSetupBufferSeconds");
            RequireBufferSeconds(teardown, "defaultTeardownBufferSeconds");
            RequireMinGapSeconds(minGap, "defaultMinGapSeconds");
            var sameOperation = input.AllowSameOperationOverlap
                ?? current.AllowSameOperationOverlap;
            if (maxCapacity != current.MaxCapacity)
            {
                using var usage = connection.CreateCommand();
                usage.Transaction = transaction;
                usage.CommandText = """
                    SELECT 1 FROM resources
                    WHERE organization_id = $organization
                      AND resource_type_id = $type
                      AND capacity > $max
                    LIMIT 1;
                    """;
                Add(usage, "$organization", organizationId);
                Add(usage, "$type", resourceTypeId);
                Add(usage, "$max", maxCapacity);
                if (usage.ExecuteScalar() is not null)
                {
                    throw new OperationsConflictException(
                        "A resource exceeds the new maximum capacity for this resource type.");
                }

                changed.Add("maxCapacity");
            }

            if (defaultCapacity != current.DefaultCapacity)
            {
                changed.Add("defaultCapacity");
            }

            if (sameOperation != current.AllowSameOperationOverlap)
            {
                changed.Add("allowSameOperationOverlap");
                using var sync = connection.CreateCommand();
                sync.Transaction = transaction;
                sync.CommandText = """
                    UPDATE resources
                    SET allow_same_operation_overlap = $same,
                        version = version + 1,
                        updated_at = $updated
                    WHERE organization_id = $organization AND resource_type_id = $type;
                    """;
                Add(sync, "$same", sameOperation ? 1 : 0);
                Add(sync, "$updated", Timestamp(now.ToUniversalTime()));
                Add(sync, "$organization", organizationId);
                Add(sync, "$type", resourceTypeId);
                sync.ExecuteNonQuery();
            }

            if (setup != current.DefaultSetupBufferSeconds)
            {
                changed.Add("defaultSetupBufferSeconds");
            }

            if (teardown != current.DefaultTeardownBufferSeconds)
            {
                changed.Add("defaultTeardownBufferSeconds");
            }

            if (minGap != current.DefaultMinGapSeconds)
            {
                changed.Add("defaultMinGapSeconds");
            }

            if (changed.Count == 0)
            {
                transaction.Commit();
                return new ResourceTypeChangeResult(current, current, [], false);
            }

            var updated = current with
            {
                Name = name,
                Description = description,
                MaxCapacity = maxCapacity,
                DefaultCapacity = defaultCapacity,
                AllowSameOperationOverlap = sameOperation,
                DefaultSetupBufferSeconds = setup,
                DefaultTeardownBufferSeconds = teardown,
                DefaultMinGapSeconds = minGap,
                Version = current.Version + 1,
                UpdatedAt = now.ToUniversalTime(),
            };
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE resource_types
                    SET name = $name, description = $description,
                        max_capacity = $max, default_capacity = $default,
                        allow_same_operation_overlap = $same,
                        default_setup_buffer_seconds = $setup,
                        default_teardown_buffer_seconds = $teardown,
                        default_min_gap_seconds = $gap,
                        version = $version, updated_at = $updated
                    WHERE organization_id = $organization AND resource_type_id = $type;
                    """;
                Add(command, "$name", updated.Name);
                Add(command, "$description", updated.Description);
                Add(command, "$max", updated.MaxCapacity);
                Add(command, "$default", updated.DefaultCapacity);
                Add(command, "$same", updated.AllowSameOperationOverlap ? 1 : 0);
                Add(command, "$setup", updated.DefaultSetupBufferSeconds);
                Add(command, "$teardown", updated.DefaultTeardownBufferSeconds);
                Add(command, "$gap", updated.DefaultMinGapSeconds);
                Add(command, "$version", updated.Version);
                Add(command, "$updated", Timestamp(updated.UpdatedAt));
                Add(command, "$organization", organizationId);
                Add(command, "$type", resourceTypeId);
                command.ExecuteNonQuery();
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "resource_type",
                resourceTypeId,
                "resource.changed",
                new OperationsActor("system", null),
                "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceTypeId"] = resourceTypeId,
                    ["changeType"] = "updated",
                    ["capacityShape"] = updated.CapacityShape,
                    ["changedFields"] = changed,
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new ResourceTypeChangeResult(current, updated, changed, true);
        }
    }

    public ResourceTypeChangeResult? DeleteResourceType(
        string organizationId,
        string resourceTypeId,
        DateTimeOffset? expectedUpdatedAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceTypeId, "resourceTypeId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = LoadResourceTypeRow(
                connection, transaction, organizationId, resourceTypeId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            using (var inUse = connection.CreateCommand())
            {
                inUse.Transaction = transaction;
                inUse.CommandText = """
                    SELECT 1 FROM resources
                    WHERE organization_id = $organization AND resource_type_id = $type
                    LIMIT 1;
                    """;
                Add(inUse, "$organization", organizationId);
                Add(inUse, "$type", resourceTypeId);
                if (inUse.ExecuteScalar() is not null)
                {
                    throw new OperationsConflictException(
                        "The resource type is in use by a resource and cannot be deleted.");
                }
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM resource_types
                    WHERE organization_id = $organization AND resource_type_id = $type;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$type", resourceTypeId);
                command.ExecuteNonQuery();
            }

            InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "resource_type",
                resourceTypeId,
                "resource.changed",
                new OperationsActor("system", null),
                "resource.changed",
                new Dictionary<string, object?>
                {
                    ["resourceTypeId"] = resourceTypeId,
                    ["changeType"] = "deleted",
                    ["capacityShape"] = current.CapacityShape,
                },
                now,
                writeBusinessEvent: false);
            transaction.Commit();
            return new ResourceTypeChangeResult(current, null, ["deleted"], true);
        }
    }

    public void RemoveResourceTypeForRollback(string organizationId, string resourceTypeId)
    {
        RequireOrganization(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(resourceTypeId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            RemoveResourceTypeRow(connection, transaction, organizationId, resourceTypeId);
            transaction.Commit();
        }
    }

    public void RestoreResourceType(string organizationId, ResourceTypeRecord previous)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            RemoveResourceTypeRow(
                connection, transaction, organizationId, previous.ResourceTypeId);
            InsertResourceTypeRow(connection, transaction, previous with
            {
                OrganizationId = organizationId,
            });
            transaction.Commit();
        }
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

    public ResourceAvailabilityRecord GetResourceAvailability(
        string organizationId,
        string resourceId,
        DateTimeOffset from,
        DateTimeOffset to,
        DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var asOfUtc = asOf.ToUniversalTime();
        ValidateAvailabilityRange(fromUtc, toUtc);
        lock (_gate)
        {
            using var connection = Open();
            return ComputeAvailability(
                connection, null, organizationId, resourceId, fromUtc, toUtc, asOfUtc)
                ?? throw new OperationsNotFoundException("resource", resourceId);
        }
    }

    public ResourceAlternativesRecord GetResourceAlternatives(
        string organizationId,
        string resourceId,
        DateTimeOffset from,
        DateTimeOffset to,
        int quantity,
        DateTimeOffset asOf,
        int limit = 5)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(resourceId, "resourceId");
        var fromUtc = from.ToUniversalTime();
        var toUtc = to.ToUniversalTime();
        var asOfUtc = asOf.ToUniversalTime();
        ValidateAvailabilityRange(fromUtc, toUtc);
        if (quantity < 1)
        {
            throw new OperationsValidationException("quantity must be at least 1.");
        }

        if (limit < 1 || limit > 20)
        {
            throw new OperationsValidationException("limit must be between 1 and 20.");
        }

        var duration = toUtc - fromUtc;
        if (duration > TimeSpan.FromDays(7))
        {
            throw new OperationsValidationException(
                "Alternative search duration must not exceed 7 days.");
        }

        var horizonEnd = fromUtc.AddDays(7);
        lock (_gate)
        {
            using var connection = Open();
            var resource = LoadResourceRow(connection, null, organizationId, resourceId)
                ?? throw new OperationsNotFoundException("resource", resourceId);
            if (quantity > resource.Capacity)
            {
                throw new OperationsValidationException(
                    "quantity must be between 1 and resource capacity.");
            }

            var availability = ComputeAvailability(
                connection, null, organizationId, resourceId,
                fromUtc, horizonEnd, asOfUtc)!;
            var alternatives = new List<ResourceAlternativeRecord>();
            foreach (var window in availability.Windows)
            {
                if (alternatives.Count >= limit)
                {
                    break;
                }

                if (window.RemainingCapacity < quantity)
                {
                    continue;
                }

                var earliestStart = window.StartAt.AddSeconds(resource.SetupBufferSeconds);
                var latestEnd = window.EndAt.AddSeconds(-resource.TeardownBufferSeconds);
                var candidateEnd = earliestStart + duration;
                if (candidateEnd <= latestEnd
                    && !(earliestStart == fromUtc && candidateEnd == toUtc))
                {
                    alternatives.Add(new ResourceAlternativeRecord(
                        resourceId,
                        earliestStart,
                        candidateEnd,
                        quantity,
                        window.RemainingCapacity));
                    continue;
                }

                if (resource.Status != OperationsResourceStatuses.Active)
                {
                    continue;
                }

                var nextStart = earliestStart > toUtc ? earliestStart : toUtc;
                var nextEnd = nextStart + duration;
                if (nextEnd <= latestEnd
                    && !(nextStart == fromUtc && nextEnd == toUtc))
                {
                    alternatives.Add(new ResourceAlternativeRecord(
                        resourceId,
                        nextStart,
                        nextEnd,
                        quantity,
                        window.RemainingCapacity));
                }
            }

            return new ResourceAlternativesRecord(
                resourceId,
                fromUtc,
                toUtc,
                asOfUtc,
                quantity,
                alternatives.Take(limit).ToArray());
        }
    }

    public ReservationSetRecord HoldReservationSet(
        string organizationId,
        ReservationSetCreateInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var result = HoldReservationSetInTransaction(
                connection, transaction, organizationId, input, actor, now);
            transaction.Commit();
            return result;
        }
    }

    internal static ReservationSetRecord HoldReservationSetInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        ReservationSetCreateInput input,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(input);
        ArgumentNullException.ThrowIfNull(actor);
        var nowUtc = now.ToUniversalTime();
        ExpireReservationHoldsInTransaction(connection, transaction, organizationId, nowUtc);
        var items = input.Items ?? [];
        if (items.Count == 0 || items.Count > MaxReservationItems)
        {
            throw new OperationsValidationException(
                $"A reservation set must contain between 1 and {MaxReservationItems} items.");
        }

        var operationId = NormalizeOptionalId(input.OperationId, "operationId");
        var commitmentId = NormalizeOptionalId(input.CommitmentId, "commitmentId");
        var workItemId = NormalizeOptionalId(input.WorkItemId, "workItemId");
        if (operationId is not null
            && !RowExists(
                connection, transaction,
                "SELECT 1 FROM operations WHERE organization_id = $organization AND operation_id = $id",
                organizationId, operationId))
        {
            throw new OperationsNotFoundException("operation", operationId);
        }

        if (commitmentId is not null
            && !RowExists(
                connection, transaction,
                "SELECT 1 FROM commitments WHERE organization_id = $organization AND commitment_id = $id",
                organizationId, commitmentId))
        {
            throw new OperationsNotFoundException("commitment", commitmentId);
        }

        if (workItemId is not null
            && !RowExists(
                connection, transaction,
                "SELECT 1 FROM work_items WHERE organization_id = $organization AND work_item_id = $id",
                organizationId, workItemId))
        {
            throw new OperationsNotFoundException("work_item", workItemId);
        }

        var holdMinutes = input.HoldMinutes ?? 15;
        if (holdMinutes < 1 || holdMinutes > MaxReservationHoldMinutes)
        {
            throw new OperationsValidationException(
                $"holdMinutes must be between 1 and {MaxReservationHoldMinutes}.");
        }

        var seenResources = new HashSet<string>(StringComparer.Ordinal);
        var prepared = new List<PreparedReservation>();
        foreach (var item in items)
        {
            if (item is null)
            {
                throw new OperationsValidationException("Reservation items cannot be null.");
            }

            var resourceId = NormalizeOptionalId(item.ResourceId, "resourceId")
                ?? throw new OperationsValidationException("resourceId is required.");
            if (!seenResources.Add(resourceId))
            {
                throw new OperationsValidationException(
                    "A reservation set cannot contain the same resource twice.");
            }

            if (item.StartAt is null || item.EndAt is null)
            {
                throw new OperationsValidationException(
                    "startAt and endAt are required for every reservation item.");
            }

            var start = item.StartAt.Value.ToUniversalTime();
            var end = item.EndAt.Value.ToUniversalTime();
            ValidateReservationInterval(start, end);
            var resource = LoadResourceRow(connection, transaction, organizationId, resourceId)
                ?? throw new OperationsNotFoundException("resource", resourceId);
            if (resource.Status != OperationsResourceStatuses.Active)
            {
                throw new OperationsValidationException(
                    $"Resource '{resourceId}' is disabled and cannot be reserved.");
            }

            var quantity = item.Quantity ?? 1;
            if (quantity < 1 || quantity > resource.Capacity)
            {
                throw new OperationsValidationException(
                    $"quantity must be between 1 and the capacity of resource '{resourceId}'.");
            }

            var calendar = resource.CalendarId is null
                ? null
                : LoadCalendarRow(connection, transaction, organizationId, resource.CalendarId);
            if (resource.CalendarId is not null && calendar is null)
            {
                throw new OperationsValidationException(
                    $"The calendar for resource '{resourceId}' was not found.");
            }

            var blockedStart = start.AddSeconds(-resource.SetupBufferSeconds);
            var blockedEnd = end.AddSeconds(resource.TeardownBufferSeconds);
            if (!IsBlockedIntervalOpen(
                    connection, transaction, resource, calendar, blockedStart, blockedEnd))
            {
                throw new OperationsReservationConflictException(resourceId, []);
            }

            FindCompetingReservations(
                connection,
                transaction,
                organizationId,
                resource,
                blockedStart,
                blockedEnd,
                quantity,
                resource.MinGapSeconds,
                nowUtc,
                excludeSetId: null);
            prepared.Add(new PreparedReservation(
                resource,
                quantity,
                start,
                end,
                blockedStart,
                blockedEnd));
        }

        var setId = OperationsIds.NewReservationSet();
        var holdExpiresAt = nowUtc.AddMinutes(holdMinutes);
        var records = new List<ReservationRecord>();
        foreach (var item in prepared)
        {
            records.Add(new ReservationRecord(
                OperationsIds.NewReservation(),
                organizationId,
                setId,
                item.Resource.ResourceId,
                item.Resource.ResourceTypeId,
                operationId,
                commitmentId,
                workItemId,
                item.Quantity,
                item.StartAt,
                item.EndAt,
                item.BlockedStartAt,
                item.BlockedEndAt,
                OperationsReservationStatuses.Held,
                1,
                holdExpiresAt,
                item.Resource.SetupBufferSeconds,
                item.Resource.TeardownBufferSeconds,
                item.Resource.MinGapSeconds,
                nowUtc,
                nowUtc));
        }

        var set = new ReservationSetRecord(
            setId,
            organizationId,
            OperationsReservationStatuses.Held,
            1,
            operationId,
            commitmentId,
            workItemId,
            holdExpiresAt,
            nowUtc,
            nowUtc,
            null,
            null,
            null,
            records);
        InsertReservationSetRow(connection, transaction, set);
        foreach (var record in records)
        {
            InsertReservationRow(connection, transaction, record);
        }

        WriteReservationEvent(
            connection,
            transaction,
            set,
            OperationsReservationStatuses.Held,
            "reservation.created",
            "held",
            null,
            actor,
            nowUtc);
        return set;
    }

    public ReservationSetRecord? GetReservationSet(string organizationId, string reservationSetId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(reservationSetId, "reservationSetId");
        lock (_gate)
        {
            using var connection = Open();
            return LoadReservationSet(connection, null, organizationId, reservationSetId);
        }
    }

    public IReadOnlyList<ReservationSetRecord> ListReservationSets(
        string organizationId,
        string? resourceId = null,
        DateTimeOffset? from = null,
        DateTimeOffset? to = null,
        string? status = null,
        DateTimeOffset? asOf = null,
        int limit = 200)
    {
        RequireOrganization(organizationId);
        _ = asOf;
        if (limit < 1 || limit > 200)
        {
            throw new OperationsValidationException("limit must be between 1 and 200.");
        }

        var cleanResource = NormalizeOptionalId(resourceId, "resourceId");
        var cleanStatus = string.IsNullOrWhiteSpace(status)
            ? null
            : RequireReservationStatus(status);
        var fromUtc = from?.ToUniversalTime();
        var toUtc = to?.ToUniversalTime();
        var asOfUtc = asOf?.ToUniversalTime();
        if (fromUtc is not null && toUtc is not null && toUtc <= fromUtc)
        {
            throw new OperationsValidationException("to must be later than from.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT s.reservation_set_id
                FROM reservation_sets AS s
                LEFT JOIN reservations AS r
                  ON r.organization_id = s.organization_id
                 AND r.reservation_set_id = s.reservation_set_id
                WHERE s.organization_id = $organization
                  AND ($status IS NULL OR s.status = $status)
                  AND ($resource IS NULL OR r.resource_id = $resource)
                  AND ($from IS NULL OR (r.end_at IS NOT NULL AND r.end_at > $from))
                  AND ($to IS NULL OR (r.start_at IS NOT NULL AND r.start_at < $to))
                  AND ($asOf IS NULL OR s.status <> 'held'
                       OR s.hold_expires_at IS NULL OR s.hold_expires_at > $asOf)
                GROUP BY s.reservation_set_id
                ORDER BY s.updated_at DESC, s.reservation_set_id DESC
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", cleanStatus);
            Add(command, "$resource", cleanResource);
            Add(command, "$from", fromUtc is null ? null : Timestamp(fromUtc.Value));
            Add(command, "$to", toUtc is null ? null : Timestamp(toUtc.Value));
            Add(command, "$asOf", asOfUtc is null ? null : Timestamp(asOfUtc.Value));
            Add(command, "$limit", limit);
            var ids = new List<string>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    ids.Add(reader.GetString(0));
                }
            }

            var result = new List<ReservationSetRecord>();
            foreach (var id in ids)
            {
                var set = LoadReservationSet(connection, null, organizationId, id);
                if (set is not null)
                {
                    result.Add(set);
                }
            }

            return result;
        }
    }

    public ReservationSetChangeResult? ConfirmReservationSet(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId,
            reservationSetId,
            expectedVersion,
            actor,
            now,
            "confirm",
            null,
            null,
            null,
            null);

    public ReservationSetChangeResult? MoveReservationSet(
        string organizationId,
        string reservationSetId,
        DateTimeOffset? startAt,
        DateTimeOffset? endAt,
        int? holdMinutes,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId,
            reservationSetId,
            expectedVersion,
            actor,
            now,
            "move",
            startAt,
            endAt,
            holdMinutes,
            null);

    public ReservationSetChangeResult? CancelReservationSet(
        string organizationId,
        string reservationSetId,
        string? reasonCode,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId,
            reservationSetId,
            expectedVersion,
            actor,
            now,
            "cancel",
            null,
            null,
            null,
            reasonCode);

    public ReservationSetChangeResult? FulfillReservationSet(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId,
            reservationSetId,
            expectedVersion,
            actor,
            now,
            "fulfill",
            null,
            null,
            null,
            null);

    public ReservationSetChangeResult? MarkReservationSetNoShow(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now) =>
        RunReservationCommand(
            organizationId,
            reservationSetId,
            expectedVersion,
            actor,
            now,
            "no_show",
            null,
            null,
            null,
            null);

    public int ExpireReservationHolds(string organizationId, DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var expired = ExpireReservationHoldsInTransaction(
                connection, transaction, organizationId, nowUtc);
            transaction.Commit();
            return expired;
        }
    }

    public int ExpireReservationHolds(DateTimeOffset now)
    {
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var organizations = new List<string>();
            using (var lookup = connection.CreateCommand())
            {
                lookup.Transaction = transaction;
                lookup.CommandText = """
                    SELECT DISTINCT organization_id
                    FROM reservation_sets
                    WHERE status = 'held'
                      AND hold_expires_at IS NOT NULL
                      AND hold_expires_at <= $now;
                    """;
                Add(lookup, "$now", Timestamp(nowUtc));
                using var reader = lookup.ExecuteReader();
                while (reader.Read())
                {
                    organizations.Add(reader.GetString(0));
                }
            }

            var expired = 0;
            foreach (var org in organizations)
            {
                expired += ExpireReservationHoldsInTransaction(
                    connection, transaction, org, nowUtc);
            }

            transaction.Commit();
            return expired;
        }
    }

    public void RemoveReservationSetForRollback(string organizationId, string reservationSetId)
    {
        RequireOrganization(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reservationSetId);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            RemoveReservationSetRows(
                connection, transaction, organizationId, reservationSetId);
            transaction.Commit();
        }
    }

    public void RestoreReservationSet(string organizationId, ReservationSetRecord previous)
    {
        RequireOrganization(organizationId);
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            RemoveReservationSetRows(
                connection, transaction, organizationId, previous.ReservationSetId);
            var restored = previous with { OrganizationId = organizationId };
            InsertReservationSetRow(connection, transaction, restored);
            foreach (var item in restored.Items)
            {
                InsertReservationRow(connection, transaction, item with
                {
                    OrganizationId = organizationId,
                    ReservationSetId = restored.ReservationSetId,
                });
            }

            transaction.Commit();
        }
    }

    private static int ExpireReservationHoldsInTransaction(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        DateTimeOffset nowUtc)
    {
        var expiredIds = new List<string>();
        using (var lookup = connection.CreateCommand())
        {
            lookup.Transaction = transaction;
            lookup.CommandText = """
                SELECT reservation_set_id
                FROM reservation_sets
                WHERE organization_id = $organization
                  AND status = 'held'
                  AND hold_expires_at IS NOT NULL
                  AND hold_expires_at <= $now
                ORDER BY updated_at, reservation_set_id;
                """;
            Add(lookup, "$organization", organizationId);
            Add(lookup, "$now", Timestamp(nowUtc));
            using var reader = lookup.ExecuteReader();
            while (reader.Read())
            {
                expiredIds.Add(reader.GetString(0));
            }
        }

        var expired = 0;
        foreach (var setId in expiredIds)
        {
            var current = LoadReservationSet(connection, transaction, organizationId, setId);
            if (current is null || current.Status != OperationsReservationStatuses.Held)
            {
                continue;
            }

            var newVersion = current.Version + 1;
            using (var updateSet = connection.CreateCommand())
            {
                updateSet.Transaction = transaction;
                updateSet.CommandText = """
                    UPDATE reservation_sets
                    SET status = 'expired', version = $version, updated_at = $updated
                    WHERE organization_id = $organization AND reservation_set_id = $set;
                    """;
                Add(updateSet, "$version", newVersion);
                Add(updateSet, "$updated", Timestamp(nowUtc));
                Add(updateSet, "$organization", organizationId);
                Add(updateSet, "$set", setId);
                updateSet.ExecuteNonQuery();
            }

            using (var updateItems = connection.CreateCommand())
            {
                updateItems.Transaction = transaction;
                updateItems.CommandText = """
                    UPDATE reservations
                    SET status = 'expired', version = version + 1, updated_at = $updated
                    WHERE organization_id = $organization AND reservation_set_id = $set;
                    """;
                Add(updateItems, "$updated", Timestamp(nowUtc));
                Add(updateItems, "$organization", organizationId);
                Add(updateItems, "$set", setId);
                updateItems.ExecuteNonQuery();
            }

            var updated = current with
            {
                Status = OperationsReservationStatuses.Expired,
                Version = newVersion,
                UpdatedAt = nowUtc,
                Items = current.Items.Select(item => item with
                {
                    Status = OperationsReservationStatuses.Expired,
                    Version = item.Version + 1,
                    UpdatedAt = nowUtc,
                }).ToArray(),
            };
            WriteReservationEvent(
                connection,
                transaction,
                updated,
                OperationsReservationStatuses.Held,
                "reservation.changed",
                "expired",
                null,
                new OperationsActor("system", null),
                nowUtc);
            expired++;
        }

        return expired;
    }

    private ReservationSetChangeResult? RunReservationCommand(
        string organizationId,
        string reservationSetId,
        int? expectedVersion,
        OperationsActor actor,
        DateTimeOffset now,
        string command,
        DateTimeOffset? startAt,
        DateTimeOffset? endAt,
        int? holdMinutes,
        string? reasonCode)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(reservationSetId, "reservationSetId");
        ArgumentNullException.ThrowIfNull(actor);
        var nowUtc = now.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            ExpireReservationHoldsInTransaction(connection, transaction, organizationId, nowUtc);
            var current = LoadReservationSet(
                connection, transaction, organizationId, reservationSetId);
            if (current is null)
            {
                transaction.Commit();
                return null;
            }

            if (expectedVersion is not null && current.Version != expectedVersion.Value)
            {
                throw new OperationsPreconditionFailedException(
                    "The reservation changed since it was read. Reload and try again.");
            }

            ReservationSetRecord updated;
            var changed = new List<string>();
            string eventType;
            string changeType;
            var newHoldExpires = current.HoldExpiresAt;
            DateTimeOffset? cancelledAt = current.CancelledAt;
            DateTimeOffset? fulfilledAt = current.FulfilledAt;
            DateTimeOffset? noShowAt = current.NoShowAt;
            var newStatus = current.Status;
            switch (command)
            {
                case "confirm":
                    if (current.Status != OperationsReservationStatuses.Held)
                    {
                        throw new OperationsConflictException(
                            "Only held reservations can be confirmed.",
                            "reservation.state");
                    }

                    newStatus = OperationsReservationStatuses.Confirmed;
                    newHoldExpires = null;
                    changed.Add("status");
                    changed.Add("holdExpiresAt");
                    eventType = "reservation.changed";
                    changeType = "confirmed";
                    break;
                case "move":
                {
                    if (current.Status is not (OperationsReservationStatuses.Held
                        or OperationsReservationStatuses.Confirmed))
                    {
                        throw new OperationsConflictException(
                            "Only held or confirmed reservations can be moved.",
                            "reservation.state");
                    }

                    if (startAt is null || endAt is null)
                    {
                        throw new OperationsValidationException(
                            "startAt and endAt are required to move a reservation.");
                    }

                    var newStart = startAt.Value.ToUniversalTime();
                    var newEnd = endAt.Value.ToUniversalTime();
                    ValidateReservationInterval(newStart, newEnd);
                    if (current.Status == OperationsReservationStatuses.Confirmed
                        && holdMinutes is not null)
                    {
                        throw new OperationsValidationException(
                            "holdMinutes is only allowed for held reservations.");
                    }

                    if (current.Status == OperationsReservationStatuses.Held
                        && holdMinutes is not null)
                    {
                        RequireHoldMinutes(holdMinutes.Value);
                        newHoldExpires = nowUtc.AddMinutes(holdMinutes.Value);
                    }

                    var movedItems = new List<ReservationRecord>();
                    foreach (var item in current.Items)
                    {
                        var resource = LoadResourceRow(
                                connection, transaction, organizationId, item.ResourceId)
                            ?? throw new OperationsNotFoundException("resource", item.ResourceId);
                        if (resource.Status != OperationsResourceStatuses.Active)
                        {
                            throw new OperationsValidationException(
                                $"Resource '{resource.ResourceId}' is disabled and cannot be reserved.");
                        }

                        var calendar = resource.CalendarId is null
                            ? null
                            : LoadCalendarRow(
                                connection, transaction, organizationId, resource.CalendarId);
                        if (resource.CalendarId is not null && calendar is null)
                        {
                            throw new OperationsValidationException(
                                $"The calendar for resource '{resource.ResourceId}' was not found.");
                        }

                        var blockedStart = newStart.AddSeconds(-resource.SetupBufferSeconds);
                        var blockedEnd = newEnd.AddSeconds(resource.TeardownBufferSeconds);
                        if (!IsBlockedIntervalOpen(
                                connection, transaction, resource, calendar,
                                blockedStart, blockedEnd))
                        {
                            throw new OperationsReservationConflictException(
                                resource.ResourceId, []);
                        }

                        FindCompetingReservations(
                            connection,
                            transaction,
                            organizationId,
                            resource,
                            blockedStart,
                            blockedEnd,
                            item.Quantity,
                            resource.MinGapSeconds,
                            nowUtc,
                            reservationSetId);
                        movedItems.Add(item with
                        {
                            StartAt = newStart,
                            EndAt = newEnd,
                            BlockedStartAt = blockedStart,
                            BlockedEndAt = blockedEnd,
                            SetupBufferSeconds = resource.SetupBufferSeconds,
                            TeardownBufferSeconds = resource.TeardownBufferSeconds,
                            MinGapSeconds = resource.MinGapSeconds,
                        });
                    }

                    var anyMoveChange = movedItems.Any(newItem =>
                    {
                        var old = current.Items.First(item =>
                            string.Equals(
                                item.ReservationId, newItem.ReservationId,
                                StringComparison.Ordinal));
                        return old.StartAt != newItem.StartAt || old.EndAt != newItem.EndAt;
                    }) || current.HoldExpiresAt != newHoldExpires;
                    if (!anyMoveChange)
                    {
                        transaction.Commit();
                        return new ReservationSetChangeResult(current, current, [], false);
                    }

                    var version = current.Version + 1;
                    updated = current with
                    {
                        Version = version,
                        HoldExpiresAt = newHoldExpires,
                        UpdatedAt = nowUtc,
                        Items = movedItems.Select(item => item with
                        {
                            Version = version,
                            HoldExpiresAt = newHoldExpires,
                            UpdatedAt = nowUtc,
                        }).ToArray(),
                    };
                    if (current.Items.Any(item => item.StartAt != updated.Items[0].StartAt))
                    {
                        changed.Add("startAt");
                        changed.Add("endAt");
                    }
                    else
                    {
                        changed.Add("startAt");
                        changed.Add("endAt");
                    }

                    if (current.HoldExpiresAt != newHoldExpires)
                    {
                        changed.Add("holdExpiresAt");
                    }

                    PersistReservationUpdate(connection, transaction, updated);
                    WriteReservationEvent(
                        connection, transaction, updated, current.Status,
                        "reservation.changed", "moved", null, actor, nowUtc);
                    transaction.Commit();
                    return new ReservationSetChangeResult(current, updated, changed, true);
                }
                case "cancel":
                {
                    if (current.Status is not (OperationsReservationStatuses.Held
                        or OperationsReservationStatuses.Confirmed))
                    {
                        throw new OperationsConflictException(
                            "Only held or confirmed reservations can be cancelled.",
                            "reservation.state");
                    }

                    var cleanReason = OperationsCalendarValidation.OptionalReasonCode(
                        reasonCode);
                    newStatus = OperationsReservationStatuses.Cancelled;
                    newHoldExpires = null;
                    cancelledAt = nowUtc;
                    changed.Add("status");
                    eventType = "reservation.cancelled";
                    changeType = "cancelled";
                    var version = current.Version + 1;
                    updated = current with
                    {
                        Status = newStatus,
                        Version = version,
                        HoldExpiresAt = null,
                        UpdatedAt = nowUtc,
                        CancelledAt = cancelledAt,
                        Items = current.Items.Select(item => item with
                        {
                            Status = newStatus,
                            Version = version,
                            HoldExpiresAt = null,
                            UpdatedAt = nowUtc,
                        }).ToArray(),
                    };
                    PersistReservationUpdate(connection, transaction, updated);
                    WriteReservationEvent(
                        connection, transaction, updated, current.Status,
                        eventType, changeType, cleanReason, actor, nowUtc);
                    transaction.Commit();
                    return new ReservationSetChangeResult(current, updated, changed, true);
                }
                case "fulfill":
                    if (current.Status != OperationsReservationStatuses.Confirmed)
                    {
                        throw new OperationsConflictException(
                            "Only confirmed reservations can be fulfilled.",
                            "reservation.state");
                    }

                    newStatus = OperationsReservationStatuses.Fulfilled;
                    newHoldExpires = null;
                    fulfilledAt = nowUtc;
                    changed.Add("status");
                    eventType = "reservation.changed";
                    changeType = "fulfilled";
                    break;
                case "no_show":
                    if (current.Status != OperationsReservationStatuses.Confirmed)
                    {
                        throw new OperationsConflictException(
                            "Only confirmed reservations can be marked no-show.",
                            "reservation.state");
                    }

                    newStatus = OperationsReservationStatuses.NoShow;
                    newHoldExpires = null;
                    noShowAt = nowUtc;
                    changed.Add("status");
                    eventType = "reservation.changed";
                    changeType = "no_show";
                    break;
                default:
                    throw new OperationsValidationException("Unknown reservation command.");
            }

            var nextVersion = current.Version + 1;
            updated = current with
            {
                Status = newStatus,
                Version = nextVersion,
                HoldExpiresAt = newHoldExpires,
                UpdatedAt = nowUtc,
                CancelledAt = cancelledAt,
                FulfilledAt = fulfilledAt,
                NoShowAt = noShowAt,
                Items = current.Items.Select(item => item with
                {
                    Status = newStatus,
                    Version = nextVersion,
                    HoldExpiresAt = newHoldExpires,
                    UpdatedAt = nowUtc,
                }).ToArray(),
            };
            PersistReservationUpdate(connection, transaction, updated);
            WriteReservationEvent(
                connection, transaction, updated, current.Status,
                eventType, changeType, null, actor, nowUtc);
            transaction.Commit();
            return new ReservationSetChangeResult(current, updated, changed, true);
        }
    }

    private static void PersistReservationUpdate(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReservationSetRecord updated)
    {
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE reservation_sets
                SET status = $status, version = $version,
                    hold_expires_at = $hold, updated_at = $updated,
                    cancelled_at = $cancelled, fulfilled_at = $fulfilled,
                    no_show_at = $noShow
                WHERE organization_id = $organization AND reservation_set_id = $set;
                """;
            Add(command, "$status", updated.Status);
            Add(command, "$version", updated.Version);
            Add(command, "$hold", updated.HoldExpiresAt is null
                ? null : Timestamp(updated.HoldExpiresAt.Value));
            Add(command, "$updated", Timestamp(updated.UpdatedAt));
            Add(command, "$cancelled", updated.CancelledAt is null
                ? null : Timestamp(updated.CancelledAt.Value));
            Add(command, "$fulfilled", updated.FulfilledAt is null
                ? null : Timestamp(updated.FulfilledAt.Value));
            Add(command, "$noShow", updated.NoShowAt is null
                ? null : Timestamp(updated.NoShowAt.Value));
            Add(command, "$organization", updated.OrganizationId);
            Add(command, "$set", updated.ReservationSetId);
            command.ExecuteNonQuery();
        }

        using (var items = connection.CreateCommand())
        {
            items.Transaction = transaction;
            items.CommandText = """
                UPDATE reservations
                SET status = $status, version = $version,
                    start_at = $start, end_at = $end,
                    blocked_start_at = $blockedStart, blocked_end_at = $blockedEnd,
                    hold_expires_at = $hold, setup_buffer_seconds = $setup,
                    teardown_buffer_seconds = $teardown, min_gap_seconds = $gap,
                    updated_at = $updated
                WHERE organization_id = $organization AND reservation_set_id = $set
                  AND reservation_id = $reservation;
                """;
            foreach (var item in updated.Items)
            {
                items.Parameters.Clear();
                Add(items, "$status", item.Status);
                Add(items, "$version", item.Version);
                Add(items, "$start", Timestamp(item.StartAt));
                Add(items, "$end", Timestamp(item.EndAt));
                Add(items, "$blockedStart", Timestamp(item.BlockedStartAt));
                Add(items, "$blockedEnd", Timestamp(item.BlockedEndAt));
                Add(items, "$hold", item.HoldExpiresAt is null
                    ? null : Timestamp(item.HoldExpiresAt.Value));
                Add(items, "$setup", item.SetupBufferSeconds);
                Add(items, "$teardown", item.TeardownBufferSeconds);
                Add(items, "$gap", item.MinGapSeconds);
                Add(items, "$updated", Timestamp(item.UpdatedAt));
                Add(items, "$organization", updated.OrganizationId);
                Add(items, "$set", updated.ReservationSetId);
                Add(items, "$reservation", item.ReservationId);
                items.ExecuteNonQuery();
            }
        }
    }

    private static void WriteReservationEvent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReservationSetRecord set,
        string? priorStatus,
        string eventType,
        string changeType,
        string? reasonCode,
        OperationsActor actor,
        DateTimeOffset now)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["reservationSetId"] = set.ReservationSetId,
            ["reservationIds"] = set.Items.Select(item => item.ReservationId).ToArray(),
            ["resourceIds"] = set.Items.Select(item => item.ResourceId).ToArray(),
            ["status"] = set.Status,
            ["changeType"] = changeType,
            ["version"] = set.Version,
            ["startAt"] = Timestamp(set.Items[0].StartAt),
            ["endAt"] = Timestamp(set.Items[0].EndAt),
        };
        if (priorStatus is not null)
        {
            metadata["priorStatus"] = priorStatus;
        }

        if (set.Items.Count == 1)
        {
            metadata["quantity"] = set.Items[0].Quantity;
        }

        if (set.HoldExpiresAt is not null)
        {
            metadata["holdExpiresAt"] = Timestamp(set.HoldExpiresAt.Value);
        }

        if (set.OperationId is not null)
        {
            metadata["operationId"] = set.OperationId;
        }

        if (set.CommitmentId is not null)
        {
            metadata["commitmentId"] = set.CommitmentId;
        }

        if (set.WorkItemId is not null)
        {
            metadata["workItemId"] = set.WorkItemId;
        }

        if (reasonCode is not null)
        {
            metadata["reasonCode"] = reasonCode;
        }

        var eventKey = eventType == "reservation.created"
            ? $"reservation.created:{set.ReservationSetId}"
            : $"{eventType}:{set.ReservationSetId}:{set.Version}";
        InsertTimeline(
            connection,
            transaction,
            set.OrganizationId,
            set.OperationId,
            "reservation",
            set.ReservationSetId,
            eventType,
            actor,
            eventType,
            metadata,
            now,
            businessEventKey: eventKey,
            businessSubjectType: "reservation",
            businessSubjectId: set.ReservationSetId,
            businessPayload: metadata);
    }

    private static ResourceAvailabilityRecord? ComputeAvailability(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string resourceId,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        DateTimeOffset asOfUtc)
    {
        var resource = LoadResourceRow(connection, transaction, organizationId, resourceId);
        if (resource is null)
        {
            return null;
        }

        var calendar = resource.CalendarId is null
            ? null
            : LoadCalendarRow(connection, transaction, organizationId, resource.CalendarId);
        var baseWindows = ResourceOpenWindows(
            resource, calendar, fromUtc, toUtc, includeExceptions: true);
        var blocking = LoadBlockingReservations(
            connection, transaction, organizationId, resourceId, asOfUtc);
        var conflicts = blocking
            .Where(item => item.OccupiedStartUtc < toUtc && item.OccupiedEndUtc > fromUtc)
            .Select(item => item.Record)
            .ToArray();
        var windows = resource.Status == OperationsResourceStatuses.Active
            ? BuildAvailabilityWindows(resource, baseWindows, blocking, fromUtc, toUtc)
            : [];
        return new ResourceAvailabilityRecord(
            resource.ResourceId,
            resource.ResourceTypeId,
            resource.CapacityShape,
            resource.TimeZone,
            fromUtc,
            toUtc,
            asOfUtc,
            resource.Capacity,
            windows,
            conflicts,
            resource.Exceptions);
    }

    private static List<BlockingReservation> LoadBlockingReservations(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string resourceId,
        DateTimeOffset asOfUtc)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT reservation_id, reservation_set_id, resource_id, status, quantity,
                   start_at, end_at, blocked_start_at, blocked_end_at, hold_expires_at,
                   min_gap_seconds
            FROM reservations
            WHERE organization_id = $organization
              AND resource_id = $resource
              AND (status = 'confirmed'
                OR (status = 'held' AND hold_expires_at IS NOT NULL
                    AND hold_expires_at > $asOf))
            ORDER BY blocked_start_at, reservation_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$resource", resourceId);
        Add(command, "$asOf", Timestamp(asOfUtc));
        using var reader = command.ExecuteReader();
        var result = new List<BlockingReservation>();
        while (reader.Read())
        {
            var record = new ResourceBlockingReservationRecord(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.GetInt32(4),
                ParseTimestamp(reader.GetString(5)),
                ParseTimestamp(reader.GetString(6)),
                ParseTimestamp(reader.GetString(7)),
                ParseTimestamp(reader.GetString(8)),
                reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)));
            var gap = reader.GetInt32(10);
            result.Add(new BlockingReservation(
                record,
                record.BlockedStartAt.AddSeconds(-gap),
                record.BlockedEndAt.AddSeconds(gap)));
        }

        return result;
    }

    private static List<ResourceAvailabilityWindowRecord> BuildAvailabilityWindows(
        ResourceRecord resource,
        IReadOnlyList<OperationsCalendarInterval> baseWindows,
        IReadOnlyList<BlockingReservation> blocking,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc)
    {
        var result = new List<ResourceAvailabilityWindowRecord>();
        if (resource.Capacity <= 0)
        {
            return result;
        }

        foreach (var baseWindow in baseWindows)
        {
            var start = baseWindow.StartUtc > fromUtc ? baseWindow.StartUtc : fromUtc;
            var end = baseWindow.EndUtc < toUtc ? baseWindow.EndUtc : toUtc;
            if (end <= start)
            {
                continue;
            }

            var cuts = new List<DateTimeOffset> { start, end };
            foreach (var item in blocking)
            {
                if (item.OccupiedStartUtc < end && item.OccupiedEndUtc > start)
                {
                    var clipStart = item.OccupiedStartUtc > start
                        ? item.OccupiedStartUtc : start;
                    var clipEnd = item.OccupiedEndUtc < end ? item.OccupiedEndUtc : end;
                    if (clipStart > start && clipStart < end)
                    {
                        cuts.Add(clipStart);
                    }

                    if (clipEnd > start && clipEnd < end)
                    {
                        cuts.Add(clipEnd);
                    }
                }
            }

            cuts.Sort();
            var points = cuts.Distinct().ToArray();
            for (var index = 0; index < points.Length - 1; index++)
            {
                var segmentStart = points[index];
                var segmentEnd = points[index + 1];
                if (segmentEnd <= segmentStart)
                {
                    continue;
                }

                var midpoint = segmentStart + TimeSpan.FromTicks(
                    (segmentEnd - segmentStart).Ticks / 2);
                var used = blocking
                    .Where(item =>
                        item.OccupiedStartUtc <= midpoint && midpoint < item.OccupiedEndUtc)
                    .Sum(item => item.Record.Quantity);
                var remaining = resource.Capacity - used;
                if (remaining <= 0)
                {
                    continue;
                }

                if (result.Count > 0
                    && result[^1].RemainingCapacity == remaining
                    && result[^1].EndAt == segmentStart)
                {
                    result[^1] = result[^1] with { EndAt = segmentEnd };
                }
                else
                {
                    result.Add(new ResourceAvailabilityWindowRecord(
                        segmentStart, segmentEnd, remaining));
                }
            }
        }

        return result;
    }

    private static List<OperationsCalendarInterval> ResourceOpenWindows(
        ResourceRecord resource,
        OperationsCalendarRecord? calendar,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc,
        bool includeExceptions)
    {
        var intervals = new List<OperationsCalendarInterval>();
        var hasCalendar = resource.CalendarId is not null && calendar is not null;
        var hasWeekly = resource.WeeklyWindows.Count > 0;
        if (hasCalendar && calendar is not null)
        {
            var zone = OperationsTimeZones.Find(calendar.TimeZone);
            var firstDate = DateOnly.FromDateTime(
                    TimeZoneInfo.ConvertTime(fromUtc, zone).DateTime)
                .AddDays(-1);
            var lastDate = DateOnly.FromDateTime(
                    TimeZoneInfo.ConvertTime(toUtc, zone).DateTime)
                .AddDays(1);
            for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
            {
                intervals.AddRange(OperationsCalendarResolver.GetOpenWindows(calendar, date));
            }

            intervals = MergeIntervals(intervals)
                .Where(item => item.StartUtc < toUtc && item.EndUtc > fromUtc)
                .Select(item => new OperationsCalendarInterval(
                    item.StartUtc < fromUtc ? fromUtc : item.StartUtc,
                    item.EndUtc > toUtc ? toUtc : item.EndUtc))
                .Where(item => item.EndUtc > item.StartUtc)
                .ToList();
        }

        var weeklyIntervals = new List<OperationsCalendarInterval>();
        if (hasWeekly)
        {
            weeklyIntervals = WeeklyOpenWindows(
                resource.TimeZone, resource.WeeklyWindows, fromUtc, toUtc);
        }

        if (hasCalendar && hasWeekly)
        {
            intervals = IntersectIntervals(intervals, weeklyIntervals);
        }
        else if (hasWeekly)
        {
            intervals = weeklyIntervals;
        }
        else if (!hasCalendar)
        {
            intervals = [new OperationsCalendarInterval(fromUtc, toUtc)];
        }

        if (includeExceptions && resource.Exceptions.Count > 0)
        {
            var exceptions = resource.Exceptions
                .Select(item => new OperationsCalendarInterval(item.StartsAt, item.EndsAt))
                .OrderBy(item => item.StartUtc)
                .ToArray();
            intervals = SubtractIntervals(intervals, exceptions);
        }

        return MergeIntervals(intervals)
            .Where(item => item.StartUtc < toUtc && item.EndUtc > fromUtc)
            .Select(item => new OperationsCalendarInterval(
                item.StartUtc < fromUtc ? fromUtc : item.StartUtc,
                item.EndUtc > toUtc ? toUtc : item.EndUtc))
            .Where(item => item.EndUtc > item.StartUtc)
            .ToList();
    }

    private static List<OperationsCalendarInterval> WeeklyOpenWindows(
        string timeZone,
        IReadOnlyList<OperationsCalendarWeeklyWindow> weekly,
        DateTimeOffset fromUtc,
        DateTimeOffset toUtc)
    {
        var zone = OperationsTimeZones.Find(timeZone);
        var firstDate = DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(fromUtc, zone).DateTime)
            .AddDays(-1);
        var lastDate = DateOnly.FromDateTime(
                TimeZoneInfo.ConvertTime(toUtc, zone).DateTime)
            .AddDays(1);
        var intervals = new List<OperationsCalendarInterval>();
        for (var date = firstDate; date <= lastDate; date = date.AddDays(1))
        {
            var day = OperationsCalendarValidation.DayToken(date);
            foreach (var window in weekly.Where(item =>
                         string.Equals(item.DayOfWeek, day, StringComparison.Ordinal)))
            {
                var start = OperationsCalendarResolver.ResolveLocal(
                    zone,
                    date,
                    OperationsCalendarValidation.ToMinutes(window.Start, "weeklyWindows.start"));
                var end = OperationsCalendarResolver.ResolveLocal(
                    zone,
                    date,
                    OperationsCalendarValidation.ToMinutes(window.End, "weeklyWindows.end"));
                if (end > start)
                {
                    intervals.Add(new OperationsCalendarInterval(start, end));
                }
            }
        }

        return MergeIntervals(intervals)
            .Where(item => item.StartUtc < toUtc && item.EndUtc > fromUtc)
            .Select(item => new OperationsCalendarInterval(
                item.StartUtc < fromUtc ? fromUtc : item.StartUtc,
                item.EndUtc > toUtc ? toUtc : item.EndUtc))
            .Where(item => item.EndUtc > item.StartUtc)
            .ToList();
    }

    private static bool IsBlockedIntervalOpen(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        ResourceRecord resource,
        OperationsCalendarRecord? calendar,
        DateTimeOffset blockedStart,
        DateTimeOffset blockedEnd)
    {
        var windows = ResourceOpenWindows(
            resource, calendar, blockedStart, blockedEnd, includeExceptions: true);
        return windows.Any(window =>
            window.StartUtc <= blockedStart && blockedEnd <= window.EndUtc);
    }

    private static void FindCompetingReservations(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        ResourceRecord resource,
        DateTimeOffset candidateBlockedStart,
        DateTimeOffset candidateBlockedEnd,
        int candidateQuantity,
        int candidateMinGapSeconds,
        DateTimeOffset nowUtc,
        string? excludeSetId)
    {
        var candidateOccupiedStart = candidateBlockedStart.AddSeconds(-candidateMinGapSeconds);
        var candidateOccupiedEnd = candidateBlockedEnd.AddSeconds(candidateMinGapSeconds);
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT r.reservation_id, r.quantity, r.blocked_start_at,
                   r.blocked_end_at, r.min_gap_seconds
            FROM reservations AS r
            JOIN reservation_sets AS s
              ON s.organization_id = r.organization_id
             AND s.reservation_set_id = r.reservation_set_id
            WHERE r.organization_id = $organization
              AND r.resource_id = $resource
              AND (r.status = 'confirmed'
                OR (r.status = 'held' AND r.hold_expires_at IS NOT NULL
                    AND r.hold_expires_at > $now))
              AND ($exclude IS NULL OR r.reservation_set_id <> $exclude)
              AND r.blocked_start_at < $upper
              AND r.blocked_end_at > $lower
            ORDER BY r.blocked_start_at, r.reservation_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$resource", resource.ResourceId);
        Add(command, "$now", Timestamp(nowUtc));
        Add(command, "$exclude", excludeSetId);
        Add(command, "$lower", Timestamp(candidateOccupiedStart.AddDays(-15)));
        Add(command, "$upper", Timestamp(candidateOccupiedEnd.AddDays(15)));
        using var reader = command.ExecuteReader();
        var competing = new List<string>();
        var total = 0;
        while (reader.Read())
        {
            var id = reader.GetString(0);
            var quantity = reader.GetInt32(1);
            var blockedStart = ParseTimestamp(reader.GetString(2));
            var blockedEnd = ParseTimestamp(reader.GetString(3));
            var gap = reader.GetInt32(4);
            var occupiedStart = blockedStart.AddSeconds(-gap);
            var occupiedEnd = blockedEnd.AddSeconds(gap);
            if (occupiedStart < candidateOccupiedEnd
                && occupiedEnd > candidateOccupiedStart)
            {
                competing.Add(id);
                total += quantity;
            }
        }

        if (total + candidateQuantity > resource.Capacity)
        {
            throw new OperationsReservationConflictException(
                resource.ResourceId, competing.Take(100).ToArray());
        }
    }

    private static void ValidateAvailabilityRange(DateTimeOffset fromUtc, DateTimeOffset toUtc)
    {
        if (toUtc <= fromUtc)
        {
            throw new OperationsValidationException("to must be later than from.");
        }

        if ((toUtc - fromUtc).TotalDays > MaxAvailabilityRangeDays)
        {
            throw new OperationsValidationException(
                $"Availability range must not exceed {MaxAvailabilityRangeDays} days.");
        }
    }

    private static void ValidateReservationInterval(DateTimeOffset start, DateTimeOffset end)
    {
        if (end <= start)
        {
            throw new OperationsValidationException("endAt must be later than startAt.");
        }

        if ((end - start).TotalDays > MaxReservationDurationDays)
        {
            throw new OperationsValidationException(
                $"A reservation must not exceed {MaxReservationDurationDays} days.");
        }
    }

    private static void RequireHoldMinutes(int holdMinutes)
    {
        if (holdMinutes < 1 || holdMinutes > MaxReservationHoldMinutes)
        {
            throw new OperationsValidationException(
                $"holdMinutes must be between 1 and {MaxReservationHoldMinutes}.");
        }
    }

    private static bool RowExists(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        string organizationId,
        string id)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        Add(command, "$organization", organizationId);
        Add(command, "$id", id);
        return command.ExecuteScalar() is not null;
    }

    private static List<OperationsCalendarInterval> MergeIntervals(
        IEnumerable<OperationsCalendarInterval> intervals)
    {
        var ordered = intervals
            .Where(item => item.EndUtc > item.StartUtc)
            .OrderBy(item => item.StartUtc)
            .ThenBy(item => item.EndUtc)
            .ToList();
        var merged = new List<OperationsCalendarInterval>();
        foreach (var interval in ordered)
        {
            if (merged.Count > 0 && interval.StartUtc <= merged[^1].EndUtc)
            {
                if (interval.EndUtc > merged[^1].EndUtc)
                {
                    merged[^1] = merged[^1] with { EndUtc = interval.EndUtc };
                }

                continue;
            }

            merged.Add(interval);
        }

        return merged;
    }

    private static List<OperationsCalendarInterval> IntersectIntervals(
        IReadOnlyList<OperationsCalendarInterval> left,
        IReadOnlyList<OperationsCalendarInterval> right)
    {
        var a = MergeIntervals(left);
        var b = MergeIntervals(right);
        var result = new List<OperationsCalendarInterval>();
        var i = 0;
        var j = 0;
        while (i < a.Count && j < b.Count)
        {
            var start = a[i].StartUtc > b[j].StartUtc ? a[i].StartUtc : b[j].StartUtc;
            var end = a[i].EndUtc < b[j].EndUtc ? a[i].EndUtc : b[j].EndUtc;
            if (end > start)
            {
                result.Add(new OperationsCalendarInterval(start, end));
            }

            if (a[i].EndUtc <= b[j].EndUtc)
            {
                i++;
            }
            else
            {
                j++;
            }
        }

        return MergeIntervals(result);
    }

    private static List<OperationsCalendarInterval> SubtractIntervals(
        IReadOnlyList<OperationsCalendarInterval> bases,
        IReadOnlyList<OperationsCalendarInterval> excluded)
    {
        var result = new List<OperationsCalendarInterval>();
        var orderedExcluded = MergeIntervals(excluded);
        foreach (var baseInterval in MergeIntervals(bases))
        {
            var pieces = new List<OperationsCalendarInterval> { baseInterval };
            foreach (var cut in orderedExcluded)
            {
                var next = new List<OperationsCalendarInterval>();
                foreach (var piece in pieces)
                {
                    if (cut.EndUtc <= piece.StartUtc || cut.StartUtc >= piece.EndUtc)
                    {
                        next.Add(piece);
                        continue;
                    }

                    if (piece.StartUtc < cut.StartUtc)
                    {
                        next.Add(new OperationsCalendarInterval(
                            piece.StartUtc, cut.StartUtc));
                    }

                    if (cut.EndUtc < piece.EndUtc)
                    {
                        next.Add(new OperationsCalendarInterval(
                            cut.EndUtc, piece.EndUtc));
                    }
                }

                pieces = next;
                if (pieces.Count == 0)
                {
                    break;
                }
            }

            result.AddRange(pieces);
        }

        return MergeIntervals(result);
    }

    private static void ValidateCapacity(int capacity, ResourceTypeRecord type)
    {
        if (type.CapacityShape == OperationsResourceCapacityShapes.Quantity)
        {
            if (capacity < 0 || capacity > type.MaxCapacity)
            {
                throw new OperationsValidationException(
                    $"capacity must be between 0 and {type.MaxCapacity} for quantity resources.");
            }

            return;
        }

        if (capacity < 1 || capacity > type.MaxCapacity)
        {
            throw new OperationsValidationException(
                $"capacity must be between 1 and {type.MaxCapacity} for {type.CapacityShape} resources.");
        }
    }

    private static void RequireMaxCapacity(int value)
    {
        if (value < 1 || value > 1000000)
        {
            throw new OperationsValidationException(
                "maxCapacity must be between 1 and 1000000.");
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

    private static string RequireResourceTypeKey(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrWhiteSpace(text)
            || text.Length > MaxResourceTypeKeyLength
            || !char.IsAsciiLetterLower(text[0])
            || text.Any(character =>
                !(char.IsAsciiLetterLower(character)
                    || char.IsAsciiDigit(character)
                    || character is '_' or '-')))
        {
            throw new OperationsValidationException(
                "key must start with a lowercase letter and contain only lowercase letters, digits, '_' or '-'.");
        }

        return text;
    }

    private static string RequireResourceName(string? value)
    {
        var text = value?.Trim();
        if (string.IsNullOrWhiteSpace(text)
            || text.Length > 160
            || text.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                "name is required and must be at most 160 characters without control characters.");
        }

        return text;
    }

    private static string? NormalizeOptionalText(string? value, string name, int maxLength)
    {
        var text = value?.Trim();
        if (string.IsNullOrEmpty(text))
        {
            return null;
        }

        if (text.Length > maxLength || text.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                $"{name} must be at most {maxLength} characters without control characters.");
        }

        return text;
    }

    private static string RequireCapacityShape(string? value)
    {
        var text = value?.Trim();
        if (!OperationsResourceCapacityShapes.IsValid(text))
        {
            throw new OperationsValidationException(
                "capacityShape must be calendar_time, quantity or external_slot.");
        }

        return text!;
    }

    private static string RequireResourceStatus(string? value)
    {
        var text = value?.Trim();
        if (!OperationsResourceStatuses.IsValid(text))
        {
            throw new OperationsValidationException("status must be active or disabled.");
        }

        return text!;
    }

    private static string RequireReservationStatus(string? value)
    {
        var text = value?.Trim();
        if (!OperationsReservationStatuses.IsValid(text))
        {
            throw new OperationsValidationException(
                "status must be held, confirmed, cancelled, fulfilled, no_show or expired.");
        }

        return text!;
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

    private static void EnsureResourceTypeKeyAvailable(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string key,
        string? exceptId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM resource_types
            WHERE organization_id = $organization AND type_key = $key
              AND ($except IS NULL OR resource_type_id <> $except)
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$key", key);
        Add(command, "$except", exceptId);
        if (command.ExecuteScalar() is not null)
        {
            throw new OperationsConflictException(
                "A resource type with this key already exists in the organization.");
        }
    }

    private static ResourceTypeRecord ReadResourceType(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.IsDBNull(4) ? null : reader.GetString(4),
            reader.GetString(5),
            reader.GetInt32(6),
            reader.GetInt32(7),
            reader.GetInt32(8) == 1,
            reader.GetInt32(9),
            reader.GetInt32(10),
            reader.GetInt32(11),
            reader.GetInt32(12),
            ParseTimestamp(reader.GetString(13)),
            ParseTimestamp(reader.GetString(14)));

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

    private static ResourceTypeRecord? LoadResourceTypeRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string resourceTypeId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ResourceTypeColumns}
            FROM resource_types
            WHERE organization_id = $organization AND resource_type_id = $type;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$type", resourceTypeId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadResourceType(reader) : null;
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

    private static void InsertResourceTypeRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ResourceTypeRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO resource_types (
                resource_type_id, organization_id, type_key, name, description,
                capacity_shape, max_capacity, default_capacity,
                allow_same_operation_overlap, default_setup_buffer_seconds,
                default_teardown_buffer_seconds, default_min_gap_seconds,
                version, created_at, updated_at)
            VALUES (
                $id, $organization, $key, $name, $description,
                $shape, $max, $default,
                $same, $setup, $teardown, $gap,
                $version, $created, $updated);
            """;
        Add(command, "$id", record.ResourceTypeId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$key", record.Key);
        Add(command, "$name", record.Name);
        Add(command, "$description", record.Description);
        Add(command, "$shape", record.CapacityShape);
        Add(command, "$max", record.MaxCapacity);
        Add(command, "$default", record.DefaultCapacity);
        Add(command, "$same", record.AllowSameOperationOverlap ? 1 : 0);
        Add(command, "$setup", record.DefaultSetupBufferSeconds);
        Add(command, "$teardown", record.DefaultTeardownBufferSeconds);
        Add(command, "$gap", record.DefaultMinGapSeconds);
        Add(command, "$version", record.Version);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        command.ExecuteNonQuery();
    }

    private static void RemoveResourceTypeRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string resourceTypeId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM resource_types
            WHERE organization_id = $organization AND resource_type_id = $type;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$type", resourceTypeId);
        command.ExecuteNonQuery();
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

    private static ReservationRecord ReadReservation(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetInt32(8),
            ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)),
            ParseTimestamp(reader.GetString(12)),
            reader.GetString(13),
            reader.GetInt32(14),
            reader.IsDBNull(15) ? null : ParseTimestamp(reader.GetString(15)),
            reader.GetInt32(16),
            reader.GetInt32(17),
            reader.GetInt32(18),
            ParseTimestamp(reader.GetString(19)),
            ParseTimestamp(reader.GetString(20)));

    private static ReservationSetRecord? LoadReservationSet(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string reservationSetId)
    {
        ReservationSetRecord? set = null;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = $"""
                SELECT {ReservationSetColumns}
                FROM reservation_sets
                WHERE organization_id = $organization AND reservation_set_id = $set;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$set", reservationSetId);
            using var reader = command.ExecuteReader();
            if (reader.Read())
            {
                set = new ReservationSetRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt32(3),
                    reader.IsDBNull(4) ? null : reader.GetString(4),
                    reader.IsDBNull(5) ? null : reader.GetString(5),
                    reader.IsDBNull(6) ? null : reader.GetString(6),
                    reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)),
                    ParseTimestamp(reader.GetString(8)),
                    ParseTimestamp(reader.GetString(9)),
                    reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)),
                    reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)),
                    reader.IsDBNull(12) ? null : ParseTimestamp(reader.GetString(12)),
                    []);
            }
        }

        if (set is null)
        {
            return null;
        }

        using (var items = connection.CreateCommand())
        {
            items.Transaction = transaction;
            items.CommandText = $"""
                SELECT {ReservationColumns}
                FROM reservations
                WHERE organization_id = $organization AND reservation_set_id = $set
                ORDER BY resource_id, reservation_id;
                """;
            Add(items, "$organization", organizationId);
            Add(items, "$set", reservationSetId);
            using var reader = items.ExecuteReader();
            var rows = new List<ReservationRecord>();
            while (reader.Read())
            {
                rows.Add(ReadReservation(reader));
            }

            return set with { Items = rows };
        }
    }

    private static void InsertReservationSetRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReservationSetRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO reservation_sets (
                reservation_set_id, organization_id, status, version,
                operation_id, commitment_id, work_item_id, hold_expires_at,
                created_at, updated_at, cancelled_at, fulfilled_at, no_show_at)
            VALUES (
                $id, $organization, $status, $version,
                $operation, $commitment, $workItem, $hold,
                $created, $updated, $cancelled, $fulfilled, $noShow);
            """;
        Add(command, "$id", record.ReservationSetId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$status", record.Status);
        Add(command, "$version", record.Version);
        Add(command, "$operation", record.OperationId);
        Add(command, "$commitment", record.CommitmentId);
        Add(command, "$workItem", record.WorkItemId);
        Add(command, "$hold", record.HoldExpiresAt is null
            ? null : Timestamp(record.HoldExpiresAt.Value));
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        Add(command, "$cancelled", record.CancelledAt is null
            ? null : Timestamp(record.CancelledAt.Value));
        Add(command, "$fulfilled", record.FulfilledAt is null
            ? null : Timestamp(record.FulfilledAt.Value));
        Add(command, "$noShow", record.NoShowAt is null
            ? null : Timestamp(record.NoShowAt.Value));
        command.ExecuteNonQuery();
    }

    private static void InsertReservationRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReservationRecord record)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO reservations (
                reservation_id, organization_id, reservation_set_id,
                resource_id, resource_type_id, operation_id, commitment_id,
                work_item_id, quantity, start_at, end_at, blocked_start_at,
                blocked_end_at, status, version, hold_expires_at,
                setup_buffer_seconds, teardown_buffer_seconds,
                min_gap_seconds, created_at, updated_at)
            VALUES (
                $id, $organization, $set,
                $resource, $type, $operation, $commitment,
                $workItem, $quantity, $start, $end, $blockedStart,
                $blockedEnd, $status, $version, $hold,
                $setup, $teardown,
                $gap, $created, $updated);
            """;
        Add(command, "$id", record.ReservationId);
        Add(command, "$organization", record.OrganizationId);
        Add(command, "$set", record.ReservationSetId);
        Add(command, "$resource", record.ResourceId);
        Add(command, "$type", record.ResourceTypeId);
        Add(command, "$operation", record.OperationId);
        Add(command, "$commitment", record.CommitmentId);
        Add(command, "$workItem", record.WorkItemId);
        Add(command, "$quantity", record.Quantity);
        Add(command, "$start", Timestamp(record.StartAt));
        Add(command, "$end", Timestamp(record.EndAt));
        Add(command, "$blockedStart", Timestamp(record.BlockedStartAt));
        Add(command, "$blockedEnd", Timestamp(record.BlockedEndAt));
        Add(command, "$status", record.Status);
        Add(command, "$version", record.Version);
        Add(command, "$hold", record.HoldExpiresAt is null
            ? null : Timestamp(record.HoldExpiresAt.Value));
        Add(command, "$setup", record.SetupBufferSeconds);
        Add(command, "$teardown", record.TeardownBufferSeconds);
        Add(command, "$gap", record.MinGapSeconds);
        Add(command, "$created", Timestamp(record.CreatedAt));
        Add(command, "$updated", Timestamp(record.UpdatedAt));
        command.ExecuteNonQuery();
    }

    private static void RemoveReservationSetRows(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string reservationSetId)
    {
        using (var items = connection.CreateCommand())
        {
            items.Transaction = transaction;
            items.CommandText = """
                DELETE FROM reservations
                WHERE organization_id = $organization AND reservation_set_id = $set;
                """;
            Add(items, "$organization", organizationId);
            Add(items, "$set", reservationSetId);
            items.ExecuteNonQuery();
        }

        using (var set = connection.CreateCommand())
        {
            set.Transaction = transaction;
            set.CommandText = """
                DELETE FROM reservation_sets
                WHERE organization_id = $organization AND reservation_set_id = $set;
                """;
            Add(set, "$organization", organizationId);
            Add(set, "$set", reservationSetId);
            set.ExecuteNonQuery();
        }
    }

    private sealed record PreparedReservation(
        ResourceRecord Resource,
        int Quantity,
        DateTimeOffset StartAt,
        DateTimeOffset EndAt,
        DateTimeOffset BlockedStartAt,
        DateTimeOffset BlockedEndAt);

    private sealed record BlockingReservation(
        ResourceBlockingReservationRecord Record,
        DateTimeOffset OccupiedStartUtc,
        DateTimeOffset OccupiedEndUtc);
}
