using System.Globalization;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;

namespace StoryForge.App;

/// <summary>
/// Reads a project's persisted artifact graph. Family inventory, version listing,
/// version lookup, direct inputs and lineage traces use the stored nodes and edges
/// only; no draft record is scanned and the project is opened read-only once.
/// </summary>
public sealed class ArtifactGraphCommand
{
    private readonly SqliteProjectStore _store;

    public ArtifactGraphCommand(SqliteProjectStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>
    /// Lists every family when no artifact is selected, or queries one artifact.
    /// <paramref name="inputs"/> prints the selected version's direct input edges.
    /// </summary>
    public async Task<int> ExecuteAsync(
        string projectId,
        string? artifactId,
        int? version,
        bool trace,
        TextWriter output,
        bool inputs = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        if (trace && inputs)
        {
            throw new ArgumentException(
                "Lineage trace and direct inputs cannot be requested together.",
                nameof(inputs));
        }

        if (artifactId is null && (version is not null || trace || inputs))
        {
            throw new ArgumentException(
                "Version, trace and inputs require an artifact id.",
                nameof(artifactId));
        }

        var stored = await _store
            .LoadArtifactGraphAsync(projectId, cancellationToken)
            .ConfigureAwait(false);
        var graph = stored.Graph;

        if (artifactId is null)
        {
            await WriteInventoryAsync(stored.Details.Project.Id, graph, output).ConfigureAwait(false);
            return 0;
        }

        var requested = version is null
            ? (ArtifactRef?)null
            : new ArtifactRef(artifactId, version.Value);
        var familyId = requested?.ArtifactId
            ?? new ArtifactRef(artifactId, version: 1).ArtifactId;
        var versions = graph.Versions(familyId);

        if (versions.Count == 0)
        {
            throw new InvalidDataException(
                $"Artifact '{familyId}' is not recorded in project '{stored.Details.Project.Id}'.");
        }

        var selected = requested is null
            ? null
            : versions.FirstOrDefault(node => node.Ref == requested.Value);
        if (requested is not null && selected is null)
        {
            throw new InvalidDataException(
                $"Artifact '{requested.Value}' is not recorded in project '{stored.Details.Project.Id}'.");
        }

        var traceTarget = trace
            ? requested ?? versions[^1].Ref
            : (ArtifactRef?)null;

        await output.WriteLineAsync($"project: {stored.Details.Project.Id}").ConfigureAwait(false);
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
                await WriteEdgeAsync(edge, output).ConfigureAwait(false);
            }

            return 0;
        }

        var detail = selected ?? (inputs ? versions[^1] : null);
        if (detail is not null)
        {
            await WriteNodeAsync(detail, output).ConfigureAwait(false);
            if (inputs)
            {
                await WriteInputsAsync(graph, detail.Ref, output).ConfigureAwait(false);
            }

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

    private static async Task WriteInventoryAsync(
        string projectId,
        ArtifactGraph graph,
        TextWriter output)
    {
        var families = graph.Families();
        await output.WriteLineAsync($"project: {projectId}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"families: {families.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);

        foreach (var family in families)
        {
            await output.WriteLineAsync(
                    $"family: {family.ArtifactId}\thead={family.Head}"
                    + $"\tversions={family.VersionCount.ToString(CultureInfo.InvariantCulture)}"
                    + $"\ttype={family.ArtifactType}\tepisode={family.EpisodeId ?? "-"}")
                .ConfigureAwait(false);
        }
    }

    private static async Task WriteInputsAsync(
        ArtifactGraph graph,
        ArtifactRef artifact,
        TextWriter output)
    {
        var edges = graph.Inputs(artifact);
        await output.WriteLineAsync(
                $"inputs: {edges.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);

        foreach (var edge in edges)
        {
            await WriteEdgeAsync(edge, output).ConfigureAwait(false);
        }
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

    private static Task WriteEdgeAsync(ArtifactEdge edge, TextWriter output) =>
        output.WriteLineAsync(
            $"edge: child={edge.Child}\tparent={edge.Parent}\trole={edge.Role}");
}
