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
}
