using System.Globalization;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Shots;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>The plan node and one node per shot, as recorded in the graph.</summary>
public sealed record RecordedShotPlan(
    ArtifactRef PlanRef,
    IReadOnlyDictionary<string, ArtifactRef> Shots);

/// <summary>
/// Records a shot plan and every shot as immutable graph nodes. Recording the
/// same plan twice reuses the nodes, so regenerating one still does not create a
/// duplicate shot version. Each shot is an input of its still.
/// </summary>
public sealed class ShotPlanRecorder
{
    private const int MaxAttempts = 3;

    private readonly IArtifactGraphStore _repository;
    private readonly TimeProvider _clock;

    public ShotPlanRecorder(IArtifactGraphStore repository, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(clock);
        _repository = repository;
        _clock = clock;
    }

    /// <summary>Appends or reuses the plan and shot nodes.</summary>
    /// <remarks>
    /// A shot is linked to the scene artifact recorded for the same outline when
    /// that scene exists; scene text is recorded only after it is generated.
    /// </remarks>
    /// <exception cref="ArgumentException">The scene plan node is not recorded.</exception>
    public async Task<RecordedShotPlan> RecordAsync(
        string projectId,
        string? episodeId,
        string recordId,
        ShotPlan plan,
        EpisodeScenePlan scenePlan,
        ArtifactRef scenePlanRef,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(recordId);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(scenePlan);

        var planHash = plan.Hash();
        var planFamily = DraftArtifactFamily.For(episodeId, ArtifactTypes.ShotPlan);
        var shotFamily = DraftArtifactFamily.For(episodeId, ArtifactTypes.Shot);

        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await _repository
                .LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var graph = snapshot.Graph;
            if (!graph.TryGetNode(scenePlanRef, out _))
            {
                throw new ArgumentException(
                    $"Scene plan '{scenePlanRef}' is not recorded in project '{projectId}'.",
                    nameof(scenePlanRef));
            }

            var sceneRefs = new Dictionary<string, ArtifactRef>(StringComparer.Ordinal);
            foreach (var scene in scenePlan.Scenes)
            {
                var sceneFamily = DraftArtifactFamily.For(
                    episodeId,
                    $"{ArtifactTypes.Scene}-"
                    + scene.Number.ToString(CultureInfo.InvariantCulture));
                var sceneNode = graph.Versions(sceneFamily).LastOrDefault(node =>
                    string.Equals(node.RecordId, recordId, StringComparison.Ordinal));
                if (sceneNode is not null)
                {
                    sceneRefs[scene.Id] = sceneNode.Ref;
                }
            }

            var planNode = graph.Versions(planFamily).LastOrDefault(node =>
                string.Equals(node.RecordId, recordId, StringComparison.Ordinal)
                && string.Equals(node.ContentHash, planHash, StringComparison.Ordinal));
            if (planNode is null)
            {
                var planHead = graph.Head(planFamily);
                var planRef = new ArtifactRef(
                    planFamily, (planHead?.Ref.Version ?? 0) + 1);
                graph.AddNode(ArtifactNode.Create(
                    projectId,
                    planRef,
                    ArtifactTypes.ShotPlan,
                    ArtifactStatus.Draft,
                    _clock.GetUtcNow(),
                    episodeId,
                    recordId,
                    planHash));
                graph.AddEdge(ArtifactEdge.Create(
                    projectId, planRef, scenePlanRef, ArtifactEdgeRole.Primary));
                if (planHead is not null)
                {
                    graph.AddEdge(ArtifactEdge.Create(
                        projectId, planRef, planHead.Ref, ArtifactEdgeRole.Primary));
                }

                planNode = graph.GetNode(planRef);
            }

            var shots = new Dictionary<string, ArtifactRef>(StringComparer.Ordinal);
            foreach (var shot in plan.Shots)
            {
                var shotHash = ArtifactContentHash.OfText(shot.CanonicalText());
                var shotNode = graph.Versions(shotFamily).LastOrDefault(node =>
                    string.Equals(node.RecordId, shot.Id, StringComparison.Ordinal)
                    && string.Equals(node.ContentHash, shotHash, StringComparison.Ordinal));
                if (shotNode is null)
                {
                    var shotHead = graph.Head(shotFamily);
                    var shotRef = new ArtifactRef(
                        shotFamily, (shotHead?.Ref.Version ?? 0) + 1);
                    graph.AddNode(ArtifactNode.Create(
                        projectId,
                        shotRef,
                        ArtifactTypes.Shot,
                        ArtifactStatus.Draft,
                        _clock.GetUtcNow(),
                        episodeId,
                        shot.Id,
                        shotHash));
                    graph.AddEdge(ArtifactEdge.Create(
                        projectId, shotRef, planNode.Ref, ArtifactEdgeRole.Primary));
                    shotNode = graph.GetNode(shotRef);
                }

                if (sceneRefs.TryGetValue(shot.SceneId, out var sceneRef))
                {
                    graph.AddEdge(ArtifactEdge.Create(
                        projectId, shotNode.Ref, sceneRef, ArtifactEdgeRole.Primary));
                }

                shots[shot.Id] = shotNode.Ref;
            }

            try
            {
                await _repository
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return new RecordedShotPlan(planNode.Ref, shots);
            }
            catch (ArtifactGraphConflictException) when (attempt < MaxAttempts)
            {
                // Another writer changed the graph; rebuild against its new head.
            }
        }
    }
}
