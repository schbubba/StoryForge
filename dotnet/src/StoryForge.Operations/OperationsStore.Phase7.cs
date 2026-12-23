using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public static class SavedViewTypes
{
    public static readonly IReadOnlyList<string> All =
    [
        "today",
        "overdue",
        "work_items",
        "queues",
        "operations",
        "commitments",
        "resources",
        "reservations",
        "events",
    ];

    public static bool IsValid(string? value) =>
        value is not null && All.Contains(value, StringComparer.Ordinal);
}

public sealed record SavedViewRecord(
    string ViewId,
    string OrganizationId,
    string OwnerUserId,
    string Name,
    string ViewType,
    JsonElement Filters,
    JsonElement Display,
    bool Shared,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record SavedViewWriteInput(
    string? Name,
    string? ViewType,
    JsonElement? Filters,
    JsonElement? Display,
    bool? Shared);

public sealed record OperationsPhase7Counts(
    int DueToday,
    int OverdueWorkItems,
    int OpenWorkItems,
    int AtRiskCommitments,
    int BreachedCommitments,
    int WaitingDecisions,
    int FailedRuleRuns,
    int FailedIntegrationActions,
    int ReservationConflicts,
    int UnclaimedQueueWork,
    int FailedLinkedRuns);

public sealed record OperationsAgingRowRecord(
    string Bucket,
    int OpenWorkItems,
    int OverdueWorkItems);

public sealed record OperationsQueueSummaryRecord(
    string QueueId,
    string Name,
    int OpenWorkItems,
    int OverdueWorkItems,
    int WaitingDecisions);

public sealed record OperationsPhase7Metrics(
    OperationsPhase7Counts Counts,
    IReadOnlyList<OperationsAgingRowRecord> Aging,
    IReadOnlyList<OperationsQueueSummaryRecord> ByQueue);

public sealed record RelatedOperationRecord(
    string OperationId,
    string Title,
    string State,
    string Relation,
    string LinkId);

public sealed record OperationsExportData(
    IReadOnlyList<string> Columns,
    IReadOnlyList<Dictionary<string, object?>> Rows,
    bool Truncated);

public sealed partial class OperationsStore
{
    private const string SavedViewColumns = """
        view_id, organization_id, owner_user_id, name, view_type,
        filters_json, display_json, shared, version, created_at, updated_at
        """;

    public IReadOnlyList<SavedViewRecord> ListSavedViews(
        string organizationId,
        string ownerUserId,
        string? viewType = null)
    {
        RequireOrganization(organizationId);
        var cleanOwner = OptionalIdentifier(ownerUserId, "ownerUserId");
        var cleanType = string.IsNullOrWhiteSpace(viewType)
            ? null
            : viewType.Trim().ToLowerInvariant();
        if (cleanType is not null && !SavedViewTypes.IsValid(cleanType))
        {
            throw new OperationsValidationException("viewType is not valid.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {SavedViewColumns}
                FROM operations_saved_views
                WHERE organization_id = $organization
                  AND (owner_user_id = $owner OR shared = 1)
                  AND ($viewType IS NULL OR view_type = $viewType)
                ORDER BY updated_at DESC, view_id
                LIMIT 100;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$owner", cleanOwner);
            Add(command, "$viewType", cleanType);
            using var reader = command.ExecuteReader();
            var rows = new List<SavedViewRecord>();
            while (reader.Read())
            {
                rows.Add(ReadSavedView(reader));
            }

            return rows;
        }
    }

    public SavedViewRecord? GetSavedView(string organizationId, string viewId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(viewId, "viewId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadSavedViewRow(connection, null, organizationId, viewId);
        }
    }

    public SavedViewRecord CreateSavedView(
        string organizationId,
        string ownerUserId,
        SavedViewWriteInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var owner = OptionalIdentifier(ownerUserId, "ownerUserId")!;
        var name = RequireSavedViewName(input.Name);
        var viewType = RequireSavedViewType(input.ViewType);
        var filters = NormalizeJsonObject(input.Filters, "filters");
        var display = NormalizeJsonObject(input.Display, "display");
        var shared = input.Shared ?? false;
        var viewId = OperationsIds.NewSavedView();
        var version = 1;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                INSERT INTO operations_saved_views (
                    organization_id, view_id, owner_user_id, name, view_type,
                    filters_json, display_json, shared, version, created_at, updated_at)
                VALUES (
                    $organization, $id, $owner, $name, $viewType,
                    $filters, $display, $shared, 1, $created, $updated);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", viewId);
            Add(command, "$owner", owner);
            Add(command, "$name", name);
            Add(command, "$viewType", viewType);
            Add(command, "$filters", filters);
            Add(command, "$display", display);
            Add(command, "$shared", shared ? 1 : 0);
            Add(command, "$created", Timestamp(now));
            Add(command, "$updated", Timestamp(now));
            command.ExecuteNonQuery();
            return new SavedViewRecord(
                viewId,
                organizationId,
                owner,
                name,
                viewType,
                ParseJson(filters),
                ParseJson(display),
                shared,
                version,
                now,
                now);
        }
    }

    public SavedViewRecord? UpdateSavedView(
        string organizationId,
        string viewId,
        string ownerUserId,
        SavedViewWriteInput input,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(viewId, "viewId");
        var owner = OptionalIdentifier(ownerUserId, "ownerUserId")!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadSavedViewRow(connection, transaction, organizationId, viewId);
            if (current is null
                || !string.Equals(current.OwnerUserId, owner, StringComparison.Ordinal))
            {
                return null;
            }

            var name = input.Name is null ? current.Name : RequireSavedViewName(input.Name);
            var viewType = input.ViewType is null ? current.ViewType : RequireSavedViewType(input.ViewType);
            var filters = input.Filters is null
                ? SerializeElement(current.Filters)
                : NormalizeJsonObject(input.Filters, "filters");
            var display = input.Display is null
                ? SerializeElement(current.Display)
                : NormalizeJsonObject(input.Display, "display");
            var shared = input.Shared ?? current.Shared;
            var version = current.Version + 1;
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    UPDATE operations_saved_views
                    SET name = $name, view_type = $viewType,
                        filters_json = $filters, display_json = $display,
                        shared = $shared, version = $version, updated_at = $updated
                    WHERE organization_id = $organization AND view_id = $id
                      AND owner_user_id = $owner;
                    """;
                Add(command, "$name", name);
                Add(command, "$viewType", viewType);
                Add(command, "$filters", filters);
                Add(command, "$display", display);
                Add(command, "$shared", shared ? 1 : 0);
                Add(command, "$version", version);
                Add(command, "$updated", Timestamp(now));
                Add(command, "$organization", organizationId);
                Add(command, "$id", viewId);
                Add(command, "$owner", owner);
                command.ExecuteNonQuery();
            }

            transaction.Commit();
            return new SavedViewRecord(
                viewId,
                organizationId,
                owner,
                name,
                viewType,
                ParseJson(filters),
                ParseJson(display),
                shared,
                version,
                current.CreatedAt,
                now);
        }
    }

    public bool DeleteSavedView(
        string organizationId,
        string viewId,
        string ownerUserId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(viewId, "viewId");
        var owner = OptionalIdentifier(ownerUserId, "ownerUserId")!;
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DELETE FROM operations_saved_views
                WHERE organization_id = $organization AND view_id = $id
                  AND owner_user_id = $owner;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", viewId);
            Add(command, "$owner", owner);
            return command.ExecuteNonQuery() == 1;
        }
    }

    public OperationsPhase7Metrics GetPhase7Metrics(
        string organizationId,
        DateTimeOffset asOf,
        DateTimeOffset dayStart,
        DateTimeOffset dayEnd)
    {
        RequireOrganization(organizationId);
        var instant = asOf.ToUniversalTime();
        var items = new List<(DateTimeOffset CreatedAt, DateTimeOffset? DueAt, bool Overdue)>();
        int waitingDecisions;
        int failedRuleRuns;
        int failedIntegrationActions;
        int reservationConflicts;
        int unclaimedQueueWork;
        int failedLinkedRuns;
        lock (_gate)
        {
            using var connection = Open();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT status, created_at, due_at
                    FROM work_items
                    WHERE organization_id = $organization;
                    """;
                Add(command, "$organization", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var status = reader.GetString(0);
                    var createdAt = ParseTimestamp(reader.GetString(1));
                    DateTimeOffset? dueAt = reader.IsDBNull(2)
                        ? null
                        : ParseTimestamp(reader.GetString(2));
                    var open = status is not ("done" or "cancelled");
                    if (!open)
                    {
                        continue;
                    }

                    var itemOverdue = dueAt is not null && dueAt.Value < instant;
                    if (createdAt > instant)
                    {
                        createdAt = instant;
                    }

                    items.Add((createdAt, dueAt, itemOverdue));
                }
            }

            waitingDecisions = ScalarCount(connection, """
                SELECT COUNT(*) FROM work_item_decisions
                WHERE organization_id = $organization AND status = 'open';
                """, organizationId);
            failedRuleRuns = ScalarCount(connection, """
                SELECT COUNT(*) FROM rule_runs
                WHERE organization_id = $organization AND status = 'failed';
                """, organizationId);
            failedIntegrationActions = ScalarCount(connection, """
                SELECT COUNT(*) FROM integration_action_outbox
                WHERE organization_id = $organization AND status IN ('failed', 'unknown');
                """, organizationId);
            unclaimedQueueWork = ScalarCount(connection, """
                SELECT COUNT(*) FROM work_items
                WHERE organization_id = $organization
                  AND queue_id IS NOT NULL AND status = 'open' AND assignee_id IS NULL;
                """, organizationId);
            failedLinkedRuns = ScalarCount(connection, """
                SELECT COUNT(DISTINCT l.target_id)
                FROM operation_links AS l
                JOIN operation_run_states AS s
                  ON s.organization_id = l.organization_id AND s.run_id = l.target_id
                WHERE l.organization_id = $organization
                  AND l.target_type = 'run' AND s.status = 'failed';
                """, organizationId);
            reservationConflicts = ScalarCount(connection, """
                SELECT COUNT(DISTINCT a.reservation_id)
                FROM reservations AS a
                JOIN reservations AS b
                  ON b.organization_id = a.organization_id
                 AND b.resource_id = a.resource_id
                 AND b.reservation_id <> a.reservation_id
                 AND b.status IN ('held', 'confirmed')
                 AND a.blocked_start_at < b.blocked_end_at
                 AND a.blocked_end_at > b.blocked_start_at
                WHERE a.organization_id = $organization
                  AND a.status IN ('held', 'confirmed');
                """, organizationId);
        }

        var dueToday = items.Count(item =>
            item.DueAt is not null && item.DueAt >= dayStart && item.DueAt < dayEnd);
        var overdue = items.Count(item => item.Overdue);
        var atRisk = GetAtRiskView(organizationId, instant);
        var atRiskCount = atRisk.Items.Count(item => item.RiskStatus == "at_risk");
        var breachedCount = atRisk.Items.Count(item => item.RiskStatus == "breached");
        var bottlenecks = GetBottleneckView(organizationId, instant);
        var counts = new OperationsPhase7Counts(
            dueToday,
            overdue,
            items.Count,
            atRiskCount,
            breachedCount,
            waitingDecisions,
            failedRuleRuns,
            failedIntegrationActions,
            reservationConflicts,
            unclaimedQueueWork,
            failedLinkedRuns);
        var aging = BuildAging(items, instant);
        var byQueue = bottlenecks.Queues
            .Select(queue => new OperationsQueueSummaryRecord(
                queue.QueueId,
                queue.Name,
                queue.OpenItems,
                queue.OverdueItems,
                queue.WaitingDecisions))
            .ToArray();
        return new OperationsPhase7Metrics(counts, aging, byQueue);
    }

    public IReadOnlyList<RelatedOperationRecord> ListRelatedOperations(
        string organizationId,
        string targetType,
        string targetId)
    {
        RequireOrganization(organizationId);
        var cleanType = targetType.Trim().ToLowerInvariant();
        if (cleanType is not ("run" or "artifact" or "project"))
        {
            throw new OperationsValidationException(
                "targetType must be run, artifact or project.");
        }

        var cleanId = targetId.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(cleanId, 160))
        {
            throw new OperationsValidationException("targetId is not valid.");
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT o.operation_id, o.title, o.state, l.relation, l.link_id
                FROM operation_links AS l
                JOIN operations AS o
                  ON o.organization_id = l.organization_id
                 AND o.operation_id = l.operation_id
                WHERE l.organization_id = $organization
                  AND l.operation_id IS NOT NULL
                  AND l.target_type = $type
                  AND l.target_id = $target
                ORDER BY o.title COLLATE NOCASE, l.link_id
                LIMIT 50;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$type", cleanType);
            Add(command, "$target", cleanId);
            using var reader = command.ExecuteReader();
            var rows = new List<RelatedOperationRecord>();
            while (reader.Read())
            {
                rows.Add(new RelatedOperationRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.GetString(3),
                    reader.GetString(4)));
            }

            return rows;
        }
    }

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

    private static IReadOnlyList<OperationsAgingRowRecord> BuildAging(
        IReadOnlyList<(DateTimeOffset CreatedAt, DateTimeOffset? DueAt, bool Overdue)> items,
        DateTimeOffset asOf)
    {
        var buckets = new (string Name, double MinHours, double MaxHours)[]
        {
            ("0-24h", 0, 24),
            ("1-3d", 24, 72),
            ("3-7d", 72, 168),
            ("over_7d", 168, double.MaxValue),
        };
        return buckets.Select(bucket =>
        {
            var matching = items.Where(item =>
            {
                var hours = (asOf - item.CreatedAt).TotalHours;
                return hours >= bucket.MinHours && hours < bucket.MaxHours;
            }).ToArray();
            return new OperationsAgingRowRecord(
                bucket.Name,
                matching.Length,
                matching.Count(item => item.Overdue));
        }).ToArray();
    }

    private static int ScalarCount(
        SqliteConnection connection,
        string sql,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        Add(command, "$organization", organizationId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static SavedViewRecord ReadSavedView(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            ParseJson(reader.GetString(5)),
            ParseJson(reader.GetString(6)),
            reader.GetInt64(7) == 1,
            reader.GetInt32(8),
            ParseTimestamp(reader.GetString(9)),
            ParseTimestamp(reader.GetString(10)));

    private static SavedViewRecord? ReadSavedViewRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string viewId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {SavedViewColumns}
            FROM operations_saved_views
            WHERE organization_id = $organization AND view_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", viewId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadSavedView(reader) : null;
    }

    private static string RequireSavedViewName(string? value)
    {
        var name = value?.Trim();
        if (string.IsNullOrWhiteSpace(name) || name.Length > 120 || name.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                "name is required and must be at most 120 characters.");
        }

        return name;
    }

    private static string RequireSavedViewType(string? value)
    {
        var type = value?.Trim().ToLowerInvariant();
        if (!SavedViewTypes.IsValid(type))
        {
            throw new OperationsValidationException("viewType is not valid.");
        }

        return type!;
    }

    private static string NormalizeJsonObject(JsonElement? value, string name)
    {
        if (value is null || value.Value.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
        {
            return "{}";
        }

        if (value.Value.ValueKind != JsonValueKind.Object)
        {
            throw new OperationsValidationException($"{name} must be a JSON object.");
        }

        var json = value.Value.GetRawText();
        if (json.Length > 4096)
        {
            throw new OperationsValidationException($"{name} is too large.");
        }

        return json;
    }

    private static string SerializeElement(JsonElement value) => value.GetRawText();

    private static JsonElement ParseJson(string value)
    {
        using var document = JsonDocument.Parse(value);
        return document.RootElement.Clone();
    }
}
