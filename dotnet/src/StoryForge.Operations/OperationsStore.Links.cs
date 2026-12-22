using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private static readonly IReadOnlyDictionary<string, HashSet<string>> LinkRelations =
        new Dictionary<string, HashSet<string>>(StringComparer.Ordinal)
        {
            ["project"] = new(["project_context"], StringComparer.Ordinal),
            ["run"] = new(
                ["assigned_run", "evidence", "produced_by", "depends_on"],
                StringComparer.Ordinal),
            ["artifact"] = new(
                ["evidence", "fulfills", "artifact_of", "produced_by"],
                StringComparer.Ordinal),
            ["work_item"] = new(
                ["tracks", "evidence", "depends_on", "follow_up", "related"],
                StringComparer.Ordinal),
            ["operation"] = new(
                ["depends_on", "blocks", "follow_up", "related"],
                StringComparer.Ordinal),
        };

    private const string LinkColumns = """
        organization_id, link_id, operation_id, source_type, source_id,
        target_type, target_id, relation, created_by_user_id, created_at,
        target_version
        """;

    public OperationLinkMutationResult? CreateOperationLink(
        string organizationId,
        string operationId,
        string relation,
        string targetType,
        string targetId,
        string? createdByUserId,
        OperationsActor actor,
        DateTimeOffset now,
        int? targetVersion = null) =>
        CreateLink(
            organizationId,
            "operation",
            operationId,
            operationId,
            relation,
            targetType,
            targetId,
            targetVersion,
            createdByUserId,
            actor,
            now);

    public OperationLinkMutationResult? CreateWorkItemLink(
        string organizationId,
        string workItemId,
        string relation,
        string targetType,
        string targetId,
        string? createdByUserId,
        OperationsActor actor,
        DateTimeOffset now,
        int? targetVersion = null) =>
        CreateLink(
            organizationId,
            "work_item",
            workItemId,
            null,
            relation,
            targetType,
            targetId,
            targetVersion,
            createdByUserId,
            actor,
            now);

    private OperationLinkMutationResult? CreateLink(
        string organizationId,
        string sourceType,
        string sourceId,
        string? owningOperationId,
        string relation,
        string targetType,
        string targetId,
        int? targetVersion,
        string? createdByUserId,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(sourceId, sourceType == "operation" ? "operationId" : "workItemId");
        var (cleanTargetType, cleanTargetId, cleanRelation) = NormalizeOperationLinkInput(
            relation,
            targetType,
            targetId);
        var cleanVersion = NormalizeLinkTargetVersion(cleanTargetType, targetVersion);
        var cleanCreator = OptionalIdentifier(createdByUserId, "createdByUserId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (owningOperationId is not null
                && ReadOperationRow(connection, transaction, organizationId, owningOperationId) is null)
            {
                return null;
            }

            if (owningOperationId is null)
            {
                owningOperationId = ReadWorkItemOperationId(
                    connection,
                    transaction,
                    organizationId,
                    sourceId);
                if (owningOperationId is null
                    && !LinkWorkItemExists(connection, transaction, organizationId, sourceId))
                {
                    return null;
                }
            }

            using (var duplicate = connection.CreateCommand())
            {
                duplicate.Transaction = transaction;
                duplicate.CommandText = """
                    SELECT 1 FROM operation_links
                    WHERE organization_id = $organization
                      AND source_type = $sourceType AND source_id = $sourceId
                      AND target_type = $targetType AND target_id = $targetId
                      AND relation = $relation
                      AND COALESCE(target_version, 0) = COALESCE($targetVersion, 0);
                    """;
                Add(duplicate, "$organization", organizationId);
                Add(duplicate, "$sourceType", sourceType);
                Add(duplicate, "$sourceId", sourceId);
                Add(duplicate, "$targetType", cleanTargetType);
                Add(duplicate, "$targetId", cleanTargetId);
                Add(duplicate, "$relation", cleanRelation);
                Add(duplicate, "$targetVersion", cleanVersion);
                if (duplicate.ExecuteScalar() is not null)
                {
                    throw new OperationsConflictException("This operation link already exists.");
                }
            }

            var linkId = OperationsIds.NewLink();
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO operation_links (
                        organization_id, link_id, operation_id, source_type, source_id,
                        target_type, target_id, target_version, relation,
                        created_by_user_id, created_at)
                    VALUES (
                        $organization, $link, $operation, $sourceType, $sourceId,
                        $targetType, $targetId, $targetVersion, $relation,
                        $createdBy, $created);
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$link", linkId);
                Add(command, "$operation", owningOperationId);
                Add(command, "$sourceType", sourceType);
                Add(command, "$sourceId", sourceId);
                Add(command, "$targetType", cleanTargetType);
                Add(command, "$targetId", cleanTargetId);
                Add(command, "$targetVersion", cleanVersion);
                Add(command, "$relation", cleanRelation);
                Add(command, "$createdBy", cleanCreator);
                Add(command, "$created", Timestamp(now));
                command.ExecuteNonQuery();
            }

            string? timelineId = null;
            var metadata = new Dictionary<string, object?>
            {
                ["linkId"] = linkId,
                ["sourceType"] = sourceType,
                ["sourceId"] = sourceId,
                ["targetType"] = cleanTargetType,
                ["targetId"] = cleanTargetId,
                ["relation"] = cleanRelation,
            };
            if (cleanVersion is not null)
            {
                metadata["targetVersion"] = cleanVersion;
            }

            if (owningOperationId is not null
                || string.Equals(sourceType, "work_item", StringComparison.Ordinal))
            {
                timelineId = InsertTimeline(
                    connection,
                    transaction,
                    organizationId,
                    owningOperationId,
                    string.Equals(sourceType, "work_item", StringComparison.Ordinal)
                        ? "work_item"
                        : "link",
                    string.Equals(sourceType, "work_item", StringComparison.Ordinal)
                        ? sourceId
                        : linkId,
                    "operation.link.created",
                    actor,
                    "operation.link.created",
                    metadata,
                    now,
                    businessSubjectType: sourceType,
                    businessSubjectId: sourceId);
            }

            transaction.Commit();
            return new OperationLinkMutationResult(
                new OperationLinkRecord(
                    organizationId,
                    linkId,
                    owningOperationId,
                    sourceType,
                    sourceId,
                    cleanTargetType,
                    cleanTargetId,
                    cleanRelation,
                    cleanCreator,
                    now,
                    cleanVersion),
                timelineId);
        }
    }

    public IReadOnlyList<OperationLinkRecord> ListOperationLinks(
        string organizationId,
        string operationId) =>
        ListLinks(organizationId, "operation", operationId, "operationId");

    public IReadOnlyList<OperationLinkRecord> ListWorkItemLinks(
        string organizationId,
        string workItemId) =>
        ListLinks(organizationId, "work_item", workItemId, "workItemId");

    public IReadOnlyList<OperationLinkRecord> ListWorkItemArtifactLinks(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {LinkColumns}
                FROM operation_links
                WHERE organization_id = $organization
                  AND target_type = 'artifact'
                  AND (
                    (source_type = 'work_item' AND source_id = $id)
                    OR (
                      source_type = 'operation'
                      AND operation_id IS NOT NULL
                      AND operation_id = (
                        SELECT operation_id FROM work_items
                        WHERE organization_id = $organization AND work_item_id = $id
                      )
                    )
                  )
                ORDER BY created_at, link_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", workItemId);
            using var reader = command.ExecuteReader();
            var links = new List<OperationLinkRecord>();
            while (reader.Read())
            {
                links.Add(ReadLink(reader));
            }

            return links;
        }
    }

    public IReadOnlyList<OperationLinkRecord> ListOperationArtifactLinks(
        string organizationId,
        string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {LinkColumns}
                FROM operation_links
                WHERE organization_id = $organization
                  AND operation_id = $operation
                  AND target_type = 'artifact'
                ORDER BY created_at, link_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$operation", operationId);
            using var reader = command.ExecuteReader();
            var links = new List<OperationLinkRecord>();
            while (reader.Read())
            {
                links.Add(ReadLink(reader));
            }

            return links;
        }
    }

    private IReadOnlyList<OperationLinkRecord> ListLinks(
        string organizationId,
        string sourceType,
        string sourceId,
        string parameterName)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(sourceId, parameterName);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {LinkColumns}
                FROM operation_links
                WHERE organization_id = $organization
                  AND source_type = $sourceType AND source_id = $sourceId
                ORDER BY created_at, link_id;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$sourceType", sourceType);
            Add(command, "$sourceId", sourceId);
            using var reader = command.ExecuteReader();
            var links = new List<OperationLinkRecord>();
            while (reader.Read())
            {
                links.Add(ReadLink(reader));
            }

            return links;
        }
    }

    public OperationLinkRemovalResult? RemoveOperationLink(
        string organizationId,
        string operationId,
        string linkId,
        string? reasonCode,
        OperationsActor actor,
        DateTimeOffset now) =>
        RemoveLink(organizationId, "operation", operationId, linkId, reasonCode, actor, now);

    public OperationLinkRemovalResult? RemoveWorkItemLink(
        string organizationId,
        string workItemId,
        string linkId,
        string? reasonCode,
        OperationsActor actor,
        DateTimeOffset now) =>
        RemoveLink(organizationId, "work_item", workItemId, linkId, reasonCode, actor, now);

    private OperationLinkRemovalResult? RemoveLink(
        string organizationId,
        string sourceType,
        string sourceId,
        string linkId,
        string? reasonCode,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(sourceId, sourceType == "operation" ? "operationId" : "workItemId");
        RequireIdentifier(linkId, "linkId");
        var reason = OperationsDefinitionValidator.OptionalSafeToken(reasonCode, "reasonCode");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var link = ReadLinkRow(
                connection,
                transaction,
                organizationId,
                sourceType,
                sourceId,
                linkId);
            if (link is null)
            {
                return null;
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM operation_links
                    WHERE organization_id = $organization
                      AND source_type = $sourceType AND source_id = $sourceId
                      AND link_id = $link;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$sourceType", sourceType);
                Add(command, "$sourceId", sourceId);
                Add(command, "$link", linkId);
                command.ExecuteNonQuery();
            }

            var metadata = new Dictionary<string, object?>
            {
                ["sourceType"] = link.SourceType,
                ["sourceId"] = link.SourceId,
                ["targetType"] = link.TargetType,
                ["targetId"] = link.TargetId,
                ["relation"] = link.Relation,
            };
            if (link.TargetVersion is not null)
            {
                metadata["targetVersion"] = link.TargetVersion;
            }

            if (reason is not null)
            {
                metadata["reasonCode"] = reason;
            }

            string? timelineId = null;
            if (link.OperationId is not null
                || string.Equals(link.SourceType, "work_item", StringComparison.Ordinal))
            {
                timelineId = InsertTimeline(
                    connection,
                    transaction,
                    organizationId,
                    link.OperationId,
                    string.Equals(link.SourceType, "work_item", StringComparison.Ordinal)
                        ? "work_item"
                        : "link",
                    string.Equals(link.SourceType, "work_item", StringComparison.Ordinal)
                        ? link.SourceId
                        : linkId,
                    "operation.link.removed",
                    actor,
                    "operation.link.removed",
                    metadata,
                    now,
                    businessSubjectType: link.SourceType,
                    businessSubjectId: link.SourceId);
            }

            transaction.Commit();
            return new OperationLinkRemovalResult(link, timelineId);
        }
    }

    public void RestoreOperationLink(
        OperationLinkRecord previous,
        string? timelineId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            InsertLinkRow(connection, transaction, previous);
            if (timelineId is not null)
            {
                DeleteTimeline(connection, transaction, previous.OrganizationId, timelineId);
            }

            transaction.Commit();
        }
    }

    public void DeleteCreatedOperationLink(
        string organizationId,
        string linkId,
        string? timelineId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(linkId, "linkId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM operation_links
                    WHERE organization_id = $organization AND link_id = $link;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$link", linkId);
                command.ExecuteNonQuery();
            }

            if (timelineId is not null)
            {
                DeleteTimeline(connection, transaction, organizationId, timelineId);
            }

            transaction.Commit();
        }
    }

    private static string? ReadWorkItemOperationId(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT operation_id FROM work_items
            WHERE organization_id = $organization AND work_item_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        var value = command.ExecuteScalar();
        return value is null or DBNull ? null : value as string;
    }

    private static bool LinkWorkItemExists(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string workItemId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT 1 FROM work_items
            WHERE organization_id = $organization AND work_item_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", workItemId);
        return command.ExecuteScalar() is not null;
    }

    private static OperationLinkRecord? ReadLinkRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string sourceType,
        string sourceId,
        string linkId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {LinkColumns}
            FROM operation_links
            WHERE organization_id = $organization
              AND source_type = $sourceType AND source_id = $sourceId
              AND link_id = $link;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$sourceType", sourceType);
        Add(command, "$sourceId", sourceId);
        Add(command, "$link", linkId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadLink(reader) : null;
    }

    private static OperationLinkRecord ReadLink(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.IsDBNull(2) ? null : reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            ParseTimestamp(reader.GetString(9)),
            reader.IsDBNull(10) ? null : reader.GetInt32(10));

    private static void InsertLinkRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        OperationLinkRecord link)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO operation_links (
                organization_id, link_id, operation_id, source_type, source_id,
                target_type, target_id, target_version, relation,
                created_by_user_id, created_at)
            VALUES (
                $organization, $link, $operation, $sourceType, $sourceId,
                $targetType, $targetId, $targetVersion, $relation,
                $createdBy, $created);
            """;
        Add(command, "$organization", link.OrganizationId);
        Add(command, "$link", link.LinkId);
        Add(command, "$operation", link.OperationId);
        Add(command, "$sourceType", link.SourceType);
        Add(command, "$sourceId", link.SourceId);
        Add(command, "$targetType", link.TargetType);
        Add(command, "$targetId", link.TargetId);
        Add(command, "$targetVersion", link.TargetVersion);
        Add(command, "$relation", link.Relation);
        Add(command, "$createdBy", link.CreatedByUserId);
        Add(command, "$created", Timestamp(link.CreatedAt));
        command.ExecuteNonQuery();
    }

    public static (string TargetType, string TargetId, string Relation) NormalizeOperationLinkInput(
        string? relation,
        string? targetType,
        string? targetId)
    {
        var cleanTargetType = targetType?.Trim() ?? string.Empty;
        if (!LinkRelations.ContainsKey(cleanTargetType))
        {
            throw new OperationsValidationException(
                "targetType must be project, run, artifact, work_item or operation.");
        }

        var cleanRelation = RequireLinkRelation(relation, cleanTargetType);
        var cleanTargetId = targetId?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(cleanTargetId, 200))
        {
            throw new OperationsValidationException("targetId must be a safe identifier.");
        }

        return (cleanTargetType, cleanTargetId, cleanRelation);
    }

    public static int? NormalizeLinkTargetVersion(string? targetType, int? targetVersion)
    {
        var cleanTarget = targetType?.Trim() ?? string.Empty;
        if (targetVersion is not null && targetVersion <= 0)
        {
            throw new OperationsValidationException(
                "targetVersion must be a positive integer.");
        }

        if (cleanTarget == "artifact" && targetVersion is null)
        {
            throw new OperationsValidationException(
                "targetVersion is required for artifact links.");
        }

        if (targetVersion is not null && cleanTarget is not "artifact" and not "work_item")
        {
            throw new OperationsValidationException(
                "targetVersion is only supported for artifact and work_item links.");
        }

        return targetVersion;
    }

    private static string RequireLinkRelation(string? relation, string? targetType)
    {
        var cleanRelation = relation?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(cleanRelation, 64))
        {
            throw new OperationsValidationException("relation is required and must be a safe identifier.");
        }

        var cleanTarget = targetType?.Trim() ?? string.Empty;
        if (!LinkRelations.TryGetValue(cleanTarget, out var allowed))
        {
            throw new OperationsValidationException(
                "targetType must be project, run, artifact, work_item or operation.");
        }

        if (!allowed.Contains(cleanRelation))
        {
            throw new OperationsValidationException(
                $"relation '{cleanRelation}' is not supported for {cleanTarget} links.");
        }

        return cleanRelation;
    }
}
