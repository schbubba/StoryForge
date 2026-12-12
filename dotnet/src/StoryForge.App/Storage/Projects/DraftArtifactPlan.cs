using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>
/// The graph identity a draft will be saved under. Commit it with
/// <see cref="DraftArtifactRecorder.RecordAsync"/> once the record id exists, then
/// attach it to the record with <c>DraftStore.AttachArtifactAsync</c>.
/// </summary>
public sealed class DraftArtifactPlan
{
    internal DraftArtifactPlan(
        ArtifactGraph graph,
        string graphRevision,
        BriefArtifactDecision brief,
        ArtifactRef artifactRef,
        string contentHash,
        string artifactType,
        string? episodeId,
        ArtifactRef? previousDraft,
        ArtifactRef? parent,
        ArtifactRef outlineRef,
        string outlineHash,
        ArtifactRef? previousOutline,
        IReadOnlyList<PlannedSceneArtifact> scenes)
    {
        Graph = graph;
        GraphRevision = graphRevision;
        Brief = brief;
        Ref = artifactRef;
        ContentHash = contentHash;
        ArtifactType = artifactType;
        EpisodeId = episodeId;
        PreviousDraft = previousDraft;
        Parent = parent;
        OutlineRef = outlineRef;
        OutlineHash = outlineHash;
        PreviousOutline = previousOutline;
        Scenes = scenes;
    }

    /// <summary>Version this draft will occupy in its artifact family.</summary>
    public ArtifactRef Ref { get; }

    /// <summary>SHA-256 of the draft text, lowercase hex.</summary>
    internal string ContentHash { get; }

    internal ArtifactGraph Graph { get; }

    /// <summary>Revision the graph had when this plan was made.</summary>
    internal string GraphRevision { get; }

    internal BriefArtifactDecision Brief { get; }

    internal string ArtifactType { get; }

    internal string? EpisodeId { get; }

    internal ArtifactRef? PreviousDraft { get; }

    internal ArtifactRef? Parent { get; }

    /// <summary>Outline version that seeded this draft.</summary>
    internal ArtifactRef OutlineRef { get; }

    /// <summary>SHA-256 of the outline text, lowercase hex.</summary>
    internal string OutlineHash { get; }

    internal ArtifactRef? PreviousOutline { get; }

    /// <summary>Scene versions that seeded this draft, in planned order.</summary>
    internal IReadOnlyList<PlannedSceneArtifact> Scenes { get; }
}

/// <summary>One scene version and the version it replaces, if any.</summary>
internal sealed record PlannedSceneArtifact(
    ArtifactRef Ref,
    string ContentHash,
    ArtifactRef? Previous);
