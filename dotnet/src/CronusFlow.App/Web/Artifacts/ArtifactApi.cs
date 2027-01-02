using System.Text.Json;
using System.Text.Json.Nodes;
using CronusFlow.App.Web.Uploads;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Artifacts;
using CronusFlow.Core.Projects;

namespace CronusFlow.App.Web.Artifacts;

/// <summary>The bytes of one artifact, with its stored media type.</summary>
public sealed record ArtifactContent(byte[] Bytes, string MediaType, string FileName);

/// <summary>Raised when a stored artifact file exists but its bytes cannot be read.</summary>
public sealed class ArtifactContentUnreadableException : Exception
{
    public ArtifactContentUnreadableException(string message, Exception innerException)
        : base(message, innerException)
    {
    }
}

/// <summary>
/// Lists project artifacts and serves their metadata, content and diff. Every
/// response names artifacts by id and version; no path leaves this class.
/// </summary>
public sealed class ArtifactApi
{
    /// <summary>The artifact type of an uploaded project file.</summary>
    public const string UploadType = "upload";

    private readonly WorkflowRunStore _store;
    private readonly IProjectStore _projects;
    private readonly ProjectUploadStore? _uploads;

    public ArtifactApi(
        WorkflowRunStore store,
        IProjectStore projects,
        ProjectUploadStore? uploads = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);

