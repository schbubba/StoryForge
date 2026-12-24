using Microsoft.Data.Sqlite;

namespace StoryForge.Reporting;

public sealed partial class ReportingStore
{
    public ReportTemplateVersionRecord CreateTemplateDraft(
        ReportTemplate template,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!string.Equals(
                template.Status,
                ReportDefinitionStatuses.Draft,
                StringComparison.Ordinal))
        {
            throw new ReportingValidationException(
                "New report template versions must start as drafts.",
                "report.status.invalid");
        }

        ReportTemplateValidator.Validate(template);
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            if (FindTemplateRow(connection, transaction, template) is not null)
            {
                throw new ReportingConflictException(
                    $"Report template '{template.TemplateKey}@{template.Version}' already exists.",
                    "report.version.exists");
            }

            using (var identity = connection.CreateCommand())
            {
                identity.Transaction = transaction;
                identity.CommandText =
                    """
                    INSERT INTO report_templates (
                        organization_id, template_key, created_at, updated_at, archived_at)
                    VALUES ($organization, $key, $now, $now, NULL)
                    ON CONFLICT (organization_id, template_key) DO UPDATE SET
                        updated_at = excluded.updated_at,
                        archived_at = NULL;
                    """;
                Add(identity, "$organization", template.OrganizationId);
                Add(identity, "$key", template.TemplateKey);
                Add(identity, "$now", timestamp);
                identity.ExecuteNonQuery();
            }

            using (var insert = connection.CreateCommand())
            {
                insert.Transaction = transaction;
                insert.CommandText =
                    """
                    INSERT INTO report_template_versions (
                        organization_id, template_key, version, status, template_json,
                        created_at, updated_at, published_at, archived_at)
                    VALUES (
                        $organization, $key, $version, 'draft', $json,
                        $now, $now, NULL, NULL);
                    """;
                Add(insert, "$organization", template.OrganizationId);
                Add(insert, "$key", template.TemplateKey);
                Add(insert, "$version", template.Version);
                Add(insert, "$json", SerializeTemplate(template));
                Add(insert, "$now", timestamp);
                insert.ExecuteNonQuery();
            }

