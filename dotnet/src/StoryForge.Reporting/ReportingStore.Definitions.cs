using Microsoft.Data.Sqlite;

namespace StoryForge.Reporting;

public sealed partial class ReportingStore
{
    public ReportDefinitionVersionRecord CreateDefinitionDraft(
        ReportDefinition definition,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!string.Equals(
                definition.Status,
                ReportDefinitionStatuses.Draft,
                StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "New report definition versions must start as drafts.",
                "report.status.invalid");
        }

        ReportDefinitionValidator.Validate(definition);
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (FindDefinitionRow(connection, transaction, definition) is not null)
            {
                throw new ReportingConflictException(
                    $"Report definition '{definition.ReportKey}@{definition.Version}' already exists.",
                    "report.version.exists");
            }

            using (var identity = connection.CreateCommand())
            {
                identity.Transaction = transaction;
                identity.CommandText =
                    """
                    INSERT INTO report_definitions (
                        organization_id, report_key, created_at, updated_at, archived_at)
                    VALUES ($organization, $key, $now, $now, NULL)
                    ON CONFLICT (organization_id, report_key) DO UPDATE SET
                        updated_at = excluded.updated_at,
                        archived_at = NULL;
                    """;
                Add(identity, "$organization", definition.OrganizationId);
                Add(identity, "$key", definition.ReportKey);
                Add(identity, "$now", timestamp);
                identity.ExecuteNonQuery();
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText =
                    """
                    INSERT INTO report_definition_versions (
                        organization_id, report_key, version, status, definition_json,
                        created_at, updated_at, published_at, archived_at)
                    VALUES (
                        $organization, $key, $version, 'draft', $json,
                        $now, $now, NULL, NULL);
                    """;
                Add(insert, "$organization", definition.OrganizationId);
                Add(insert, "$key", definition.ReportKey);
                Add(insert, "$version", definition.Version);
                Add(insert, "$json", SerializeDefinition(definition));
                Add(insert, "$now", timestamp);
                insert.ExecuteNonQuery();
            }

