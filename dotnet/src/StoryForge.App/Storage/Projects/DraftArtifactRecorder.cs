using System.Globalization;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>
/// Records a saved draft in its project's artifact graph: the brief version it
/// used, the planned outline and scenes that seeded drafting, the draft's own
/// version, and the input edges between them and any earlier versions or explicit
/// parent. Every version is appended, never replaced.
/// </summary>
public sealed class DraftArtifactRecorder
{
    private readonly IArtifactGraphStore _repository;

    public DraftArtifactRecorder(IArtifactGraphStore repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
    }

    /// <summary>
    /// Resolves the brief, outline, scene and draft versions to write. The brief
    /// head is reused when its content is unchanged; every planned or drafted
    /// artifact appends a new version to its family.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The scope has no project, or a scope family or artifact is unusable.
    /// </exception>
    public async Task<DraftArtifactPlan> PlanAsync(
        DraftRecordScope scope,
        EpisodeBrief brief,
        string draftText,
        EpisodeArtifacts artifacts,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(draftText);
        ArgumentNullException.ThrowIfNull(artifacts);

        if (artifacts.Scenes.Count == 0)
        {
            throw new ArgumentException(
                "A draft artifact requires at least one scene.", nameof(artifacts));
        }

        if (scope.ProjectId is null)
        {
            throw new ArgumentException(
                "A draft artifact requires a project scope.", nameof(scope));
        }

        var snapshot = await _repository
            .LoadSnapshotAsync(cancellationToken)
            .ConfigureAwait(false);
        var graph = snapshot.Graph;

        var briefFamily = scope.EpisodeId is null
            ? BriefArtifactFamily.Project
            : BriefArtifactFamily.ForEpisode(scope.EpisodeId);
        var briefDecision = BriefArtifactVersioner.Plan(graph, briefFamily, brief);

        var draftFamily = DraftArtifactFamily.For(scope.EpisodeId, scope.ArtifactType);
        var head = graph.Head(draftFamily);
        var draftRef = new ArtifactRef(draftFamily, (head?.Ref.Version ?? 0) + 1);

        var outlineFamily = DraftArtifactFamily.For(scope.EpisodeId, ArtifactTypes.Outline);
        var outlineHead = graph.Head(outlineFamily);
        var outlineRef = new ArtifactRef(
            outlineFamily, (outlineHead?.Ref.Version ?? 0) + 1);

        var scenes = new List<PlannedSceneArtifact>(artifacts.Scenes.Count);
        for (var index = 0; index < artifacts.Scenes.Count; index++)
        {
            var sceneNumber = (index + 1).ToString(CultureInfo.InvariantCulture);
            var family = DraftArtifactFamily.For(
                scope.EpisodeId, $"{ArtifactTypes.Scene}-{sceneNumber}");
            var sceneHead = graph.Head(family);
            scenes.Add(new PlannedSceneArtifact(
                new ArtifactRef(family, (sceneHead?.Ref.Version ?? 0) + 1),
                ArtifactContentHash.OfText(artifacts.Scenes[index]),
                sceneHead?.Ref));
        }

        ArtifactRef? parent = null;
        if (scope.ParentArtifactId is string parentId
            && scope.ParentArtifactVersion is int parentVersion)
        {
            parent = new ArtifactRef(parentId, parentVersion);
        }

        return new DraftArtifactPlan(
            graph,
            snapshot.Revision,
            briefDecision,
            draftRef,
            ArtifactContentHash.OfText(draftText),
            scope.ArtifactType,
            scope.EpisodeId,
            head?.Ref,
            parent,
            outlineRef,
            ArtifactContentHash.OfText(artifacts.Outline),
            outlineHead?.Ref,
            scenes);
    }

    /// <summary>
    /// Plans and commits a draft, re-planning when another writer changed the
    /// graph first. Each retry reloads the graph, so versions cannot be reused.
    /// </summary>
    /// <param name="maxAttempts">Total plan-and-record attempts; at least one.</param>
    /// <exception cref="ArtifactGraphConflictException">
    /// Every attempt lost a race with another graph writer.
    /// </exception>
    public async Task<DraftArtifactPlan> RecordWithRetryAsync(
        DraftRecordScope scope,
        EpisodeBrief brief,
        string draftText,
        EpisodeArtifacts artifacts,
        string recordId,
        DateTimeOffset createdAt,
        int maxAttempts = 3,
        CancellationToken cancellationToken = default)
    {
        ArgumentOutOfRangeException.ThrowIfLessThan(maxAttempts, 1);

        for (var attempt = 1; ; attempt++)
        {
            var plan = await PlanAsync(
                    scope, brief, draftText, artifacts, cancellationToken)
                .ConfigureAwait(false);
            try
            {
                await RecordAsync(plan, recordId, createdAt, cancellationToken)
                    .ConfigureAwait(false);
                return plan;
            }
            catch (ArtifactGraphConflictException) when (attempt < maxAttempts)
            {
                // Another writer committed after this plan loaded the graph.
            }
        }
    }

