namespace StoryForge.Core.Artifacts;

/// <summary>One artifact family's head and version count.</summary>
public sealed record ArtifactFamilySummary(
    string ArtifactId,
    ArtifactRef Head,
    int VersionCount,
    string ArtifactType,
    string? EpisodeId);