            var record = ReadDefinition(
                connection,
                transaction,
                definition.OrganizationId,
                definition.ReportKey,
                definition.Version)!;
            transaction.Commit();
            return record;
        }
    }

    public ReportDefinitionVersionRecord? UpdateDefinitionDraft(
        ReportDefinition definition,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(definition);
        if (!string.Equals(
                definition.Status,
                ReportDefinitionStatuses.Draft,
                StringComparison.Ordinal))
        {
            throw new ReportingConflictException(
                "Published report definition versions are immutable.",
                "report.version.immutable");
        }

        ReportDefinitionValidator.Validate(definition);
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var existing = FindDefinitionRow(connection, transaction, definition);
            if (existing is null)
            {
                transaction.Commit();
                return null;
            }

            if (!string.Equals(existing.Value.Status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal)
                || existing.Value.PublishedAt is not null)
            {
                throw new ReportingConflictException(
                    "Published report definition versions are immutable.",
                    "report.version.immutable");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_definition_versions
                    SET definition_json = $json, updated_at = $now
                    WHERE organization_id = $organization
                      AND report_key = $key
                      AND version = $version
                      AND status = 'draft'
                      AND published_at IS NULL;
                    """;
                Add(update, "$json", SerializeDefinition(definition));
                Add(update, "$now", timestamp);
                Add(update, "$organization", definition.OrganizationId);
                Add(update, "$key", definition.ReportKey);
                Add(update, "$version", definition.Version);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new ReportingConflictException(
                        "Published report definition versions are immutable.",
                        "report.version.immutable");
                }
            }

            TouchDefinitionIdentity(
                connection,
                transaction,
                definition.OrganizationId,
                definition.ReportKey,
                timestamp);
            var record = ReadDefinition(
                connection,
                transaction,
                definition.OrganizationId,
                definition.ReportKey,
                definition.Version)!;
            transaction.Commit();
            return record;
        }
    }

    public ReportDefinitionVersionRecord? PublishDefinitionVersion(
        string organizationId,
        string reportKey,
        int version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        ReportingIdentifiers.ValidateVersion(version, nameof(version));
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText =
                    """
                    SELECT status, published_at
                    FROM report_definition_versions
                    WHERE organization_id = $organization
                      AND report_key = $key
                      AND version = $version;
                    """;
                Add(select, "$organization", organizationId);
                Add(select, "$key", reportKey);
                Add(select, "$version", version);
                using var reader = select.ExecuteReader();
                if (!reader.Read())
                {
                    transaction.Commit();
                    return null;
                }

                var status = reader.GetString(0);
                var published = reader.IsDBNull(1) ? null : reader.GetString(1);
                if (string.Equals(status, ReportDefinitionStatuses.Published, StringComparison.Ordinal)
                    && published is not null)
                {
                    reader.Close();
                    var current = ReadDefinition(
                        connection,
                        transaction,
                        organizationId,
                        reportKey,
                        version)!;
                    transaction.Commit();
                    return current;
                }

                if (published is not null
                    || !string.Equals(status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal))
                {
                    throw new ReportingConflictException(
                        "Archived report definition versions cannot be published.",
                        "report.version.immutable");
                }
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_definition_versions
                    SET status = 'published', published_at = $now, updated_at = $now
                    WHERE organization_id = $organization
                      AND report_key = $key
                      AND version = $version
                      AND status = 'draft'
                      AND published_at IS NULL;
                    """;
                Add(update, "$now", timestamp);
                Add(update, "$organization", organizationId);
                Add(update, "$key", reportKey);
                Add(update, "$version", version);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new ReportingConflictException(
                        "Report definition version could not be published.",
                        "report.version.immutable");
                }
            }

            TouchDefinitionIdentity(
                connection,
                transaction,
                organizationId,
                reportKey,
                timestamp);
            var record = ReadDefinition(
                connection,
                transaction,
                organizationId,
                reportKey,
                version)!;
            transaction.Commit();
            return record;
        }
    }

    public ReportDefinitionVersionRecord? ArchiveDefinitionVersion(
        string organizationId,
        string reportKey,
        int version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        ReportingIdentifiers.ValidateVersion(version, nameof(version));
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var select = connection.CreateCommand())
            {
                select.Transaction = transaction;
                select.CommandText =
                    """
                    SELECT status, published_at
                    FROM report_definition_versions
                    WHERE organization_id = $organization
                      AND report_key = $key
                      AND version = $version;
                    """;
                Add(select, "$organization", organizationId);
                Add(select, "$key", reportKey);
                Add(select, "$version", version);
                using var reader = select.ExecuteReader();
                if (!reader.Read())
                {
                    transaction.Commit();
                    return null;
                }

                var status = reader.GetString(0);
                if (string.Equals(status, ReportDefinitionStatuses.Archived, StringComparison.Ordinal))
                {
                    reader.Close();
                    var current = ReadDefinition(
                        connection,
                        transaction,
                        organizationId,
                        reportKey,
                        version)!;
                    transaction.Commit();
                    return current;
                }

                if (!string.Equals(status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
                {
                    throw new ReportingConflictException(
                        "Only published report definition versions can be archived.",
                        "report.version.immutable");
                }
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_definition_versions
                    SET status = 'archived', archived_at = $now, updated_at = $now
                    WHERE organization_id = $organization
                      AND report_key = $key
                      AND version = $version
                      AND status = 'published';
                    """;
                Add(update, "$now", timestamp);
                Add(update, "$organization", organizationId);
                Add(update, "$key", reportKey);
                Add(update, "$version", version);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new ReportingConflictException(
                        "Report definition version could not be archived.",
                        "report.version.immutable");
                }
            }

            using (var identity = connection.CreateCommand())
            {
                identity.Transaction = transaction;
                identity.CommandText =
                    """
                    UPDATE report_definitions
                    SET updated_at = $now, archived_at = $now
                    WHERE organization_id = $organization AND report_key = $key;
                    """;
                Add(identity, "$now", timestamp);
                Add(identity, "$organization", organizationId);
                Add(identity, "$key", reportKey);
                identity.ExecuteNonQuery();
            }

            var record = ReadDefinition(
                connection,
                transaction,
                organizationId,
                reportKey,
                version)!;
            transaction.Commit();
            return record;
        }
    }

    public ReportDefinitionVersionRecord? GetDefinitionVersion(
        string organizationId,
        string reportKey,
        int version)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        ReportingIdentifiers.ValidateVersion(version, nameof(version));
        lock (_gate)
        {
            using var connection = Open();
            return ReadDefinition(connection, null, organizationId, reportKey, version);
        }
    }

    public IReadOnlyList<ReportDefinitionVersionRecord> ListDefinitionVersions(
        string organizationId,
        string? reportKey = null)
    {
        RequireOrganization(organizationId);
        if (reportKey is not null)
        {
            ReportingIdentifiers.Validate(reportKey, nameof(reportKey));
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT definition_json, status, created_at, updated_at, published_at, archived_at
                FROM report_definition_versions
                WHERE organization_id = $organization
                  AND ($key IS NULL OR report_key = $key)
                ORDER BY report_key, version DESC;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", reportKey);
            using var reader = command.ExecuteReader();
            var rows = new List<ReportDefinitionVersionRecord>();
            while (reader.Read())
            {
                rows.Add(ReadDefinitionColumns(reader));
            }

            return rows;
        }
    }

    private static string SerializeDefinition(ReportDefinition definition) =>
        System.Text.Json.JsonSerializer.Serialize(definition, Json);

    private static ReportDefinitionVersionRecord ReadDefinitionColumns(SqliteDataReader reader)
    {
        var status = reader.GetString(1);
        ReportDefinition definition;
        try
        {
            definition = System.Text.Json.JsonSerializer.Deserialize<ReportDefinition>(
                    reader.GetString(0),
                    Json)
                ?? throw new ReportingCorruptionException("A stored report definition is empty.");
        }
        catch (System.Text.Json.JsonException exception)
        {
            throw new ReportingCorruptionException(
                "A stored report definition is not valid JSON.",
                "report.definition.corrupt",
                exception);
        }

        return new ReportDefinitionVersionRecord(
            definition with { Status = status },
            ParseTimestamp(reader.GetString(2)),
            ParseTimestamp(reader.GetString(3)),
            reader.IsDBNull(4) ? null : ParseTimestamp(reader.GetString(4)),
            reader.IsDBNull(5) ? null : ParseTimestamp(reader.GetString(5)));
    }

    private static (string Status, string? PublishedAt)? FindDefinitionRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReportDefinition definition)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            SELECT status, published_at
            FROM report_definition_versions
            WHERE organization_id = $organization
              AND report_key = $key
              AND version = $version;
            """;
        Add(command, "$organization", definition.OrganizationId);
        Add(command, "$key", definition.ReportKey);
        Add(command, "$version", definition.Version);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1))
            : null;
    }

    private static ReportDefinitionVersionRecord? ReadDefinition(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string reportKey,
        int version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            SELECT definition_json, status, created_at, updated_at, published_at, archived_at
            FROM report_definition_versions
            WHERE organization_id = $organization
              AND report_key = $key
              AND version = $version;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$key", reportKey);
        Add(command, "$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadDefinitionColumns(reader) : null;
    }

    private static void TouchDefinitionIdentity(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string reportKey,
        string timestamp)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            UPDATE report_definitions
            SET updated_at = $now
            WHERE organization_id = $organization AND report_key = $key;
            """;
        Add(command, "$now", timestamp);
        Add(command, "$organization", organizationId);
        Add(command, "$key", reportKey);
        command.ExecuteNonQuery();
    }

}
