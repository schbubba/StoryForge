using System.Globalization;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;

namespace StoryForge.App;

/// <summary>
/// Reads a project's persisted artifact graph. Version listing, version lookup
/// and lineage traces use the stored nodes and edges only; no draft record is
/// scanned and the project is opened read-only.
/// </summary>
public sealed class ArtifactGraphCommand
{
    private readonly SqliteProjectStore _store;

    public ArtifactGraphCommand(SqliteProjectStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>Lists a family's versions, prints one version, or traces its lineage.</summary>
    public async Task<int> ExecuteAsync(
        string projectId,
        string artifactId,
        int? version,
        bool trace,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);

        var requested = version is null
            ? (ArtifactRef?)null
            : new ArtifactRef(artifactId, version.Value);
        var familyId = requested?.ArtifactId
            ?? new ArtifactRef(artifactId, version: 1).ArtifactId;

        var stored = await _store
            .OpenReadOnlyAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var graph = await new ArtifactGraphRepository(new ProjectDatabase(stored.Directory))
            .LoadAsync(cancellationToken)
            .ConfigureAwait(false);
        var versions = graph.Versions(familyId);

        if (versions.Count == 0)
        {
            throw new InvalidDataException(
                $"Artifact '{familyId}' is not recorded in project '{stored.Project.Id}'.");
        }

        var selected = requested is null
            ? null
            : versions.FirstOrDefault(node => node.Ref == requested.Value);
        if (requested is not null && selected is null)
        {
            throw new InvalidDataException(
                $"Artifact '{requested.Value}' is not recorded in project '{stored.Project.Id}'.");
        }

        var traceTarget = trace
            ? requested ?? versions[^1].Ref
            : (ArtifactRef?)null;

        await output.WriteLineAsync($"project: {stored.Project.Id}").ConfigureAwait(false);
        await output.WriteLineAsync($"artifact: {familyId}").ConfigureAwait(false);

        if (traceTarget is { } target)
        {
            var nodes = graph.Trace(target);
            await output.WriteLineAsync($"trace: {target}").ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"nodes: {nodes.Count.ToString(CultureInfo.InvariantCulture)}")
                .ConfigureAwait(false);

            foreach (var node in nodes)
            {
                await WriteNodeAsync(node, output).ConfigureAwait(false);
            }

            var edges = nodes
                .SelectMany(node => graph.Inputs(node.Ref))
                .ToArray();
            await output.WriteLineAsync(
                    $"edges: {edges.Length.ToString(CultureInfo.InvariantCulture)}")
                .ConfigureAwait(false);

            foreach (var edge in edges)
            {
                await output.WriteLineAsync(
                        $"edge: child={edge.Child}\tparent={edge.Parent}\trole={edge.Role}")
                    .ConfigureAwait(false);
            }

            return 0;
        }

        if (selected is not null)
        {
            await WriteNodeAsync(selected, output).ConfigureAwait(false);
            return 0;
        }

        await output.WriteLineAsync($"head: {versions[^1].Ref}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"versions: {versions.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);

        foreach (var node in versions)
        {
            await WriteNodeAsync(node, output).ConfigureAwait(false);
        }

        return 0;
    }

    private static async Task WriteNodeAsync(ArtifactNode node, TextWriter output)
    {
        await output.WriteLineAsync(
                $"node: {node.Ref}\ttype={node.ArtifactType}\tstatus={node.Status}"
                + $"\tepisode={node.EpisodeId ?? "-"}\trecord={node.RecordId ?? "-"}"
                + $"\thash={node.ContentHash ?? "-"}"
                + $"\tcreated={node.CreatedAt.ToString("O", CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
    }
}