    /// <summary>
    /// Adds the full manifest graph for a record that already exists: brief,
    /// outline, ordered scenes, and draft, with the same content hashes and input
    /// edges a normal recording run writes. The caller owns the graph save.
    /// </summary>
    /// <returns>The draft artifact reference to attach to the record.</returns>
    public ArtifactRef AddBackfillArtifacts(
        ArtifactGraph graph,
        DraftRecordScope scope,
        EpisodeBrief brief,
        string draftText,
        EpisodeArtifacts artifacts,
        string recordId,
        DateTimeOffset createdAt)
    {
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(draftText);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentException.ThrowIfNullOrWhiteSpace(recordId);

        if (artifacts.Scenes.Count == 0)
        {
            throw new ArgumentException(
                "A draft artifact requires at least one scene.", nameof(artifacts));
        }

        if (scope.ProjectId is null)
        {
            throw new ArgumentException(
                "A draft artifact requires a project scope.", nameof(scope));
        }

        var briefFamily = scope.EpisodeId is null
            ? BriefArtifactFamily.Project
            : BriefArtifactFamily.ForEpisode(scope.EpisodeId);
        var briefDecision = BriefArtifactVersioner.Plan(graph, briefFamily, brief);
        if (!briefDecision.Reused)
        {
            graph.AddNode(BriefArtifactVersioner.CreateNode(
                graph.ProjectId,
                briefDecision,
                createdAt,
                ArtifactStatus.Draft,
                scope.EpisodeId,
                recordId));
            AddInput(briefDecision.Ref, briefDecision.PreviousRef);
        }

        var outlineFamily = DraftArtifactFamily.For(scope.EpisodeId, ArtifactTypes.Outline);
        var outlineHead = graph.Head(outlineFamily);
        var outlineRef = new ArtifactRef(outlineFamily, (outlineHead?.Ref.Version ?? 0) + 1);
        graph.AddNode(ArtifactNode.Create(
            graph.ProjectId,
            outlineRef,
            ArtifactTypes.Outline,
            ArtifactStatus.Draft,
            createdAt,
            scope.EpisodeId,
            recordId,
            ArtifactContentHash.OfText(artifacts.Outline)));
        graph.AddEdge(ArtifactEdge.Create(
            graph.ProjectId, outlineRef, briefDecision.Ref, ArtifactEdgeRole.Primary));
        AddInput(outlineRef, outlineHead?.Ref);

        var sceneRefs = new List<ArtifactRef>(artifacts.Scenes.Count);
        for (var index = 0; index < artifacts.Scenes.Count; index++)
        {
            var sceneNumber = (index + 1).ToString(CultureInfo.InvariantCulture);
            var family = DraftArtifactFamily.For(
                scope.EpisodeId, $"{ArtifactTypes.Scene}-{sceneNumber}");
            var sceneHead = graph.Head(family);
            var sceneRef = new ArtifactRef(family, (sceneHead?.Ref.Version ?? 0) + 1);
            graph.AddNode(ArtifactNode.Create(
                graph.ProjectId,
                sceneRef,
                ArtifactTypes.Scene,
                ArtifactStatus.Draft,
                createdAt,
                scope.EpisodeId,
                recordId,
                ArtifactContentHash.OfText(artifacts.Scenes[index])));
            graph.AddEdge(ArtifactEdge.Create(
                graph.ProjectId, sceneRef, outlineRef, ArtifactEdgeRole.Primary));
            AddInput(sceneRef, sceneHead?.Ref);
            sceneRefs.Add(sceneRef);
        }

        var draftFamily = DraftArtifactFamily.For(scope.EpisodeId, scope.ArtifactType);
        var draftHead = graph.Head(draftFamily);
        var draftRef = new ArtifactRef(draftFamily, (draftHead?.Ref.Version ?? 0) + 1);
        graph.AddNode(ArtifactNode.Create(
            graph.ProjectId,
            draftRef,
            scope.ArtifactType,
            ArtifactStatus.Draft,
            createdAt,
            scope.EpisodeId,
            recordId,
            ArtifactContentHash.OfText(draftText)));
        graph.AddEdge(ArtifactEdge.Create(
            graph.ProjectId, draftRef, briefDecision.Ref, ArtifactEdgeRole.Primary));
        foreach (var sceneRef in sceneRefs)
        {
            AddInput(draftRef, sceneRef);
        }

        AddInput(draftRef, draftHead?.Ref);
        if (scope.ParentArtifactId is string parentId
            && scope.ParentArtifactVersion is int parentVersion)
        {
            AddInput(draftRef, new ArtifactRef(parentId, parentVersion));
        }

        return draftRef;

        void AddInput(ArtifactRef child, ArtifactRef? input)
        {
            if (input is ArtifactRef parent && graph.TryGetNode(parent, out _))
            {
                graph.AddEdge(ArtifactEdge.Create(
                    graph.ProjectId, child, parent, ArtifactEdgeRole.Primary));
            }
        }
    }

