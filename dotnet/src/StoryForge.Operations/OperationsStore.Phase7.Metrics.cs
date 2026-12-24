using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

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

public sealed partial class OperationsStore
{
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
}
