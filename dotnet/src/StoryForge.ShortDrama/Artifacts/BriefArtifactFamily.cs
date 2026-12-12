using StoryForge.Core.Artifacts;

using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Artifacts;

/// <summary>
/// Names the artifact family that holds an episode brief. A project has one
/// shared brief family; every episode has its own.
/// </summary>
public static class BriefArtifactFamily
{
    /// <summary>Family id used by a project-level brief.</summary>
    public const string Project = "project:brief";

    /// <summary>Suffix appended to an episode id to name its brief family.</summary>
    public const string EpisodeSuffix = ":brief";

    /// <summary>Family id holding the brief for one episode.</summary>
    /// <exception cref="ArgumentException">
    /// The episode id is not a valid slug, or it would collide with the project family.
    /// </exception>
    public static string ForEpisode(string episodeId)
    {
        var id = SlugId.Validate(episodeId, nameof(episodeId), "Episode id");

        if (string.Equals(id, "project", StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Episode id '{id}' would collide with the project brief family.",
                nameof(episodeId));
        }

        return id + EpisodeSuffix;
    }

    /// <summary>Whether an artifact id names a brief family.</summary>
    public static bool IsBriefFamily(string? artifactId)
    {
        if (string.IsNullOrWhiteSpace(artifactId))
        {
            return false;
        }

        var id = artifactId.Trim();
        return string.Equals(id, Project, StringComparison.Ordinal)
            || id.EndsWith(EpisodeSuffix, StringComparison.Ordinal)
                && id.Length > EpisodeSuffix.Length;
    }
}
