using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    private const string FeedColumns =
        """
        feed_id, organization_id, calendar_id, scope, publisher_user_id,
        field_selection_json, token_selector, token_hash, token_version, status,
        created_at, rotated_at, revoked_at, updated_at, version
        """;

    private const string ConnectionColumns =
        """
        connection_id, organization_id, owner_user_id, owner_type, provider, status,
        secret_reference, granted_scopes_json, account_label, version,
        created_at, updated_at, revoked_at
        """;

    public CalendarFeedRecord CreateFeed(CalendarFeedRecord feed)
    {
        ArgumentNullException.ThrowIfNull(feed);
        var normalized = ValidateFeed(feed);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var calendar = ReadCalendar(
                connection,
                transaction,
                normalized.OrganizationId,
                normalized.CalendarId)
                ?? throw new CalendarNotFoundException("Calendar was not found.");
            if (calendar.Status != CalendarStatus.Active)
            {
                throw Invalid("An archived calendar cannot accept feeds.");
            }

            if (calendar.Scope != normalized.Scope)
            {
                throw Invalid("feed.scope must match the calendar scope.");
            }

            if (_directory is not null
                && !_directory.IsActiveOrganizationUser(
                    normalized.OrganizationId,
                    normalized.PublisherUserId))
            {
                throw Invalid("The feed publisher must be an active organization user.");
            }

            try
            {
                using var insert = connection.CreateCommand();
                insert.Transaction = transaction;
                insert.CommandText = """
                    INSERT INTO platform_feeds (
                        feed_id, organization_id, calendar_id, scope, publisher_user_id,
                        field_selection_json, token_selector, token_hash, token_version,
                        status, created_at, rotated_at, revoked_at, updated_at, version)
                    VALUES (
                        $id, $organization, $calendar, $scope, $publisher,
                        $fields, $selector, $hash, $token_version,
                        $status, $created, $rotated, $revoked, $updated, $version);
                    """;
                AddFeedParameters(insert, normalized);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "A feed with this id or token selector already exists.",
                    "calendar.feed.conflict");
            }

            transaction.Commit();
            return normalized;
        }
    }

    public CalendarFeedRecord? GetFeed(string organizationId, string feedId)
    {
        organizationId = RequireOrganization(organizationId);
        feedId = CalendarValidation.RequireId(feedId, "feedId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadFeed(connection, null, organizationId, feedId);
        }
    }

    public IReadOnlyList<CalendarFeedRecord> ListFeeds(
        string organizationId,
        string? calendarId = null,
        CalendarFeedStatus? status = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        if (calendarId is not null)
        {
            calendarId = CalendarValidation.RequireId(calendarId, "calendarId");
        }

        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {FeedColumns}
                FROM platform_feeds
                WHERE organization_id = $organization
                  AND ($calendar IS NULL OR calendar_id = $calendar)
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at, feed_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$calendar", calendarId);
            Add(command, "$status", status is null ? null : Token(status.Value));
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarFeedRecord>();
            while (reader.Read())
            {
                rows.Add(ReadFeed(reader));
            }

            return rows;
        }
    }

    public CalendarFeedRecord RevokeFeed(
        string organizationId,
        string feedId,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = RequireOrganization(organizationId);
        feedId = CalendarValidation.RequireId(feedId, "feedId");
        var revokedAt = at.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadFeed(connection, transaction, organizationId, feedId)
                ?? throw new CalendarNotFoundException("Feed was not found.");
            if (current.Version != expectedVersion)
            {
                throw new CalendarConflictException(
                    "The feed version does not match the current version.",
                    "calendar.feed.version-conflict");
            }

            if (current.Status == CalendarFeedStatus.Revoked)
            {
                transaction.Commit();
                return current;
            }

            var updated = ValidateFeed(current with
            {
                Status = CalendarFeedStatus.Revoked,
                RevokedAt = revokedAt,
                UpdatedAt = revokedAt,
                Version = current.Version + 1,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_feeds
                    SET status = 'revoked',
                        revoked_at = $revoked,
                        updated_at = $updated,
                        version = $version
                    WHERE organization_id = $organization
                      AND feed_id = $id
                      AND version = $expected;
                    """;
                Add(update, "$revoked", Timestamp(revokedAt));
                Add(update, "$updated", Timestamp(revokedAt));
                Add(update, "$version", updated.Version);
                Add(update, "$organization", organizationId);
                Add(update, "$id", feedId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The feed changed since it was read.",
                        "calendar.feed.version-conflict");
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    public CalendarConnectionRecord CreateConnection(CalendarConnectionRecord connectionRecord)
    {
        ArgumentNullException.ThrowIfNull(connectionRecord);
        var normalized = ValidateConnection(connectionRecord);
        if (_directory is not null
            && !_directory.IsActiveOrganizationUser(
                normalized.OrganizationId,
                normalized.OwnerUserId))
        {
            throw Invalid("The connection owner must be an active organization user.");
        }

        lock (_gate)
        {
            using var connection = Open();
            try
            {
                using var insert = connection.CreateCommand();
                insert.CommandText = """
                    INSERT INTO platform_connections (
                        connection_id, organization_id, owner_user_id, owner_type,
                        provider, status, secret_reference, granted_scopes_json,
                        account_label, version, created_at, updated_at, revoked_at)
                    VALUES (
                        $id, $organization, $owner, $owner_type,
                        $provider, $status, $secret_reference, $scopes,
                        $label, $version, $created, $updated, $revoked);
                    """;
                AddConnectionParameters(insert, normalized);
                insert.ExecuteNonQuery();
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "A connection with this id already exists.",
                    "calendar.connection.id-conflict");
            }

            return normalized;
        }
    }

    public CalendarConnectionRecord? GetConnection(
        string organizationId,
        string connectionId)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = CalendarValidation.RequireId(connectionId, "connectionId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadConnection(connection, null, organizationId, connectionId);
        }
    }

    public IReadOnlyList<CalendarConnectionRecord> ListConnections(
        string organizationId,
        CalendarConnectionStatus? status = null,
        int limit = 200)
    {
        organizationId = RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 500);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {ConnectionColumns}
                FROM platform_connections
                WHERE organization_id = $organization
                  AND ($status IS NULL OR status = $status)
                ORDER BY created_at, connection_id
                LIMIT $limit;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$status", status is null ? null : Token(status.Value));
            Add(command, "$limit", bounded);
            using var reader = command.ExecuteReader();
            var rows = new List<CalendarConnectionRecord>();
            while (reader.Read())
            {
                rows.Add(ReadConnection(reader));
            }

            return rows;
        }
    }

    public CalendarConnectionRecord RevokeConnection(
        string organizationId,
        string connectionId,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = RequireOrganization(organizationId);
        connectionId = CalendarValidation.RequireId(connectionId, "connectionId");
        var revokedAt = at.ToUniversalTime();
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadConnection(connection, transaction, organizationId, connectionId)
                ?? throw new CalendarNotFoundException("Connection was not found.");
            if (current.Version != expectedVersion)
            {
                throw new CalendarConflictException(
                    "The connection version does not match the current version.",
                    "calendar.connection.version-conflict");
            }

            if (current.Status == CalendarConnectionStatus.Revoked)
            {
                transaction.Commit();
                return current;
            }

            var updated = ValidateConnection(current with
            {
                Status = CalendarConnectionStatus.Revoked,
                SecretReference = null,
                RevokedAt = revokedAt,
                UpdatedAt = revokedAt,
                Version = current.Version + 1,
            });
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_connections
                    SET status = 'revoked',
                        secret_reference = NULL,
                        revoked_at = $revoked,
                        updated_at = $updated,
                        version = $version
                    WHERE organization_id = $organization
                      AND connection_id = $id
                      AND version = $expected;
                    """;
                Add(update, "$revoked", Timestamp(revokedAt));
                Add(update, "$updated", Timestamp(revokedAt));
                Add(update, "$version", updated.Version);
                Add(update, "$organization", organizationId);
                Add(update, "$id", connectionId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() == 0)
                {
                    throw new CalendarConflictException(
                        "The connection changed since it was read.",
                        "calendar.connection.version-conflict");
                }
            }

            transaction.Commit();
            return updated;
        }
    }

    private static CalendarFeedRecord ValidateFeed(CalendarFeedRecord feed)
    {
        var feedId = CalendarValidation.RequireId(feed.FeedId, "feedId");
        var organizationId = RequireOrganization(feed.OrganizationId);
        var calendarId = CalendarValidation.RequireId(feed.CalendarId, "calendarId");
        if (!Enum.IsDefined(feed.Scope))
        {
            throw Invalid("feed.scope must be personal, organization or project.");
        }

        var publisherUserId = CalendarValidation.RequireId(feed.PublisherUserId, "publisherUserId");
        var fields = RequireJsonStringArray(feed.FieldSelectionJson, "fieldSelectionJson", 32, 64);
        var selector = RequireTokenSelector(feed.TokenSelector);
        var hash = RequireTokenHash(feed.TokenHash);
        if (feed.TokenVersion < 1)
        {
            throw Invalid("tokenVersion must be at least 1.");
        }

        if (!Enum.IsDefined(feed.Status))
        {
            throw Invalid("feed.status must be active or revoked.");
        }

        if (feed.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        var createdAt = feed.CreatedAt.ToUniversalTime();
        var updatedAt = feed.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        DateTimeOffset? rotatedAt = feed.RotatedAt?.ToUniversalTime();
        DateTimeOffset? revokedAt = feed.RevokedAt?.ToUniversalTime();
        if (feed.Status == CalendarFeedStatus.Revoked && revokedAt is null)
        {
            throw Invalid("A revoked feed requires revokedAt.");
        }

        if (feed.Status == CalendarFeedStatus.Active && revokedAt is not null)
        {
            throw Invalid("revokedAt is only allowed when status is revoked.");
        }

        if (rotatedAt is not null && rotatedAt < createdAt)
        {
            throw Invalid("rotatedAt must not be earlier than createdAt.");
        }

        return new CalendarFeedRecord(
            feedId,
            organizationId,
            calendarId,
            feed.Scope,
            publisherUserId,
            fields,
            selector,
            hash,
            feed.TokenVersion,
            feed.Status,
            createdAt,
            rotatedAt,
            revokedAt,
            updatedAt,
            feed.Version);
    }

    private static void AddFeedParameters(SqliteCommand command, CalendarFeedRecord feed)
    {
        Add(command, "$id", feed.FeedId);
        Add(command, "$organization", feed.OrganizationId);
        Add(command, "$calendar", feed.CalendarId);
        Add(command, "$scope", ScopeToken(feed.Scope));
        Add(command, "$publisher", feed.PublisherUserId);
        Add(command, "$fields", feed.FieldSelectionJson);
        Add(command, "$selector", feed.TokenSelector);
        Add(command, "$hash", feed.TokenHash);
        Add(command, "$token_version", feed.TokenVersion);
        Add(command, "$status", Token(feed.Status));
        Add(command, "$created", Timestamp(feed.CreatedAt));
        Add(command, "$rotated", feed.RotatedAt is null ? null : Timestamp(feed.RotatedAt.Value));
        Add(command, "$revoked", feed.RevokedAt is null ? null : Timestamp(feed.RevokedAt.Value));
        Add(command, "$updated", Timestamp(feed.UpdatedAt));
        Add(command, "$version", feed.Version);
    }

    private static CalendarFeedRecord? ReadFeed(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string feedId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {FeedColumns}
            FROM platform_feeds
            WHERE organization_id = $organization AND feed_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", feedId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadFeed(reader) : null;
    }

    private static CalendarFeedRecord ReadFeed(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            ParseToken<CalendarScope>(reader.GetString(3), "scope"),
            reader.GetString(4),
            reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetInt32(8),
            ParseToken<CalendarFeedStatus>(reader.GetString(9), "status"),
            ParseTimestamp(reader.GetString(10)),
            reader.IsDBNull(11) ? null : ParseTimestamp(reader.GetString(11)),
            reader.IsDBNull(12) ? null : ParseTimestamp(reader.GetString(12)),
            ParseTimestamp(reader.GetString(13)),
            reader.GetInt32(14));

    private static CalendarConnectionRecord ValidateConnection(CalendarConnectionRecord record)
    {
        var connectionId = CalendarValidation.RequireId(record.ConnectionId, "connectionId");
        var organizationId = RequireOrganization(record.OrganizationId);
        var ownerUserId = CalendarValidation.RequireId(record.OwnerUserId, "ownerUserId");
        if (!Enum.IsDefined(record.OwnerType))
        {
            throw Invalid("ownerType must be user or organization.");
        }

        var provider = RequireProvider(record.Provider);
        if (!Enum.IsDefined(record.Status))
        {
            throw Invalid("connection status is not supported.");
        }

        var secretReference = OptionalSecretReference(record.SecretReference);
        var scopes = RequireJsonStringArray(record.GrantedScopesJson, "grantedScopesJson", 32, 256);
        var label = OptionalSafeLabel(
            record.AccountLabel,
            "accountLabel",
            CalendarLimits.MaxSafeLabelLength);
        if (record.Version < 1)
        {
            throw Invalid("version must be at least 1.");
        }

        var createdAt = record.CreatedAt.ToUniversalTime();
        var updatedAt = record.UpdatedAt.ToUniversalTime();
        if (updatedAt < createdAt)
        {
            throw Invalid("updatedAt must not be earlier than createdAt.");
        }

        DateTimeOffset? revokedAt = record.RevokedAt?.ToUniversalTime();
        if (record.Status is CalendarConnectionStatus.Connected
                or CalendarConnectionStatus.NeedsReauth
            && secretReference is null)
        {
            throw Invalid("A connected or re-authentication connection requires a vault:// secretReference.");
        }

        if (record.Status is CalendarConnectionStatus.Disabled or CalendarConnectionStatus.Revoked
            && secretReference is not null)
        {
            throw Invalid("A disabled or revoked connection must not retain a secretReference.");
        }

        if (record.Status == CalendarConnectionStatus.Revoked && revokedAt is null)
        {
            throw Invalid("A revoked connection requires revokedAt.");
        }

        if (record.Status != CalendarConnectionStatus.Revoked && revokedAt is not null)
        {
            throw Invalid("revokedAt is only allowed when status is revoked.");
        }

        return new CalendarConnectionRecord(
            connectionId,
            organizationId,
            ownerUserId,
            record.OwnerType,
            provider,
            record.Status,
            secretReference,
            scopes,
            label,
            record.Version,
            createdAt,
            updatedAt,
            revokedAt);
    }

    private static void AddConnectionParameters(
        SqliteCommand command,
        CalendarConnectionRecord connectionRecord)
    {
        Add(command, "$id", connectionRecord.ConnectionId);
        Add(command, "$organization", connectionRecord.OrganizationId);
        Add(command, "$owner", connectionRecord.OwnerUserId);
        Add(command, "$owner_type", Token(connectionRecord.OwnerType));
        Add(command, "$provider", connectionRecord.Provider);
        Add(command, "$status", Token(connectionRecord.Status));
        Add(command, "$secret_reference", connectionRecord.SecretReference);
        Add(command, "$scopes", connectionRecord.GrantedScopesJson);
        Add(command, "$label", connectionRecord.AccountLabel);
        Add(command, "$version", connectionRecord.Version);
        Add(command, "$created", Timestamp(connectionRecord.CreatedAt));
        Add(command, "$updated", Timestamp(connectionRecord.UpdatedAt));
        Add(command, "$revoked", connectionRecord.RevokedAt is null
            ? null
            : Timestamp(connectionRecord.RevokedAt.Value));
    }

    private static CalendarConnectionRecord? ReadConnection(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string connectionId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = $"""
            SELECT {ConnectionColumns}
            FROM platform_connections
            WHERE organization_id = $organization AND connection_id = $id;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$id", connectionId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadConnection(reader) : null;
    }

    private static CalendarConnectionRecord ReadConnection(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            ParseToken<CalendarConnectionOwnerType>(reader.GetString(3), "owner_type"),
            reader.GetString(4),
            ParseToken<CalendarConnectionStatus>(reader.GetString(5), "status"),
            reader.IsDBNull(6) ? null : reader.GetString(6),
            reader.GetString(7),
            reader.IsDBNull(8) ? null : reader.GetString(8),
            reader.GetInt32(9),
            ParseTimestamp(reader.GetString(10)),
            ParseTimestamp(reader.GetString(11)),
            reader.IsDBNull(12) ? null : ParseTimestamp(reader.GetString(12)));
}
