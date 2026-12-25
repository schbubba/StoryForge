using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Reporting;
using StoryForge.Reporting.Audit;

namespace StoryForge.App.Web.Reporting;

/// <summary>Versioned definition, template and branding publication endpoints.</summary>
internal static class ReportingPublicationEndpoints
{
    public static void Map(
        WebApplication app,
        ReportPublicationService service,
        AuditTrail? audit = null,
        ProjectStore? projects = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(service);
        MapDefinitions(app, service, audit);
        MapTemplates(app, service, audit);
        MapBranding(app, service, audit);
        MapProjectOverrides(app, service, projects, audit);
    }

    private static void MapDefinitions(
        WebApplication app,
        ReportPublicationService service,
        AuditTrail? audit)
    {
        app.MapGet(
            "/api/organizations/{organizationId}/reporting/definitions",
            (string organizationId, string? reportKey) =>
            {
                try
                {
                    return Results.Ok(service.ListDefinitionVersions(organizationId, reportKey));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            "/api/organizations/{organizationId}/reporting/definitions/{reportKey}",
            (string organizationId, string reportKey) =>
            {
                try
                {
                    return ReportingEndpointSupport.OkOrNotFound(
                        service.GetLatestDefinition(organizationId, reportKey));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}",
            (string organizationId, string reportKey, int version) =>
            {
                try
                {
                    return ReportingEndpointSupport.OkOrNotFound(
                        service.GetDefinitionVersion(organizationId, reportKey, version));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/reporting/definitions",
            async (string organizationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<ReportDefinition>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var definition = ReportingEndpointSupport.NormalizeDefinition(
                        organizationId,
                        reportKey: null,
                        version: null,
                        body!);
                    var record = service.CreateDefinitionDraft(definition, DateTimeOffset.UtcNow);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/reporting/definitions/"
                        + $"{record.Definition.ReportKey}/versions/{record.Definition.Version}",
                        record);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions",
            async (string organizationId, string reportKey, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<ReportDefinition>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var definition = ReportingEndpointSupport.NormalizeDefinition(
                        organizationId,
                        reportKey,
                        version: null,
                        body!);
                    var record = service.CreateDefinitionDraft(definition, DateTimeOffset.UtcNow);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/reporting/definitions/"
                        + $"{record.Definition.ReportKey}/versions/{record.Definition.Version}",
                        record);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPut(
            "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}",
            async (string organizationId, string reportKey, int version, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<ReportDefinition>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var definition = ReportingEndpointSupport.NormalizeDefinition(
                        organizationId,
                        reportKey,
                        version,
                        body!);
                    return ReportingEndpointSupport.OkOrNotFound(
                        service.UpdateDefinitionDraft(definition, DateTimeOffset.UtcNow));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}/publish",
            (string organizationId, string reportKey, int version, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var current = service.GetDefinitionVersion(organizationId, reportKey, version);
                    if (current is null)
                    {
                        return ReportingEndpointSupport.Error(
                            ReportingErrorCodes.NotFound,
                            StatusCodes.Status404NotFound);
                    }

                    var previous = service.ListDefinitionVersions(organizationId, reportKey)
                        .Where(record =>
                            record.Definition.Version < version
                            && string.Equals(
                                record.Definition.Status,
                                ReportDefinitionStatuses.Published,
                                StringComparison.Ordinal))
                        .OrderByDescending(record => record.Definition.Version)
                        .FirstOrDefault();
                    var record = service.PublishDefinition(
                        organizationId,
                        reportKey,
                        version,
                        DateTimeOffset.UtcNow);
                    if (record is null)
                    {
                        return ReportingEndpointSupport.Error(
                            ReportingErrorCodes.NotFound,
                            StatusCodes.Status404NotFound);
                    }

                    ReportingEndpointSupport.RecordPublished(
                        context,
                        audit,
                        ReportingAuditEvents.DefinitionPublished,
                        organizationId,
                        "reportKey",
                        reportKey,
                        version,
                        ReportingEndpointSupport.DefinitionChangedFields(
                            previous?.Definition,
                            record.Definition),
                        "report_definition");
                    return Results.Ok(record);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}/archive",
            (string organizationId, string reportKey, int version, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var record = service.ArchiveDefinition(
                        organizationId,
                        reportKey,
                        version,
                        DateTimeOffset.UtcNow);
                    if (record is null)
                    {
                        return ReportingEndpointSupport.Error(
                            ReportingErrorCodes.NotFound,
                            StatusCodes.Status404NotFound);
                    }

                    ReportingEndpointSupport.RecordArchived(
                        context,
                        audit,
                        ReportingAuditEvents.DefinitionArchived,
                        organizationId,
                        "reportKey",
                        reportKey,
                        version,
                        "report_definition");
                    return Results.Ok(record);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }

    private static void MapTemplates(
        WebApplication app,
        ReportPublicationService service,
        AuditTrail? audit)
    {
        app.MapGet(
            "/api/organizations/{organizationId}/reporting/templates",
            (string organizationId, string? templateKey) =>
            {
                try
                {
                    return Results.Ok(service.ListTemplateVersions(organizationId, templateKey));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            "/api/organizations/{organizationId}/reporting/templates/{templateKey}",
            (string organizationId, string templateKey) =>
            {
                try
                {
                    return ReportingEndpointSupport.OkOrNotFound(
                        service.GetLatestTemplate(organizationId, templateKey));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapGet(
            "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}",
            (string organizationId, string templateKey, int version) =>
            {
                try
                {
                    return ReportingEndpointSupport.OkOrNotFound(
                        service.GetTemplateVersion(organizationId, templateKey, version));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/reporting/templates",
            async (string organizationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<ReportTemplate>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var template = ReportingEndpointSupport.NormalizeTemplate(
                        organizationId,
                        templateKey: null,
                        version: null,
                        body!);
                    var record = service.CreateTemplateDraft(template, DateTimeOffset.UtcNow);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/reporting/templates/"
                        + $"{record.Template.TemplateKey}/versions/{record.Template.Version}",
                        record);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions",
            async (string organizationId, string templateKey, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<ReportTemplate>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var template = ReportingEndpointSupport.NormalizeTemplate(
                        organizationId,
                        templateKey,
                        version: null,
                        body!);
                    var record = service.CreateTemplateDraft(template, DateTimeOffset.UtcNow);
                    return Results.Created(
                        $"/api/organizations/{organizationId}/reporting/templates/"
                        + $"{record.Template.TemplateKey}/versions/{record.Template.Version}",
                        record);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPut(
            "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}",
            async (string organizationId, string templateKey, int version, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<ReportTemplate>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var template = ReportingEndpointSupport.NormalizeTemplate(
                        organizationId,
                        templateKey,
                        version,
                        body!);
                    return ReportingEndpointSupport.OkOrNotFound(
                        service.UpdateTemplateDraft(template, DateTimeOffset.UtcNow));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}/publish",
            (string organizationId, string templateKey, int version, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var current = service.GetTemplateVersion(organizationId, templateKey, version);
                    if (current is null)
                    {
                        return ReportingEndpointSupport.Error(
                            ReportingErrorCodes.NotFound,
                            StatusCodes.Status404NotFound);
                    }

                    var previous = service.ListTemplateVersions(organizationId, templateKey)
                        .Where(record =>
                            record.Template.Version < version
                            && string.Equals(
                                record.Template.Status,
                                ReportDefinitionStatuses.Published,
                                StringComparison.Ordinal))
                        .OrderByDescending(record => record.Template.Version)
                        .FirstOrDefault();
                    var record = service.PublishTemplate(
                        organizationId,
                        templateKey,
                        version,
                        DateTimeOffset.UtcNow);
                    if (record is null)
                    {
                        return ReportingEndpointSupport.Error(
                            ReportingErrorCodes.NotFound,
                            StatusCodes.Status404NotFound);
                    }

                    ReportingEndpointSupport.RecordPublished(
                        context,
                        audit,
                        ReportingAuditEvents.TemplatePublished,
                        organizationId,
                        "templateKey",
                        templateKey,
                        version,
                        ReportingEndpointSupport.TemplateChangedFields(
                            previous?.Template,
                            record.Template),
                        "report_template");
                    return Results.Ok(record);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}/archive",
            (string organizationId, string templateKey, int version, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var record = service.ArchiveTemplate(
                        organizationId,
                        templateKey,
                        version,
                        DateTimeOffset.UtcNow);
                    if (record is null)
                    {
                        return ReportingEndpointSupport.Error(
                            ReportingErrorCodes.NotFound,
                            StatusCodes.Status404NotFound);
                    }

                    ReportingEndpointSupport.RecordArchived(
                        context,
                        audit,
                        ReportingAuditEvents.TemplateArchived,
                        organizationId,
                        "templateKey",
                        templateKey,
                        version,
                        "report_template");
                    return Results.Ok(record);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }

    private static void MapProjectOverrides(
        WebApplication app,
        ReportPublicationService service,
        ProjectStore? projects,
        AuditTrail? audit)
    {
        app.MapGet(
            "/api/organizations/{organizationId}/reporting/projects/{projectId}/template",
            (string organizationId, string projectId) =>
            {
                try
                {
                    if (!ProjectInOrganization(projects, organizationId, projectId))
                    {
                        return ReportingEndpointSupport.Error(
                            ReportingErrorCodes.NotFound,
                            StatusCodes.Status404NotFound);
                    }

                    return ReportingEndpointSupport.OkOrNotFound(
                        service.GetProjectTemplateOverride(organizationId, projectId));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPut(
            "/api/organizations/{organizationId}/reporting/projects/{projectId}/template",
            async (string organizationId, string projectId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!ProjectInOrganization(projects, organizationId, projectId))
                {
                    return ReportingEndpointSupport.Error(
                        ReportingErrorCodes.NotFound,
                        StatusCodes.Status404NotFound);
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<ReportProjectTemplateOverrideRequestDto>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var record = service.SetProjectTemplateOverride(
                        organizationId,
                        projectId,
                        body!.TemplateKey,
                        body.TemplateVersion,
                        DateTimeOffset.UtcNow);
                    return Results.Ok(record);
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }

    private static bool ProjectInOrganization(
        ProjectStore? projects,
        string organizationId,
        string projectId)
    {
        if (projects is null)
        {
            return true;
        }

        var project = projects.Get(projectId);
        if (project is null)
        {
            return false;
        }

        var projectOrganization = project.OrganizationId ?? OrganizationIds.LocalOrganization;
        return string.Equals(projectOrganization, organizationId, StringComparison.Ordinal);
    }

    private static void MapBranding(
        WebApplication app,
        ReportPublicationService service,
        AuditTrail? audit)
    {
        app.MapGet(
            "/api/organizations/{organizationId}/reporting/branding",
            (string organizationId) =>
            {
                try
                {
                    var stored = service.GetBrandingRecord(organizationId);
                    return Results.Ok(new ReportBrandingResponseDto(
                        stored?.Branding ?? service.GetBranding(organizationId),
                        stored?.UpdatedAt));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });

        app.MapPut(
            "/api/organizations/{organizationId}/reporting/branding",
            async (string organizationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var (body, error) = await ReportingEndpointSupport.ReadJsonAsync<ReportBranding>(context);
                if (error is not null)
                {
                    return error;
                }

                try
                {
                    var branding = ReportingEndpointSupport.NormalizeBranding(
                        organizationId,
                        body!);
                    var record = service.SetBranding(branding, DateTimeOffset.UtcNow);
                    return Results.Ok(new ReportBrandingResponseDto(
                        record.Branding,
                        record.UpdatedAt));
                }
                catch (Exception exception)
                {
                    return ReportingEndpointSupport.FromException(exception);
                }
            });
    }
}
