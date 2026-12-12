using StoryForge.Core.Artifacts;

using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Artifacts;

/// <summary>
/// Names the artifact family that holds saved drafts. A project without an
/// episode has one family per artifact type; an episode has its own.
/// </summary>
public static class DraftArtifactFamily
{
    private static string ForProject(string artifactType) =>
        $"project:{ValidateType(artifactType)}";

    /// <summary>Family id holding drafts for one episode and artifact type.</summary>
    /// <exception cref="ArgumentException">
    /// The episode id is not a valid slug, it would collide with the project
    /// family, or the artifact type is unusable.
    /// </exception>
    public static string ForEpisode(string episodeId, string artifactType)
    {
        var id = SlugId.Validate(episodeId, nameof(episodeId), "Episode id");
        if (string.Equals(id, "project", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Episode id '{id}' would collide with the project draft family.",
                nameof(episodeId));
        }

        return $"{id}:{ValidateType(artifactType)}";
    }

    /// <summary>Family id for an optional episode scope.</summary>
    public static string For(string? episodeId, string artifactType) =>
        string.IsNullOrWhiteSpace(episodeId)
            ? ForProject(artifactType)
            : ForEpisode(episodeId, artifactType);

    private static string ValidateType(string artifactType)
    {
        var type = ArtifactTypes.Validate(artifactType);
        if (string.Equals(type, ArtifactTypes.Brief, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "A draft family cannot use the brief artifact type.", nameof(artifactType));
        }

        return type;
    }
}
