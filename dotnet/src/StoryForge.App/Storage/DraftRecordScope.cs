using StoryForge.ShortDrama.Drafts;

namespace StoryForge.App.Storage;

/// <summary>
/// Validated artifact identity for a saved draft. Project scopes are created by
/// <see cref="Projects.ProjectWorkspace"/> after the project and optional episode
/// have been resolved; flat drafts use <see cref="Flat"/>.
/// </summary>
public sealed record DraftRecordScope
{
    internal DraftRecordScope(
        string? projectId,
        string? episodeId,
        string artifactType,
        string? parentArtifactId,
        int? parentArtifactVersion)
    {
        ProjectId = NormalizeOptional(projectId);
        EpisodeId = NormalizeOptional(episodeId);

        if (EpisodeId is not null && ProjectId is null)
        {
            throw new ArgumentException(
                "An episode scope requires a project scope.",
                nameof(episodeId));
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(artifactType);
        ArtifactType = artifactType.Trim();

        var normalizedParentId = NormalizeOptional(parentArtifactId);
        if ((normalizedParentId is null) != (parentArtifactVersion is null))
        {
            throw new ArgumentException(
                "Parent artifact id and version must be supplied together.",
                nameof(parentArtifactId));
        }

        if (parentArtifactVersion <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(parentArtifactVersion),
                parentArtifactVersion,
                "Parent artifact version must be positive.");
        }

        ParentArtifactId = normalizedParentId;
        ParentArtifactVersion = parentArtifactVersion;
    }

    /// <summary>Flat drafting mode; no project or episode scope.</summary>
    public static DraftRecordScope Flat { get; } = new(
        null,
        null,
        DraftRecord.EpisodeDraftArtifactType,
        null,
        null);

    public string? ProjectId { get; }

    public string? EpisodeId { get; }

    public string ArtifactType { get; }

    public string? ParentArtifactId { get; }

    public int? ParentArtifactVersion { get; }

    private static string? NormalizeOptional(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();
}
