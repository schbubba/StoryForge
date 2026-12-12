namespace StoryForge.ShortDrama.Episodes;

/// <summary>Text conventions shared by the prompt and the lint.</summary>
public static class EpisodeFormat
{
    /// <summary>
    /// A line containing only this marks a scene break, so scene count is
    /// verifiable rather than guessed from prose.
    /// </summary>
    public const string SceneDivider = "***";
}