            var record = ReadTemplate(
                connection,
                transaction,
                template.OrganizationId,
                template.TemplateKey,
                template.Version)!;
            transaction.Commit();
            return record;
        }
    }

    public ReportTemplateVersionRecord? UpdateTemplateDraft(
        ReportTemplate template,
        DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(template);
        if (!string.Equals(
                template.Status,
                ReportDefinitionStatuses.Draft,
                StringComparison.Ordinal))
        {
            throw new ReportingConflictException(
                "Published report template versions are immutable.",
                "report.version.immutable");
        }

        ReportTemplateValidator.Validate(template);
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var existing = FindTemplateRow(connection, transaction, template);
            if (existing is null)
            {
                transaction.Commit();
                return null;
            }

            if (!string.Equals(existing.Value.Status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal)
                || existing.Value.PublishedAt is not null)
            {
                throw new ReportingConflictException(
                    "Published report template versions are immutable.",
                    "report.version.immutable");
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_template_versions
                    SET template_json = $json, updated_at = $now
                    WHERE organization_id = $organization
                      AND template_key = $key
                      AND version = $version
                      AND status = 'draft'
                      AND published_at IS NULL;
                    """;
                Add(update, "$json", SerializeTemplate(template));
                Add(update, "$now", timestamp);
                Add(update, "$organization", template.OrganizationId);
                Add(update, "$key", template.TemplateKey);
                Add(update, "$version", template.Version);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new ReportingConflictException(
                        "Published report template versions are immutable.",
                        "report.version.immutable");
                }
            }

            TouchTemplateIdentity(
                connection,
                transaction,
                template.OrganizationId,
                template.TemplateKey,
                timestamp);
            var record = ReadTemplate(
                connection,
                transaction,
                template.OrganizationId,
                template.TemplateKey,
                template.Version)!;
            transaction.Commit();
            return record;
        }
    }

    public ReportTemplateVersionRecord? PublishTemplateVersion(
        string organizationId,
        string templateKey,
        int version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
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
                    FROM report_template_versions
                    WHERE organization_id = $organization
                      AND template_key = $key
                      AND version = $version;
                    """;
                Add(select, "$organization", organizationId);
                Add(select, "$key", templateKey);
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
                    var current = ReadTemplate(
                        connection,
                        transaction,
                        organizationId,
                        templateKey,
                        version)!;
                    transaction.Commit();
                    return current;
                }

                if (published is not null
                    || !string.Equals(status, ReportDefinitionStatuses.Draft, StringComparison.Ordinal))
                {
                    throw new ReportingConflictException(
                        "Archived report template versions cannot be published.",
                        "report.version.immutable");
                }
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_template_versions
                    SET status = 'published', published_at = $now, updated_at = $now
                    WHERE organization_id = $organization
                      AND template_key = $key
                      AND version = $version
                      AND status = 'draft'
                      AND published_at IS NULL;
                    """;
                Add(update, "$now", timestamp);
                Add(update, "$organization", organizationId);
                Add(update, "$key", templateKey);
                Add(update, "$version", version);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new ReportingConflictException(
                        "Report template version could not be published.",
                        "report.version.immutable");
                }
            }

            TouchTemplateIdentity(
                connection,
                transaction,
                organizationId,
                templateKey,
                timestamp);
            var record = ReadTemplate(
                connection,
                transaction,
                organizationId,
                templateKey,
                version)!;
            transaction.Commit();
            return record;
        }
    }

    public ReportTemplateVersionRecord? ArchiveTemplateVersion(
        string organizationId,
        string templateKey,
        int version,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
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
                    FROM report_template_versions
                    WHERE organization_id = $organization
                      AND template_key = $key
                      AND version = $version;
                    """;
                Add(select, "$organization", organizationId);
                Add(select, "$key", templateKey);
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
                    var current = ReadTemplate(
                        connection,
                        transaction,
                        organizationId,
                        templateKey,
                        version)!;
                    transaction.Commit();
                    return current;
                }

                if (!string.Equals(status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
                {
                    throw new ReportingConflictException(
                        "Only published report template versions can be archived.",
                        "report.version.immutable");
                }
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText =
                    """
                    UPDATE report_template_versions
                    SET status = 'archived', archived_at = $now, updated_at = $now
                    WHERE organization_id = $organization
                      AND template_key = $key
                      AND version = $version
                      AND status = 'published';
                    """;
                Add(update, "$now", timestamp);
                Add(update, "$organization", organizationId);
                Add(update, "$key", templateKey);
                Add(update, "$version", version);
                if (update.ExecuteNonQuery() != 1)
                {
                    throw new ReportingConflictException(
                        "Report template version could not be archived.",
                        "report.version.immutable");
                }
            }

            using (var identity = connection.CreateCommand())
            {
                identity.Transaction = transaction;
                identity.CommandText =
                    """
                    UPDATE report_templates
                    SET updated_at = $now, archived_at = $now
                    WHERE organization_id = $organization AND template_key = $key;
                    """;
                Add(identity, "$now", timestamp);
                Add(identity, "$organization", organizationId);
                Add(identity, "$key", templateKey);
                identity.ExecuteNonQuery();
            }

            var record = ReadTemplate(
                connection,
                transaction,
                organizationId,
                templateKey,
                version)!;
            transaction.Commit();
            return record;
        }
    }

    public ReportTemplateVersionRecord? GetTemplateVersion(
        string organizationId,
        string templateKey,
        int version)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
        ReportingIdentifiers.ValidateVersion(version, nameof(version));
        lock (_gate)
        {
            using var connection = Open();
            return ReadTemplate(connection, null, organizationId, templateKey, version);
        }
    }

    public IReadOnlyList<ReportTemplateVersionRecord> ListTemplateVersions(
        string organizationId,
        string? templateKey = null)
    {
        RequireOrganization(organizationId);
        if (templateKey is not null)
        {
            ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
        }

        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT template_json, status, created_at, updated_at, published_at, archived_at
                FROM report_template_versions
                WHERE organization_id = $organization
                  AND ($key IS NULL OR template_key = $key)
                ORDER BY template_key, version DESC;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$key", templateKey);
            using var reader = command.ExecuteReader();
            var rows = new List<ReportTemplateVersionRecord>();
            while (reader.Read())
            {
                rows.Add(ReadTemplateColumns(reader));
            }

            return rows;
        }
    }

    private static string SerializeTemplate(ReportTemplate template) =>
        System.Text.Json.JsonSerializer.Serialize(template, Json);

    private static ReportTemplateVersionRecord ReadTemplateColumns(SqliteDataReader reader)
    {
        var status = reader.GetString(1);
        ReportTemplate template;
        try
        {
            template = System.Text.Json.JsonSerializer.Deserialize<ReportTemplate>(
                    reader.GetString(0),
                    Json)
                ?? throw new ReportingCorruptionException("A stored report template is empty.");
        }
        catch (System.Text.Json.JsonException exception)
        {
            throw new ReportingCorruptionException(
                "A stored report template is not valid JSON.",
                "report.template.corrupt",
                exception);
        }

        return new ReportTemplateVersionRecord(
            template with { Status = status },
            ParseTimestamp(reader.GetString(2)),
            ParseTimestamp(reader.GetString(3)),
            reader.IsDBNull(4) ? null : ParseTimestamp(reader.GetString(4)),
            reader.IsDBNull(5) ? null : ParseTimestamp(reader.GetString(5)));
    }

    private static (string Status, string? PublishedAt)? FindTemplateRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ReportTemplate template)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            SELECT status, published_at
            FROM report_template_versions
            WHERE organization_id = $organization
              AND template_key = $key
              AND version = $version;
            """;
        Add(command, "$organization", template.OrganizationId);
        Add(command, "$key", template.TemplateKey);
        Add(command, "$version", template.Version);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (reader.GetString(0), reader.IsDBNull(1) ? null : reader.GetString(1))
            : null;
    }

    private static ReportTemplateVersionRecord? ReadTemplate(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string templateKey,
        int version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            SELECT template_json, status, created_at, updated_at, published_at, archived_at
            FROM report_template_versions
            WHERE organization_id = $organization
              AND template_key = $key
              AND version = $version;
            """;
        Add(command, "$organization", organizationId);
        Add(command, "$key", templateKey);
        Add(command, "$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadTemplateColumns(reader) : null;
    }

    private static void TouchTemplateIdentity(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string templateKey,
        string timestamp)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText =
            """
            UPDATE report_templates
            SET updated_at = $now
            WHERE organization_id = $organization AND template_key = $key;
            """;
        Add(command, "$now", timestamp);
        Add(command, "$organization", organizationId);
        Add(command, "$key", templateKey);
        command.ExecuteNonQuery();
    }
}
