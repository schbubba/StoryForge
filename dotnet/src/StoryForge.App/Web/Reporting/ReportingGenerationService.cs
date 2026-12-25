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

    private static readonly IReadOnlyDictionary<string, IReportRenderer> Renderers =
        new Dictionary<string, IReportRenderer>(StringComparer.Ordinal)
        {
            [ReportFormats.Xlsx] = new XlsxReportRenderer(),
            [ReportFormats.Docx] = new DocxReportRenderer(),
        };

    private readonly ReportingStore _store;
    private readonly ReportPublicationService _publications;
    private readonly RbacService _rbac;
    private readonly WorkflowRunStore _runs;
    private readonly ArtifactApi _artifacts;
    private readonly AuditTrail? _audit;
    private readonly string _dataDirectory;
    private readonly Func<RbacPrincipal, ReportingDataProviders> _providersFactory;
    private readonly Func<DateTimeOffset> _utcNow;

    public ReportingGenerationService(
        ReportingStore store,
        ReportPublicationService publications,
        RbacService rbac,
        WorkflowRunStore runs,
        ArtifactApi artifacts,
        AuditTrail? audit,
        string dataDirectory,
        Func<RbacPrincipal, ReportingDataProviders> providersFactory,
        Func<DateTimeOffset>? utcNow = null)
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
        var now = _utcNow();
        var organizations = _store.ListGenerationOrganizationsWithRunnableJobs(now);
        var processed = 0;
        foreach (var organizationId in organizations)
        {
            cancellationToken.ThrowIfCancellationRequested();
            foreach (var recovered in _store.RecoverExpiredGenerationJobs(organizationId, _utcNow()))
            {
                RecordExpiredRecoveryAudit(recovered);
            }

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

        return processed;
    }

    private void ProcessClaimedJob(
        ReportGenerationJobRecord job,
        string leaseOwner,
        CancellationToken cancellationToken)
    {
        var organizationId = job.OrganizationId;
        ReportGenerationRequestRecord? request = null;
        string? snapshotHash = null;
        ReportGenerationArtifactRecord? stagedArtifact = null;
        var wroteArtifact = false;
        var completedJob = false;
        try
        {
            request = _store.GetGenerationRequest(organizationId, job.GenerationId);
            if (request is null)
            {
                Fail(job, leaseOwner, "report.job.invalid", retryable: false, request, null);
                return;
            }

            if (IsCancellationRequested(job))
            {
                AcknowledgeCancelled(job, leaseOwner, request, "cancelled_before_render");
                return;
            }

            var principal = FrozenPrincipal(request);
            if (!HasWorkerAuthority(principal, job))
            {
                Fail(job, leaseOwner, ReportingErrorCodes.GenerationForbidden, retryable: false, request, null);
                return;
            }

            var definition = _store.GetDefinitionVersion(
                    organizationId,
                    job.ReportKey,
                    job.DefinitionVersion)
                ?.Definition
                ?? throw Validation("report.version.not_found");
            var template = _store.GetTemplateVersion(
                    organizationId,
                    job.TemplateKey,
                    job.TemplateVersion)
                ?.Template
                ?? throw Validation("report.version.not_found");
            ReportCompatibilityValidator.ValidateTemplate(definition, template);
            if (!Renderers.TryGetValue(job.Format, out var renderer))
            {
                throw Validation("report.renderer.unsupported-format");
            }

            ReportCompatibilityValidator.ValidateRenderer(
                definition,
                renderer.GetCapabilities());

            var snapshot = EnsureSnapshot(job, request, principal);
            snapshotHash = snapshot.Metadata.Sha256;
            var payload = ReportInputSnapshots.Deserialize(snapshot.Content);
            EnsureSourceReferences(job, payload);

            if (IsCancellationRequested(job))
            {
                AcknowledgeCancelled(job, leaseOwner, request, "cancelled_before_render");
                return;
            }

            var datasets = payload.Datasets.ToDictionary(
                item => item.BindingId,
                item => item.Dataset,
                StringComparer.Ordinal);
            var model = ReportDocumentBuilder.Build(new ReportDocumentBuildInput(
                definition,
                template,
                job.Format,
                renderer.RendererId,
                renderer.RendererVersion,
                payload.OrganizationLabel,
                payload.ProjectLabel,
                payload.CapturedAt,
                payload.AsOf,
                payload.TimeZone,
                payload.Locale,
                payload.Sensitivity,
                datasets,
                ResolveAssets(job, definition, template)));
            cancellationToken.ThrowIfCancellationRequested();
            if (IsCancellationRequested(job))
            {
                AcknowledgeCancelled(job, leaseOwner, request, "cancelled_before_render");
                return;
            }

            var binding = new ReportTemplateBinding(
                template.TemplateKey,
                template.Version,
                template);
            var result = renderer.Render(model, binding);
            ReportCompatibilityValidator.ValidateRenderResult(
                result,
                renderer.GetCapabilities());
            cancellationToken.ThrowIfCancellationRequested();
            if (IsCancellationRequested(job))
            {
                AcknowledgeCancelled(job, leaseOwner, request, "cancelled_before_write");
                return;
            }

            var output = WriteTemporaryAndHash(job, result.Bytes);
            var now = _utcNow();
            if (!_store.RenewGenerationLease(
                    organizationId,
                    job.GenerationId,
                    leaseOwner,
                    now,
                    LeaseDuration))
            {
                return;
            }

            if (IsCancellationRequested(job))
            {
                AcknowledgeCancelled(job, leaseOwner, request, "cancelled_before_write");
                return;
            }

            var familyId = ArtifactFamily(job.ReportKey, job.Format);
            var reused = TryReusePreviousArtifact(
                job,
                request,
                familyId,
                output.Sha256);
            string artifactId;
            int artifactVersion;
            var reusedPrevious = reused is not null;
            if (reused is { } existing)
            {
                artifactId = existing.ArtifactId;
                artifactVersion = existing.Version;
            }
            else
            {
                stagedArtifact = _runs.FindReportGenerationArtifact(
                    organizationId,
                    job.ProjectId,
                    job.GenerationId);
                if (stagedArtifact is not null
                    && !string.Equals(
                        stagedArtifact.ContentHash,
                        output.Sha256,
                        StringComparison.Ordinal))
                {
                    _runs.RemoveReportGenerationArtifact(
                        organizationId,
                        job.ProjectId,
                        job.GenerationId);
                    stagedArtifact = null;
                }

                if (stagedArtifact is not null)
                {
                    artifactId = stagedArtifact.ArtifactId;
                    artifactVersion = stagedArtifact.Version;
                }
                else if (job.ProjectId is not null)
                {
                    var artifact = _runs.AddReportGenerationArtifact(
                        job.ProjectId,
                        familyId,
                        job.GenerationId,
                        ArtifactType,
                        result.MediaType,
                        result.FileName,
                        output.Bytes,
                        now,
                        ArtifactStatus.Pending);
                    artifactId = artifact.ArtifactId;
                    artifactVersion = artifact.Version;
                    wroteArtifact = true;
                    stagedArtifact = _runs.FindReportGenerationArtifact(
                        organizationId,
                        job.ProjectId,
                        job.GenerationId);
                }
                else
                {
                    var document = _runs.AddOrganizationDocumentVersion(
                        organizationId,
                        familyId,
                        job.GenerationId,
                        ArtifactType,
                        result.MediaType,
                        result.FileName,
                        output.Bytes,
                        now,
                        ArtifactStatus.Pending);
                    artifactId = document.ArtifactId;
                    artifactVersion = document.Version;
                    wroteArtifact = true;
                    stagedArtifact = _runs.FindReportGenerationArtifact(
                        organizationId,
                        job.ProjectId,
                        job.GenerationId);
                }
            }

            ReportGenerationJobRecord completed;
            try
            {
                completed = _store.CompleteGenerationJob(
                        organizationId,
                        job.GenerationId,
                        leaseOwner,
                        now,
                        renderer.RendererId,
                        renderer.RendererVersion,
                        artifactId,
                        artifactVersion,
                        output.Sha256)
                    ?? throw new ReportingNotFoundException(
                        "The generation job was not found.",
                        "report.generation.not_found");
            }
            catch (ReportingConflictException)
            {
                if (IsCancellationRequested(job))
                {
                    if (!reusedPrevious
                        && (wroteArtifact
                            || string.Equals(
                                stagedArtifact?.Status,
                                ArtifactStatus.Pending,
                                StringComparison.Ordinal)))
                    {
                        _runs.RemoveReportGenerationArtifact(
                            organizationId,
                            job.ProjectId,
                            job.GenerationId);
                    }

                    AcknowledgeCancelled(job, leaseOwner, request, "cancelled_during_write");
                }

                return;
            }

            completedJob = true;
            RecordWorkerAudit(
                completed,
                request,
                ReportingAuditEvents.Generated,
                "render",
                "success",
                GeneratedMetadata(
                    completed,
                    snapshot,
                    output.Sha256,
                    output.Bytes.Length,
                    payload.Datasets.Sum(item => item.Dataset.Rows.Count),
                    payload.Datasets.Any(item => item.Dataset.Truncated),
                    artifactId,
                    artifactVersion,
                    WarningCodes(result.Warnings)),
                now);
            if (!reusedPrevious
                && (wroteArtifact
                    || string.Equals(
                        stagedArtifact?.Status,
                        ArtifactStatus.Pending,
                        StringComparison.Ordinal)))
            {
                try
                {
                    _runs.CommitReportGenerationArtifact(
                        organizationId,
                        job.ProjectId,
                        job.GenerationId,
                        artifactId,
                        artifactVersion);
                }
                catch (Exception)
                {
                    // The job is complete and audited; reconciliation commits the hidden artifact next.
                }
            }
        }
        catch (OperationCanceledException)
        {
            // The host is stopping. Leave the running job to lease recovery.
        }
        catch (ReportingException exception)
        {
            if (completedJob)
            {
                return;
            }

            RemoveUncommittedArtifact(organizationId, job, stagedArtifact, wroteArtifact);
            Fail(
                job,
                leaseOwner,
                IsKnownSafeCode(exception.Code) ? exception.Code : ReportingErrorCodes.RequestFailed,
                retryable: IsRetryable(exception.Code),
                request,
                snapshotHash);
        }
        catch (Exception)
        {
            if (completedJob)
            {
                return;
            }

            RemoveUncommittedArtifact(organizationId, job, stagedArtifact, wroteArtifact);
            Fail(
                job,
                leaseOwner,
                ReportingErrorCodes.RequestFailed,
                retryable: true,
                request,
                snapshotHash);
        }
    }

    private void RemoveUncommittedArtifact(
        string organizationId,
        ReportGenerationJobRecord job,
        ReportGenerationArtifactRecord? stagedArtifact,
        bool wroteArtifact)
    {
        if (wroteArtifact
            || string.Equals(
                stagedArtifact?.Status,
                ArtifactStatus.Pending,
                StringComparison.Ordinal))
        {
            _runs.RemoveReportGenerationArtifact(
                organizationId,
                job.ProjectId,
                job.GenerationId);
        }
    }

    private void ReconcilePendingArtifacts()
    {
        foreach (var artifact in _runs.ListPendingReportGenerationArtifacts())
        {
            var job = _store.GetGenerationJob(
                artifact.OrganizationId,
                artifact.ReportGenerationId);
            if (job is null)
            {
                _runs.RemoveReportGenerationArtifact(
                    artifact.OrganizationId,
                    artifact.ProjectId,
                    artifact.ReportGenerationId);
                continue;
            }

            if (string.Equals(
                    job.State,
                    ReportingGenerationJobStates.Completed,
                    StringComparison.Ordinal)
                && string.Equals(job.OutputArtifactId, artifact.ArtifactId, StringComparison.Ordinal)
                && job.OutputArtifactVersion == artifact.Version)
            {
                if (!TryAuditReconciledArtifact(job, artifact))
                {
                    continue;
                }

                _runs.CommitReportGenerationArtifact(
                    artifact.OrganizationId,
                    artifact.ProjectId,
                    artifact.ReportGenerationId,
                    artifact.ArtifactId,
                    artifact.Version);
                continue;
            }

            if (ReportingGenerationJobStates.IsTerminal(job.State))
            {
                _runs.RemoveReportGenerationArtifact(
                    artifact.OrganizationId,
                    artifact.ProjectId,
                    artifact.ReportGenerationId);
            }
        }
    }

    private ReportSnapshotContentRecord EnsureSnapshot(
        ReportGenerationJobRecord job,
        ReportGenerationRequestRecord request,
        RbacPrincipal principal)
    {
        var existing = _store.GetSnapshotContent(
            job.OrganizationId,
            job.GenerationId,
            _utcNow());
        if (existing is not null)
        {
            return existing;
        }

        var now = _utcNow();
        byte[] bytes;
        string sensitivity;
        if (string.Equals(
                request.RequestKind,
                ReportGenerationRequestKinds.Regenerate,
                StringComparison.Ordinal))
        {
            var previousId = request.PreviousGenerationId
                ?? throw new ReportingValidationException(
                    "The previous generation is not available.",
                    "report.snapshot.expired");
            var previous = _store.GetGenerationJob(job.OrganizationId, previousId)
                ?? throw new ReportingNotFoundException(
                    "The previous generation was not found.",
                    "report.generation.not_found");
            if (!string.Equals(previous.ProjectId, job.ProjectId, StringComparison.Ordinal))
            {
                throw new ReportingNotFoundException(
                    "The previous generation was not found.",
                    "report.generation.not_found");
            }

            var previousSnapshot = _store.GetSnapshotContent(
                    job.OrganizationId,
                    previousId,
                    now)
                ?? throw new ReportingValidationException(
                    "The report snapshot is not available.",
                    "report.snapshot.expired");
            bytes = previousSnapshot.Content;
            sensitivity = previousSnapshot.Metadata.HighestSensitivity;
        }
        else
        {
            var payload = CaptureSnapshot(job, request, principal, now);
            bytes = ReportInputSnapshots.Serialize(payload);
            sensitivity = payload.Sensitivity;
        }

        var saved = _store.SaveSnapshot(
            job.OrganizationId,
            job.GenerationId,
            bytes,
            sensitivity,
            now);
        return new ReportSnapshotContentRecord(saved, bytes);
    }

    private ReportInputSnapshot CaptureSnapshot(
        ReportGenerationJobRecord job,
        ReportGenerationRequestRecord request,
        RbacPrincipal principal,
        DateTimeOffset now)
    {
        var definition = _store.GetDefinitionVersion(
                job.OrganizationId,
                job.ReportKey,
                job.DefinitionVersion)
            ?.Definition
            ?? throw new ReportingValidationException(
                "The report version was not found.",
                "report.version.not_found");
        var providers = _providersFactory(principal);
        var datasets = new List<ReportSnapshotDataset>();
        foreach (var binding in definition.Bindings
                     .OrderBy(item => item.Id, StringComparer.Ordinal))
        {
            var providerParameters = new Dictionary<string, string?>(
                StringComparer.Ordinal);
            foreach (var (key, value) in binding.Parameters)
            {
                string? resolved = value;
                if (value is not null
                    && value.StartsWith("param.", StringComparison.Ordinal))
                {
                    var parameterKey = value["param.".Length..];
                    request.Parameters.TryGetValue(parameterKey, out resolved);
                    if (resolved is null)
                    {
                        continue;
                    }
                }

                providerParameters[key] = resolved;
            }

            var dataset = providers.Resolve(
                binding.Provider,
                new ReportProviderRequest(
                    job.OrganizationId,
                    job.ProjectId,
                    request.AsOf.ToUniversalTime(),
                    request.TimeZone,
                    providerParameters));
            datasets.Add(new ReportSnapshotDataset(binding.Id, binding.Provider, dataset));
        }

        var sensitivity = HighestSensitivity(
            definition.Sensitivity,
            datasets.SelectMany(item => item.Dataset.Columns)
                .Select(column => column.Sensitivity));
        if (sensitivity == ReportSensitivities.Restricted)
        {
            throw new ReportingValidationException(
                "A requested report field is not allowed.",
                ReportingErrorCodes.FieldNotAllowed);
        }

        var organization = _rbac.Store.GetOrganization(job.OrganizationId);
        var project = job.ProjectId is null ? null : _rbac.GetProject(job.ProjectId);
        return new ReportInputSnapshot(
            ReportInputSnapshots.SchemaVersion,
            now.ToUniversalTime(),
            request.AsOf.ToUniversalTime(),
            request.TimeZone,
            request.Locale,
            job.ReportKey,
            job.DefinitionVersion,
            job.TemplateKey,
            job.TemplateVersion,
            job.Format,
            LimitLabel(organization?.Name ?? job.OrganizationId),
            project is null ? null : LimitLabel(project.Name),
            sensitivity,
            datasets.ToArray());
    }

    private void EnsureSourceReferences(
        ReportGenerationJobRecord job,
        ReportInputSnapshot snapshot)
    {
        var existing = _store.ListSourceReferences(job.OrganizationId, job.GenerationId);
        var now = _utcNow();
        foreach (var item in snapshot.Datasets)
        {
            foreach (var source in item.Dataset.SourceReferences)
            {
                if (existing.Any(reference =>
                        string.Equals(reference.SourceType, source.SourceType, StringComparison.Ordinal)
                        && string.Equals(reference.SourceId, source.SourceId, StringComparison.Ordinal)
                        && string.Equals(reference.SourceVersion, source.SourceVersion, StringComparison.Ordinal)
                        && string.Equals(reference.SourceHash, source.SnapshotHash, StringComparison.Ordinal)
                        && string.Equals(reference.BindingId, item.BindingId, StringComparison.Ordinal)))
                {
                    continue;
                }

                _store.AddSourceReference(
                    job.OrganizationId,
                    job.GenerationId,
                    new ReportSourceReferenceInput(
                        source.SourceType,
                        source.SourceId,
                        source.SourceVersion,
                        source.SnapshotHash,
                        item.BindingId),
                    now);
            }
        }
    }

    private void AcknowledgeCancelled(
        ReportGenerationJobRecord job,
        string leaseOwner,
        ReportGenerationRequestRecord request,
        string reasonCode)
    {
        var now = _utcNow();
        ReportGenerationJobRecord? updated;
        try
        {
            updated = _store.AcknowledgeGenerationCancellation(
                job.OrganizationId,
                job.GenerationId,
                leaseOwner,
                now);
        }
        catch (ReportingConflictException)
        {
            return;
        }

        if (updated is null
            || !string.Equals(updated.State, ReportingGenerationJobStates.Cancelled, StringComparison.Ordinal))
        {
            return;
        }

        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["generationId"] = updated.GenerationId,
            ["reportKey"] = updated.ReportKey,
            ["reportVersion"] = updated.DefinitionVersion,
            ["scopeKind"] = ScopeKind(updated),
            ["outcome"] = "cancelled",
            ["format"] = updated.Format,
            ["templateKey"] = updated.TemplateKey,
            ["templateVersion"] = updated.TemplateVersion,
            ["reasonCode"] = reasonCode,
        };
        if (updated.ProjectId is not null)
        {
            metadata["projectId"] = updated.ProjectId;
        }

        RecordWorkerAudit(
            updated,
            request,
            ReportingAuditEvents.GenerationCancelled,
            "cancel",
            "cancelled",
            metadata,
            now);
    }

    private void Fail(
        ReportGenerationJobRecord job,
        string leaseOwner,
        string errorCode,
        bool retryable,
        ReportGenerationRequestRecord? request,
        string? snapshotHash)
    {
        var now = _utcNow();
        var delay = TimeSpan.FromSeconds(
            Math.Min(
                60,
                5 * (1 << Math.Min(Math.Max(job.Attempts - 1, 0), 4))));
        ReportGenerationJobRecord? failed;
        try
        {
            failed = _store.FailGenerationJob(
                job.OrganizationId,
                job.GenerationId,
                leaseOwner,
                now,
                errorCode,
                retryable,
                delay);
        }
        catch (ReportingConflictException)
        {
            return;
        }
        catch (ReportingValidationException)
        {
            return;
        }

        if (failed is null)
        {
            return;
        }

        if (string.Equals(failed.State, ReportingGenerationJobStates.Cancelled, StringComparison.Ordinal))
        {
            var cancelMetadata = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["generationId"] = failed.GenerationId,
                ["reportKey"] = failed.ReportKey,
                ["reportVersion"] = failed.DefinitionVersion,
                ["scopeKind"] = ScopeKind(failed),
                ["outcome"] = "cancelled",
                ["format"] = failed.Format,
                ["templateKey"] = failed.TemplateKey,
                ["templateVersion"] = failed.TemplateVersion,
                ["reasonCode"] = "cancelled_during_render",
            };
            if (failed.ProjectId is not null)
            {
                cancelMetadata["projectId"] = failed.ProjectId;
            }

            RecordWorkerAudit(
                failed,
                request,
                ReportingAuditEvents.GenerationCancelled,
                "cancel",
                "cancelled",
                cancelMetadata,
                now);
            return;
        }

        if (string.Equals(failed.State, ReportingGenerationJobStates.Failed, StringComparison.Ordinal))
        {
            var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["generationId"] = failed.GenerationId,
                ["reportKey"] = failed.ReportKey,
                ["reportVersion"] = failed.DefinitionVersion,
                ["templateKey"] = failed.TemplateKey,
                ["templateVersion"] = failed.TemplateVersion,
                ["format"] = failed.Format,
                ["scopeKind"] = ScopeKind(failed),
                ["errorCode"] = failed.ErrorCode ?? ReportingErrorCodes.RequestFailed,
            };
            if (failed.ProjectId is not null)
            {
                metadata["projectId"] = failed.ProjectId;
            }

            if (snapshotHash is not null)
            {
                metadata["snapshotHash"] = snapshotHash;
            }

            if (failed.RendererId is not null && failed.RendererVersion is not null)
            {
                metadata["rendererId"] = failed.RendererId;
                metadata["rendererVersion"] = failed.RendererVersion;
            }

            RecordWorkerAudit(
                failed,
                request,
                ReportingAuditEvents.GenerationFailed,
                "fail",
                "failure",
                metadata,
                now);
        }
    }

    private (byte[] Bytes, string Sha256) WriteTemporaryAndHash(
        ReportGenerationJobRecord job,
        byte[] bytes)
    {
        var directory = Path.Combine(_dataDirectory, "tmp", "reporting");
        Directory.CreateDirectory(directory);
        var path = Path.Combine(
            directory,
            $"{job.GenerationId}.{Guid.NewGuid():N}.tmp");
        try
        {
            using (var stream = new FileStream(
                       path,
                       FileMode.CreateNew,
                       FileAccess.Write,
                       FileShare.None,
                       bufferSize: 81920,
                       FileOptions.WriteThrough))
            {
                stream.Write(bytes);
                stream.Flush(flushToDisk: true);
            }

            HostPermissions.RestrictFile(path);
            using var read = File.OpenRead(path);
            using var hash = SHA256.Create();
            var digest = Convert.ToHexString(hash.ComputeHash(read)).ToLowerInvariant();
            var stored = File.ReadAllBytes(path);
            return (stored, digest);
        }
        finally
        {
            try
            {
                if (File.Exists(path))
                {
                    File.Delete(path);
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
            }
        }
    }

    private void CleanupTemporaryFiles()
    {
        var directory = Path.Combine(_dataDirectory, "tmp", "reporting");
        if (!Directory.Exists(directory))
        {
            return;
        }

        try
        {
            var cutoff = _utcNow().AddHours(-1);
            foreach (var file in Directory.EnumerateFiles(directory, "*.tmp"))
            {
                if (File.GetLastWriteTimeUtc(file) <= cutoff.UtcDateTime)
                {
                    File.Delete(file);
                }
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or DirectoryNotFoundException)
        {
        }
    }

    private IReadOnlyDictionary<string, ReportDocumentAsset> ResolveAssets(
        ReportGenerationJobRecord job,
        ReportDefinition definition,
        ReportTemplate template)
    {
        var assetIds = new SortedSet<string>(StringComparer.Ordinal);
        if (!string.IsNullOrWhiteSpace(template.LogoAssetId))
        {
            assetIds.Add(template.LogoAssetId);
        }

        foreach (var section in definition.Sections)
        {
            if (string.Equals(section.Kind, ReportBlockKinds.Image, StringComparison.Ordinal)
                && !string.IsNullOrWhiteSpace(section.Asset))
            {
                assetIds.Add(section.Asset);
            }
        }

        var assets = new SortedDictionary<string, ReportDocumentAsset>(StringComparer.Ordinal);
        if (assetIds.Count == 0)
        {
            return assets;
        }

        if (job.ProjectId is not null)
        {
            var artifacts = _runs.ListProjectArtifacts(job.ProjectId, 500);
            foreach (var assetId in assetIds)
            {
                var latest = artifacts
                    .Where(artifact => string.Equals(
                        artifact.ArtifactId,
                        assetId,
                        StringComparison.Ordinal))
                    .OrderByDescending(artifact => artifact.Version)
                    .FirstOrDefault();
                if (latest is null)
                {
                    continue;
                }

                var content = _artifacts.Content(job.ProjectId, assetId, latest.Version);
                if (content is not null)
                {
                    assets[assetId] = new ReportDocumentAsset(
                        assetId,
                        content.MediaType,
                        "Report image",
                        content.Bytes);
                }
            }
        }
        else
        {
            var documents = _runs.ListOrganizationDocuments(job.OrganizationId, 500);
            foreach (var assetId in assetIds)
            {
                var latest = documents
                    .Where(document => string.Equals(
                        document.ArtifactId,
                        assetId,
                        StringComparison.Ordinal))
                    .OrderByDescending(document => document.Version)
                    .FirstOrDefault();
                if (latest is null)
                {
                    continue;
                }

                var content = _runs.GetOrganizationDocumentContent(
                    job.OrganizationId,
                    assetId,
                    latest.Version);
                if (content is not null)
                {
                    assets[assetId] = new ReportDocumentAsset(
                        assetId,
                        content.MediaType,
                        "Report image",
                        content.Bytes);
                }
            }
        }

        foreach (var assetId in assetIds)
        {
            if (!assets.ContainsKey(assetId))
            {
                throw Validation("report.document.asset-missing");
            }
        }

        return assets;
    }

    private (string ArtifactId, int Version)? TryReusePreviousArtifact(
        ReportGenerationJobRecord job,
        ReportGenerationRequestRecord request,
        string familyId,
        string outputSha256)
    {
        if (!string.Equals(
                request.RequestKind,
                ReportGenerationRequestKinds.Regenerate,
                StringComparison.Ordinal)
            || request.PreviousGenerationId is null)
        {
            return null;
        }

        var previous = _store.GetGenerationJob(
            job.OrganizationId,
            request.PreviousGenerationId);
        if (previous is null
            || !string.Equals(previous.State, ReportingGenerationJobStates.Completed, StringComparison.Ordinal)
            || !string.Equals(previous.OutputArtifactId, familyId, StringComparison.Ordinal)
            || previous.OutputArtifactVersion is null
            || !string.Equals(previous.OutputSha256, outputSha256, StringComparison.Ordinal))
        {
            return null;
        }

        if (job.ProjectId is not null)
        {
            var artifact = _runs.GetProjectArtifact(
                job.ProjectId,
                familyId,
                previous.OutputArtifactVersion.Value);
            return artifact is null
                ? null
                : (artifact.ArtifactId, artifact.Version);
        }

        var document = _runs.GetOrganizationDocument(
            job.OrganizationId,
            familyId,
            previous.OutputArtifactVersion.Value);
        return document is null
            ? null
            : (document.ArtifactId, document.Version);
    }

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
        if (!Renderers.TryGetValue(format, out var renderer))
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

    private void RecordExpiredRecoveryAudit(ReportGenerationJobRecord recovered)
    {
        var request = _store.GetGenerationRequest(recovered.OrganizationId, recovered.GenerationId);
        if (string.Equals(recovered.State, ReportingGenerationJobStates.Cancelled, StringComparison.Ordinal))
        {
            var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
            {
                ["generationId"] = recovered.GenerationId,
                ["reportKey"] = recovered.ReportKey,
                ["reportVersion"] = recovered.DefinitionVersion,
                ["scopeKind"] = ScopeKind(recovered),
                ["outcome"] = "cancelled",
                ["format"] = recovered.Format,
                ["templateKey"] = recovered.TemplateKey,
                ["templateVersion"] = recovered.TemplateVersion,
                ["reasonCode"] = "lease_expired",
            };
            if (recovered.ProjectId is not null)
            {
                metadata["projectId"] = recovered.ProjectId;
            }

            RecordWorkerAudit(
                recovered,
                request,
                ReportingAuditEvents.GenerationCancelled,
                "cancel",
                "cancelled",
                metadata,
                _utcNow());
            return;
        }

        var failedMetadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["generationId"] = recovered.GenerationId,
            ["reportKey"] = recovered.ReportKey,
            ["reportVersion"] = recovered.DefinitionVersion,
            ["templateKey"] = recovered.TemplateKey,
            ["templateVersion"] = recovered.TemplateVersion,
            ["format"] = recovered.Format,
            ["scopeKind"] = ScopeKind(recovered),
            ["errorCode"] = recovered.ErrorCode ?? "report.lease_expired",
        };
        if (recovered.ProjectId is not null)
        {
            failedMetadata["projectId"] = recovered.ProjectId;
        }

        if (recovered.RendererId is not null && recovered.RendererVersion is not null)
        {
            failedMetadata["rendererId"] = recovered.RendererId;
            failedMetadata["rendererVersion"] = recovered.RendererVersion;
        }

        RecordWorkerAudit(
            recovered,
            request,
            ReportingAuditEvents.GenerationFailed,
            "fail",
            "failure",
            failedMetadata,
            _utcNow());
    }

    private bool TryAuditReconciledArtifact(
        ReportGenerationJobRecord job,
        ReportGenerationArtifactRecord artifact)
    {
        var request = _store.GetGenerationRequest(job.OrganizationId, job.GenerationId);
        var snapshot = _store.GetSnapshotContent(job.OrganizationId, job.GenerationId, _utcNow());
        if (request is null || snapshot is null)
        {
            return false;
        }

        try
        {
            var payload = ReportInputSnapshots.Deserialize(snapshot.Content);
            RecordWorkerAudit(
                job,
                request,
                ReportingAuditEvents.Generated,
                "render",
                "success",
                GeneratedMetadata(
                    job,
                    snapshot,
                    artifact.ContentHash ?? job.OutputSha256 ?? string.Empty,
                    artifact.ByteLength,
                    payload.Datasets.Sum(item => item.Dataset.Rows.Count),
                    payload.Datasets.Any(item => item.Dataset.Truncated),
                    artifact.ArtifactId,
                    artifact.Version,
                    []),
                _utcNow());
            return true;
        }
        catch (Exception)
        {
            return false;
        }
    }

    private void RecordWorkerAudit(
        ReportGenerationJobRecord job,
        ReportGenerationRequestRecord? request,
        string eventType,
        string action,
        string outcome,
        IReadOnlyDictionary<string, object?> metadata,
        DateTimeOffset now)
    {
        if (_audit is null)
        {
            throw new InvalidOperationException("Audit is not available for reporting worker events.");
        }

        try
        {
            var normalized = ReportingAuditContract.Validate(new ReportingAuditEvent(
                eventType,
                job.OrganizationId,
                action,
                "report_generation",
                job.GenerationId,
                metadata));
            var actor = request is null
                ? new AuditActorRef("system", AuditService.HostProducer, "host")
                : new AuditActorRef(
                    string.Equals(request.InitiatorType, RbacPrincipal.UserType, StringComparison.Ordinal)
                        ? "human"
                        : "service",
                    request.InitiatorId,
                    request.InitiatorName);
            _audit.Record(new AuditEventSubmission(
                AuditContract.SchemaVersion,
                "aud_" + Guid.NewGuid().ToString("N"),
                eventType,
                ReportingAuditEvents.Category,
                now.ToUniversalTime(),
                outcome,
                "info",
                actor,
                null,
                new AuditTargetRef("report_generation", job.GenerationId),
                action,
                null,
                normalized,
                new AuditSourceRef(AuditService.HostProducer, Host: WorkerSource)));
        }
        catch (ReportingAuditValidationException)
        {
            // Safe metadata validation failed; never write malformed audit events.
        }
    }

    private static Dictionary<string, object?> GeneratedMetadata(
        ReportGenerationJobRecord job,
        ReportSnapshotContentRecord snapshot,
        string outputHash,
        long byteCount,
        int rowCount,
        bool truncated,
        string artifactId,
        int artifactVersion,
        IReadOnlyList<string> warningCodes)
    {
        var metadata = new Dictionary<string, object?>(StringComparer.Ordinal)
        {
            ["generationId"] = job.GenerationId,
            ["reportKey"] = job.ReportKey,
            ["reportVersion"] = job.DefinitionVersion,
            ["templateKey"] = job.TemplateKey,
            ["templateVersion"] = job.TemplateVersion,
            ["format"] = job.Format,
            ["rendererId"] = job.RendererId ?? "unknown",
            ["rendererVersion"] = job.RendererVersion ?? "0",
            ["scopeKind"] = ScopeKind(job),
            ["snapshotHash"] = snapshot.Metadata.Sha256,
            ["outputHash"] = outputHash,
            ["rowCount"] = rowCount,
            ["byteCount"] = byteCount,
            ["truncated"] = truncated,
            ["artifactId"] = artifactId,
            ["artifactVersion"] = artifactVersion,
            ["warningCodes"] = warningCodes,
        };
        if (job.ProjectId is not null)
        {
            metadata["projectId"] = job.ProjectId;
        }

        var sourceRefs = new SortedSet<string>(StringComparer.Ordinal);
        foreach (var item in ReportInputSnapshots.Deserialize(snapshot.Content).Datasets)
        {
            foreach (var source in item.Dataset.SourceReferences)
            {
                var token = $"{source.SourceType}:{source.SourceId}";
                if (IsSafeAuditToken(token))
                {
                    sourceRefs.Add(token);
                }

                if (sourceRefs.Count >= 64)
                {
                    break;
                }
            }

            if (sourceRefs.Count >= 64)
            {
                break;
            }
        }

        if (sourceRefs.Count > 0)
        {
            metadata["sourceRefs"] = sourceRefs.ToArray();
        }

        return metadata;
    }

    private static bool IsSafeAuditToken(string value) =>
        value.Length <= 200
        && AuditTokenPattern.IsMatch(value)
        && !UnsafeAuditFragments.Any(fragment =>
            value.Contains(fragment, StringComparison.OrdinalIgnoreCase));

    private static ReportingValidationException Validation(string code) =>
        new(ReportingErrorContract.ProblemFor(code).Message, code);

    private static ReportingNotFoundException NotFound(string code) =>
        new(ReportingErrorContract.ProblemFor(code).Message, code);

    private static ReportingValidationException Forbidden() =>
        new(
            ReportingErrorContract.ProblemFor(ReportingErrorCodes.GenerationForbidden).Message,
            ReportingErrorCodes.GenerationForbidden);
}
