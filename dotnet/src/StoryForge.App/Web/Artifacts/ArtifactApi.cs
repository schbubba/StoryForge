using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Artifacts;

/// <summary>The bytes of one artifact, with its stored media type.</summary>
public sealed record ArtifactContent(byte[] Bytes, string MediaType, string FileName);

/// <summary>
/// Lists project artifacts and serves their metadata, content and diff. Every
/// response names artifacts by id and version; no path leaves this class.
/// </summary>
public sealed class ArtifactApi
{
    private readonly WorkflowRunStore _store;
    private readonly IProjectStore _projects;

    public ArtifactApi(WorkflowRunStore store, IProjectStore projects)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);

        _store = store;
        _projects = projects;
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
        var total = _store.CountProjectArtifacts(projectId);
        var families = _store.ListProjectArtifacts(projectId, pageLimit, pageOffset)
            .GroupBy(artifact => artifact.ArtifactId, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var versions = group.OrderBy(artifact => artifact.Version).ToArray();
                return new ArtifactFamilyDto(
                    group.Key,
                    versions[0].ArtifactType,
                    versions[0].EpisodeId,
                    versions.Select(Summary).ToArray());
            })
            .ToArray();

        return new ArtifactListDto(
            families,
            pageOffset,
            pageLimit,
            total,
            pageOffset + families.Sum(family => family.Versions.Count) < total);
    }

    /// <summary>One version with its lineage, or null when it is not in the project.</summary>
    public ArtifactVersionDetailDto? Get(string projectId, string artifactId, int version)
    {
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        var artifact = _store.GetProjectArtifact(projectId, artifactId, version);
        return artifact is null ? null : Detail(artifact);
    }

    /// <summary>The stored bytes of one version, or null when absent.</summary>
    public ArtifactContent? Content(string projectId, string artifactId, int version)
    {
        var artifact = _store.GetProjectArtifact(projectId, artifactId, version);
        if (artifact is null)
        {
            return null;
        }

        var data = Path.GetDirectoryName(_store.DatabasePath)!;
        var path = Path.GetFullPath(
            Path.Combine(
                data,
                artifact.RelativePath
                    .Replace('\\', '/')
                    .Replace('/', Path.DirectorySeparatorChar)));
        if (!ProjectStorage.IsUnderData(data, path) || !File.Exists(path))
        {
            return null;
        }

        return new ArtifactContent(
            File.ReadAllBytes(path),
            artifact.MediaType,
            Path.GetFileName(path));
    }

    /// <summary>
    /// A structured comparison with the parent version. Returns null when the
    /// version or its content is absent, and throws when it has no parent.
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

        var before = ReadJson(parent);
        var after = ReadJson(artifact);
        return new ArtifactDiffDto(
            artifactId,
            version,
            new ArtifactLinkDto(parent.ArtifactId, parent.Version, parentEdge.Role),
            Compare(before, after));
    }

    private static ArtifactVersionSummaryDto Summary(ProjectArtifactRecord artifact) => new(
        artifact.ArtifactId,
        artifact.Version,
        artifact.ArtifactType,
        artifact.Status,
        artifact.EpisodeId,
        artifact.ContentHash,
        artifact.RunId,
        artifact.StepId,
        artifact.Attempt,
        artifact.MediaType,
        artifact.ByteLength,
        artifact.CreatedAt);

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
            artifact.EpisodeId,
            artifact.ContentHash,
            artifact.RunId,
            artifact.StepId,
            artifact.Attempt,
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
                : null);
    }

    private JsonNode? ReadJson(ProjectArtifactRecord artifact) =>
        Content(artifact.ProjectId, artifact.ArtifactId, artifact.Version) is { } content
            ? JsonNode.Parse(content.Bytes)
            : null;

    private static IReadOnlyList<ArtifactChangeDto> Compare(JsonNode? before, JsonNode? after)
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
