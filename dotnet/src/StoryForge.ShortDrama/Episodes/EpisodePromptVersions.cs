namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// The prompt template versions this build can still interpret. Artifacts carry
/// the version that produced them; a version absent here is reported rather than
/// silently treated as current.
/// </summary>
public static class EpisodePromptVersions
{
    private static readonly HashSet<string> Known = new(StringComparer.Ordinal)
    {
        EpisodePromptBuilder.OutlineVersion,
        EpisodePromptBuilder.ScenePlanVersion,
        EpisodePromptBuilder.SceneVersion,
        EpisodePromptBuilder.AssemblyVersion,
        EpisodePromptBuilder.PlanVersion,
        EpisodePromptBuilder.Version,
        EpisodePromptBuilder.RepairVersion,
    };

    /// <summary>Version identifiers available in this build.</summary>
    public static IReadOnlySet<string> Available => Known;

    /// <summary>Whether an artifact's prompt version can still be interpreted.</summary>
    public static bool IsAvailable(string? version) =>
        version is not null && Known.Contains(version);

    /// <summary>The prompt version that belongs to one generation stage.</summary>
    public static string ForStage(GenerationStageKind stage) => stage switch
    {
        GenerationStageKind.Outline => EpisodePromptBuilder.OutlineVersion,
        GenerationStageKind.ScenePlan => EpisodePromptBuilder.ScenePlanVersion,
        GenerationStageKind.SceneGeneration => EpisodePromptBuilder.SceneVersion,
        GenerationStageKind.Assembly => EpisodePromptBuilder.AssemblyVersion,
        GenerationStageKind.Plan => EpisodePromptBuilder.PlanVersion,
        GenerationStageKind.Draft => EpisodePromptBuilder.Version,
        _ => EpisodePromptBuilder.Version,
    };

    /// <summary>
    /// Throws when an artifact names a prompt version this build no longer has.
    /// </summary>
    /// <exception cref="InvalidDataException">The version is missing or unknown.</exception>
    public static void EnsureAvailable(string? version, string artifact)
    {
        if (!IsAvailable(version))
        {
            throw new InvalidDataException(
                $"{artifact} was produced by prompt version '{version ?? "(none)"}', "
                + "which is not available in this build.");
        }
    }

    /// <summary>
    /// Throws when a version is unknown or does not belong to the artifact's stage.
    /// </summary>
    /// <exception cref="InvalidDataException">The version is missing, unknown or for another stage.</exception>
    public static void EnsureAvailable(
        GenerationStageKind stage,
        string? version,
        string artifact)
    {
        EnsureAvailable(version, artifact);
        var expected = ForStage(stage);
        if (!string.Equals(version, expected, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"{artifact} names prompt version '{version}', but stage "
                + $"'{stage}' requires '{expected}'.");
        }
    }
}
