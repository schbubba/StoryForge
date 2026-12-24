using System.Text.Json;

namespace StoryForge.Operations;

public sealed record OperationsExportData(
    IReadOnlyList<string> Columns,
    IReadOnlyList<Dictionary<string, object?>> Rows,
    bool Truncated);

public sealed partial class OperationsStore
{
    public OperationsExportData ExportPhase7Rows(
        string organizationId,
        string dataset,
        DateTimeOffset? from,
        DateTimeOffset? to,
        int limit)
    {
        RequireOrganization(organizationId);
        var cleanDataset = dataset.Trim().ToLowerInvariant();
        if (cleanDataset is not ("operations" or "work_items" or "commitments"
            or "reservations" or "resources" or "events"))
        {
            throw new OperationsValidationException(
                "dataset must be operations, work_items, commitments, reservations, resources or events.");
        }

        if (limit is < 1 or > 5000)
        {
            throw new OperationsValidationException("limit must be between 1 and 5000.");
        }

        if (from is not null && to is not null && to <= from)
        {
            throw new OperationsValidationException("to must be after from.");
        }

        var columns = ExportColumns(cleanDataset);
        var rows = new List<Dictionary<string, object?>>();
        var truncated = false;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = ExportSql(cleanDataset);
            Add(command, "$organization", organizationId);
            Add(command, "$from", from is null ? null : Timestamp(from.Value.ToUniversalTime()));
            Add(command, "$to", to is null ? null : Timestamp(to.Value.ToUniversalTime()));
            Add(command, "$limit", limit + 1);
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                if (rows.Count == limit)
                {
                    truncated = true;
                    break;
                }

                var row = new Dictionary<string, object?>(StringComparer.Ordinal);
                foreach (var column in columns)
                {
                    var ordinal = reader.GetOrdinal(column);
                    object? value = reader.IsDBNull(ordinal)
                        ? null
                        : reader.GetValue(ordinal);
                    if (cleanDataset == "events" && column == "payload")
                    {
                        value = SafeEventPayload(value as string);
                    }

                    row[column] = value;
                }

                rows.Add(row);
            }
        }

        return new OperationsExportData(columns, rows, truncated);
    }

    private static string ExportSql(string dataset) => dataset switch
    {
        "operations" => """
            SELECT operation_id, operation_type_key, operation_type_version,
                   state, priority, outcome_code, created_at, updated_at, closed_at
            FROM operations
            WHERE organization_id = $organization
              AND ($from IS NULL OR updated_at >= $from)
              AND ($to IS NULL OR updated_at < $to)
            ORDER BY updated_at DESC, operation_id
            LIMIT $limit;
            """,
        "work_items" => """
            SELECT work_item_id, operation_id, queue_id, kind, status,
                   priority, assignee_type, due_at, created_at, updated_at,
                   completed_at, cancelled_at
            FROM work_items
            WHERE organization_id = $organization
              AND ($from IS NULL OR updated_at >= $from)
              AND ($to IS NULL OR updated_at < $to)
            ORDER BY updated_at DESC, work_item_id
            LIMIT $limit;
            """,
        "commitments" => """
            SELECT commitment_id, operation_id, kind, state, due_at,
                   service_window_start, service_window_end, time_zone, created_at, updated_at
            FROM commitments
            WHERE organization_id = $organization
              AND ($from IS NULL OR updated_at >= $from)
              AND ($to IS NULL OR updated_at < $to)
            ORDER BY updated_at DESC, commitment_id
            LIMIT $limit;
            """,
        "reservations" => """
            SELECT reservation_set_id, reservation_id, resource_id, resource_type_id,
                   operation_id, commitment_id, quantity, start_at, end_at, status,
                   created_at, updated_at
            FROM reservations
            WHERE organization_id = $organization
              AND ($from IS NULL OR updated_at >= $from)
              AND ($to IS NULL OR updated_at < $to)
            ORDER BY updated_at DESC, reservation_id
            LIMIT $limit;
            """,
        "resources" => """
            SELECT resource_id, resource_type_id, status, time_zone,
                   capacity, created_at, updated_at
            FROM resources
            WHERE organization_id = $organization
              AND ($from IS NULL OR updated_at >= $from)
              AND ($to IS NULL OR updated_at < $to)
            ORDER BY name COLLATE NOCASE, resource_id
            LIMIT $limit;
            """,
        _ => """
            SELECT sequence, event_id, event_type, subject_type, subject_id,
                   source, correlation_id, payload_json AS payload, occurred_at
            FROM business_events
            WHERE organization_id = $organization
              AND ($from IS NULL OR occurred_at >= $from)
              AND ($to IS NULL OR occurred_at < $to)
            ORDER BY sequence DESC
            LIMIT $limit;
            """,
    };

    private static IReadOnlyList<string> ExportColumns(string dataset) => dataset switch
    {
        "operations" =>
        [
            "operation_id", "operation_type_key", "operation_type_version",
            "state", "priority", "outcome_code", "created_at", "updated_at", "closed_at",
        ],
        "work_items" =>
        [
            "work_item_id", "operation_id", "queue_id", "kind", "status",
            "priority", "assignee_type", "due_at", "created_at", "updated_at",
            "completed_at", "cancelled_at",
        ],
        "commitments" =>
        [
            "commitment_id", "operation_id", "kind", "state", "due_at",
            "service_window_start", "service_window_end", "time_zone", "created_at", "updated_at",
        ],
        "reservations" =>
        [
            "reservation_set_id", "reservation_id", "resource_id", "resource_type_id",
            "operation_id", "commitment_id", "quantity", "start_at", "end_at", "status",
            "created_at", "updated_at",
        ],
        "resources" =>
        [
            "resource_id", "resource_type_id", "status", "time_zone",
            "capacity", "created_at", "updated_at",
        ],
        _ =>
        [
            "sequence", "event_id", "event_type", "subject_type", "subject_id",
            "source", "correlation_id", "payload", "occurred_at",
        ],
    };

    private static string? SafeEventPayload(string? payload)
    {
        if (string.IsNullOrWhiteSpace(payload))
        {
            return payload;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            var sanitized = ScrubPersonal(ToObject(document.RootElement));
            var json = JsonSerializer.Serialize(sanitized, OperationsJson.Options);
            return json.Length <= 2048 ? json : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static object? ScrubPersonal(object? value)
    {
        if (value is Dictionary<string, object?> dictionary)
        {
            var clean = new Dictionary<string, object?>(StringComparer.Ordinal);
            foreach (var pair in dictionary)
            {
                if (IsPersonalKey(pair.Key))
                {
                    continue;
                }

                clean[pair.Key] = ScrubPersonal(pair.Value);
            }

            return clean;
        }

        if (value is List<object?> list)
        {
            return list.Select(ScrubPersonal).ToList();
        }

        return value;
    }

    private static object? ToObject(JsonElement element) => element.ValueKind switch
    {
        JsonValueKind.Object => element.EnumerateObject()
            .GroupBy(property => property.Name, StringComparer.Ordinal)
            .ToDictionary(
                group => group.Key,
                group => ToObject(group.Last().Value),
                StringComparer.Ordinal),
        JsonValueKind.Array => element.EnumerateArray().Select(ToObject).ToList(),
        JsonValueKind.String => element.GetString(),
        JsonValueKind.Number => element.TryGetInt64(out var integer) ? integer : element.GetDouble(),
        JsonValueKind.True => true,
        JsonValueKind.False => false,
        _ => null,
    };

    private static bool IsPersonalKey(string key)
    {
        var normalized = key.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();
        return normalized.Contains("email", StringComparison.Ordinal)
            || normalized.Contains("phone", StringComparison.Ordinal)
            || normalized.Contains("mobile", StringComparison.Ordinal)
            || normalized.Contains("address", StringComparison.Ordinal)
            || normalized.Contains("ssn", StringComparison.Ordinal)
            || normalized.Contains("dateofbirth", StringComparison.Ordinal)
            || normalized.Contains("nationalid", StringComparison.Ordinal)
            || normalized.Contains("personal", StringComparison.Ordinal)
            || normalized.Contains("contactname", StringComparison.Ordinal)
            || normalized.Contains("coordinator", StringComparison.Ordinal)
            || normalized.Contains("assignee", StringComparison.Ordinal);
    }
}
