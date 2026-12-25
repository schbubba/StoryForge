using System.Text;
using StoryForge.App.Security;
using StoryForge.App.Web.Artifacts;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

internal static class ReportingProjectSupport
{
    public const string ContentField = "content";

    public static string? EffectiveOrganizationId(ProjectRecord project) =>
        RbacService.EffectiveOrganizationId(project);

    public static bool HasContentGrant(ReportProviderRequest request) =>
        request.GrantedConfidentialFields?.Contains(
            ContentField,
            StringComparer.Ordinal) == true;

    public static bool IsInlineTextMediaType(string? mediaType)
    {
        var normalized = (mediaType ?? string.Empty)
            .Split(';')[0]
            .Trim()
            .ToLowerInvariant();
        return normalized.StartsWith("text/", StringComparison.Ordinal)
            || normalized == "application/json"
            || normalized.EndsWith("+json", StringComparison.Ordinal);
    }

    public static string? ReadInlineContent(
        ArtifactApi artifacts,
        string projectId,
        string artifactId,
        int version,
        string mediaType,
        long byteLength)
    {
        if (!IsInlineTextMediaType(mediaType))
        {
            return null;
        }

        if (byteLength > (long)ReportingLimits.MaxTextLength * 4)
        {
            throw Invalid("The report request exceeds an approved limit.", ReportingErrorCodes.LimitExceeded);
        }

        var content = artifacts.Content(projectId, artifactId, version)
            ?? throw Invalid(
                ReportingErrorContract.ProblemFor(ReportingErrorCodes.BindingNotFound).Message,
                ReportingErrorCodes.BindingNotFound);
        try
        {
            return new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(content.Bytes);
        }
        catch (DecoderFallbackException)
        {
            throw Invalid(
                ReportingErrorContract.ProblemFor(ReportingErrorCodes.RequestFailed).Message,
                ReportingErrorCodes.RequestFailed);
        }
    }

    public static ReportingValidationException Invalid(string message, string code) =>
        new(message, code);

    public static ReportingValidationException BindingNotFound() =>
        Invalid(
            ReportingErrorContract.ProblemFor(ReportingErrorCodes.BindingNotFound).Message,
            ReportingErrorCodes.BindingNotFound);
}

internal sealed class ProjectMetadataDataProvider : IReportDataProvider
{
    private readonly ProjectStore _projects;
    private readonly IReportDataAuthorizer _authorizer;

    public ProjectMetadataDataProvider(
        ProjectStore projects,
        IReportDataAuthorizer authorizer)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(authorizer);
        _projects = projects;
        _authorizer = authorizer;
    }

    public string ProviderId => ReportingProjectCatalog.MetadataProviderId;

    public ReportDatasetDescriptor Descriptor => ReportingProjectCatalog.Metadata;

    public ReportDataset Resolve(ReportProviderRequest request)
    {
        if (request.ProjectId is null)
        {
            throw ReportingProjectSupport.BindingNotFound();
        }

        _authorizer.DemandProject(request.OrganizationId, request.ProjectId);
        ReportDataProviderParameters.RejectUnknown(request);
        var project = _projects.Get(request.ProjectId)
            ?? throw ReportingProjectSupport.BindingNotFound();
        if (!string.Equals(
                ReportingProjectSupport.EffectiveOrganizationId(project),
                request.OrganizationId,
                StringComparison.Ordinal))
        {
            throw ReportingProjectSupport.BindingNotFound();
        }

        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["project_id"] = project.ProjectId,
            ["name"] = project.Name,
            ["description"] = project.Description,
            ["status"] = project.Status,
            ["created_at"] = project.CreatedAt,
            ["updated_at"] = project.UpdatedAt,
        };
        return ReportDatasetProjector.Project(
            Descriptor,
            [row],
            1,
            false,
            request,
            [new ReportSourceReference(
                "project",
                project.ProjectId,
                null,
                ProviderId,
                request.AsOf,
                1)]);
    }
}

