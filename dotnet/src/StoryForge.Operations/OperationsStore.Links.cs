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
        };

    public OperationLinkMutationResult? CreateOperationLink(
        string organizationId,
        string operationId,
        string relation,
        string targetType,
        string targetId,
        string? createdByUserId,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        var (cleanTargetType, cleanTargetId, cleanRelation) = NormalizeOperationLinkInput(
            relation,
            targetType,
            targetId);
        var cleanCreator = OptionalIdentifier(createdByUserId, "createdByUserId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (ReadOperationRow(connection, transaction, organizationId, operationId) is null)
            {
                return null;
            }

            using (var duplicate = connection.CreateCommand())
            {
                duplicate.Transaction = transaction;
                duplicate.CommandText = """
                    SELECT 1 FROM operation_links
                    WHERE organization_id = $organization AND operation_id = $operation
                      AND target_type = $targetType AND target_id = $targetId
                      AND relation = $relation;
                    """;
                Add(duplicate, "$organization", organizationId);
                Add(duplicate, "$operation", operationId);
                Add(duplicate, "$targetType", cleanTargetType);
                Add(duplicate, "$targetId", cleanTargetId);
                Add(duplicate, "$relation", cleanRelation);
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
                        target_type, target_id, relation, created_by_user_id, created_at)
                    VALUES (
                        $organization, $link, $operation, 'operation', $operation,
                        $targetType, $targetId, $relation, $createdBy, $created);
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$link", linkId);
                Add(command, "$operation", operationId);
                Add(command, "$targetType", cleanTargetType);
                Add(command, "$targetId", cleanTargetId);
                Add(command, "$relation", cleanRelation);
                Add(command, "$createdBy", cleanCreator);
                Add(command, "$created", Timestamp(now));
                command.ExecuteNonQuery();
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "link",
                linkId,
                "operation.link.created",
                actor,
                "operation.link.created",
                new Dictionary<string, object?>
                {
                    ["sourceType"] = "operation",
                    ["sourceId"] = operationId,
                    ["targetType"] = cleanTargetType,
                    ["targetId"] = cleanTargetId,
                    ["relation"] = cleanRelation,
                },
                now);
            transaction.Commit();
            return new OperationLinkMutationResult(
                new OperationLinkRecord(
                    organizationId,
                    linkId,
                    operationId,
                    "operation",
                    operationId,
                    cleanTargetType,
                    cleanTargetId,
                    cleanRelation,
                    cleanCreator,
                    now),
                timelineId);
        }
    }

    public IReadOnlyList<OperationLinkRecord> ListOperationLinks(
        string organizationId,
        string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                SELECT organization_id, link_id, operation_id, source_type, source_id,
                       target_type, target_id, relation, created_by_user_id, created_at
                FROM operation_links
                WHERE organization_id = $organization AND operation_id = $operation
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

    public OperationLinkRemovalResult? RemoveOperationLink(
        string organizationId,
        string operationId,
        string linkId,
        string? reasonCode,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        RequireIdentifier(linkId, "linkId");
        var reason = OperationsDefinitionValidator.OptionalSafeToken(reasonCode, "reasonCode");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var link = ReadLinkRow(connection, transaction, organizationId, operationId, linkId);
            if (link is null)
            {
                return null;
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    DELETE FROM operation_links
                    WHERE organization_id = $organization AND operation_id = $operation
                      AND link_id = $link;
                    """;
                Add(command, "$organization", organizationId);
                Add(command, "$operation", operationId);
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
            if (reason is not null)
            {
                metadata["reasonCode"] = reason;
            }

            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                operationId,
                "link",
                linkId,
                "operation.link.removed",
                actor,
                "operation.link.removed",
                metadata,
                now);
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

    private static OperationLinkRecord? ReadLinkRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string operationId,
        string linkId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, link_id, operation_id, source_type, source_id,
                   target_type, target_id, relation, created_by_user_id, created_at
            FROM operation_links
            WHERE organization_id = $organization AND operation_id = $operation
              AND link_id = $link;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$operation", operationId);
        Add(command, "$link", linkId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadLink(reader) : null;
    }

    private static OperationLinkRecord ReadLink(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            ParseTimestamp(reader.GetString(9)));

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
                target_type, target_id, relation, created_by_user_id, created_at)
            VALUES (
                $organization, $link, $operation, $sourceType, $sourceId,
                $targetType, $targetId, $relation, $createdBy, $created);
            """;
        Add(command, "$organization", link.OrganizationId);
        Add(command, "$link", link.LinkId);
        Add(command, "$operation", link.OperationId);
        Add(command, "$sourceType", link.SourceType);
        Add(command, "$sourceId", link.SourceId);
        Add(command, "$targetType", link.TargetType);
        Add(command, "$targetId", link.TargetId);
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
                "targetType must be project, run or artifact for Phase 1.");
        }

        var cleanRelation = RequireLinkRelation(relation, cleanTargetType);
        var cleanTargetId = targetId?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(cleanTargetId, 200))
        {
            throw new OperationsValidationException("targetId must be a safe identifier.");
        }

        return (cleanTargetType, cleanTargetId, cleanRelation);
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
                "targetType must be project, run or artifact for Phase 1.");
        }

        if (!allowed.Contains(cleanRelation))
        {
            throw new OperationsValidationException(
                $"relation '{cleanRelation}' is not supported for {cleanTarget} links.");
        }

        return cleanRelation;
    }
}
