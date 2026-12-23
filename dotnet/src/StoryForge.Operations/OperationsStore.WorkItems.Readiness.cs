using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public WorkItemCompletionReadinessRecord? GetWorkItemCompletionReadiness(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var connection = Open();
            var current = ReadWorkItemRow(connection, null, organizationId, workItemId);
            if (current is null)
            {
                return null;
            }

            var blockers = new List<string>();
            if (WorkItemStates.IsTerminal(current.Status))
            {
                if (!string.Equals(
                        current.Status,
                        WorkItemStates.Done,
                        StringComparison.Ordinal))
                {
                    blockers.Add("A cancelled work item cannot be completed.");
                }
            }
            else
            {
                if (HasIncompleteDependencies(
                        connection,
                        null,
                        organizationId,
                        workItemId))
                {
                    blockers.Add("Work item dependencies are not complete.");
                }

                blockers.AddRange(CriteriaBlockers(
                    connection,
                    null,
                    organizationId,
                    workItemId,
                    current.OperationId,
                    current.CompletionCriteria));
            }

            return new WorkItemCompletionReadinessRecord(blockers.Count == 0, blockers);
        }
    }

    private static void EnsureCompletionCriteriaSatisfied(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        IReadOnlyList<string> criteria)
    {
        var operationId = ReadWorkItemOperationId(
            connection,
            transaction,
            organizationId,
            workItemId);
        var blockers = CriteriaBlockers(
            connection,
            transaction,
            organizationId,
            workItemId,
            operationId,
            criteria);
        if (blockers.Count > 0)
        {
            throw new OperationsConflictException(blockers[0]);
        }
    }

    private static bool HasIncompleteDependencies(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
            FROM work_item_dependencies d
            LEFT JOIN work_items w
              ON w.organization_id = d.organization_id
             AND w.work_item_id = d.depends_on_work_item_id
            WHERE d.organization_id = $organization AND d.work_item_id = $id
              AND (w.status IS NULL OR w.status <> 'done')
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        return command.ExecuteScalar() is not null;
    }

    private static List<string> CriteriaBlockers(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId,
        string? operationId,
        IReadOnlyList<string> criteria)
    {
        var blockers = new List<string>();
        if (criteria.Contains(WorkItemCompletionCriteriaKinds.DecisionRecorded, StringComparer.Ordinal))
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                SELECT 1 FROM work_item_decisions
                WHERE organization_id = $organization
                  AND work_item_id = $id
                  AND status = 'recorded'
                  AND outcome = 'approved'
                LIMIT 1;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", workItemId);
            if (command.ExecuteScalar() is null)
            {
                blockers.Add(
                    "An approved recorded decision is required to complete this work item.");
            }
        }

        if (criteria.Contains(WorkItemCompletionCriteriaKinds.LinkedRunSucceeded, StringComparer.Ordinal)
            && !HasSucceededLinkedRun(
                connection,
                transaction,
                organizationId,
                workItemId,
                operationId))
        {
            blockers.Add(
                "A linked successful run is required to complete this work item.");
        }

        if (criteria.Contains(WorkItemCompletionCriteriaKinds.ArtifactEvidence, StringComparer.Ordinal)
            && !HasArtifactEvidence(
                connection,
                transaction,
                organizationId,
                workItemId,
                operationId))
        {
            blockers.Add(
                "A linked artifact reference is required to complete this work item.");
        }

        return blockers;
    }

    private static bool HasSucceededLinkedRun(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId,
        string? operationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
            FROM operation_links l
            JOIN operation_run_states s
              ON s.organization_id = l.organization_id
             AND s.run_id = l.target_id
            WHERE l.organization_id = $organization
              AND l.target_type = 'run'
              AND s.status = 'succeeded'
              AND (
                (l.source_type = 'work_item' AND l.source_id = $id)
                OR (
                  $operation IS NOT NULL
                  AND l.source_type = 'operation'
                  AND l.source_id = $operation
                )
              )
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        Add(command, "$operation", operationId);
        return command.ExecuteScalar() is not null;
    }

    private static bool HasArtifactEvidence(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string workItemId,
        string? operationId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1
            FROM operation_links l
            WHERE l.organization_id = $organization
              AND l.target_type = 'artifact'
              AND (
                (l.source_type = 'work_item' AND l.source_id = $id)
                OR (
                  $operation IS NOT NULL
                  AND l.source_type = 'operation'
                  AND l.source_id = $operation
                )
              )
            LIMIT 1;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        Add(command, "$operation", operationId);
        return command.ExecuteScalar() is not null;
    }

    private static Dictionary<string, object?> CompleteTimelineMetadata(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        WorkItemRecord current)
    {
        var metadata = CompleteAuditMetadata(current);
        var runIds = new List<string>();
        using (var runs = connection.CreateCommand())
        {
            runs.Transaction = transaction;
            runs.CommandText = """
                SELECT DISTINCT l.target_id
                FROM operation_links l
                JOIN operation_run_states s
                  ON s.organization_id = l.organization_id
                 AND s.run_id = l.target_id
                WHERE l.organization_id = $organization
                  AND l.target_type = 'run'
                  AND s.status = 'succeeded'
                  AND (
                    (l.source_type = 'work_item' AND l.source_id = $id)
                    OR (
                      $operation IS NOT NULL
                      AND l.source_type = 'operation'
                      AND l.source_id = $operation
                    )
                  )
                ORDER BY l.target_id;
                """;
            Add(runs, "$organization", organizationId);
            Add(runs, "$id", current.WorkItemId);
            Add(runs, "$operation", current.OperationId);
            using var reader = runs.ExecuteReader();
            while (reader.Read())
            {
                runIds.Add(reader.GetString(0));
            }
        }

        if (runIds.Count > 0)
        {
            metadata["linkedRunIds"] = runIds;
        }

        var artifacts = new List<Dictionary<string, object?>>();
        using (var links = connection.CreateCommand())
        {
            links.Transaction = transaction;
            links.CommandText = """
                SELECT l.link_id, l.target_id, l.target_version, l.relation
                FROM operation_links l
                WHERE l.organization_id = $organization
                  AND l.target_type = 'artifact'
                  AND (
                    (l.source_type = 'work_item' AND l.source_id = $id)
                    OR (
                      $operation IS NOT NULL
                      AND l.source_type = 'operation'
                      AND l.source_id = $operation
                    )
                  )
                ORDER BY l.created_at, l.link_id;
                """;
            Add(links, "$organization", organizationId);
            Add(links, "$id", current.WorkItemId);
            Add(links, "$operation", current.OperationId);
            using var reader = links.ExecuteReader();
            while (reader.Read())
            {
                artifacts.Add(new Dictionary<string, object?>
                {
                    ["linkId"] = reader.GetString(0),
                    ["artifactId"] = reader.GetString(1),
                    ["version"] = reader.IsDBNull(2) ? null : reader.GetInt32(2),
                    ["relation"] = reader.GetString(3),
                });
            }
        }

        if (artifacts.Count > 0)
        {
            metadata["artifactReferences"] = artifacts;
        }

        return metadata;
    }

    /// <summary>
    /// Flattens completion metadata for the business event payload so the event
    /// stays within the safe payload limits: scalar values or scalar arrays of
    /// at most 16 items. Timeline and work item event metadata keep their full
    /// reference shape.
    /// </summary>
    private static Dictionary<string, object?> BuildCompletionEventPayload(
        Dictionary<string, object?> metadata)
    {
        var payload = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var (key, value) in metadata)
        {
            switch (value)
            {
                case List<string> list:
                    payload[key] = list.Take(16).ToArray();
                    break;
                case List<Dictionary<string, object?>> references:
                    var artifactIds = new List<string>();
                    foreach (var reference in references.Take(16))
                    {
                        if (reference.GetValueOrDefault("artifactId") is string artifactId
                            && artifactId.Length <= BusinessEventPayloadValidator.MaxStringLength)
                        {
                            artifactIds.Add(artifactId);
                        }
                    }

                    payload[key] = artifactIds.ToArray();
                    break;
                default:
                    payload[key] = value is string[] array
                        ? array.Take(16).ToArray()
                        : value;
                    break;
            }
        }

        return payload;
    }

    private static IReadOnlyList<string> currentDependencies(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT depends_on_work_item_id
            FROM work_item_dependencies
            WHERE organization_id = $organization AND work_item_id = $id
            ORDER BY depends_on_work_item_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        using var reader = command.ExecuteReader();
        var result = new List<string>();
        while (reader.Read())
        {
            result.Add(reader.GetString(0));
        }

        return result;
    }

    private static void InsertDependencyRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        string dependsOnWorkItemId,
        string? createdByUserId,
        DateTimeOffset now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO work_item_dependencies (
                organization_id, work_item_id, depends_on_work_item_id,
                created_by_user_id, created_at)
            VALUES ($organization, $id, $dependsOn, $createdBy, $created);
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        Add(command, "$dependsOn", dependsOnWorkItemId);
        Add(command, "$createdBy", createdByUserId);
        Add(command, "$created", Timestamp(now));
        command.ExecuteNonQuery();
    }

    private static void ReplaceDependencies(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId,
        IReadOnlyList<string> dependencyIds,
        string? createdByUserId,
        DateTimeOffset now)
    {
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = """
                DELETE FROM work_item_dependencies
                WHERE organization_id = $organization AND work_item_id = $id;
                """;
            Add(delete, "$organization", organizationId);
            Add(delete, "$id", workItemId);
            delete.ExecuteNonQuery();
        }

        foreach (var dependencyId in dependencyIds)
        {
            InsertDependencyRow(
                connection,
                transaction,
                organizationId,
                workItemId,
                dependencyId,
                createdByUserId,
                now);
        }
    }

    private static void EnsureExpectedWorkItem(
        WorkItemRecord current,
        DateTimeOffset? expectedUpdatedAt,
        int? expectedVersion)
    {
        EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
        if (expectedVersion is not null && current.Version != expectedVersion.Value)
        {
            throw new OperationsPreconditionFailedException(
                "The work item changed since it was read. Reload and try again.");
        }
    }

    private static void EnsureWorkItemMutable(WorkItemRecord current)
    {
        if (WorkItemStates.IsTerminal(current.Status))
        {
            throw new OperationsConflictException("A terminal work item cannot be updated.");
        }
    }

    private static string NormalizeKind(string? value)
    {
        var kind = string.IsNullOrWhiteSpace(value)
            ? "task"
            : value.Trim().ToLowerInvariant();
        if (!OperationsDefinitionValidator.IsSafeToken(kind, 64))
        {
            throw new OperationsValidationException("kind must be a safe identifier.");
        }

        return kind;
    }

    private static string RequireWorkItemTitle(string? value)
    {
        var title = value?.Trim() ?? string.Empty;
        if (title.Length == 0 || title.Length > 200 || title.Contains('\0'))
        {
            throw new OperationsValidationException(
                "title is required and must be at most 200 characters.");
        }

        return title;
    }

    private static string NormalizeWorkItemPriority(string? value)
    {
        var priority = string.IsNullOrWhiteSpace(value)
            ? WorkItemPriorities.Normal
            : value.Trim().ToLowerInvariant();
        if (!WorkItemPriorities.IsValid(priority))
        {
            throw new OperationsValidationException(
                "priority must be low, normal, high or urgent.");
        }

        return priority;
    }

    private static string NormalizeAssigneeType(string? value)
    {
        var type = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!WorkItemAssigneeTypes.IsValid(type))
        {
            throw new OperationsValidationException(
                "assigneeType must be person, team or queue.");
        }

        return type;
    }

    private static string RequireAssigneeId(string? value) =>
        RequireSafeToken(value, "assigneeId", 200);

    private static string NormalizeRequiredWorkItemStatus(string? value, string name)
    {
        var status = value?.Trim().ToLowerInvariant() ?? string.Empty;
        if (!WorkItemStates.IsValid(status))
        {
            throw new OperationsValidationException(
                $"{name} must be open, assigned, in_progress, blocked, waiting_for_decision, done or cancelled.");
        }

        return status;
    }

    private static string? NormalizeOptionalWorkItemStatus(string? value) =>
        string.IsNullOrWhiteSpace(value)
            ? null
            : NormalizeRequiredWorkItemStatus(value, "status");

    private static IReadOnlyList<string> NormalizeCompletionCriteria(
        IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [WorkItemCompletionCriteriaKinds.ManualConfirmation];
        }

        if (values.Count > 20)
        {
            throw new OperationsValidationException(
                "completionCriteria has too many entries.");
        }

        var result = new List<string>();
        foreach (var value in values)
        {
            var clean = value?.Trim().ToLowerInvariant() ?? string.Empty;
            if (!WorkItemCompletionCriteriaKinds.IsValid(clean))
            {
                throw new OperationsValidationException(
                    "completionCriteria supports manual_confirmation, decision_recorded, linked_run_succeeded and artifact_evidence.");
            }

            if (!result.Contains(clean, StringComparer.Ordinal))
            {
                result.Add(clean);
            }
        }

        return result.Count == 0
            ? [WorkItemCompletionCriteriaKinds.ManualConfirmation]
            : result;
    }

    private static IReadOnlyList<string> NormalizeDependencyIds(
        IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [];
        }

        if (values.Count > 200)
        {
            throw new OperationsValidationException(
                "dependsOnWorkItemIds has too many entries.");
        }

        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var clean = RequireSafeToken(value, "dependsOnWorkItemIds", 200);
            result.Add(clean);
        }

        return result.ToArray();
    }

    private static string RequireSafeToken(string? value, string name, int maxLength)
    {
        var text = value?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(text, maxLength))
        {
            throw new OperationsValidationException(
                $"{name} must be a safe identifier.");
        }

        return text;
    }
}
