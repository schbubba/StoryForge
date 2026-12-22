using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    private const string TeamRowColumns = """
        team_id, organization_id, name, description, status,
        created_at, updated_at, disabled_at
        """;

    private const string QueueRowColumns = """
        queue_id, organization_id, name, description, status,
        created_at, updated_at, disabled_at
        """;

    public IReadOnlyList<TeamRecord> ListTeams(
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
                SELECT {TeamRowColumns}
                FROM teams
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY name COLLATE NOCASE, team_id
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

            return rows.Select(row => new TeamRecord(
                row.Id,
                organizationId,
                row.Name,
                row.Description,
                row.Status,
                ReadDirectoryMembers(connection, null, "team_members", "team_id", organizationId, row.Id),
                row.CreatedAt,
                row.UpdatedAt,
                row.DisabledAt)).ToArray();
        }
    }

    public TeamRecord? GetTeam(string organizationId, string teamId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(teamId, "teamId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadTeamRow(connection, null, organizationId, teamId);
        }
    }

    public TeamChangeResult CreateTeam(
        string organizationId,
        string? name,
        string? description,
        IReadOnlyList<string>? memberUserIds,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        var cleanName = RequireDirectoryName(name, "team");
        var cleanDescription = OptionalText(description, 2000, "description");
        var members = NormalizeMemberIds(memberUserIds);
        var teamId = OperationsIds.NewTeam();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO teams (
                        team_id, organization_id, name, description, status,
                        created_at, updated_at, disabled_at)
                    VALUES (
                        $id, $organization, $name, $description, 'active',
                        $created, $created, NULL);
                    """;
                Add(insert, "$id", teamId);
                Add(insert, "$organization", organizationId);
                Add(insert, "$name", cleanName);
                Add(insert, "$description", cleanDescription);
                Add(insert, "$created", Timestamp(now));
                insert.ExecuteNonQuery();
            }

            InsertDirectoryMembers(
                connection,
                transaction,
                "team_members",
                "team_id",
                organizationId,
                teamId,
                members,
                now);
            var current = ReadTeamRow(connection, transaction, organizationId, teamId)!;
            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "team",
                teamId,
                "team.created",
                actor,
                "team.created",
                new Dictionary<string, object?>
                {
                    ["status"] = current.Status,
                    ["memberCount"] = current.MemberUserIds.Count,
                },
                now);
            transaction.Commit();
            return new TeamChangeResult(
                current,
                current,
                [],
                timelineId,
                true);
        }
    }

    public TeamChangeResult? UpdateTeam(
        string organizationId,
        string teamId,
        string? name,
        string? description,
        IReadOnlyList<string>? memberUserIds,
        bool membersSpecified,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(teamId, "teamId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadTeamRow(connection, transaction, organizationId, teamId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            EnsureDirectoryActive(current.Status, "team");
            var changedFields = new List<string>();
            var cleanName = current.Name;
            if (name is not null)
            {
                var value = RequireDirectoryName(name, "team");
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
                return new TeamChangeResult(current, current, [], null, false);
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE teams
                    SET name = $name, description = $description, updated_at = $updated
                    WHERE organization_id = $organization AND team_id = $id;
                    """;
                Add(update, "$name", cleanName);
                Add(update, "$description", cleanDescription);
                Add(update, "$updated", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$id", teamId);
                update.ExecuteNonQuery();
            }

            if (membersSpecified)
            {
                ReplaceDirectoryMembers(
                    connection,
                    transaction,
                    "team_members",
                    "team_id",
                    organizationId,
                    teamId,
                    members,
                    now);
            }

            var updated = ReadTeamRow(connection, transaction, organizationId, teamId)!;
            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "team",
                teamId,
                "team.updated",
                actor,
                "team.updated",
                new Dictionary<string, object?>
                {
                    ["changedFields"] = changedFields,
                },
                now);
            transaction.Commit();
            return new TeamChangeResult(
                current,
                updated,
                changedFields,
                timelineId,
                true);
        }
    }

    public TeamChangeResult? DisableTeam(
        string organizationId,
        string teamId,
        DateTimeOffset? expectedUpdatedAt,
        OperationsActor actor,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(teamId, "teamId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadTeamRow(connection, transaction, organizationId, teamId);
            if (current is null)
            {
                return null;
            }

            EnsureExpectedUpdatedAt(current.UpdatedAt, expectedUpdatedAt);
            if (string.Equals(current.Status, DirectoryStates.Disabled, StringComparison.Ordinal))
            {
                transaction.Commit();
                return new TeamChangeResult(current, current, [], null, false);
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE teams
                    SET status = 'disabled', updated_at = $updated, disabled_at = $updated
                    WHERE organization_id = $organization AND team_id = $id;
                    """;
                Add(update, "$updated", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$id", teamId);
                update.ExecuteNonQuery();
            }

            var updated = ReadTeamRow(connection, transaction, organizationId, teamId)!;
            var timelineId = InsertTimeline(
                connection,
                transaction,
                organizationId,
                null,
                "team",
                teamId,
                "team.disabled",
                actor,
                "team.disabled",
                new Dictionary<string, object?>
                {
                    ["priorStatus"] = DirectoryStates.Active,
                    ["status"] = DirectoryStates.Disabled,
                },
                now);
            transaction.Commit();
            return new TeamChangeResult(
                current,
                updated,
                ["status"],
                timelineId,
                true);
        }
    }

    public void RestoreTeam(TeamRecord previous, string? timelineId)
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
                    UPDATE teams
                    SET name = $name, description = $description, status = $status,
                        updated_at = $updated, disabled_at = $disabled
                    WHERE organization_id = $organization AND team_id = $id;
                    """;
                Add(update, "$name", previous.Name);
                Add(update, "$description", previous.Description);
                Add(update, "$status", previous.Status);
                Add(update, "$updated", Timestamp(previous.UpdatedAt));
                Add(update, "$disabled", previous.DisabledAt is null ? null : Timestamp(previous.DisabledAt.Value));
                Add(update, "$organization", previous.OrganizationId);
                Add(update, "$id", previous.TeamId);
                update.ExecuteNonQuery();
            }

            ReplaceDirectoryMembers(
                connection,
                transaction,
                "team_members",
                "team_id",
                previous.OrganizationId,
                previous.TeamId,
                previous.MemberUserIds,
                previous.CreatedAt);
            if (timelineId is not null)
            {
                DeleteTimeline(connection, transaction, previous.OrganizationId, timelineId);
            }

            transaction.Commit();
        }
    }

    public void DeleteTeamForRollback(string organizationId, string teamId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(teamId, "teamId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            DeleteDirectoryRollback(
                connection,
                transaction,
                "teams",
                "team_id",
                "team_members",
                organizationId,
                teamId);
            transaction.Commit();
        }
    }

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

    private static TeamRecord? ReadTeamRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string teamId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {TeamRowColumns}
            FROM teams
            WHERE organization_id = $organization AND team_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", teamId);
        TeamRecord? result = null;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                result = new TeamRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetString(4),
                    [],
                    ParseTimestamp(reader.GetString(5)),
                    ParseTimestamp(reader.GetString(6)),
                    reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)));
            }
        }

        return result is null
            ? null
            : result with
            {
                MemberUserIds = ReadDirectoryMembers(
                    connection,
                    transaction,
                    "team_members",
                    "team_id",
                    organizationId,
                    result.TeamId),
            };
    }

    private static QueueRecord? ReadQueueRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string queueId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {QueueRowColumns}
            FROM queues
            WHERE organization_id = $organization AND queue_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", queueId);
        QueueRecord? result = null;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                result = new QueueRecord(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    reader.IsDBNull(3) ? null : reader.GetString(3),
                    reader.GetString(4),
                    [],
                    ParseTimestamp(reader.GetString(5)),
                    ParseTimestamp(reader.GetString(6)),
                    reader.IsDBNull(7) ? null : ParseTimestamp(reader.GetString(7)));
            }
        }

        return result is null
            ? null
            : result with
            {
                MemberUserIds = ReadDirectoryMembers(
                    connection,
                    transaction,
                    "queue_members",
                    "queue_id",
                    organizationId,
                    result.QueueId),
            };
    }

    private static IReadOnlyList<string> ReadDirectoryMembers(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string table,
        string idColumn,
        string organizationId,
        string directoryId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT user_id FROM {table}
            WHERE organization_id = $organization AND {idColumn} = $id
            ORDER BY user_id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", directoryId);
        using var reader = command.ExecuteReader();
        var members = new List<string>();
        while (reader.Read())
        {
            members.Add(reader.GetString(0));
        }

        return members;
    }

    private static void InsertDirectoryMembers(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string idColumn,
        string organizationId,
        string directoryId,
        IReadOnlyList<string> members,
        DateTimeOffset now)
    {
        foreach (var userId in members)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = $"""
                INSERT OR IGNORE INTO {table} (
                    organization_id, {idColumn}, user_id, created_at)
                VALUES ($organization, $id, $user, $created);
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$id", directoryId);
            Add(command, "$user", userId);
            Add(command, "$created", Timestamp(now));
            command.ExecuteNonQuery();
        }
    }

    private static void ReplaceDirectoryMembers(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string idColumn,
        string organizationId,
        string directoryId,
        IReadOnlyList<string> members,
        DateTimeOffset now)
    {
        using (var delete = connection.CreateCommand())
        {
            delete.Transaction = transaction;
            delete.CommandText = $"""
                DELETE FROM {table}
                WHERE organization_id = $organization AND {idColumn} = $id;
                """;
            Add(delete, "$organization", organizationId);
            Add(delete, "$id", directoryId);
            delete.ExecuteNonQuery();
        }

        InsertDirectoryMembers(
            connection,
            transaction,
            table,
            idColumn,
            organizationId,
            directoryId,
            members,
            now);
    }

    private static void DeleteDirectoryRollback(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string table,
        string idColumn,
        string memberTable,
        string organizationId,
        string directoryId)
    {
        foreach (var statement in new[]
                 {
                     $"""
                      DELETE FROM {memberTable}
                      WHERE organization_id = $organization AND {idColumn} = $id;
                      """,
                     $"""
                      DELETE FROM {table}
                      WHERE organization_id = $organization AND {idColumn} = $id;
                      """,
                 })
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = statement;
            Add(command, "$organization", organizationId);
            Add(command, "$id", directoryId);
            command.ExecuteNonQuery();
        }

        using var timeline = connection.CreateCommand();
        timeline.Transaction = transaction;
        timeline.CommandText = """
            DELETE FROM operation_timeline
            WHERE organization_id = $organization
              AND entity_id = $id
              AND entity_type IN ('team', 'queue');
            """;
        Add(timeline, "$organization", organizationId);
        Add(timeline, "$id", directoryId);
        timeline.ExecuteNonQuery();
    }

    private static string? NormalizeOptionalDirectoryStatus(string? status)
    {
        if (string.IsNullOrWhiteSpace(status))
        {
            return null;
        }

        var normalized = status.Trim().ToLowerInvariant();
        if (!DirectoryStates.IsValid(normalized))
        {
            throw new OperationsValidationException("status must be active or disabled.");
        }

        return normalized;
    }

    private static string RequireDirectoryName(string? value, string kind)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.Length == 0 || name.Length > 200 || name.Contains('\0'))
        {
            throw new OperationsValidationException(
                $"{kind} name is required and must be at most 200 characters.");
        }

        return name;
    }

    private static IReadOnlyList<string> NormalizeMemberIds(IReadOnlyList<string>? values)
    {
        if (values is null || values.Count == 0)
        {
            return [];
        }

        if (values.Count > 200)
        {
            throw new OperationsValidationException("memberUserIds has too many entries.");
        }

        var result = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var value in values)
        {
            var clean = value?.Trim() ?? string.Empty;
            if (!OperationsDefinitionValidator.IsSafeToken(clean, 128))
            {
                throw new OperationsValidationException(
                    "memberUserIds must contain safe user identifiers.");
            }

            result.Add(clean);
        }

        return result.ToArray();
    }

    private static void EnsureDirectoryActive(string status, string kind)
    {
        if (!string.Equals(status, DirectoryStates.Active, StringComparison.Ordinal))
        {
            throw new OperationsConflictException($"The {kind} is disabled.");
        }
    }

    private static void RequirePage(int limit, int offset)
    {
        if (limit is < 1 or > 500)
        {
            throw new OperationsValidationException("limit must be between 1 and 500.");
        }

        if (offset < 0)
        {
            throw new OperationsValidationException("offset must be zero or greater.");
        }
    }
}