internal sealed class ProjectArtifactDataProvider : IReportDataProvider
{
    private readonly ProjectStore _projects;
    private readonly ArtifactApi _artifacts;
    private readonly IReportDataAuthorizer _authorizer;

    public ProjectArtifactDataProvider(
        ProjectStore projects,
        ArtifactApi artifacts,
        IReportDataAuthorizer authorizer)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(authorizer);
        _projects = projects;
        _artifacts = artifacts;
        _authorizer = authorizer;
    }

    public string ProviderId => ReportingProjectCatalog.ArtifactProviderId;

    public ReportDatasetDescriptor Descriptor => ReportingProjectCatalog.Artifact;

    public ReportDataset Resolve(ReportProviderRequest request)
    {
        if (request.ProjectId is null)
        {
            throw ReportingProjectSupport.BindingNotFound();
        }

        _authorizer.DemandProject(request.OrganizationId, request.ProjectId);
        ReportDataProviderParameters.RejectUnknown(request, "artifactId", "version");
        var artifactId = ReportDataProviderParameters.RequireArtifactIdentifier(request, "artifactId");
        var version = ReportDataProviderParameters.RequireVersion(request, "version");
        var project = _projects.Get(request.ProjectId)
            ?? throw ReportingProjectSupport.BindingNotFound();
        if (!string.Equals(
                ReportingProjectSupport.EffectiveOrganizationId(project),
                request.OrganizationId,
                StringComparison.Ordinal))
        {
            throw ReportingProjectSupport.BindingNotFound();
        }

        var detail = _artifacts.Get(request.ProjectId, artifactId, version)
            ?? throw ReportingProjectSupport.BindingNotFound();
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["artifact_id"] = detail.ArtifactId,
            ["version"] = detail.Version,
            ["artifact_type"] = detail.ArtifactType,
            ["status"] = detail.Status,
            ["media_type"] = detail.MediaType,
            ["byte_length"] = detail.ByteLength,
            ["content_hash"] = detail.ContentHash,
            ["run_id"] = NullIfEmpty(detail.RunId),
            ["step_id"] = NullIfEmpty(detail.StepId),
            ["attempt"] = detail.Attempt,
            ["file_name"] = detail.FileName,
            ["created_at"] = detail.CreatedAt,
        };
        if (ReportingProjectSupport.HasContentGrant(request))
        {
            row[ReportingProjectSupport.ContentField] = ReportingProjectSupport.ReadInlineContent(
                _artifacts,
                request.ProjectId,
                detail.ArtifactId,
                detail.Version,
                detail.MediaType,
                detail.ByteLength);
        }

        return ReportDatasetProjector.Project(
            Descriptor,
            [row],
            1,
            false,
            request,
            [new ReportSourceReference(
                "artifact",
                detail.ArtifactId,
                detail.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ProviderId,
                request.AsOf,
                1)]);
    }

    private static string? NullIfEmpty(string? value) =>
        string.IsNullOrEmpty(value) ? null : value;
}

internal sealed class ProjectDeliverableDataProvider : IReportDataProvider
{
    private readonly ProjectStore _projects;
    private readonly WorkflowRunStore _runs;
    private readonly ArtifactApi _artifacts;
    private readonly WorkflowApiService _workflows;
    private readonly IReportDataAuthorizer _authorizer;

