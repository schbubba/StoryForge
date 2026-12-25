using System.Globalization;
using Microsoft.Extensions.Logging;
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

/// <summary>
/// Owns durable report generation requests, status, refresh/regenerate/cancel,
/// downloads and the bounded host worker. The worker acts with the initiating
/// caller's frozen identity and re-checks that authority before every render.
/// </summary>
internal sealed partial class ReportingGenerationService
{
    private const string ArtifactType = "report.document";
    private const string WorkerSource = "reporting.worker";

    private static readonly Regex IdempotencyPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9._:-]{0,127}$",
        RegexOptions.CultureInvariant);

    private static readonly Regex LocalePattern = new(
        "^[A-Za-z]{2,3}(?:-[A-Za-z0-9]{2,8})*$",
        RegexOptions.CultureInvariant);

    private static readonly Regex AuditTokenPattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:+-]*$",
        RegexOptions.CultureInvariant);

    private static readonly string[] UnsafeAuditFragments =
    [
        "secret",
        "password",
        "passphrase",
        "token",
        "bearer",
        "credential",
        "apikey",
        "api_key",
        "privatekey",
        "private_key",
        "prompt",
    ];

    public static IReadOnlyList<string> SupportedFormats { get; } =
        ReportRendererDefaults.Create()
            .Select(item => item.Format)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(format => format, StringComparer.Ordinal)
            .ToArray();

    private readonly IReadOnlyDictionary<string, IReportRenderer> _renderers;
    private readonly ReportingStore _store;
    private readonly ReportPublicationService _publications;
    private readonly RbacService _rbac;
    private readonly WorkflowRunStore _runs;
    private readonly ArtifactApi _artifacts;
    private readonly AuditTrail? _audit;
    private readonly string _dataDirectory;
    private readonly Func<RbacPrincipal, ReportingDataProviders> _providersFactory;
    private readonly Func<DateTimeOffset> _utcNow;
    private readonly ILogger? _logger;

    public ReportingGenerationService(
        ReportingStore store,
        ReportPublicationService publications,
        RbacService rbac,
        WorkflowRunStore runs,
        ArtifactApi artifacts,
        AuditTrail? audit,
        string dataDirectory,
        Func<RbacPrincipal, ReportingDataProviders> providersFactory,
        Func<DateTimeOffset>? utcNow = null,
        IReadOnlyDictionary<string, IReportRenderer>? renderers = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(publications);
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentNullException.ThrowIfNull(providersFactory);
        _store = store;
        _publications = publications;
        _rbac = rbac;
        _runs = runs;
        _artifacts = artifacts;
        _audit = audit;
        _dataDirectory = dataDirectory;
        _providersFactory = providersFactory;
        _utcNow = utcNow ?? (() => DateTimeOffset.UtcNow);
        _logger = logger;
        _renderers = renderers is not null
            ? new Dictionary<string, IReportRenderer>(renderers, StringComparer.Ordinal)
            : new Dictionary<string, IReportRenderer>(StringComparer.Ordinal)
            {
                [ReportFormats.Xlsx] = new XlsxReportRenderer(),
                [ReportFormats.Docx] = new DocxReportRenderer(),
                [ReportFormats.Pdf] = new PdfReportRenderer(
                    new ProcessPdfTransport(dataDirectory)),
            };
    }

    public TimeSpan LeaseDuration { get; set; } =
        TimeSpan.FromSeconds(ReportingJobPolicies.DefaultLeaseSeconds);

    public IReadOnlyList<ReportDefinitionVersionRecord> ListProjectDefinitions(
        string projectId)
    {
        var project = _rbac.GetProject(projectId)
            ?? throw NotFound("report.not_found");
        return _publications
            .ListDefinitionVersions(RbacService.EffectiveOrganizationId(project))
            .Where(record => string.Equals(
                    record.Definition.Scope.Kind,
                    ReportScopeKinds.Project,
                    StringComparison.Ordinal)
                && string.Equals(
                    record.Definition.Status,
                    ReportDefinitionStatuses.Published,
                    StringComparison.Ordinal))
            .ToArray();
    }

    public ReportGenerationCreateOutcome RequestGeneration(
        RbacPrincipal principal,
        string organizationId,
        string? projectId,
        ReportGenerationRequestDto? body,
        string? idempotencyKey,
        string? initiatorName = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var key = RequireIdempotencyKey(idempotencyKey);
        if (body is null)
        {
            throw Validation("report.request.invalid");
        }

        var now = _utcNow();
        var project = RequireRequestScope(principal, organizationId, projectId);
        organizationId = project is null
            ? organizationId
            : RbacService.EffectiveOrganizationId(project);
        var definition = RequireDefinition(
            organizationId,
            body.ReportKey,
            body.DefinitionVersion);
        var template = RequireTemplate(
            organizationId,
            body.TemplateKey,
            body.TemplateVersion);
        ValidatePinnedVersions(definition, template);
        var format = ValidateFormat(body.Format);
        var renderer = ValidateRenderer(definition, format);
        ValidateScope(definition, projectId);
        var parameters = ReportGenerationRequestValidator.ValidateParameters(
            definition,
            body.Parameters);
        var timeZone = ValidateTimeZone(body.TimeZone);
        var locale = ValidateLocale(body.Locale);
                    var fingerprint = ReportGenerationRequestValidator.Fingerprint(
                organizationId,
                projectId,
                ReportGenerationRequestKinds.Generate,
                previousGenerationId: null,
                definition.ReportKey,
                definition.Version,
                template.TemplateKey,
                template.Version,
                format,
                parameters,
                body.AsOf?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
                timeZone,
                locale);
        var input = RequestInput(
            principal,
            initiatorName,
            parameters,
            body.AsOf ?? now,
            timeZone,
            locale,
            ReportGenerationRequestKinds.Generate,
            previousGenerationId: null);
        var result = CreateJob(
            organizationId,
            projectId,
            definition,
            template,
            format,
            key,
            fingerprint,
            input,
            now);
        return new ReportGenerationCreateOutcome(
            Map(result.Job, includeSources: result.Created),
            result.Created);
    }

    public ReportGenerationCreateOutcome RefreshGeneration(
        RbacPrincipal principal,
        string organizationId,
        string? projectId,
        string generationId,
        ReportGenerationRefreshRequestDto? body,
        string? idempotencyKey,
        string? initiatorName = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var key = RequireIdempotencyKey(idempotencyKey);
        var now = _utcNow();
        var project = RequireRequestScope(principal, organizationId, projectId);
        organizationId = project is null
            ? organizationId
            : RbacService.EffectiveOrganizationId(project);
        var previous = RequireScopedJob(organizationId, projectId, generationId);
        var previousRequest = RequireRequestRecord(previous);
        var definition = RequireDefinition(
            organizationId,
            previous.ReportKey,
            previous.DefinitionVersion);
        var template = RequireTemplate(
            organizationId,
            previous.TemplateKey,
            previous.TemplateVersion);
        ValidatePinnedVersions(definition, template);
        var format = ValidateFormat(previous.Format);
        ValidateRenderer(definition, format);
        var parameters = previousRequest.Parameters;
        var timeZone = ValidateTimeZone(body?.TimeZone ?? previousRequest.TimeZone);
        var locale = ValidateLocale(body?.Locale ?? previousRequest.Locale);
        var fingerprint = ReportGenerationRequestValidator.Fingerprint(
            organizationId,
            projectId,
            ReportGenerationRequestKinds.Refresh,
            previous.GenerationId,
            definition.ReportKey,
            definition.Version,
            template.TemplateKey,
            template.Version,
            format,
            parameters,
            body?.AsOf?.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            timeZone,
            locale);
        var input = RequestInput(
            principal,
            initiatorName,
            parameters,
            body?.AsOf ?? now,
            timeZone,
            locale,
            ReportGenerationRequestKinds.Refresh,
            previous.GenerationId);
        var result = _store.CreateGenerationJob(
            JobRequest(
                organizationId,
                projectId,
                definition,
                template,
                format,
                key,
                fingerprint),
            input,
            now);
        return new ReportGenerationCreateOutcome(
            Map(result.Job, includeSources: result.Created),
            result.Created);
    }

    public ReportGenerationCreateOutcome RegenerateGeneration(
        RbacPrincipal principal,
        string organizationId,
        string? projectId,
        string generationId,
        string? idempotencyKey,
        string? initiatorName = null)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var key = RequireIdempotencyKey(idempotencyKey);
        var now = _utcNow();
        var project = RequireRequestScope(principal, organizationId, projectId);
        organizationId = project is null
            ? organizationId
            : RbacService.EffectiveOrganizationId(project);
        var previous = RequireScopedJob(organizationId, projectId, generationId);
        var previousRequest = RequireRequestRecord(previous);
        var definition = RequireDefinition(
            organizationId,
            previous.ReportKey,
            previous.DefinitionVersion);
        var template = RequireTemplate(
            organizationId,
            previous.TemplateKey,
            previous.TemplateVersion);
        ValidatePinnedVersions(definition, template);
        var format = ValidateFormat(previous.Format);
        ValidateRenderer(definition, format);
        var fingerprint = ReportGenerationRequestValidator.Fingerprint(
            organizationId,
            projectId,
            ReportGenerationRequestKinds.Regenerate,
            previous.GenerationId,
            definition.ReportKey,
            definition.Version,
            template.TemplateKey,
            template.Version,
            format,
            previousRequest.Parameters,
            previousRequest.AsOf.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture),
            previousRequest.TimeZone,
            previousRequest.Locale);
        var input = RequestInput(
            principal,
            initiatorName,
            previousRequest.Parameters,
            previousRequest.AsOf,
            previousRequest.TimeZone,
            previousRequest.Locale,
            ReportGenerationRequestKinds.Regenerate,
            previous.GenerationId);
        var result = _store.CreateGenerationJob(
            JobRequest(
                organizationId,
                projectId,
                definition,
                template,
                format,
                key,
                fingerprint),
            input,
            now);
        return new ReportGenerationCreateOutcome(
            Map(result.Job, includeSources: result.Created),
            result.Created);
    }

    public ReportGenerationCancelOutcome CancelGeneration(
        RbacPrincipal principal,
        string organizationId,
        string? projectId,
        string generationId)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var project = RequireRequestScope(principal, organizationId, projectId);
        organizationId = project is null
            ? organizationId
            : RbacService.EffectiveOrganizationId(project);
        var job = RequireScopedJob(organizationId, projectId, generationId);
        var request = RequireRequestRecord(job);
        if (!principal.IsUser
            || !string.Equals(request.InitiatorId, principal.Id, StringComparison.Ordinal))
        {
            throw Forbidden();
        }

        if (ReportingGenerationJobStates.IsTerminal(job.State))
        {
            return new ReportGenerationCancelOutcome(Map(job, includeSources: false), false);
        }

        var updated = _store.RequestGenerationCancellation(
                organizationId,
                generationId,
                _utcNow())
            ?? throw NotFound("report.generation.not_found");
        var changed = !string.Equals(updated.State, job.State, StringComparison.Ordinal)
            || updated.CancellationRequested != job.CancellationRequested;
        return new ReportGenerationCancelOutcome(
            Map(updated, includeSources: false),
            changed);
    }

    public IReadOnlyList<ReportGenerationDto> ListGenerations(
        RbacPrincipal principal,
        string organizationId,
        string? projectId,
        int? limit)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var project = RequireReadScope(principal, organizationId, projectId);
        organizationId = project is null
            ? organizationId
            : RbacService.EffectiveOrganizationId(project);
        var pageLimit = Math.Clamp(limit ?? 50, 1, 200);
        var jobs = project is null
            ? _store.ListOrganizationGenerationJobs(organizationId, pageLimit)
            : _store.ListGenerationJobsForProject(
                organizationId,
                project.ProjectId,
                pageLimit);
        return jobs.Select(job => Map(job, includeSources: false)).ToArray();
    }

    public ReportGenerationDto GetGeneration(
        RbacPrincipal principal,
        string organizationId,
        string? projectId,
        string generationId)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var project = RequireReadScope(principal, organizationId, projectId);
        organizationId = project is null
            ? organizationId
            : RbacService.EffectiveOrganizationId(project);
        var job = RequireScopedJob(organizationId, projectId, generationId);
        return Map(job, includeSources: true);
    }

    public long? OutputByteCount(ReportGenerationDto job)
    {
        ArgumentNullException.ThrowIfNull(job);
        if (job.OutputArtifactId is null || job.OutputArtifactVersion is null)
        {
            return null;
        }

        if (job.ProjectId is not null)
        {
            return _runs.GetProjectArtifact(
                    job.ProjectId,
                    job.OutputArtifactId,
                    job.OutputArtifactVersion.Value)
                ?.ByteLength;
        }

        return _runs.GetOrganizationDocument(
                job.OrganizationId,
                job.OutputArtifactId,
                job.OutputArtifactVersion.Value)
            ?.ByteLength;
    }

    public ReportGenerationDownload GetDownload(
        RbacPrincipal principal,
        string projectId,
        string generationId)
    {
        ArgumentNullException.ThrowIfNull(principal);
        var project = _rbac.GetProject(projectId)
            ?? throw NotFound("report.not_found");
        var organizationId = RbacService.EffectiveOrganizationId(project);
        if (!_rbac.IsActive(principal)
            || !_rbac.CanSeeProject(principal, project.ProjectId)
            || !_rbac.HasProjectPermission(principal, project, RbacPermissions.ReportingRead)
            || !_rbac.HasProjectPermission(principal, project, RbacPermissions.ArtifactRead))
        {
            throw Forbidden();
        }

        var job = RequireScopedJob(organizationId, projectId, generationId);
        if (!string.Equals(job.State, ReportingGenerationJobStates.Completed, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(job.OutputArtifactId)
            || job.OutputArtifactVersion is null)
        {
            throw new ReportingConflictException(
                "The report generation has no completed output.",
                "report.generation.not_completed");
        }

        var content = _artifacts.Content(
                projectId,
                job.OutputArtifactId,
                job.OutputArtifactVersion.Value)
            ?? throw NotFound("report.generation.not_completed");
        return new ReportGenerationDownload(
            Map(job, includeSources: false),
            content.Bytes,
            content.MediaType,
            content.FileName);
    }

    public ReportGenerationDownload GetOrganizationDownload(
        RbacPrincipal principal,
        string organizationId,
        string generationId)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!_rbac.IsActive(principal)
            || !_rbac.HasOrganizationPermission(
                principal,
                organizationId,
                RbacPermissions.ReportingRead))
        {
            throw Forbidden();
        }

        var job = RequireScopedJob(organizationId, projectId: null, generationId);
        if (!string.Equals(job.State, ReportingGenerationJobStates.Completed, StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(job.OutputArtifactId)
            || job.OutputArtifactVersion is null)
        {
            throw new ReportingConflictException(
                "The report generation has no completed output.",
                "report.generation.not_completed");
        }

        var content = _runs.GetOrganizationDocumentContent(
                organizationId,
                job.OutputArtifactId,
                job.OutputArtifactVersion.Value)
            ?? throw NotFound("report.generation.not_completed");
        return new ReportGenerationDownload(
            Map(job, includeSources: false),
            content.Bytes,
            content.MediaType,
            content.FileName);
    }

    /// <summary>Processes at most one runnable job for each organization.</summary>
    public int RunWorkerOnce(
        string leaseOwner,
        CancellationToken cancellationToken = default)
    {
        CleanupTemporaryFiles();
        ReconcilePendingArtifacts();
        DrainGenerationAuditOutbox();
        var now = _utcNow();
        var organizations = _store.ListGenerationOrganizationsWithRunnableJobs(now);
        var processed = 0;
        foreach (var organizationId in organizations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            _ = _store.RecoverExpiredGenerationJobs(organizationId, _utcNow());

            ReportGenerationJobRecord? claimed;
            try
            {
                claimed = _store.ClaimGenerationJob(
                    organizationId,
                    leaseOwner,
                    _utcNow(),
                    LeaseDuration);
            }
            catch (ReportingConflictException)
            {
                continue;
            }

            if (claimed is null)
            {
                continue;
            }

            ProcessClaimedJob(claimed, leaseOwner, cancellationToken);
            processed++;
        }

        DrainGenerationAuditOutbox();
        return processed;
    }

}
