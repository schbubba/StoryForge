using StoryForge.Core.Artifacts;

namespace StoryForge.ShortDrama.Artifacts;

/// <summary>
/// What recording one brief should do to its family: reuse the current head
/// when the content is unchanged, or append the next version linked to it.
/// </summary>
public sealed record BriefArtifactDecision
{
    /// <summary>Artifact family that holds the brief.</summary>
    public required string FamilyId { get; init; }

    /// <summary>Version to link to the draft.</summary>
    public required ArtifactRef Ref { get; init; }

    /// <summary>Canonical content hash of the brief.</summary>
    public required string ContentHash { get; init; }

    /// <summary>Whether <see cref="Ref"/> is the unchanged head already stored.</summary>
    public required bool Reused { get; init; }

    /// <summary>Version this one replaces, or <see langword="null"/> for version one.</summary>
    public ArtifactRef? PreviousRef { get; init; }

    /// <summary>Whether recording the brief creates a node.</summary>
    public bool IsNew => !Reused;
}