        _store = store;
        _projects = projects;
        _uploads = uploads;
    }

    /// <summary>
    /// One page of artifact families for a project, oldest family first. The
    /// offset and limit select version rows, so callers append pages to see
    /// every version.
    /// </summary>
    public ArtifactListDto? List(
        string projectId,
        int limit = 200,
        int offset = 0)
    {
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        var pageLimit = Math.Clamp(limit, 1, 500);
        var pageOffset = Math.Max(offset, 0);
        var artifacts = _store.CountProjectArtifacts(projectId);
        var families = _store.ListProjectArtifacts(projectId, pageLimit, pageOffset)
            .GroupBy(artifact => artifact.ArtifactId, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var versions = group.OrderBy(artifact => artifact.Version).ToArray();
                return new ArtifactFamilyDto(
                    group.Key,
                    versions[0].ArtifactType,
                    versions.Select(Summary).ToArray());
            })
            .ToArray();

        // An upload has no run and no step, so it is not a project artifact row.
        // It joins the first page as a family with one version.
        var uploads = _uploads?.List(projectId) ?? [];
        var total = artifacts + uploads.Count;
        var page = pageOffset == 0
            ? families.Concat(uploads.Select(UploadFamily)).ToArray()
            : families;

        return new ArtifactListDto(
            page,
            pageOffset,
            pageLimit,
            total,
            pageOffset + families.Sum(family => family.Versions.Count) < artifacts);
    }

    /// <summary>One version with its lineage, or null when it is not in the project.</summary>
    public ArtifactVersionDetailDto? Get(string projectId, string artifactId, int version)
    {
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        var artifact = _store.GetProjectArtifact(projectId, artifactId, version);
        if (artifact is not null)
        {
            return Detail(artifact);
        }

        return version == 1 && _uploads?.Get(projectId, artifactId) is { } upload
            ? UploadDetail(projectId, upload)
            : null;
    }

    /// <summary>
    /// The stored bytes of one version, or null when the file is absent. Throws
    /// <see cref="ArtifactContentUnreadableException"/> when the file exists but
    /// cannot be read.
    /// </summary>
    public ArtifactContent? Content(string projectId, string artifactId, int version)
    {
        var artifact = _store.GetProjectArtifact(projectId, artifactId, version);
        if (artifact is null)
        {
            return version == 1 && _uploads?.Get(projectId, artifactId) is { } upload
                ? UploadContent(upload)
                : null;
        }

        if (HostedArtifactReference.TryParse(artifact.RelativePath, out _))
        {
            var organizationId = _projects.Get(projectId)?.OrganizationId;
            if (string.IsNullOrWhiteSpace(organizationId))
            {
                return null;
            }

            try
            {
                var hostedBytes = _store.ReadHostedArtifactContent(
                    organizationId,
                    artifact.RelativePath);
                return hostedBytes is null
                    ? null
                    : new ArtifactContent(
                        hostedBytes,
                        artifact.MediaType,
                        FileName(artifact) ?? StoredFileName(artifact.RelativePath));
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or InvalidOperationException)
            {
                throw new ArtifactContentUnreadableException(
                    $"The stored content of artifact '{artifactId}@{version}' could not be read.",
                    exception);
            }
        }

        var data = Path.GetDirectoryName(_store.DatabasePath)!;
        var path = Path.GetFullPath(
            Path.Combine(
                data,
                artifact.RelativePath
                    .Replace('\\', '/')
                    .Replace('/', Path.DirectorySeparatorChar)));
        if (!ProjectStorage.IsUnderData(data, path))
        {
            return null;
        }

        try
        {
            return new ArtifactContent(
                File.ReadAllBytes(path),
                artifact.MediaType,
                FileName(artifact) ?? StoredFileName(artifact.RelativePath));
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new ArtifactContentUnreadableException(
                $"The stored content of artifact '{artifactId}@{version}' could not be read.",
                exception);
        }
    }

    /// <summary>
    /// A structured comparison with the parent version. Returns null when the
    /// version or either stored content file is absent, throws when it has no
    /// parent, and propagates <see cref="ArtifactContentUnreadableException"/>.
    /// </summary>
    public ArtifactDiffDto? Diff(string projectId, string artifactId, int version)
    {
        var artifact = _store.GetProjectArtifact(projectId, artifactId, version);
        if (artifact is null)
        {
            return null;
        }

        var parentEdge = _store.ArtifactParents(projectId, artifactId, version).FirstOrDefault();
        if (parentEdge is null)
        {
            throw new InvalidOperationException(
                $"Artifact '{artifactId}@{version}' has no parent to compare with.");
        }

        var parent = _store.GetProjectArtifact(
            projectId,
            parentEdge.ParentArtifactId,
            parentEdge.ParentVersion)
            ?? throw new InvalidOperationException(
                $"Parent artifact '{parentEdge.ParentArtifactId}@{parentEdge.ParentVersion}'"
                + " was not found.");

        var beforeContent = Content(parent.ProjectId, parent.ArtifactId, parent.Version);
        var afterContent = Content(artifact.ProjectId, artifact.ArtifactId, artifact.Version);
        if (beforeContent is null || afterContent is null)
        {
            return null;
        }

        if (!IsJsonContent(beforeContent.MediaType)
            || !IsJsonContent(afterContent.MediaType))
        {
            throw new InvalidOperationException(
                "Only JSON artifact versions can be compared as structured content.");
        }

        JsonNode beforeNode;
        JsonNode afterNode;
        try
        {
            beforeNode = JsonNode.Parse(beforeContent.Bytes) ?? new JsonObject();
            afterNode = JsonNode.Parse(afterContent.Bytes) ?? new JsonObject();
        }
        catch (JsonException)
        {
            throw new InvalidOperationException(
                "Only readable JSON artifact versions can be compared as structured content.");
        }

        return new ArtifactDiffDto(
            artifactId,
            version,
            new ArtifactLinkDto(parent.ArtifactId, parent.Version, parentEdge.Role),
            Compare(beforeNode, afterNode));
    }

    private static bool IsJsonContent(string mediaType)
    {
        var normalized = mediaType.Split(';')[0].Trim();
        return normalized.Equals("application/json", StringComparison.OrdinalIgnoreCase)
            || normalized.EndsWith("+json", StringComparison.OrdinalIgnoreCase);
    }

    private static bool IsBinaryContent(string mediaType)
    {
        var normalized = mediaType.Split(';')[0].Trim();
        return !IsJsonContent(mediaType)
            && !normalized.StartsWith("text/", StringComparison.OrdinalIgnoreCase);
    }

    private static string? FileName(ProjectArtifactRecord artifact)
    {
        if (!IsBinaryContent(artifact.MediaType))
        {
            return null;
        }

        var fileName = string.IsNullOrWhiteSpace(artifact.FileName)
            ? StoredFileName(artifact.RelativePath)
            : artifact.FileName;
        return string.IsNullOrWhiteSpace(fileName) ? null : fileName;
    }

    private static string StoredFileName(string relativePath) =>
        Path.GetFileName(relativePath.Replace('\\', '/'));

    private static ArtifactFamilyDto UploadFamily(ProjectUploadRecord upload) => new(
        upload.ArtifactId,
        UploadType,
        [UploadVersion(upload)]);

    private static ArtifactVersionSummaryDto UploadVersion(ProjectUploadRecord upload) => new(
        upload.ArtifactId,
        1,
        UploadType,
        "draft",
        upload.ArtifactId,
        string.Empty,
        string.Empty,
        0,
        upload.MediaType,
        upload.ByteLength,
        upload.CreatedAt,
        upload.FileName);

    private static ArtifactVersionDetailDto UploadDetail(
        string projectId,
        ProjectUploadRecord upload) => new(
        upload.ArtifactId,
        1,
        UploadType,
        "draft",
        upload.ArtifactId,
        string.Empty,
        string.Empty,
        0,
        upload.MediaType,
        upload.ByteLength,
        upload.CreatedAt,
        null,
        [],
        [],
        $"/api/projects/{Uri.EscapeDataString(projectId)}"
        + $"/uploads/{Uri.EscapeDataString(upload.ArtifactId)}",
        null,
        upload.FileName);

    private ArtifactContent? UploadContent(ProjectUploadRecord upload)
    {
        var path = ProjectUploadStore.ResolvePath(_store.DatabasePath, upload);
        if (path is null)
        {
            return null;
        }

        try
        {
            return new ArtifactContent(
                File.ReadAllBytes(path),
                upload.MediaType,
                upload.FileName);
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new ArtifactContentUnreadableException(
                $"The stored content of upload '{upload.ArtifactId}' could not be read.",
                exception);
        }
    }

    private static ArtifactVersionSummaryDto Summary(ProjectArtifactRecord artifact) => new(
        artifact.ArtifactId,
        artifact.Version,
        artifact.ArtifactType,
        artifact.Status,
        artifact.ContentHash,
        artifact.RunId ?? string.Empty,
        artifact.StepId ?? string.Empty,
        artifact.Attempt ?? 0,
        artifact.MediaType,
        artifact.ByteLength,
        artifact.CreatedAt,
        artifact.ProducerKind == ArtifactProducerKinds.ReportGeneration
            ? FileName(artifact)
            : null);

    private ArtifactVersionDetailDto Detail(ProjectArtifactRecord artifact)
    {
        var parents = _store.ArtifactParents(
                artifact.ProjectId,
                artifact.ArtifactId,
                artifact.Version)
            .Select(edge => new ArtifactLinkDto(
                edge.ParentArtifactId,
                edge.ParentVersion,
                edge.Role))
            .ToArray();
        var basePath =
            $"/api/artifacts/{Uri.EscapeDataString(artifact.ArtifactId)}"
            + $"/versions/{artifact.Version}"
            + $"?projectId={Uri.EscapeDataString(artifact.ProjectId)}";
        var decision = _store.GetArtifactDecision(
            artifact.ProjectId,
            artifact.ArtifactId,
            artifact.Version);

        return new ArtifactVersionDetailDto(
            artifact.ArtifactId,
            artifact.Version,
            artifact.ArtifactType,
            artifact.Status,
            artifact.ContentHash,
            artifact.RunId ?? string.Empty,
            artifact.StepId ?? string.Empty,
            artifact.Attempt ?? 0,
            artifact.MediaType,
            artifact.ByteLength,
            artifact.CreatedAt,
            decision is null
                ? null
                : new ArtifactDecisionDto(
                    decision.ArtifactId,
                    decision.Version,
                    decision.Decision,
                    decision.Comment,
                    decision.Actor,
                    decision.DecidedAt),
            parents,
            _store.ArtifactChildren(artifact.ProjectId, artifact.ArtifactId, artifact.Version)
                .Select(edge => new ArtifactLinkDto(
                    edge.ChildArtifactId,
                    edge.ChildVersion,
                    edge.Role))
                .ToArray(),
            basePath.Replace("?", "/content?", StringComparison.Ordinal),
            parents.Length > 0
                ? basePath.Replace("?", "/diff?", StringComparison.Ordinal)
                : null,
            FileName(artifact));
    }

    private static IReadOnlyList<ArtifactChangeDto> Compare(JsonNode before, JsonNode after)
    {
        var left = new Dictionary<string, string?>(StringComparer.Ordinal);
        var right = new Dictionary<string, string?>(StringComparer.Ordinal);
        Flatten(before, "$", left);
        Flatten(after, "$", right);

        var changes = new List<ArtifactChangeDto>();
        foreach (var path in left.Keys.Union(right.Keys).OrderBy(value => value, StringComparer.Ordinal))
        {
            left.TryGetValue(path, out var oldValue);
            right.TryGetValue(path, out var newValue);
            if (!string.Equals(oldValue, newValue, StringComparison.Ordinal))
            {
                changes.Add(new ArtifactChangeDto(path, oldValue, newValue));
            }
        }

        return changes;
    }

    private static void Flatten(
        JsonNode? node,
        string path,
        Dictionary<string, string?> values)
    {
        switch (node)
        {
            case JsonObject item:
                foreach (var pair in item.OrderBy(pair => pair.Key, StringComparer.Ordinal))
                {
                    Flatten(pair.Value, $"{path}.{pair.Key}", values);
                }

                break;
            case JsonArray item:
                for (var index = 0; index < item.Count; index++)
                {
                    Flatten(item[index], $"{path}[{index}]", values);
                }

                break;
            default:
                values[path] = node?.ToJsonString();
                break;
        }
    }
}
