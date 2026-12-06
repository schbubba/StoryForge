using StoryForge.Core.Artifacts;
using StoryForge.Core.Episodes;

namespace StoryForge.App.Storage.Projects;

/// <summary>
/// Records a saved draft in its project's artifact graph: the brief version it
/// used, the draft's own version, and the input edges between them and any
/// earlier draft or explicit parent. Every version is appended, never replaced.
/// </summary>
public sealed class DraftArtifactRecorder
{
    private readonly ArtifactGraphRepository _repository;

    public DraftArtifactRecorder(ArtifactGraphRepository repository)
    {
        ArgumentNullException.ThrowIfNull(repository);
        _repository = repository;
    }

    /// <summary>
    /// Resolves the brief and draft versions to write. The brief head is reused
    /// when its content is unchanged; the draft always appends to its family.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The scope has no project, or a scope family or artifact is unusable.
    /// </exception>
    public async Task<DraftArtifactPlan> PlanAsync(
        DraftRecordScope scope,
        EpisodeBrief brief,
        string draftText,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(draftText);

        if (scope.ProjectId is null)
        {
            throw new ArgumentException(
                "A draft artifact requires a project scope.", nameof(scope));
        }

        var graph = await _repository.LoadAsync(cancellationToken).ConfigureAwait(false);

        var briefFamily = scope.EpisodeId is null
            ? BriefArtifactFamily.Project
            : BriefArtifactFamily.ForEpisode(scope.EpisodeId);
        var briefDecision = BriefArtifactVersioner.Plan(graph, briefFamily, brief);

        var draftFamily = DraftArtifactFamily.For(scope.EpisodeId, scope.ArtifactType);
        var head = graph.Head(draftFamily);
        var draftRef = new ArtifactRef(draftFamily, (head?.Ref.Version ?? 0) + 1);

        ArtifactRef? parent = null;
        if (scope.ParentArtifactId is string parentId
            && scope.ParentArtifactVersion is int parentVersion)
        {
            parent = new ArtifactRef(parentId, parentVersion);
        }

        return new DraftArtifactPlan(
            graph,
            briefDecision,
            draftRef,
            ArtifactContentHash.OfText(draftText),
            scope.ArtifactType,
            scope.EpisodeId,
            head?.Ref,
            parent);
    }

    /// <summary>
    /// Commits a plan after its record has been written. Unresolvable explicit
    /// parents are skipped rather than failing the save.
    /// </summary>
    /// <param name="plan">Plan returned by <see cref="PlanAsync"/>.</param>
    /// <param name="recordId">Directory id of the record holding the content.</param>
    /// <param name="createdAt">Record creation time used for both nodes.</param>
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

        AddInput(plan.PreviousDraft);
        AddInput(plan.Parent);

        await _repository.SaveAsync(graph, cancellationToken).ConfigureAwait(false);

        void AddInput(ArtifactRef? input)
        {
            if (input is not ArtifactRef parent || !graph.TryGetNode(parent, out _))
            {
                return;
            }

            graph.AddEdge(ArtifactEdge.Create(
                graph.ProjectId,
                plan.Ref,
                parent,
                ArtifactEdgeRole.Primary));
        }
    }
}
