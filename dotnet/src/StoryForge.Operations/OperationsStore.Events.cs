using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    /// <summary>
    /// Appends one immutable business event. A duplicate event key in the same
    /// organization is discarded and increments the duplicate counter; it never
    /// inserts a second row.
    /// </summary>
    internal static string? InsertBusinessEvent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string eventType,
        string subjectType,
        string subjectId,
        string source,
        string? correlationId,
        string eventKey,
        string payloadJson,
        DateTimeOffset occurredAt,
        DateTimeOffset? createdAt = null,
        bool countDuplicates = true)
    {
        if (!BusinessEventTypes.IsValid(eventType))
        {
            throw new OperationsValidationException(
                $"Business event type '{eventType}' is not in the approved registry.");
        }

        if (!BusinessEventSources.IsValid(source))
        {
            throw new OperationsValidationException(
                $"Business event source '{source}' is not valid.");
        }

        RequireEventReference(subjectType, "subjectType");
        RequireEventReference(subjectId, "subjectId");
        RequireEventKey(eventKey);
        if (correlationId is not null && correlationId.Length > 256)
        {
            throw new OperationsValidationException(
                "correlationId is too long for a business event.");
        }

        BusinessEventPayloadValidator.Validate(payloadJson);
        var eventId = OperationsIds.NewBusinessEvent();
        var recordedAt = createdAt ?? DateTimeOffset.UtcNow;
        using (var insert = connection.CreateCommand())
        {
            insert.Transaction = transaction;
            insert.CommandText = """
                INSERT INTO business_events (
                    event_id, organization_id, event_type, subject_type,
                    subject_id, source, correlation_id, event_key,
                    payload_json, occurred_at, created_at)
                VALUES (
                    $event, $organization, $eventType, $subjectType,
                    $subject, $source, $correlation, $key,
                    $payload, $occurred, $created)
                ON CONFLICT(organization_id, event_key) DO NOTHING;
                """;
            Add(insert, "$event", eventId);
            Add(insert, "$organization", organizationId);
            Add(insert, "$eventType", eventType);
            Add(insert, "$subjectType", subjectType);
            Add(insert, "$subject", subjectId);
            Add(insert, "$source", source);
            Add(insert, "$correlation", correlationId);
            Add(insert, "$key", eventKey);
            Add(insert, "$payload", payloadJson);
            Add(insert, "$occurred", Timestamp(occurredAt));
            Add(insert, "$created", Timestamp(recordedAt));
            if (insert.ExecuteNonQuery() == 1)
            {
                return eventId;
            }
        }

        if (!countDuplicates)
        {
            return null;
        }

        using (var duplicate = connection.CreateCommand())
        {
            duplicate.Transaction = transaction;
            duplicate.CommandText = """
                INSERT INTO business_event_duplicates (
                    organization_id, event_key, event_type, duplicate_count,
                    first_duplicate_at, last_duplicate_at)
                VALUES (
                    $organization, $key, $eventType, 1, $now, $now)
                ON CONFLICT(organization_id, event_key) DO UPDATE SET
                    duplicate_count = duplicate_count + 1,
                    last_duplicate_at = excluded.last_duplicate_at;
                """;
            Add(duplicate, "$organization", organizationId);
            Add(duplicate, "$key", eventKey);
            Add(duplicate, "$eventType", eventType);
            Add(duplicate, "$now", Timestamp(recordedAt));
            duplicate.ExecuteNonQuery();
        }

        return null;
    }

    /// <summary>
    /// Counts a duplicate delivery for an existing event key without inserting
    /// a row. Used when the run inbox discards a replayed observation.
    /// </summary>
    internal static void CountBusinessEventDuplicateIfExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string eventKey,
        string eventType,
        DateTimeOffset now)
    {
        using var duplicate = connection.CreateCommand();
        duplicate.Transaction = transaction;
        duplicate.CommandText = """
            INSERT INTO business_event_duplicates (
                organization_id, event_key, event_type, duplicate_count,
                first_duplicate_at, last_duplicate_at)
            SELECT $organization, $key, $eventType, 1, $now, $now
            WHERE EXISTS (
                SELECT 1 FROM business_events
                WHERE organization_id = $organization AND event_key = $key)
            ON CONFLICT(organization_id, event_key) DO UPDATE SET
                duplicate_count = duplicate_count + 1,
                last_duplicate_at = excluded.last_duplicate_at;
            """;
        Add(duplicate, "$organization", organizationId);
        Add(duplicate, "$key", eventKey);
        Add(duplicate, "$eventType", eventType);
        Add(duplicate, "$now", Timestamp(now));
        duplicate.ExecuteNonQuery();
    }

    /// <summary>
    /// Organization-scoped business event query, oldest first by append
    /// sequence. The cursor is the opaque encoding of the last returned
    /// sequence; pass it back to read the next newer page.
    /// </summary>
    public BusinessEventPageRecord ListBusinessEventsPage(
        string organizationId,
        string? eventType = null,
        string? subjectType = null,
        string? subjectId = null,
        string? source = null,
        DateTimeOffset? occurredAfter = null,
        DateTimeOffset? occurredBefore = null,
        long? afterSequence = null,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        var cleanType = OptionalEventFilter(eventType, "type");
        var cleanSubjectType = OptionalEventFilter(subjectType, "subjectType");
        var cleanSubjectId = OptionalEventFilter(subjectId, "subjectId");
        var cleanSource = OptionalEventFilter(source, "source");
        if (cleanSource is not null && !BusinessEventSources.IsValid(cleanSource))
        {
            throw new OperationsValidationException(
                $"source '{cleanSource}' is not a valid business event source.");
        }

        if (occurredAfter is not null
            && occurredBefore is not null
            && occurredAfter > occurredBefore)
        {
            throw new OperationsValidationException(
                "occurredAfter must not be later than occurredBefore.");
        }

        if (afterSequence is not null && afterSequence < 0)
        {
            throw new OperationsValidationException(
                "afterSequence must not be negative.");
        }

        var boundedLimit = Math.Clamp(limit, 1, 200);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT sequence, event_id, organization_id, event_type,
                       subject_type, subject_id, source, correlation_id,
                       event_key, payload_json, occurred_at, created_at
                FROM business_events
                WHERE organization_id = $organization
                  AND ($type IS NULL OR event_type = $type)
                  AND ($subjectType IS NULL OR subject_type = $subjectType)
                  AND ($subjectId IS NULL OR subject_id = $subjectId)
                  AND ($source IS NULL OR source = $source)
                  AND ($after IS NULL OR sequence > $after)
                  AND ($occurredAfter IS NULL OR occurred_at >= $occurredAfter)
                  AND ($occurredBefore IS NULL OR occurred_at <= $occurredBefore)
                ORDER BY sequence
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$type", cleanType);
            Add(command, "$subjectType", cleanSubjectType);
            Add(command, "$subjectId", cleanSubjectId);
            Add(command, "$source", cleanSource);
            Add(command, "$after", afterSequence);
            Add(command, "$occurredAfter",
                occurredAfter is null ? null : Timestamp(occurredAfter.Value));
            Add(command, "$occurredBefore",
                occurredBefore is null ? null : Timestamp(occurredBefore.Value));
            Add(command, "$limit", boundedLimit + 1);
            using var reader = command.ExecuteReader();
            var items = new List<BusinessEventRecord>();
            while (reader.Read())
            {
                items.Add(ReadBusinessEvent(reader));
            }

            if (items.Count <= boundedLimit)
            {
                return new BusinessEventPageRecord(items, null);
            }

            var page = items.GetRange(0, boundedLimit);
            return new BusinessEventPageRecord(
                page,
                BusinessEventCursor.Encode(page[^1].Sequence));
        }
    }

    public IReadOnlyList<BusinessEventRecord> ListBusinessEvents(
        string organizationId,
        string? eventType = null,
        string? subjectType = null,
        string? subjectId = null,
        string? source = null,
        DateTimeOffset? occurredAfter = null,
        DateTimeOffset? occurredBefore = null,
        long? afterSequence = null,
        int limit = 200) =>
        ListBusinessEventsPage(
                organizationId,
                eventType,
                subjectType,
                subjectId,
                source,
                occurredAfter,
                occurredBefore,
                afterSequence,
                limit)
            .Items;

    public IReadOnlyList<BusinessEventDuplicateRecord> ListBusinessEventDuplicates(
        string organizationId,
        string? eventKey = null)
    {
        RequireOrganization(organizationId);
        var cleanKey = OptionalEventFilter(eventKey, "eventKey");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, event_key, event_type,
                       duplicate_count, first_duplicate_at, last_duplicate_at
                FROM business_event_duplicates
                WHERE organization_id = $organization
                  AND ($key IS NULL OR event_key = $key)
                ORDER BY event_key;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", cleanKey);
            using var reader = command.ExecuteReader();
            var items = new List<BusinessEventDuplicateRecord>();
            while (reader.Read())
            {
                items.Add(new BusinessEventDuplicateRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetInt64(3),
                    ParseTimestamp(reader.GetString(4)),
                    ParseTimestamp(reader.GetString(5))));
            }

            return items;
        }
    }

    public long GetBusinessEventDuplicateCount(string organizationId, string eventKey)
    {
        RequireOrganization(organizationId);
        RequireEventKey(eventKey);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT duplicate_count FROM business_event_duplicates
                WHERE organization_id = $organization AND event_key = $key;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", eventKey);
            return command.ExecuteScalar() is long count ? count : 0;
        }
    }

    internal static void DeleteBusinessEventForTimeline(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string timelineId,
        string eventType)
    {
        SetBusinessEventMaintenance(connection, transaction, true);
        try
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                DELETE FROM business_events
                WHERE organization_id = $organization AND event_key = $key;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", $"cmd:{timelineId}:0:{eventType}");
            command.ExecuteNonQuery();
        }
        finally
        {
            SetBusinessEventMaintenance(connection, transaction, false);
        }
    }

    internal static void SetBusinessEventMaintenance(
        SqliteConnection connection,
        SqliteTransaction transaction,
        bool enabled)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = enabled
            ? "INSERT OR IGNORE INTO business_event_maintenance (singleton) VALUES (1);"
            : "DELETE FROM business_event_maintenance WHERE singleton = 1;";
        command.ExecuteNonQuery();
    }

    private static BusinessEventRecord ReadBusinessEvent(SqliteDataReader reader) =>
        new(
            reader.GetInt64(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.IsDBNull(7) ? null : reader.GetString(7),
            reader.GetString(8),
            reader.GetString(9),
            ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)));

    private static string? ExtractCorrelationId(string metadataJson)
    {
        try
        {
            using var document = JsonDocument.Parse(metadataJson);
            if (document.RootElement.ValueKind != JsonValueKind.Object)
            {
                return null;
            }

            foreach (var name in new[] { "correlationId", "requestKey", "outboxId" })
            {
                if (document.RootElement.TryGetProperty(name, out var value)
                    && value.ValueKind == JsonValueKind.String
                    && !string.IsNullOrWhiteSpace(value.GetString()))
                {
                    return value.GetString();
                }
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static string? OptionalEventFilter(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var clean = value.Trim();
        if (clean.Length > 128
            || clean.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException($"{name} is invalid.");
        }

        return clean;
    }

    private static void RequireEventReference(string value, string name)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 128
            || value.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException($"{name} is invalid.");
        }
    }

    private static void RequireEventKey(string value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 256
            || value.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new OperationsValidationException("eventKey is invalid.");
        }
    }
}
