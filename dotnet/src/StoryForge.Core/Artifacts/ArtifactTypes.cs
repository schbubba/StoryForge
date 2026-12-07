namespace StoryForge.Core.Artifacts;

/// <summary>
/// Stable artifact type names recorded on graph nodes. Values are persisted, so
/// they must not change; a new kind of artifact gets a new constant.
/// </summary>
public static class ArtifactTypes
{
    /// <summary>A brief an artifact was written from.</summary>
    public const string Brief = "brief";

    /// <summary>A story outline for an episode or season.</summary>
    public const string Outline = "outline";

    /// <summary>A plan breaking an outline into scenes.</summary>
    public const string ScenePlan = "scenePlan";

    /// <summary>One scene written from a plan.</summary>
    public const string Scene = "scene";

    /// <summary>A complete episode draft.</summary>
    public const string EpisodeDraft = "episodeDraft";

    /// <summary>A durable result produced by a registered story tool.</summary>
    public const string ToolResult = "toolResult";

    /// <summary>A generated image or audio artifact linked to a text artifact.</summary>
    public const string Media = "media";

    /// <summary>A deterministic shot list derived from a scene plan.</summary>
    public const string ShotPlan = "shotPlan";

    /// <summary>One planned camera setup within a shot plan.</summary>
    public const string Shot = "shot";

    /// <summary>A generated still image, such as a shot or a character portrait.</summary>
    public const string Image = "image";

    /// <summary>A generated audio asset: dialogue, music or a sound effect.</summary>
    public const string Audio = "audio";

    /// <summary>A generated video clip.</summary>
    public const string Video = "video";

    /// <summary>A rendered episode export and its timeline identity.</summary>
    public const string EpisodeExport = "episodeExport";

    /// <summary>Whether the type is one of the generated media kinds.</summary>
    public static bool IsMedia(string artifactType) =>
        artifactType is Image or Audio or Video;

    /// <summary>Longest accepted type name.</summary>
    public const int MaxLength = 64;

    /// <summary>Validates and trims an artifact type name.</summary>
    /// <exception cref="ArgumentException">The type is blank, too long or contains whitespace.</exception>
    public static string Validate(string? artifactType, string parameter = "artifactType")
    {
        if (string.IsNullOrWhiteSpace(artifactType))
        {
            throw new ArgumentException("Artifact type is required.", parameter);
        }

        var trimmed = artifactType.Trim();
        if (trimmed.Length > MaxLength)
        {
            throw new ArgumentException(
                $"Artifact type must be at most {MaxLength} characters; it is {trimmed.Length}.",
                parameter);
        }

        if (trimmed.Any(char.IsWhiteSpace))
        {
            throw new ArgumentException(
                "Artifact type must not contain whitespace.", parameter);
        }

        return trimmed;
    }
}
