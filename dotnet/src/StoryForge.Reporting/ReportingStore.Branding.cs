using Microsoft.Data.Sqlite;

namespace StoryForge.Reporting;

public sealed partial class ReportingStore
{
    public ReportBrandingRecord? GetBranding(string organizationId)
    {
        RequireOrganization(organizationId);
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT branding_json, updated_at
                FROM report_branding
                WHERE organization_id = $organization;
                """;
            Add(command, "$organization", organizationId);
            using var reader = command.ExecuteReader();
            if (!reader.Read())
            {
                return null;
            }

            ReportBranding branding;
            try
            {
                branding = System.Text.Json.JsonSerializer.Deserialize<ReportBranding>(
                        reader.GetString(0),
                        Json)
                    ?? throw new ReportingCorruptionException(
                        "Stored report branding is empty.",
                        "report.branding.corrupt");
            }
            catch (System.Text.Json.JsonException exception)
            {
                throw new ReportingCorruptionException(
                    "Stored report branding is not valid JSON.",
                    "report.branding.corrupt",
                    exception);
            }

            return new ReportBrandingRecord(
                branding,
                ParseTimestamp(reader.GetString(1)));
        }
    }

    public ReportBrandingRecord SetBranding(ReportBranding branding, DateTimeOffset now)
    {
        ArgumentNullException.ThrowIfNull(branding);
        ReportBrandingValidator.Validate(branding);
        var timestamp = Timestamp(now)!;
        var serialized = System.Text.Json.JsonSerializer.Serialize(branding, Json);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var upsert = connection.CreateCommand())
            {
                upsert.Transaction = transaction;
                upsert.CommandText =
                    """
                    INSERT INTO report_branding (organization_id, branding_json, updated_at)
                    VALUES ($organization, $json, $now)
                    ON CONFLICT (organization_id) DO UPDATE SET
                        branding_json = excluded.branding_json,
                        updated_at = excluded.updated_at;
                    """;
                Add(upsert, "$organization", branding.OrganizationId);
                Add(upsert, "$json", serialized);
                Add(upsert, "$now", timestamp);
                upsert.ExecuteNonQuery();
            }

            transaction.Commit();
            return new ReportBrandingRecord(branding, now.ToUniversalTime());
        }
    }

    public ReportProjectTemplateOverrideRecord? GetProjectTemplateOverride(
        string organizationId,
        string projectId)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(projectId, nameof(projectId));
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                SELECT template_key, template_version, updated_at
                FROM report_project_template_overrides
                WHERE organization_id = $organization AND project_id = $project;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$project", projectId);
            using var reader = command.ExecuteReader();
            return reader.Read()
                ? new ReportProjectTemplateOverrideRecord(
                    organizationId,
                    projectId,
                    reader.GetString(0),
                    reader.GetInt32(1),
                    ParseTimestamp(reader.GetString(2)))
                : null;
        }
    }

    public ReportProjectTemplateOverrideRecord SetProjectTemplateOverride(
        string organizationId,
        string projectId,
        string templateKey,
        int templateVersion,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(projectId, nameof(projectId));
        ReportingIdentifiers.Validate(templateKey, nameof(templateKey));
        ReportingIdentifiers.ValidateVersion(templateVersion, nameof(templateVersion));
        var timestamp = Timestamp(now)!;
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            using (var template = connection.CreateCommand())
            {
                template.Transaction = transaction;
                template.CommandText =
                    """
                    SELECT status FROM report_template_versions
                    WHERE organization_id = $organization
                      AND template_key = $key
                      AND version = $version;
                    """;
                Add(template, "$organization", organizationId);
                Add(template, "$key", templateKey);
                Add(template, "$version", templateVersion);
                var status = template.ExecuteScalar() as string;
                if (!string.Equals(status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
                {
                    throw new ReportingValidationException(
                        "Project template overrides must reference a published organization template.",
                        "report.project-template.not-found");
                }
            }

            using (var upsert = connection.CreateCommand())
            {
                upsert.Transaction = transaction;
                upsert.CommandText =
                    """
                    INSERT INTO report_project_template_overrides (
                        organization_id, project_id, template_key, template_version, updated_at)
                    VALUES ($organization, $project, $key, $version, $now)
                    ON CONFLICT (organization_id, project_id) DO UPDATE SET
                        template_key = excluded.template_key,
                        template_version = excluded.template_version,
                        updated_at = excluded.updated_at;
                    """;
                Add(upsert, "$organization", organizationId);
                Add(upsert, "$project", projectId);
                Add(upsert, "$key", templateKey);
                Add(upsert, "$version", templateVersion);
                Add(upsert, "$now", timestamp);
                upsert.ExecuteNonQuery();
            }

            transaction.Commit();
            return new ReportProjectTemplateOverrideRecord(
                organizationId,
                projectId,
                templateKey,
                templateVersion,
                now.ToUniversalTime());
        }
    }

    public bool ClearProjectTemplateOverride(
        string organizationId,
        string projectId)
    {
        RequireOrganization(organizationId);
        ReportingIdentifiers.Validate(projectId, nameof(projectId));
        lock (_gate)
        {
            using var connection = Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                """
                DELETE FROM report_project_template_overrides
                WHERE organization_id = $organization AND project_id = $project;
                """;
            Add(command, "$organization", organizationId);
            Add(command, "$project", projectId);
            return command.ExecuteNonQuery() == 1;
        }
    }
}
