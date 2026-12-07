using StoryForge.Core.Artifacts;
using StoryForge.Core.Episodes;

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
