using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record CalendarReservationOverlayRecord(
    ReservationRecord Reservation,
    string? ResourceName);

public sealed record CalendarTriggerOverlayRecord(
    RuleTriggerRecord Trigger,
    string RuleName);

/// <summary>
/// Bounded, read-only queries used by the host calendar overlay providers.
/// These methods always scope to one organization and one explicit instant
/// window. They never mutate operational records.
/// </summary>
public sealed partial class OperationsStore
{
    public IReadOnlyList<CommitmentRecord> ListCalendarCommitments(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        string? operationId = null,
        int limit = 2000)
    {
        RequireOrganization(organizationId);
        var window = RequireCalendarWindow(fromInclusive, toExclusive);
        var bounded = Math.Clamp(limit, 1, 5000);
        var operation = NormalizeOptionalId(operationId, "operationId");
        var anchorFloor = window.From.AddDays(
            -(OperationsCalendarResolver.HorizonDays + 2));
        lock (_gate)
        {
            using var connection = Open();
            var rows = new List<CommitmentRecord>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = $"""
                    SELECT {CommitmentRowColumns}
                    FROM commitments
                    WHERE organization_id = $organization
                      AND state NOT IN ('fulfilled', 'cancelled')
                      AND ($operation IS NULL OR operation_id = $operation)
                      AND (
                        (service_window_start IS NOT NULL
                         AND service_window_start < $to
                         AND service_window_end > $from)
                        OR (service_window_start IS NULL
                         AND COALESCE(deadline_kind, 'fixed')
                             NOT IN ('business_days', 'business_hours')
                         AND due_at IS NOT NULL
                         AND due_at >= $from AND due_at < $to)
                      )
                    ORDER BY COALESCE(service_window_start, due_at, deadline_anchor_at),
                             commitment_id
                    LIMIT $limit;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$operation", operation);
                Add(command, "$from", Timestamp(window.From));
                Add(command, "$to", Timestamp(window.To));
                Add(command, "$limit", bounded);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    rows.Add(ReadCommitment(reader));
                }
            }

            var matched = rows
                .Select(item => EnrichCommitment(connection, null, item))
                .Where(item => CommitmentOverlaps(item, window.From, window.To))
                .ToList();

            // Business deadlines need the calendar resolver to know their
            // effective due instant. Scan them in bounded keyset batches so
            // old out-of-range anchors cannot consume the row cap and starve
            // an in-range commitment.
            const int batchSize = 500;
            var after = string.Empty;
            while (matched.Count < bounded)
            {
                var batch = new List<CommitmentRecord>();
                using (var command = connection.CreateCommand())
                {
                    command.CommandText = $"""
                        SELECT {CommitmentRowColumns}
                        FROM commitments
                        WHERE organization_id = $organization
                          AND state NOT IN ('fulfilled', 'cancelled')
                          AND ($operation IS NULL OR operation_id = $operation)
                          AND service_window_start IS NULL
                          AND deadline_kind IN ('business_days', 'business_hours')
                          AND deadline_anchor_at IS NOT NULL
                          AND deadline_anchor_at >= $anchorFloor
                          AND deadline_anchor_at < $to
                          AND commitment_id > $after
                        ORDER BY commitment_id
                        LIMIT $batch;
                        """;
                    Add(command, "$organization", organizationId);
                    Add(command, "$operation", operation);
                    Add(command, "$anchorFloor", Timestamp(anchorFloor));
                    Add(command, "$to", Timestamp(window.To));
                    Add(command, "$after", after);
                    Add(command, "$batch", batchSize);
                    using var reader = command.ExecuteReader();
                    while (reader.Read())
                    {
                        batch.Add(ReadCommitment(reader));
                    }
                }

                if (batch.Count == 0)
                {
                    break;
                }

                foreach (var item in batch)
                {
                    var enriched = EnrichCommitment(connection, null, item);
                    if (!CommitmentOverlaps(enriched, window.From, window.To))
                    {
                        continue;
                    }

                    matched.Add(enriched);
                    if (matched.Count >= bounded)
                    {
                        break;
                    }
                }

                after = batch[^1].CommitmentId;
                if (batch.Count < batchSize)
                {
                    break;
                }
            }

            return matched;
        }
    }

    public IReadOnlyList<WorkItemRecord> ListCalendarWorkItems(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        string? operationId = null,
        int limit = 2000)
    {
        RequireOrganization(organizationId);
        var window = RequireCalendarWindow(fromInclusive, toExclusive);
        var bounded = Math.Clamp(limit, 1, 5000);
        var operation = NormalizeOptionalId(operationId, "operationId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {WorkItemRowColumns}
                FROM work_items
                WHERE organization_id = $organization
                  AND status NOT IN ('done', 'cancelled')
                  AND due_at IS NOT NULL
                  AND due_at >= $from AND due_at < $to
                  AND ($operation IS NULL OR operation_id = $operation)
                ORDER BY due_at, work_item_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operation);
            Add(command, "$from", Timestamp(window.From));
            Add(command, "$to", Timestamp(window.To));
            Add(command, "$limit", bounded);
            return ReadWorkItems(command);
        }
    }

    public IReadOnlyList<WorkItemDecisionInboxRecord> ListCalendarDecisions(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        string? operationId = null,
        int limit = 2000)
    {
        RequireOrganization(organizationId);
        var window = RequireCalendarWindow(fromInclusive, toExclusive);
        var bounded = Math.Clamp(limit, 1, 5000);
        var operation = NormalizeOptionalId(operationId, "operationId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT d.decision_id, d.organization_id, d.work_item_id, d.operation_id,
                       d.prompt, d.due_at, d.status, d.outcome, d.note,
                       d.decider_user_id, d.created_by_user_id,
                       d.created_at, d.updated_at, d.decided_at,
                       w.title, w.status
                FROM work_item_decisions AS d
                JOIN work_items AS w
                  ON w.organization_id = d.organization_id
                 AND w.work_item_id = d.work_item_id
                WHERE d.organization_id = $organization
                  AND d.status = 'open'
                  AND d.due_at IS NOT NULL
                  AND d.due_at >= $from AND d.due_at < $to
                  AND ($operation IS NULL OR d.operation_id = $operation)
                ORDER BY d.due_at, d.decision_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operation);
            Add(command, "$from", Timestamp(window.From));
            Add(command, "$to", Timestamp(window.To));
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<WorkItemDecisionInboxRecord>();
            while (reader.Read())
            {
                rows.Add(new WorkItemDecisionInboxRecord(
                    ReadDecision(reader),
                    reader.GetString(14),
                    reader.GetString(15)));
            }

            return rows;
        }
    }

    public IReadOnlyList<CalendarReservationOverlayRecord> ListCalendarReservations(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        DateTimeOffset asOf,
        string? operationId = null,
        string? resourceId = null,
        int limit = 2000)
    {
        RequireOrganization(organizationId);
        var window = RequireCalendarWindow(fromInclusive, toExclusive);
        var bounded = Math.Clamp(limit, 1, 5000);
        var operation = NormalizeOptionalId(operationId, "operationId");
        var resource = NormalizeOptionalId(resourceId, "resourceId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT r.reservation_id, r.organization_id, r.reservation_set_id,
                       r.resource_id, r.resource_type_id, r.operation_id,
                       r.commitment_id, r.work_item_id, r.quantity,
                       r.start_at, r.end_at, r.blocked_start_at, r.blocked_end_at,
                       r.status, r.version, r.hold_expires_at,
                       r.setup_buffer_seconds, r.teardown_buffer_seconds,
                       r.min_gap_seconds, r.created_at, r.updated_at,
                       resource.name
                FROM reservations AS r
                LEFT JOIN resources AS resource
                  ON resource.organization_id = r.organization_id
                 AND resource.resource_id = r.resource_id
                WHERE r.organization_id = $organization
                  AND r.status IN ('held', 'confirmed')
                  AND r.start_at < $to AND r.end_at > $from
                  AND NOT (r.status = 'held'
                       AND r.hold_expires_at IS NOT NULL
                       AND r.hold_expires_at <= $asOf)
                  AND ($operation IS NULL OR r.operation_id = $operation)
                  AND ($resource IS NULL OR r.resource_id = $resource)
                ORDER BY r.start_at, r.reservation_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operation);
            Add(command, "$resource", resource);
            Add(command, "$from", Timestamp(window.From));
            Add(command, "$to", Timestamp(window.To));
            Add(command, "$asOf", Timestamp(asOf.ToUniversalTime()));
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarReservationOverlayRecord>();
            while (reader.Read())
            {
                rows.Add(new CalendarReservationOverlayRecord(
                    ReadReservation(reader),
                    reader.IsDBNull(21) ? null : reader.GetString(21)));
            }

            return rows;
        }
    }

    public IReadOnlyList<CalendarTriggerOverlayRecord> ListCalendarTriggers(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive,
        int limit = 2000)
    {
        RequireOrganization(organizationId);
        var window = RequireCalendarWindow(fromInclusive, toExclusive);
        var bounded = Math.Clamp(limit, 1, 5000);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {TriggerColumns}, v.trigger_json, rules.name
                FROM triggers AS t
                JOIN rule_versions AS v
                  ON v.organization_id = t.organization_id
                 AND v.rule_id = t.rule_id
                 AND v.version = t.rule_version
                JOIN rules
                  ON rules.organization_id = t.organization_id
                 AND rules.rule_id = t.rule_id
                WHERE t.organization_id = $organization
                  AND t.kind = 'time'
                  AND t.enabled = 1
                  AND t.status IN ('scheduled', 'due')
                  AND t.next_due_at IS NOT NULL
                  AND t.next_due_at >= $from AND t.next_due_at < $to
                ORDER BY t.next_due_at, t.trigger_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$from", Timestamp(window.From));
            Add(command, "$to", Timestamp(window.To));
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarTriggerOverlayRecord>();
            while (reader.Read())
            {
                rows.Add(new CalendarTriggerOverlayRecord(
                    ReadTriggerRecord(reader),
                    reader.GetString(29)));
            }

            return rows;
        }
    }

    private static (DateTimeOffset From, DateTimeOffset To) RequireCalendarWindow(
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive)
    {
        var from = fromInclusive.ToUniversalTime();
        var to = toExclusive.ToUniversalTime();
        if (to <= from)
        {
            throw new OperationsValidationException(
                "The calendar window end must be after the start.");
        }

        return (from, to);
    }

    private static bool CommitmentOverlaps(
        CommitmentRecord commitment,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive)
    {
        if (commitment.ServiceWindowStart is not null
            && commitment.ServiceWindowEnd is not null)
        {
            return commitment.ServiceWindowStart.Value < toExclusive
                && commitment.ServiceWindowEnd.Value > fromInclusive;
        }

        var due = commitment.EffectiveDueAt ?? commitment.DueAt;
        return due is not null
            && due.Value >= fromInclusive
            && due.Value < toExclusive;
    }
}