    /// <summary>
    /// Commits a plan after its record has been written. Unresolvable explicit
    /// parents are skipped rather than failing the save.
    /// </summary>
    /// <param name="plan">Plan returned by <see cref="PlanAsync"/>.</param>
    /// <param name="recordId">Directory id of the record holding the content.</param>
    /// <param name="createdAt">Record creation time used for every node.</param>
    public async Task RecordAsync(
        DraftArtifactPlan plan,
        string recordId,
        DateTimeOffset createdAt,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentException.ThrowIfNullOrWhiteSpace(recordId);

        var graph = plan.Graph;

        if (plan.Brief.IsNew)
        {
            graph.AddNode(BriefArtifactVersioner.CreateNode(
                graph.ProjectId,
                plan.Brief,
                createdAt,
                ArtifactStatus.Draft,
                plan.EpisodeId,
                recordId));

            if (plan.Brief.PreviousRef is ArtifactRef previousBrief)
            {
                graph.AddEdge(ArtifactEdge.Create(
                    graph.ProjectId,
                    plan.Brief.Ref,
                    previousBrief,
                    ArtifactEdgeRole.Primary));
            }
        }

        graph.AddNode(ArtifactNode.Create(
            graph.ProjectId,
            plan.OutlineRef,
            ArtifactTypes.Outline,
            ArtifactStatus.Draft,
            createdAt,
            plan.EpisodeId,
            recordId,
            plan.OutlineHash));

        graph.AddEdge(ArtifactEdge.Create(
            graph.ProjectId,
            plan.OutlineRef,
            plan.Brief.Ref,
            ArtifactEdgeRole.Primary));
        AddInput(plan.OutlineRef, plan.PreviousOutline);

        foreach (var scene in plan.Scenes)
        {
            graph.AddNode(ArtifactNode.Create(
                graph.ProjectId,
                scene.Ref,
                ArtifactTypes.Scene,
                ArtifactStatus.Draft,
                createdAt,
                plan.EpisodeId,
                recordId,
                scene.ContentHash));

            graph.AddEdge(ArtifactEdge.Create(
                graph.ProjectId,
                scene.Ref,
                plan.OutlineRef,
                ArtifactEdgeRole.Primary));
            AddInput(scene.Ref, scene.Previous);
        }

        graph.AddNode(ArtifactNode.Create(
            graph.ProjectId,
            plan.Ref,
            plan.ArtifactType,
            ArtifactStatus.Draft,
            createdAt,
            plan.EpisodeId,
            recordId,
            plan.ContentHash));

        graph.AddEdge(ArtifactEdge.Create(
            graph.ProjectId,
            plan.Ref,
            plan.Brief.Ref,
            ArtifactEdgeRole.Primary));

        foreach (var scene in plan.Scenes)
        {
            AddInput(plan.Ref, scene.Ref);
        }

        AddInput(plan.Ref, plan.PreviousDraft);
        AddInput(plan.Ref, plan.Parent);

        await _repository
            .SaveAsync(graph, plan.GraphRevision, cancellationToken)
            .ConfigureAwait(false);

        void AddInput(ArtifactRef child, ArtifactRef? input)
        {
            if (input is ArtifactRef parent && graph.TryGetNode(parent, out _))
            {
                graph.AddEdge(ArtifactEdge.Create(
                    graph.ProjectId,
                    child,
                    parent,
                    ArtifactEdgeRole.Primary));
            }
        }
    }
}
