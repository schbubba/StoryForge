using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Artifacts;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Projects;
using StoryForge.Reporting;
using StoryForge.Reporting.Audit;
using StoryForge.Reporting.Renderers;

namespace StoryForge.App.Web.Reporting;

internal sealed partial class ReportingGenerationService
{
    private ReportGenerationJobRecord RequireScopedJob(
        string organizationId,
        string? projectId,
        string generationId)
    {
        var job = _store.GetGenerationJob(organizationId, generationId)
            ?? throw NotFound("report.generation.not_found");
        if (projectId is null)
        {
            if (job.ProjectId is not null)
            {
                throw NotFound("report.generation.not_found");
            }
        }
        else if (!string.Equals(job.ProjectId, projectId, StringComparison.Ordinal))
        {
            throw NotFound("report.generation.not_found");
        }

        return job;
    }

    private ReportGenerationRequestRecord RequireRequestRecord(
        ReportGenerationJobRecord job) =>
        _store.GetGenerationRequest(job.OrganizationId, job.GenerationId)
        ?? throw NotFound("report.generation.not_found");

    private ProjectRecord? RequireReadScope(
        RbacPrincipal principal,
        string organizationId,
        string? projectId)
    {
        if (projectId is not null)
        {
            var project = _rbac.GetProject(projectId)
                ?? throw NotFound("report.not_found");
            if (!string.Equals(
                    RbacService.EffectiveOrganizationId(project),
                    organizationId,
                    StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(organizationId))
            {
                throw NotFound("report.not_found");
            }

            if (!_rbac.IsActive(principal)
                || !_rbac.CanSeeProject(principal, project.ProjectId)
                || !_rbac.HasProjectPermission(principal, project, RbacPermissions.ReportingRead)
                || !_rbac.HasProjectPermission(principal, project, RbacPermissions.ProjectRead))
            {
                throw Forbidden();
            }

            return project;
        }

        if (!_rbac.IsActive(principal)
            || !_rbac.HasOrganizationPermission(principal, organizationId, RbacPermissions.ReportingRead))
        {
            throw Forbidden();
        }

        return null;
    }

    private ProjectRecord? RequireRequestScope(
        RbacPrincipal principal,
        string organizationId,
        string? projectId)
    {
        if (projectId is not null)
        {
            var project = _rbac.GetProject(projectId)
                ?? throw NotFound("report.not_found");
            if (!string.Equals(
                    RbacService.EffectiveOrganizationId(project),
                    organizationId,
                    StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(organizationId))
            {
                throw NotFound("report.not_found");
            }

            if (!_rbac.IsActive(principal)
                || !_rbac.CanSeeProject(principal, project.ProjectId)
                || !_rbac.HasProjectPermission(principal, project, RbacPermissions.ReportingGenerate)
                || !_rbac.HasProjectPermission(principal, project, RbacPermissions.ReportingRead)
                || !_rbac.HasProjectPermission(principal, project, RbacPermissions.ProjectRead))
            {
                throw Forbidden();
            }

            return project;
        }

        if (!_rbac.IsActive(principal)
            || !_rbac.HasOrganizationPermission(principal, organizationId, RbacPermissions.ReportingGenerate)
            || !_rbac.HasOrganizationPermission(principal, organizationId, RbacPermissions.ReportingRead)
            || !_rbac.HasOrganizationPermission(principal, organizationId, RbacPermissions.OperationsRead))
        {
            throw Forbidden();
        }

        return null;
    }

    private ReportDefinition RequireDefinition(
        string organizationId,
        string? reportKey,
        int version)
    {
        ReportingIdentifiers.Validate(reportKey, "reportKey");
        ReportingIdentifiers.ValidateVersion(version, "definitionVersion");
        return _publications.GetDefinitionVersion(organizationId, reportKey!, version)
            ?.Definition
            ?? throw NotFound("report.version.not_found");
    }

    private ReportTemplate RequireTemplate(
        string organizationId,
        string? templateKey,
        int version)
    {
        ReportingIdentifiers.Validate(templateKey, "templateKey");
        ReportingIdentifiers.ValidateVersion(version, "templateVersion");
        return _publications.GetTemplateVersion(organizationId, templateKey!, version)
            ?.Template
            ?? throw NotFound("report.version.not_found");
    }

    private static void ValidatePinnedVersions(
        ReportDefinition definition,
        ReportTemplate template)
    {
        if (!string.Equals(definition.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal)
            || !string.Equals(template.Status, ReportDefinitionStatuses.Published, StringComparison.Ordinal))
        {
            throw Validation("report.version.not_published");
        }

        ReportCompatibilityValidator.ValidateTemplate(definition, template);
    }

    private static string ValidateFormat(string? format)
    {
        if (!ReportFormats.IsValid(format))
        {
            throw Validation("report.format.invalid");
        }

        return format!;
    }

    private IReportRenderer ValidateRenderer(
        ReportDefinition definition,
        string format)
    {
        if (!_renderers.TryGetValue(format, out var renderer))
        {
            throw Validation("report.renderer.unsupported-format");
        }

        ReportCompatibilityValidator.ValidateRenderer(definition, renderer.GetCapabilities());
        return renderer;
    }

    private static void ValidateScope(
        ReportDefinition definition,
        string? projectId)
    {
        var projectScoped = string.Equals(
            definition.Scope.Kind,
            ReportScopeKinds.Project,
            StringComparison.Ordinal);
        if (projectScoped != (projectId is not null))
        {
            throw Validation("report.scope.invalid");
        }
    }

    private static string ValidateTimeZone(string? value)
    {
        var zone = (value ?? "UTC").Trim();
        if (zone.Length == 0
            || zone.Length > 64
            || zone.Any(character => char.IsControl(character) || char.IsWhiteSpace(character))
            || !TimeZoneInfo.TryFindSystemTimeZoneById(zone, out _))
        {
            throw Validation("report.request.invalid");
        }

        return zone;
    }

    private static string ValidateLocale(string? value)
    {
        var locale = (value ?? "en-US").Trim();
        if (!LocalePattern.IsMatch(locale))
        {
            throw Validation("report.request.invalid");
        }

        return locale;
    }

    private static string RequireIdempotencyKey(string? value)
    {
        var key = value?.Trim();
        if (string.IsNullOrEmpty(key) || !IdempotencyPattern.IsMatch(key))
        {
            throw Validation("report.request.invalid");
        }

        return key;
    }

    private static ReportGenerationRequestInput RequestInput(
        RbacPrincipal principal,
        string? initiatorName,
        IReadOnlyDictionary<string, string?> parameters,
        DateTimeOffset asOf,
        string timeZone,
        string locale,
        string requestKind,
        string? previousGenerationId) =>
        new(
            principal.Type,
            principal.Id,
            string.IsNullOrWhiteSpace(initiatorName) ? principal.Id : initiatorName.Trim(),
            principal.OrganizationId,
            parameters,
            asOf.ToUniversalTime(),
            timeZone,
            locale,
            requestKind,
            previousGenerationId);

    private static ReportGenerationJobRequest JobRequest(
        string organizationId,
        string? projectId,
        ReportDefinition definition,
        ReportTemplate template,
        string format,
        string idempotencyKey,
        string fingerprint) =>
        new(
            organizationId,
            projectId,
            definition.ReportKey,
            definition.Version,
            template.TemplateKey,
            template.Version,
            format,
            idempotencyKey,
            fingerprint);

    private ReportGenerationCreateResult CreateJob(
        string organizationId,
        string? projectId,
        ReportDefinition definition,
        ReportTemplate template,
        string format,
        string idempotencyKey,
        string fingerprint,
        ReportGenerationRequestInput input,
        DateTimeOffset now) =>
        _store.CreateGenerationJob(
            JobRequest(
                organizationId,
                projectId,
                definition,
                template,
                format,
                idempotencyKey,
                fingerprint),
            input,
            now);

    private static ReportingValidationException Validation(string code) =>
        new(ReportingErrorContract.ProblemFor(code).Message, code);

    private static ReportingNotFoundException NotFound(string code) =>
        new(ReportingErrorContract.ProblemFor(code).Message, code);

    private static ReportingValidationException Forbidden() =>
        new(
            ReportingErrorContract.ProblemFor(ReportingErrorCodes.GenerationForbidden).Message,
            ReportingErrorCodes.GenerationForbidden);
}
