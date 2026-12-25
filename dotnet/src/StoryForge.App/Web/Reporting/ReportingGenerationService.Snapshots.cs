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

}
