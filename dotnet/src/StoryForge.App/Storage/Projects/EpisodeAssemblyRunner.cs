using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Timeline;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>The durable result of one episode assembly.</summary>
public sealed record EpisodeAssemblyOutcome(
    StoredEpisodeTimeline Stored,
    EpisodeRenderReceipt Receipt,
    ArtifactRef? ExportRef);

/// <summary>
/// Stores the deterministic timeline, asks the Python renderer for the MP4, and
/// records the export in the artifact graph. No media processing happens here.
/// </summary>
public sealed class EpisodeAssemblyRunner
{
    private const int MaxAttempts = 3;

    private readonly IEpisodeRenderer _renderer;
    private readonly string _projectDirectory;
    private readonly TimeProvider _clock;

    public EpisodeAssemblyRunner(
        IEpisodeRenderer renderer,
        string projectDirectory,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(renderer);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(clock);

        _renderer = renderer;
        _projectDirectory = projectDirectory;
        _clock = clock;
    }

    /// <summary>Runs one assembly and records its export.</summary>
    public async Task<EpisodeAssemblyOutcome> RunAsync(
        EpisodeTimeline timeline,
        string scopeId,
        string projectId,
        string? episodeId,
        string outputPath,
        ArtifactRef? scenePlan,
        IArtifactGraphStore? artifacts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(timeline);
        ArgumentException.ThrowIfNullOrWhiteSpace(scopeId);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(outputPath);

        var store = new TimelineStore(_projectDirectory, scopeId);
        var stored = await store.SaveAsync(timeline, cancellationToken).ConfigureAwait(false);
        var receipt = await _renderer
            .RenderAsync(stored.Path, _projectDirectory, outputPath, cancellationToken)
            .ConfigureAwait(false);

        if (receipt.Frames != timeline.FrameCount)
        {
            throw new EpisodeRenderException(
                $"The renderer produced {receipt.Frames} frames but the timeline "
                + $"declares {timeline.FrameCount}.");
        }

        var durationTolerance = 1.0 / timeline.Fps;
        if (Math.Abs(receipt.DurationSeconds - timeline.DurationSeconds) > durationTolerance)
        {
            throw new EpisodeRenderException(
                $"The renderer reported {receipt.DurationSeconds:0.###} s but the timeline "
                + $"declares {timeline.DurationSeconds:0.###} s (tolerance "
                + $"{durationTolerance:0.###} s).");
        }

        ArtifactRef? reference = null;
        if (artifacts is not null)
        {
            reference = await RecordAsync(
                    artifacts,
                    projectId,
                    episodeId,
                    scopeId,
                    timeline,
                    scenePlan,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return new EpisodeAssemblyOutcome(stored, receipt, reference);
    }

    private async Task<ArtifactRef> RecordAsync(
        IArtifactGraphStore repository,
        string projectId,
        string? episodeId,
        string scopeId,
        EpisodeTimeline timeline,
        ArtifactRef? scenePlan,
        CancellationToken cancellationToken)
    {
        var family = DraftArtifactFamily.For(episodeId, ArtifactTypes.EpisodeExport);
        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await repository
                .LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var graph = snapshot.Graph;
            var hash = timeline.Hash();
            var existing = graph.Versions(family).LastOrDefault(node =>
                string.Equals(node.RecordId, scopeId, StringComparison.Ordinal)
                && string.Equals(node.ContentHash, hash, StringComparison.Ordinal));
            if (existing is not null)
            {
                return existing.Ref;
            }

            var head = graph.Head(family);
            var reference = new ArtifactRef(family, (head?.Ref.Version ?? 0) + 1);
            graph.AddNode(ArtifactNode.Create(
                projectId,
                reference,
                ArtifactTypes.EpisodeExport,
                ArtifactStatus.Draft,
                _clock.GetUtcNow(),
                episodeId,
                scopeId,
                hash));
            if (scenePlan is { } planRef && graph.TryGetNode(planRef, out _))
            {
                graph.AddEdge(ArtifactEdge.Create(
                    projectId, reference, planRef, ArtifactEdgeRole.Primary));
            }

            if (head is not null)
            {
                graph.AddEdge(ArtifactEdge.Create(
                    projectId, reference, head.Ref, ArtifactEdgeRole.Primary));
            }

            try
            {
                await repository
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return reference;
            }
            catch (ArtifactGraphConflictException) when (attempt < MaxAttempts)
            {
                // Another writer changed the graph; reload and retry.
            }
        }
    }
}
