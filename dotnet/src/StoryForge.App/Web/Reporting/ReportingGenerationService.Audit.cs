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
            SubmitWorkerAudit(
                job.OrganizationId,
                job.GenerationId,
                request,
                eventId: null,
                eventType,
                action,
                outcome,
                normalized,
                now);
        }
        catch (ReportingAuditValidationException)
        {
            // Safe metadata validation failed; never write malformed audit events.
        }
    }

    private void SubmitWorkerAudit(
        string organizationId,
        string generationId,
        ReportGenerationRequestRecord? request,
        string? eventId,
        string eventType,
        string action,
        string outcome,
        JsonElement metadata,
        DateTimeOffset occurredAt)
    {
        if (_audit is null)
        {
            throw new InvalidOperationException("Audit is not available for reporting worker events.");
        }

        _audit.Record(new AuditEventSubmission(
            AuditContract.SchemaVersion,
            eventId ?? "aud_" + Guid.NewGuid().ToString("N"),
            eventType,
            ReportingAuditEvents.Category,
            occurredAt.ToUniversalTime(),
            outcome,
            "info",
            WorkerActor(request),
            null,
            new AuditTargetRef("report_generation", generationId),
            action,
            null,
            metadata,
            new AuditSourceRef(AuditService.HostProducer, Host: WorkerSource)));
    }

    private static AuditActorRef WorkerActor(ReportGenerationRequestRecord? request) =>
        request is null
            ? new AuditActorRef("system", AuditService.HostProducer, "host")
            : new AuditActorRef(
                string.Equals(request.InitiatorType, RbacPrincipal.UserType, StringComparison.Ordinal)
                    ? "human"
                    : "service",
                request.InitiatorId,
                request.InitiatorName);

    private void DrainGenerationAuditOutbox()
    {
        if (_audit is null)
        {
            return;
        }

        foreach (var entry in _store.ListPendingGenerationAudits(100))
        {
            var request = _store.GetGenerationRequest(entry.OrganizationId, entry.GenerationId);
            try
            {
                var metadata = JsonSerializer.Deserialize<JsonElement>(entry.MetadataJson);
                SubmitWorkerAudit(
                    entry.OrganizationId,
                    entry.GenerationId,
                    request,
                    entry.EventId,
                    entry.EventType,
                    entry.Action,
                    entry.Outcome,
                    metadata,
                    entry.OccurredAt);
            }
            catch (AuditUnavailableException)
            {
                break;
            }
            catch (AuditRequestException)
            {
                // The stored event cannot be accepted, for example a conflicting
                // event id or an invalid envelope value. Drop it so one poison row
                // cannot block later delivery or job processing.
                _store.DeleteGenerationAudit(entry.OrganizationId, entry.EventId);
                continue;
            }
            catch (JsonException)
            {
                _store.DeleteGenerationAudit(entry.OrganizationId, entry.EventId);
                continue;
            }

            _store.DeleteGenerationAudit(entry.OrganizationId, entry.EventId);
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

}
