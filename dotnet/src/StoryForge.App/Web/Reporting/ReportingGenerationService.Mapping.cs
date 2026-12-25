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
    private ReportGenerationDto Map(
        ReportGenerationJobRecord job,
        bool includeSources)
    {
        var request = _store.GetGenerationRequest(job.OrganizationId, job.GenerationId);
        var sources = includeSources
            ? _store.ListSourceReferences(job.OrganizationId, job.GenerationId)
                .Select(reference => new ReportSourceReferenceDto(
                    reference.SourceType,
                    reference.SourceId,
                    reference.SourceVersion,
                    reference.SourceHash,
                    reference.BindingId,
                    reference.CreatedAt))
                .ToArray()
            : null;
        string? contentUrl = null;
        if (string.Equals(job.State, ReportingGenerationJobStates.Completed, StringComparison.Ordinal)
            && job.OutputArtifactId is not null
            && job.OutputArtifactVersion is not null)
        {
            contentUrl = job.ProjectId is null
                ? $"/api/organizations/{Uri.EscapeDataString(job.OrganizationId)}"
                    + $"/reporting/generations/{Uri.EscapeDataString(job.GenerationId)}/download"
                : $"/api/projects/{Uri.EscapeDataString(job.ProjectId)}"
                    + $"/reporting/generations/{Uri.EscapeDataString(job.GenerationId)}/download";
        }

        return new ReportGenerationDto(
            job.GenerationId,
            job.OrganizationId,
            job.ProjectId,
            job.ReportKey,
            job.DefinitionVersion,
            job.TemplateKey,
            job.TemplateVersion,
            job.Format,
            job.ReviewPolicy,
            job.State,
            job.Attempts,
            job.MaxAttempts,
            job.ErrorCode,
            job.CancellationRequested,
            job.RendererId,
            job.RendererVersion,
            job.OutputArtifactId,
            job.OutputArtifactVersion,
            job.OutputSha256,
            job.CreatedAt,
            job.UpdatedAt,
            job.StartedAt,
            job.CompletedAt,
            job.TerminalAt,
            job.SnapshotExpiresAt,
            job.SnapshotExpired,
            request?.RequestKind ?? ReportGenerationRequestKinds.Generate,
            request?.PreviousGenerationId,
            contentUrl,
            sources);
    }

    private static RbacPrincipal FrozenPrincipal(ReportGenerationRequestRecord request) =>
        new(
            request.InitiatorType,
            request.InitiatorId,
            ScopePermissions: null,
            OrganizationId: request.InitiatorOrganizationId);

    private bool HasWorkerAuthority(
        RbacPrincipal principal,
        ReportGenerationJobRecord job)
    {
        if (!_rbac.IsActive(principal))
        {
            return false;
        }

        if (job.ProjectId is not null)
        {
            var project = _rbac.GetProject(job.ProjectId);
            return project is not null
                && string.Equals(
                    RbacService.EffectiveOrganizationId(project),
                    job.OrganizationId,
                    StringComparison.Ordinal)
                && _rbac.CanSeeProject(principal, project.ProjectId)
                && _rbac.HasProjectPermission(principal, project, RbacPermissions.ReportingGenerate)
                && _rbac.HasProjectPermission(principal, project, RbacPermissions.ReportingRead)
                && _rbac.HasProjectPermission(principal, project, RbacPermissions.ProjectRead);
        }

        return _rbac.HasOrganizationPermission(principal, job.OrganizationId, RbacPermissions.ReportingGenerate)
            && _rbac.HasOrganizationPermission(principal, job.OrganizationId, RbacPermissions.ReportingRead)
            && _rbac.HasOrganizationPermission(principal, job.OrganizationId, RbacPermissions.OperationsRead);
    }

    private bool IsCancellationRequested(ReportGenerationJobRecord claimed) =>
        _store.GetGenerationJob(claimed.OrganizationId, claimed.GenerationId)
            ?.CancellationRequested == true;

    private static string HighestSensitivity(
        string definitionSensitivity,
        IEnumerable<string> columnSensitivities)
    {
        var highest = definitionSensitivity;
        foreach (var candidate in columnSensitivities)
        {
            if (Rank(candidate) > Rank(highest))
            {
                highest = candidate;
            }
        }

        return highest;
    }

    private static int Rank(string sensitivity) => sensitivity switch
    {
        ReportSensitivities.Public => 0,
        ReportSensitivities.Internal => 1,
        ReportSensitivities.Confidential => 2,
        _ => 3,
    };

    private static string LimitLabel(string value)
    {
        var trimmed = value.Trim();
        return trimmed.Length <= 200 ? trimmed : trimmed[..200];
    }

    private static string ArtifactFamily(string reportKey, string format)
    {
        var id = $"report:{reportKey}:{format}";
        if (id.Length <= ArtifactIds.MaxLength)
        {
            return id;
        }

        var suffix = $"report:{format}";
        return $"{suffix}:{Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(reportKey))).ToLowerInvariant()}";
    }

    private static IReadOnlyList<string> WarningCodes(IReadOnlyList<string> warnings)
    {
        var codes = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var warning in warnings)
        {
            if (warning.Contains("truncated", StringComparison.OrdinalIgnoreCase))
            {
                codes.Add("table_truncated");
            }
            else if (warning.Contains("data table", StringComparison.OrdinalIgnoreCase))
            {
                codes.Add("chart_fallback");
            }
            else
            {
                codes.Add("renderer_warning");
            }
        }

        return codes.Take(50).ToArray();
    }

    private static bool IsKnownSafeCode(string? code) =>
        code is not null && ReportingErrorContract.IsKnown(code);

    private static bool IsRetryable(string code) =>
        code is ReportingErrorCodes.RendererFailed
            or ReportingErrorCodes.RequestFailed
            or "report.renderer.invalid-result";

    private static string ScopeKind(ReportGenerationJobRecord job) =>
        job.ProjectId is null
            ? ReportScopeKinds.Organization
            : ReportScopeKinds.Project;

}
