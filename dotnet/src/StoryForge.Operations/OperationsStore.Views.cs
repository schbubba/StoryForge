using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed record WorkItemDecisionInboxRecord(
    WorkItemDecisionRecord Decision,
    string WorkItemTitle,
    string WorkItemStatus);

/// <summary>
/// Read models for the today, overdue and decision inbox views. Comparisons use
/// the caller-supplied instant; the caller resolves the display time zone.
/// </summary>
public sealed partial class OperationsStore
{
    public IReadOnlyList<WorkItemRecord> ListWorkItemsDueBetween(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive)
    {
        RequireOrganization(organizationId);
        if (toExclusive <= fromInclusive)
        {
            throw new OperationsValidationException(
                "The due window end must be after the start.");
        }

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
                ORDER BY due_at, work_item_id
                LIMIT 500;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$from", Timestamp(fromInclusive));
            Add(command, "$to", Timestamp(toExclusive));
            return ReadWorkItems(command);
        }
    }

    public IReadOnlyList<WorkItemRecord> ListOverdueWorkItems(
        string organizationId,
        DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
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
                  AND due_at < $asOf
                ORDER BY due_at, work_item_id
                LIMIT 500;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$asOf", Timestamp(asOf));
            return ReadWorkItems(command);
        }
    }

    public IReadOnlyList<CommitmentRecord> ListCommitmentsDueBetween(
        string organizationId,
        DateTimeOffset fromInclusive,
        DateTimeOffset toExclusive)
    {
        RequireOrganization(organizationId);
        if (toExclusive <= fromInclusive)
        {
            throw new OperationsValidationException(
                "The due window end must be after the start.");
        }

        lock (_gate)
        {
            using var connection = Open();
            var active = ReadActiveCommitments(connection, organizationId);
            return active
                .Select(item => EnrichCommitment(connection, null, item))
                .Where(item =>
                    (item.ServiceWindowStart ?? item.EffectiveDueAt) is { } reference
                    && reference >= fromInclusive
                    && reference < toExclusive)
                .OrderBy(item => item.ServiceWindowStart ?? item.EffectiveDueAt)
                .ThenBy(item => item.CommitmentId, StringComparer.Ordinal)
                .Take(500)
                .ToArray();
        }
    }

    public IReadOnlyList<CommitmentRecord> ListOverdueCommitments(
        string organizationId,
        DateTimeOffset asOf)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            var active = ReadActiveCommitments(connection, organizationId);
            return active
                .Select(item => EnrichCommitment(connection, null, item))
                .Where(item =>
                    (item.ServiceWindowEnd ?? item.EffectiveDueAt) is { } reference
                    && reference < asOf)
                .OrderBy(item => item.ServiceWindowEnd ?? item.EffectiveDueAt)
                .ThenBy(item => item.CommitmentId, StringComparer.Ordinal)
                .Take(500)
                .ToArray();
        }
    }

    private static IReadOnlyList<CommitmentRecord> ReadActiveCommitments(
        SqliteConnection connection,
        string organizationId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT {CommitmentRowColumns}
            FROM commitments
            WHERE organization_id = $organization
              AND state NOT IN ('fulfilled', 'cancelled')
            ORDER BY commitment_id;
            """;
        Add(command, "$organization", organizationId);
        using var reader = command.ExecuteReader();
        var items = new List<CommitmentRecord>();
        while (reader.Read())
        {
            items.Add(ReadCommitment(reader));
        }

        return items;
    }

    public IReadOnlyList<WorkItemDecisionInboxRecord> ListOrganizationDecisions(
        string organizationId,
        string? status = null,
        DateTimeOffset? dueBefore = null,
        int limit = 100,
        int offset = 0)
    {
        RequireOrganization(organizationId);
        RequirePage(limit, offset);
        var cleanStatus = NormalizeOptionalDecisionStatus(status);
        var boundedLimit = Math.Clamp(limit, 1, 200);
        var boundedOffset = Math.Max(offset, 0);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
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
                  AND ($status IS NULL OR d.status = $status)
                  AND ($dueBefore IS NULL OR (d.due_at IS NOT NULL AND d.due_at < $dueBefore))
                ORDER BY (d.status = 'recorded'), (d.due_at IS NULL), d.due_at,
                         d.created_at, d.decision_id
                LIMIT $limit OFFSET $offset;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", cleanStatus);
            Add(command, "$dueBefore", dueBefore is null ? null : Timestamp(dueBefore.Value));
            Add(command, "$limit", boundedLimit);
            Add(command, "$offset", boundedOffset);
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

    private static IReadOnlyList<WorkItemRecord> ReadWorkItems(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var items = new List<WorkItemRecord>();
        while (reader.Read())
        {
            items.Add(ReadWorkItem(reader));
        }

        return items;
    }

    private static IReadOnlyList<CommitmentRecord> ReadCommitments(SqliteCommand command)
    {
        using var reader = command.ExecuteReader();
        var items = new List<CommitmentRecord>();
        while (reader.Read())
        {
            items.Add(ReadCommitment(reader));
        }

        return items;
    }
}
