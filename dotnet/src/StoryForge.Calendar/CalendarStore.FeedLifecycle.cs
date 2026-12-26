using Microsoft.Data.Sqlite;

namespace StoryForge.Calendar;

public sealed partial class CalendarStore
{
    public CalendarFeedRecord? GetFeedByTokenSelector(string? tokenSelector)
    {
        var selector = RequireTokenSelector(tokenSelector);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = $"""
                SELECT {FeedColumns}
                FROM platform_feeds
                WHERE token_selector = $selector;
                """;
            Add(command, "$selector", selector);
            using var reader = command.ExecuteReader();
            return reader.Read() ? ReadFeed(reader) : null;
        }
    }

    public CalendarFeedRecord UpdateFeedSelection(
        string organizationId,
        string feedId,
        string fieldSelectionJson,
        bool rotate,
        string? tokenSelector,
        string? tokenHash,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = RequireOrganization(organizationId);
        feedId = CalendarValidation.RequireId(feedId, "feedId");
        var fields = RequireJsonStringArray(fieldSelectionJson, "fieldSelectionJson", 32, 64);
        if (rotate)
        {
            tokenSelector = RequireTokenSelector(tokenSelector);
            tokenHash = RequireTokenHash(tokenHash);
        }

        var updatedAt = at.ToUniversalTime();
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

            if (current.Status != CalendarFeedStatus.Active)
            {
                throw new CalendarConflictException(
                    "The feed is revoked.",
                    "calendar.feed.revoked");
            }

            var calendar = ReadCalendar(connection, transaction, organizationId, current.CalendarId)
                ?? throw new CalendarNotFoundException("Calendar was not found.");
            if (calendar.Status != CalendarStatus.Active)
            {
                throw Invalid("An archived calendar cannot change feeds.");
            }

            var updated = ValidateFeed(current with
            {
                FieldSelectionJson = fields,
                TokenSelector = rotate ? tokenSelector! : current.TokenSelector,
                TokenHash = rotate ? tokenHash! : current.TokenHash,
                TokenVersion = rotate ? current.TokenVersion + 1 : current.TokenVersion,
                RotatedAt = rotate ? updatedAt : current.RotatedAt,
                UpdatedAt = updatedAt,
                Version = current.Version + 1,
            });
            try
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_feeds
                    SET field_selection_json = $fields,
                        token_selector = $selector,
                        token_hash = $hash,
                        token_version = $token_version,
                        rotated_at = $rotated,
                        updated_at = $updated,
                        version = $version
                    WHERE organization_id = $organization
                      AND feed_id = $id
                      AND version = $expected;
                    """;
                Add(update, "$fields", updated.FieldSelectionJson);
                Add(update, "$selector", updated.TokenSelector);
                Add(update, "$hash", updated.TokenHash);
                Add(update, "$token_version", updated.TokenVersion);
                Add(update, "$rotated", updated.RotatedAt is null
                    ? null
                    : Timestamp(updated.RotatedAt.Value));
                Add(update, "$updated", Timestamp(updated.UpdatedAt));
                Add(update, "$version", updated.Version);
                Add(update, "$organization", organizationId);
                Add(update, "$id", feedId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new CalendarConflictException(
                        "The feed changed since it was read.",
                        "calendar.feed.version-conflict");
                }
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "A feed with this token selector already exists.",
                    "calendar.feed.conflict");
            }

            transaction.Commit();
            return updated;
        }
    }

    public CalendarFeedRecord RotateFeed(
        string organizationId,
        string feedId,
        string tokenSelector,
        string tokenHash,
        int expectedVersion,
        DateTimeOffset at)
    {
        organizationId = RequireOrganization(organizationId);
        feedId = CalendarValidation.RequireId(feedId, "feedId");
        var selector = RequireTokenSelector(tokenSelector);
        var hash = RequireTokenHash(tokenHash);
        var rotatedAt = at.ToUniversalTime();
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

            if (current.Status != CalendarFeedStatus.Active)
            {
                throw new CalendarConflictException(
                    "The feed is revoked.",
                    "calendar.feed.revoked");
            }

            var updated = ValidateFeed(current with
            {
                TokenSelector = selector,
                TokenHash = hash,
                TokenVersion = current.TokenVersion + 1,
                RotatedAt = rotatedAt,
                UpdatedAt = rotatedAt,
                Version = current.Version + 1,
            });
            try
            {
                using var update = connection.CreateCommand();
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE platform_feeds
                    SET token_selector = $selector,
                        token_hash = $hash,
                        token_version = $token_version,
                        rotated_at = $rotated,
                        updated_at = $updated,
                        version = $version
                    WHERE organization_id = $organization
                      AND feed_id = $id
                      AND version = $expected;
                    """;
                Add(update, "$selector", updated.TokenSelector);
                Add(update, "$hash", updated.TokenHash);
                Add(update, "$token_version", updated.TokenVersion);
                Add(update, "$rotated", Timestamp(rotatedAt));
                Add(update, "$updated", Timestamp(rotatedAt));
                Add(update, "$version", updated.Version);
                Add(update, "$organization", organizationId);
                Add(update, "$id", feedId);
                Add(update, "$expected", expectedVersion);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new CalendarConflictException(
                        "The feed changed since it was read.",
                        "calendar.feed.version-conflict");
                }
            }
            catch (SqliteException exception) when (IsUniqueViolation(exception))
            {
                throw new CalendarConflictException(
                    "A feed with this token selector already exists.",
                    "calendar.feed.conflict");
            }

            transaction.Commit();
            return updated;
        }
    }

    public CalendarFeedRecord? RestoreFeedForRollback(CalendarFeedRecord feed)
    {
        ArgumentNullException.ThrowIfNull(feed);
        var normalized = ValidateFeed(feed);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                UPDATE platform_feeds
                SET calendar_id = $calendar,
                    scope = $scope,
                    publisher_user_id = $publisher,
                    field_selection_json = $fields,
                    token_selector = $selector,
                    token_hash = $hash,
                    token_version = $token_version,
                    status = $status,
                    rotated_at = $rotated,
                    revoked_at = $revoked,
                    updated_at = $updated,
                    version = $version
                WHERE organization_id = $organization AND feed_id = $id;
                """;
            Add(command, "$calendar", normalized.CalendarId);
            Add(command, "$scope", ScopeToken(normalized.Scope));
            Add(command, "$publisher", normalized.PublisherUserId);
            Add(command, "$fields", normalized.FieldSelectionJson);
            Add(command, "$selector", normalized.TokenSelector);
            Add(command, "$hash", normalized.TokenHash);
            Add(command, "$token_version", normalized.TokenVersion);
            Add(command, "$status", Token(normalized.Status));
            Add(command, "$rotated", normalized.RotatedAt is null
                ? null
                : Timestamp(normalized.RotatedAt.Value));
            Add(command, "$revoked", normalized.RevokedAt is null
                ? null
                : Timestamp(normalized.RevokedAt.Value));
            Add(command, "$updated", Timestamp(normalized.UpdatedAt));
            Add(command, "$version", normalized.Version);
            Add(command, "$organization", normalized.OrganizationId);
            Add(command, "$id", normalized.FeedId);
            command.ExecuteNonQuery();
            return normalized;
        }
    }
}
