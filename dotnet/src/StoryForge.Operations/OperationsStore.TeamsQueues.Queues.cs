using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public IReadOnlyList<QueueRecord> ListQueues(
        string organizationId,
        string? status = null,
        int limit = 100,
        int offset = 0)
    {
        RequireOrganization(organizationId);
        var cleanStatus = NormalizeOptionalDirectoryStatus(status);
        RequirePage(limit, offset);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {QueueRowColumns}
                FROM queues
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY name COLLATE NOCASE, queue_id
                LIMIT $limit OFFSET $offset;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", cleanStatus);
            Add(command, "$limit", limit);
            Add(command, "$offset", offset);
            var rows = new List<(string Id, string Name, string? Description, string Status, DateTimeOffset CreatedAt, DateTimeOffset UpdatedAt, DateTimeOffset? DisabledAt)>();
            using (var reader = command.ExecuteReader())
            {
                while (reader.Read())
                {
                    rows.Add((
                        reader.GetString(0),
                        reader.GetString(2),
                        reader.IsDBNull(3) ? null : reader.GetString(3),
                        reader.GetString(4),
                        ParseTimestamp(reader.GetString(5)),
                        ParseTimestamp(reader.GetString(6)),
                        reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7))));
                }
            }

            return rows.Select(row => new QueueRecord(
                row.Id,
                organizationId,
                row.Name,
                row.Description,
                row.Status,
                ReadDirectoryMembers(connection, null, "queue_members", "queue_id", organizationId, row.Id),
                row.CreatedAt,
                row.UpdatedAt,
                row.DisabledAt)).ToArray();
        }
    }

    public QueueRecord? GetQueue(string organizationId, string queueId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(queueId, "queueId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadQueueRow(connection, null, organizationId, queueId);
        }
    }

    public QueueChangeResult CreateQueue(
        string organizationId,
        string? name,
        string? description,
        IReadOnlyList<string>? memberUserIds,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var cleanName = RequireDirectoryName(name, "queue");
        var cleanDescription = OptionalText(description, 2000, "description");
        var members = NormalizeMemberIds(memberUserIds);
        var queueId = OperationsIds.NewQueue();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO queues (
                        queue_id, organization_id, name, description, status,
                        created_at, updated_at, disabled_at)
                    VALUES (
                        $id, $organization, $name, $description, 'active',
                        $created, $created, NULL);
                    """;
                Add(insert, "$id", queueId);
                Add(insert, "$organization", organizationId);
                Add(insert, "$name", cleanName);
                Add(insert, "$description", cleanDescription);
                Add(insert, "$created", Timestamp(now));
                insert.ExecuteNonQuery();
            }

            InsertDirectoryMembers(
                connection,
                transaction,
                "queue_members",
                "queue_id",
                organizationId,
                queueId,
                members,
                now);
            var current = ReadQueueRow(connection, transaction, organizationId, queueId)!;
            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "queue",
                queueId,
                "queue.created",
                actor,
                "queue.created",
                new Dictionary<string, object?>
                {
                    ["status"] = current.Status,
                    ["memberCount"] = current.MemberUserIds.Count,
                },
                now);
            transaction.Commit();
            return new QueueChangeResult(
                current,
                current,
                [],
                timelineId,
                true);
        }
    }

    public QueueChangeResult? UpdateQueue(
        string organizationId,
        string queueId,
        string? name,
        string? description,
        IReadOnlyList<string>? memberUserIds,
        bool membersSpecified,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(queueId, "queueId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadQueueRow(connection, transaction, organizationId, queueId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            EnsureDirectoryActive(current.Status, "queue");
            var changedFields = new List<string>();
            var cleanName = current.Name;
            if (name is not null)
            {
                var value = RequireDirectoryName(name, "queue");
                if (!string.Equals(value, cleanName, StringComparison.Ordinal))
                {
                    cleanName = value;
                    changedFields.Add("name");
                }
            }

            var cleanDescription = current.Description;
            if (description is not null)
            {
                var value = OptionalText(description, 2000, "description");
                if (!string.Equals(value, cleanDescription, StringComparison.Ordinal))
                {
                    cleanDescription = value;
                    changedFields.Add("description");
                }
            }

            var members = current.MemberUserIds;
            if (membersSpecified)
            {
                var value = NormalizeMemberIds(memberUserIds);
                if (!value.SequenceEqual(members, StringComparer.Ordinal))
                {
                    members = value;
                    changedFields.Add("memberUserIds");
                }
            }

            if (changedFields.Count == 0)
            {
                transaction.Commit();
                return new QueueChangeResult(current, current, [], null, false);
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE queues
                    SET name = $name, description = $description, updated_at = $updated
                    WHERE organization_id = $organization AND queue_id = $id;
                    """;
                Add(update, "$name", cleanName);
                Add(update, "$description", cleanDescription);
                Add(update, "$updated", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$id", queueId);
                update.ExecuteNonQuery();
            }

            if (membersSpecified)
            {
                ReplaceDirectoryMembers(
                    connection,
                    transaction,
                    "queue_members",
                    "queue_id",
                    organizationId,
                    queueId,
                    members,
                    now);
            }

            var updated = ReadQueueRow(connection, transaction, organizationId, queueId)!;
            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "queue",
                queueId,
                "queue.updated",
                actor,
                "queue.updated",
                new Dictionary<string, object?>
                {
                    ["changedFields"] = changedFields,
                },
                now);
            transaction.Commit();
            return new QueueChangeResult(
                current,
                updated,
                changedFields,
                timelineId,
                true);
        }
    }

    public QueueChangeResult? DisableQueue(
        string organizationId,
        string queueId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(queueId, "queueId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadQueueRow(connection, transaction, organizationId, queueId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (string.Equals(current.Status, DirectoryStates.Disabled, StringComparison.Ordinal))
            {
                transaction.Commit();
                return new QueueChangeResult(current, current, [], null, false);
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE queues
                    SET status = 'disabled', updated_at = $updated, disabled_at = $updated
                    WHERE organization_id = $organization AND queue_id = $id;
                    """;
                Add(update, "$updated", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$id", queueId);
                update.ExecuteNonQuery();
            }

            var updated = ReadQueueRow(connection, transaction, organizationId, queueId)!;
            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "queue",
                queueId,
                "queue.disabled",
                actor,
                "queue.disabled",
                new Dictionary<string, object?>
                {
                    ["priorStatus"] = DirectoryStates.Active,
                    ["status"] = DirectoryStates.Disabled,
                },
                now);
            transaction.Commit();
            return new QueueChangeResult(
                current,
                updated,
                ["status"],
                timelineId,
                true);
        }
    }

    public void RestoreQueue(QueueRecord previous, string? timelineId)
    {
        ArgumentNullException.ThrowIfNull(previous);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE queues
                    SET name = $name, description = $description, status = $status,
                        updated_at = $updated, disabled_at = $disabled
                    WHERE organization_id = $organization AND queue_id = $id;
                    """;
                Add(update, "$name", previous.Name);
                Add(update, "$description", previous.Description);
                Add(update, "$status", previous.Status);
                Add(update, "$updated", Timestamp(previous.UpdatedAt));
                Add(update, "$disabled", previous.DisabledAt is null ? null : Timestamp(previous.DisabledAt.Value));
                Add(update, "$organization", previous.OrganizationId);
                Add(update, "$id", previous.QueueId);
                update.ExecuteNonQuery();
            }

            ReplaceDirectoryMembers(
                connection,
                transaction,
                "queue_members",
                "queue_id",
                previous.OrganizationId,
                previous.QueueId,
                previous.MemberUserIds,
                previous.CreatedAt);
            if (timelineId is not null)
            {
                DeleteTimeline(connection, transaction, previous.OrganizationId, timelineId);
            }

            transaction.Commit();
        }
    }

    public void DeleteQueueForRollback(string organizationId, string queueId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(queueId, "queueId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            DeleteDirectoryRollback(
                connection,
                transaction,
                "queues",
                "queue_id",
                "queue_members",
                organizationId,
                queueId);
            transaction.Commit();
        }
    }
}
