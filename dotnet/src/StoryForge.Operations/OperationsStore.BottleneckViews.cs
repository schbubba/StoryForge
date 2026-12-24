namespace StoryForge.Operations;

public sealed partial class OperationsStore
{

    public BottleneckViewRecord GetBottleneckView(string organizationId, DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
        var instant = asOf.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            var queues = new List<(string QueueId, string Name)>();
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT queue_id, name
                    FROM queues
                    WHERE organization_id = $organization AND status = 'active'
                    ORDER BY name COLLATE NOCASE, queue_id;
                    """;
                Add(command, "$organization", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    queues.Add((reader.GetString(0), reader.GetString(1)));
                }
            }

            var openByQueue = new Dictionary<string, int>(StringComparer.Ordinal);
            var overdueByQueue = new Dictionary<string, int>(StringComparer.Ordinal);
            var oldestByQueue = new Dictionary<string, DateTimeOffset>(StringComparer.Ordinal);
            var openTotal = 0;
            var overdueTotal = 0;
            var upcomingTotal = 0;
            DateTimeOffset? oldestOverall = null;
            var upcomingEnd = instant.AddHours(24);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT queue_id, due_at, created_at
                    FROM work_items
                    WHERE organization_id = $organization
                      AND status NOT IN ('done', 'cancelled')
                    ORDER BY work_item_id;
                    """;
                Add(command, "$organization", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var queueId = reader.IsDBNull(0) ? null : reader.GetString(0);
                    var dueAt = reader.IsDBNull(1) ? (DateTimeOffset?)null : ParseTimestamp(reader.GetString(1));
                    var createdAt = ParseTimestamp(reader.GetString(2));
                    openTotal++;
                    if (queueId is not null)
                    {
                        openByQueue[queueId] = openByQueue.GetValueOrDefault(queueId) + 1;
                    }

                    if (dueAt is not null && dueAt.Value < instant)
                    {
                        overdueTotal++;
                        if (queueId is not null)
                        {
                            overdueByQueue[queueId] = overdueByQueue.GetValueOrDefault(queueId) + 1;
                        }
                    }
                    else if (dueAt is not null && dueAt.Value >= instant && dueAt.Value < upcomingEnd)
                    {
                        upcomingTotal++;
                    }

                    if (queueId is not null)
                    {
                        if (!oldestByQueue.TryGetValue(queueId, out var oldest)
                            || createdAt < oldest)
                        {
                            oldestByQueue[queueId] = createdAt;
                        }
                    }

                    if (oldestOverall is null || createdAt < oldestOverall.Value)
                    {
                        oldestOverall = createdAt;
                    }
                }
            }

            var waitingByQueue = new Dictionary<string, int>(StringComparer.Ordinal);
            var openDecisions = 0;
            using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT w.queue_id, COUNT(*)
                    FROM work_item_decisions AS d
                    JOIN work_items AS w
                      ON w.organization_id = d.organization_id
                     AND w.work_item_id = d.work_item_id
                    WHERE d.organization_id = $organization AND d.status = 'open'
                    GROUP BY w.queue_id;
                    """;
                Add(command, "$organization", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var count = reader.GetInt32(1);
                    openDecisions += count;
                    if (!reader.IsDBNull(0))
                    {
                        waitingByQueue[reader.GetString(0)] = count;
                    }
                }
            }

            var overdueCommitments = 0;
            var calendars = LoadAllCalendars(connection, null, organizationId);
            using (var command = connection.CreateCommand())
            {
                command.CommandText = $"""
                    SELECT {CommitmentRowColumns}
                    FROM commitments
                    WHERE organization_id = $organization
                      AND state NOT IN ('fulfilled', 'cancelled');
                    """;
                Add(command, "$organization", organizationId);
                using var reader = command.ExecuteReader();
                while (reader.Read())
                {
                    var commitment = ReadCommitment(reader);
                    var calendar = CalendarFor(calendars, commitment);
                    var (_, breachAt) = CommitmentRiskInstants(commitment, calendar);
                    if (breachAt is not null && breachAt.Value < instant)
                    {
                        overdueCommitments++;
                    }
                }
            }

            var queueRows = queues.Select(queue =>
            {
                oldestByQueue.TryGetValue(queue.QueueId, out var oldest);
                var hasOldest = oldestByQueue.ContainsKey(queue.QueueId);
                return new QueueBottleneckRecord(
                    queue.QueueId,
                    queue.Name,
                    openByQueue.GetValueOrDefault(queue.QueueId),
                    overdueByQueue.GetValueOrDefault(queue.QueueId),
                    waitingByQueue.GetValueOrDefault(queue.QueueId),
                    hasOldest ? AgeSeconds(instant, oldest) : 0,
                    hasOldest ? oldest : null);
            }).ToArray();

            return new BottleneckViewRecord(
                instant,
                ReadOrganizationTimeZone(connection, null, organizationId)?.TimeZone
                    ?? OperationsTimeZones.Default,
                upcomingEnd,
                oldestOverall is null ? 0 : AgeSeconds(instant, oldestOverall.Value),
                oldestOverall,
                openTotal,
                overdueTotal,
                upcomingTotal,
                overdueCommitments,
                openDecisions,
                queueRows);
        }
    }

    private static long AgeSeconds(DateTimeOffset asOf, DateTimeOffset created) =>
        Math.Max(0L, (long)(asOf - created).TotalSeconds);
}