    public ProjectDeliverableDataProvider(
        ProjectStore projects,
        WorkflowRunStore runs,
        ArtifactApi artifacts,
        WorkflowApiService workflows,
        IReportDataAuthorizer authorizer)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(workflows);
        ArgumentNullException.ThrowIfNull(authorizer);
        _projects = projects;
        _runs = runs;
        _artifacts = artifacts;
        _workflows = workflows;
        _authorizer = authorizer;
    }

    public string ProviderId => ReportingProjectCatalog.DeliverableProviderId;

    public ReportDatasetDescriptor Descriptor => ReportingProjectCatalog.Deliverable;

    public ReportDataset Resolve(ReportProviderRequest request)
    {
        if (request.ProjectId is null)
        {
            throw ReportingProjectSupport.BindingNotFound();
        }

        _authorizer.DemandProject(request.OrganizationId, request.ProjectId);
        ReportDataProviderParameters.RejectUnknown(
            request,
            "workflowId",
            "workflowVersion",
            "outputName",
            "runId");
        var workflowId = ReportDataProviderParameters.RequireIdentifier(request, "workflowId");
        var workflowVersion = ReportDataProviderParameters.RequireVersionToken(
            request,
            "workflowVersion");
        var outputName = ReportDataProviderParameters.RequireIdentifier(request, "outputName");
        var requestedRunId = ReportDataProviderParameters.OptionalText(request, "runId", 64);
        if (requestedRunId is not null && !ReportingIdentifiers.IsValid(requestedRunId))
        {
            throw ReportingProjectSupport.Invalid(
                ReportingErrorContract.ProblemFor(ReportingErrorCodes.ValidationFailed).Message,
                ReportingErrorCodes.ValidationFailed);
        }

        var project = _projects.Get(request.ProjectId)
            ?? throw ReportingProjectSupport.BindingNotFound();
        if (!string.Equals(
                ReportingProjectSupport.EffectiveOrganizationId(project),
                request.OrganizationId,
                StringComparison.Ordinal))
        {
            throw ReportingProjectSupport.BindingNotFound();
        }

        var lookup = _workflows.Find(request.OrganizationId, workflowId, workflowVersion);
        var package = lookup.Package
            ?? throw ReportingProjectSupport.BindingNotFound();
        var output = package.Outputs.FirstOrDefault(item =>
            string.Equals(item.Name, outputName, StringComparison.Ordinal))
            ?? throw ReportingProjectSupport.BindingNotFound();
        var sourceStep = OutputSourceStep(output.From);
        if (sourceStep is null)
        {
            throw ReportingProjectSupport.BindingNotFound();
        }

        var runs = ListDeliverableRuns(
                request.ProjectId,
                workflowId,
                workflowVersion,
                request.AsOf)
            .Where(run => string.Equals(run.ProjectId, request.ProjectId, StringComparison.Ordinal)
                && (run.OrganizationId is null
                    || string.Equals(
                        run.OrganizationId,
                        request.OrganizationId,
                        StringComparison.Ordinal)))
            .ToArray();
        if (requestedRunId is not null)
        {
            runs = runs.Where(run =>
                    string.Equals(run.RunId, requestedRunId, StringComparison.Ordinal))
                .ToArray();
        }

        if (runs.Length == 0)
        {
            throw ReportingProjectSupport.BindingNotFound();
        }

        var runIds = runs.Select(run => run.RunId).ToHashSet(StringComparer.Ordinal);
        var artifacts = ListProjectArtifacts(request.ProjectId)
            .Where(artifact => artifact.CreatedAt <= request.AsOf
                && !string.Equals(
                    artifact.ArtifactType,
                    ArtifactApi.UploadType,
                    StringComparison.Ordinal))
            .ToArray();
        var targets = OutputFamilyTargets(package, output, workflowId, sourceStep);
        ProjectArtifactRecord? candidate = null;
        foreach (var target in targets)
        {
            candidate = artifacts
                .Where(artifact => FamilyMatchesTarget(artifact.ArtifactId, target)
                    && ((artifact.RunId is not null
                            && runIds.Contains(artifact.RunId)
                            && string.Equals(
                                artifact.StepId,
                                sourceStep,
                                StringComparison.Ordinal))
                        || string.Equals(
                            artifact.ArtifactType,
                            "revision",
                            StringComparison.Ordinal)))
                .OrderByDescending(artifact => artifact.Version)
                .ThenByDescending(artifact => artifact.CreatedAt)
                .FirstOrDefault();
            if (candidate is not null)
            {
                break;
            }
        }

        if (candidate is null)
        {
            throw ReportingProjectSupport.BindingNotFound();
        }
        var row = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["workflow_id"] = workflowId,
            ["workflow_version"] = workflowVersion,
            ["output_name"] = outputName,
            ["model"] = output.Model,
            ["from"] = output.From,
            ["artifact_id"] = candidate.ArtifactId,
            ["artifact_version"] = candidate.Version,
            ["artifact_type"] = candidate.ArtifactType,
            ["status"] = candidate.Status,
            ["media_type"] = candidate.MediaType,
            ["byte_length"] = candidate.ByteLength,
            ["content_hash"] = candidate.ContentHash,
            ["run_id"] = candidate.RunId,
            ["step_id"] = candidate.StepId,
            ["attempt"] = candidate.Attempt,
            ["created_at"] = candidate.CreatedAt,
        };
        if (ReportingProjectSupport.HasContentGrant(request))
        {
            row[ReportingProjectSupport.ContentField] = ReportingProjectSupport.ReadInlineContent(
                _artifacts,
                request.ProjectId,
                candidate.ArtifactId,
                candidate.Version,
                candidate.MediaType,
                candidate.ByteLength);
        }

        return ReportDatasetProjector.Project(
            Descriptor,
            [row],
            1,
            false,
            request,
            [new ReportSourceReference(
                "artifact",
                candidate.ArtifactId,
                candidate.Version.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ProviderId,
                request.AsOf,
                1)]);
    }

    private static string? OutputSourceStep(string from)
    {
        var dot = from.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0)
        {
            return null;
        }

        var source = from[..dot];
        return string.Equals(source, "inputs", StringComparison.Ordinal) ? null : source;
    }

    private static string? OutputSourcePort(string from)
    {
        var dot = from.IndexOf('.', StringComparison.Ordinal);
        if (dot <= 0 || dot == from.Length - 1)
        {
            return null;
        }

        return from[(dot + 1)..];
    }

    private static bool OutputModelIsBinary(
        WorkflowPackageDetailDto package,
        WorkflowOutputDto output) =>
        package.Models.Any(model =>
            string.Equals(model.Path, output.Model, StringComparison.Ordinal)
            && string.Equals(model.Kind, "binary", StringComparison.OrdinalIgnoreCase));

    private static IReadOnlyList<(string Id, bool IncludeSlots)> OutputFamilyTargets(
        WorkflowPackageDetailDto package,
        WorkflowOutputDto output,
        string workflowId,
        string stepId)
    {
        var jsonFamily = $"{workflowId}:{stepId}";
        if (!OutputModelIsBinary(package, output))
        {
            return [(jsonFamily, false)];
        }

        var port = OutputSourcePort(output.From);
        return port is null
            ? [(jsonFamily, false)]
            : [($"{jsonFamily}:{port}", true), (jsonFamily, false)];
    }

    private static bool FamilyMatchesTarget(
        string artifactId,
        (string Id, bool IncludeSlots) target) =>
        string.Equals(artifactId, target.Id, StringComparison.Ordinal)
        || (target.IncludeSlots
            && artifactId.StartsWith(target.Id + ":", StringComparison.Ordinal));

    private IReadOnlyList<WorkflowRunRecord> ListDeliverableRuns(
        string projectId,
        string workflowId,
        string workflowVersion,
        DateTimeOffset asOf)
    {
        const int pageSize = 500;
        var runs = new List<WorkflowRunRecord>();
        for (var offset = 0; ; offset += pageSize)
        {
            var page = _runs.ListRuns(
                limit: pageSize,
                offset: offset,
                projectId: projectId,
                workflowId: workflowId,
                workflowVersion: workflowVersion);
            runs.AddRange(page.Where(run => run.CreatedAt <= asOf));
            if (page.Count < pageSize)
            {
                break;
            }
        }

        return runs;
    }

    private IReadOnlyList<ProjectArtifactRecord> ListProjectArtifacts(string projectId)
    {
        const int pageSize = 500;
        var artifacts = new List<ProjectArtifactRecord>();
        for (var offset = 0; ; offset += pageSize)
        {
            var page = _runs.ListProjectArtifacts(projectId, limit: pageSize, offset: offset);
            artifacts.AddRange(page);
            if (page.Count < pageSize)
            {
                break;
            }
        }

        return artifacts;
    }
}
