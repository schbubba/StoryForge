using System.Globalization;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>
/// Records the outline-first artifacts in a project's graph: every generated
/// outline, and the scene plan derived from one approved outline.
/// </summary>
/// <remarks>
/// An outline version is reused only when the same record and content hash are
/// already recorded, so a plan never points at another record's same text.
/// </remarks>
public sealed class EpisodeArtifactRecorder
{
    private const int MaxAttempts = 3;

    /// <summary>
    /// The artifact family that holds one numbered scene of an episode. The
    /// record id distinguishes outline records inside that family.
    /// </summary>
    public static string SceneFamilyId(string? episodeId, int sceneNumber) =>
        DraftArtifactFamily.For(
            episodeId,
            $"{ArtifactTypes.Scene}-{sceneNumber.ToString(CultureInfo.InvariantCulture)}");

    /// <summary>
    /// Finds the recorded scene version for one outline record and scene number.
    /// Returns null when that scene has not been generated yet.
    /// </summary>
    public static ArtifactNode? FindSceneNode(
        ArtifactGraph graph,
        string? episodeId,
        string recordId,
        int sceneNumber)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentException.ThrowIfNullOrWhiteSpace(recordId);
        return graph.Versions(SceneFamilyId(episodeId, sceneNumber))
            .LastOrDefault(node =>
                string.Equals(node.RecordId, recordId, StringComparison.Ordinal));
    }

    private readonly IArtifactGraphStore _repository;
    private readonly TimeProvider _clock;

    public EpisodeArtifactRecorder(IArtifactGraphStore repository, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(repository);
        ArgumentNullException.ThrowIfNull(clock);
        _repository = repository;
        _clock = clock;
    }

    /// <summary>
    /// Mirrors an outline review decision onto its recorded graph version. Returns
    /// false when the outline was generated before graph recording existed.
    /// </summary>
    public async Task<bool> SetOutlineStatusAsync(
        string projectId,
        DraftRecordScope scope,
        StoredEpisodeOutline outline,
        string status,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(outline);
        _ = ArtifactStatus.Validate(status);

        var recordId = Path.GetFileName(outline.Directory);
        var family = DraftArtifactFamily.For(scope.EpisodeId, ArtifactTypes.Outline);

        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await _repository
                .LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var node = snapshot.Graph.Versions(family).FirstOrDefault(candidate =>
                string.Equals(candidate.RecordId, recordId, StringComparison.Ordinal)
                && string.Equals(
                    candidate.ContentHash, outline.OutlineHash, StringComparison.Ordinal));
            if (node is null)
            {
                return false;
            }

            if (string.Equals(node.Status, status, StringComparison.Ordinal))
            {
                return true;
            }

            snapshot.Graph.SetStatus(node.Ref, status);
            try
            {
                await _repository
                    .SaveAsync(snapshot.Graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return true;
            }
            catch (ArtifactGraphConflictException) when (attempt < MaxAttempts)
            {
                // Another writer changed the graph; reload the node and retry.
            }
        }
    }

    /// <summary>
    /// Mirrors a review decision onto one recorded version, retrying when another
    /// writer changed the graph. Returns the updated node.
    /// </summary>
    /// <remarks>
    /// Use this when the caller already holds the version it showed the reviewer;
    /// deriving the node from a record's scope can pick a different version of the
    /// same content.
    /// </remarks>
    /// <exception cref="ArgumentException">The version is not in the graph.</exception>
    public async Task<ArtifactNode> SetStatusAsync(
        ArtifactRef reference,
        string status,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(reference);
        _ = ArtifactStatus.Validate(status);

        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await _repository
                .LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var node = snapshot.Graph.GetNode(reference);
            if (string.Equals(node.Status, status, StringComparison.Ordinal))
            {
                return node;
            }

            var updated = snapshot.Graph.SetStatus(reference, status);
            try
            {
                await _repository
                    .SaveAsync(snapshot.Graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return updated;
            }
            catch (ArtifactGraphConflictException) when (attempt < MaxAttempts)
            {
                // Another writer changed the graph; reload the node and retry.
            }
        }
    }

    /// <summary>Appends a draft outline version and returns its reference.</summary>
    public Task<ArtifactRef> RecordOutlineAsync(
        string projectId,
        DraftRecordScope scope,
        StoredEpisodeOutline outline,
        CancellationToken cancellationToken = default) =>
        RecordAsync(projectId, scope, outline, plan: null, cancellationToken);

    /// <summary>
    /// Appends a scene plan version after ensuring its outline is recorded, and
    /// links the plan to the outline and the previous plan version.
    /// </summary>
    public async Task RecordPlanAsync(
        string projectId,
        DraftRecordScope scope,
        StoredEpisodeOutline outline,
        EpisodeScenePlan plan,
        CancellationToken cancellationToken = default)
    {
        _ = await RecordAsync(projectId, scope, outline, plan, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Appends or reuses the graph node for one generated scene, linked to the
    /// scene plan and outline it was written from. A scene recorded twice with the
    /// same text keeps its existing version.
    /// </summary>
    public async Task<ArtifactRef> RecordSceneAsync(
        string projectId,
        DraftRecordScope scope,
        StoredEpisodeOutline outline,
        EpisodeScenePlan plan,
        EpisodeScenePlanEntry scene,
        string text,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(outline);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentException.ThrowIfNullOrWhiteSpace(text);

        var recordId = Path.GetFileName(outline.Directory);
        var planHash = ArtifactContentHash.OfText(plan.RenderMarkdown());
        var planFamily = DraftArtifactFamily.For(scope.EpisodeId, ArtifactTypes.ScenePlan);
        var outlineFamily = DraftArtifactFamily.For(scope.EpisodeId, ArtifactTypes.Outline);
        var sceneFamily = SceneFamilyId(scope.EpisodeId, scene.Number);
        var sceneHash = ArtifactContentHash.OfText(text);

        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await _repository
                .LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var graph = snapshot.Graph;
            var planNode = graph.Versions(planFamily).LastOrDefault(node =>
                string.Equals(node.RecordId, recordId, StringComparison.Ordinal)
                && string.Equals(node.ContentHash, planHash, StringComparison.Ordinal))
                ?? throw new InvalidDataException(
                    "The scene plan is not recorded in the project graph; run "
                    + "'episode plan --project <id>' first.");
            var outlineNode = graph.Versions(outlineFamily).LastOrDefault(node =>
                string.Equals(node.RecordId, recordId, StringComparison.Ordinal)
                && string.Equals(
                    node.ContentHash, outline.OutlineHash, StringComparison.Ordinal));
            var existing = graph.Versions(sceneFamily).LastOrDefault(node =>
                string.Equals(node.RecordId, recordId, StringComparison.Ordinal)
                && string.Equals(node.ContentHash, sceneHash, StringComparison.Ordinal));
            if (existing is not null)
            {
                return existing.Ref;
            }

            var sceneHead = graph.Head(sceneFamily);
            var sceneRef = new ArtifactRef(
                sceneFamily, (sceneHead?.Ref.Version ?? 0) + 1);
            graph.AddNode(ArtifactNode.Create(
                projectId,
                sceneRef,
                ArtifactTypes.Scene,
                ArtifactStatus.Draft,
                _clock.GetUtcNow(),
                scope.EpisodeId,
                recordId,
                sceneHash));
            graph.AddEdge(ArtifactEdge.Create(
                projectId, sceneRef, planNode.Ref, ArtifactEdgeRole.Primary));
            if (outlineNode is not null)
            {
                graph.AddEdge(ArtifactEdge.Create(
                    projectId, sceneRef, outlineNode.Ref, ArtifactEdgeRole.Primary));
            }

            if (sceneHead is not null)
            {
                graph.AddEdge(ArtifactEdge.Create(
                    projectId, sceneRef, sceneHead.Ref, ArtifactEdgeRole.Primary));
            }

            try
            {
                await _repository
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return sceneRef;
            }
            catch (ArtifactGraphConflictException) when (attempt < MaxAttempts)
            {
                // Another writer changed the graph; reload and retry.
            }
        }
    }

    private async Task<ArtifactRef> RecordAsync(
        string projectId,
        DraftRecordScope scope,
        StoredEpisodeOutline outline,
        EpisodeScenePlan? plan,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(outline);

        var recordId = Path.GetFileName(outline.Directory);
        var outlineFamily = DraftArtifactFamily.For(
            scope.EpisodeId, ArtifactTypes.Outline);
        var planFamily = DraftArtifactFamily.For(
            scope.EpisodeId, ArtifactTypes.ScenePlan);
        var planHash = plan is null
            ? null
            : ArtifactContentHash.OfText(plan.RenderMarkdown());
        var outlineStatus = plan is null
            ? ArtifactStatus.Draft
            : ArtifactStatus.Approved;

        for (var attempt = 1; ; attempt++)
        {
            var snapshot = await _repository
                .LoadSnapshotAsync(cancellationToken)
                .ConfigureAwait(false);
            var graph = snapshot.Graph;
            var outlineCreated = false;
            var outlineNode = graph.Versions(outlineFamily).FirstOrDefault(node =>
                string.Equals(node.RecordId, recordId, StringComparison.Ordinal)
                && string.Equals(
                    node.ContentHash, outline.OutlineHash, StringComparison.Ordinal));
            if (outlineNode is null)
            {
                var outlineHead = graph.Head(outlineFamily);
                var outlineRef = new ArtifactRef(
                    outlineFamily, (outlineHead?.Ref.Version ?? 0) + 1);
                graph.AddNode(ArtifactNode.Create(
                    projectId,
                    outlineRef,
                    ArtifactTypes.Outline,
                    outlineStatus,
                    _clock.GetUtcNow(),
                    scope.EpisodeId,
                    recordId,
                    outline.OutlineHash));
                if (outlineHead is not null)
                {
                    graph.AddEdge(ArtifactEdge.Create(
                        projectId,
                        outlineRef,
                        outlineHead.Ref,
                        ArtifactEdgeRole.Primary));
                }

                outlineNode = graph.GetNode(outlineRef);
                outlineCreated = true;
            }
            else if (!string.Equals(
                outlineNode.Status, ArtifactStatus.Approved, StringComparison.Ordinal))
            {
                graph.SetStatus(outlineNode.Ref, ArtifactStatus.Approved);
            }

            if (plan is null)
            {
                if (!outlineCreated)
                {
                    return outlineNode.Ref;
                }

                try
                {
                    await _repository
                        .SaveAsync(graph, snapshot.Revision, cancellationToken)
                        .ConfigureAwait(false);
                    return outlineNode.Ref;
                }
                catch (ArtifactGraphConflictException) when (attempt < MaxAttempts)
                {
                    continue;
                }
            }

            var planHead = graph.Head(planFamily);
            var planRef = new ArtifactRef(
                planFamily, (planHead?.Ref.Version ?? 0) + 1);
            graph.AddNode(ArtifactNode.Create(
                projectId,
                planRef,
                ArtifactTypes.ScenePlan,
                ArtifactStatus.Draft,
                _clock.GetUtcNow(),
                scope.EpisodeId,
                recordId,
                planHash!));
            graph.AddEdge(ArtifactEdge.Create(
                projectId,
                planRef,
                outlineNode.Ref,
                ArtifactEdgeRole.Primary));
            if (planHead is not null)
            {
                graph.AddEdge(ArtifactEdge.Create(
                    projectId,
                    planRef,
                    planHead.Ref,
                    ArtifactEdgeRole.Primary));
            }

            try
            {
                await _repository
                    .SaveAsync(graph, snapshot.Revision, cancellationToken)
                    .ConfigureAwait(false);
                return outlineNode.Ref;
            }
            catch (ArtifactGraphConflictException) when (attempt < MaxAttempts)
            {
                // Another writer changed the graph; rebuild against its new head.
            }
        }
    }
}
