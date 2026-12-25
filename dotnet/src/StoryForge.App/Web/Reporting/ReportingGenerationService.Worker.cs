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

internal sealed partial class ReportingGenerationService
{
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
            if (!_renderers.TryGetValue(job.Format, out var renderer))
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
            var result = RenderWithCancellation(
                renderer,
                model,
                binding,
                job,
                leaseOwner,
                request,
                cancellationToken);
            if (result is null)
            {
                return;
            }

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

            var auditJob = job with
            {
                RendererId = renderer.RendererId,
                RendererVersion = renderer.RendererVersion,
                OutputArtifactId = artifactId,
                OutputArtifactVersion = artifactVersion,
                OutputSha256 = output.Sha256,
            };
            var auditRequest = new ReportGenerationAuditRequest(
                ReportingAuditEvents.Generated,
                "render",
                ReportingAuditContract.SuccessOutcome,
                GeneratedMetadata(
                    auditJob,
                    snapshot,
                    output.Sha256,
                    output.Bytes.Length,
                    payload.Datasets.Sum(item => item.Dataset.Rows.Count),
                    payload.Datasets.Any(item => item.Dataset.Truncated),
                    artifactId,
                    artifactVersion,
                    WarningCodes(result.Warnings)));
            try
            {
                _ = _store.CompleteGenerationJob(
                        organizationId,
                        job.GenerationId,
                        leaseOwner,
                        now,
                        renderer.RendererId,
                        renderer.RendererVersion,
                        artifactId,
                        artifactVersion,
                        output.Sha256,
                        auditRequest)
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

            if (job.ProjectId is not null)
            {
                RecordSourceArtifactEdges(job, payload, artifactId, artifactVersion);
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

    private void RecordSourceArtifactEdges(
        ReportGenerationJobRecord job,
        ReportInputSnapshot payload,
        string artifactId,
        int artifactVersion)
    {
        if (job.ProjectId is null)
        {
            return;
        }

        foreach (var dataset in payload.Datasets)
        {
            foreach (var reference in dataset.Dataset.SourceReferences)
            {
                if (!string.Equals(reference.SourceType, "artifact", StringComparison.Ordinal)
                    || !int.TryParse(
                        reference.SourceVersion,
                        NumberStyles.None,
                        CultureInfo.InvariantCulture,
                        out var sourceVersion)
                    || string.Equals(reference.SourceId, artifactId, StringComparison.Ordinal))
                {
                    continue;
                }

                try
                {
                    _runs.AddProjectArtifactEdge(
                        job.ProjectId,
                        new ArtifactRef(artifactId, artifactVersion),
                        new ArtifactRef(reference.SourceId, sourceVersion),
                        ArtifactEdgeRole.Primary);
                }
                catch (Exception exception) when (
                    exception is ArgumentException or InvalidOperationException)
                {
                    // The completed generation and its source refs remain valid when a
                    // snapshot source was removed or is not eligible for an artifact edge.
                    _logger?.LogWarning(
                        "Reporting artifact lineage edge was skipped for generation {GenerationId} "
                        + "({ArtifactId}@{ArtifactVersion} -> {SourceId}@{SourceVersion}): {Reason}",
                        job.GenerationId,
                        artifactId,
                        artifactVersion,
                        reference.SourceId,
                        sourceVersion,
                        exception.Message);
                }
            }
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
            ReportingAuditContract.SuccessOutcome,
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
                ReportingAuditContract.SuccessOutcome,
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
                ReportingAuditContract.FailureOutcome,
                metadata,
                now);
        }
    }

    private RenderResult? RenderWithCancellation(
        IReportRenderer renderer,
        ReportDocumentModel model,
        ReportTemplateBinding binding,
        ReportGenerationJobRecord job,
        string leaseOwner,
        ReportGenerationRequestRecord request,
        CancellationToken cancellationToken)
    {
        if (renderer is not ICancellableReportRenderer cancellable)
        {
            return renderer.Render(model, binding);
        }

        using var linked = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        using var pollStop = new CancellationTokenSource();
        var poll = Task.Run(async () =>
        {
            try
            {
                while (true)
                {
                    await Task.Delay(200, pollStop.Token).ConfigureAwait(false);
                    if (IsCancellationRequested(job))
                    {
                        linked.Cancel();
                        return;
                    }
                }
            }
            catch (OperationCanceledException)
            {
            }
        });
        try
        {
            return cancellable.Render(model, binding, linked.Token);
        }
        catch (OperationCanceledException) when (
            !cancellationToken.IsCancellationRequested && IsCancellationRequested(job))
        {
            AcknowledgeCancelled(job, leaseOwner, request, "cancelled_during_render");
            return null;
        }
        finally
        {
            pollStop.Cancel();
            try
            {
                poll.GetAwaiter().GetResult();
            }
            catch (OperationCanceledException)
            {
            }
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

}
