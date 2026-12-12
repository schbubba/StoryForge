namespace StoryForge.ShortDrama.Story;

/// <summary>Where a resolved character state came from.</summary>
public enum CharacterStateOrigin
{
    /// <summary>The state stored for the exact episode and scene requested.</summary>
    Exact,

    /// <summary>The state stored for the nearest lower scene in the episode.</summary>
    EarlierScene,

    /// <summary>The state stored for the whole episode.</summary>
    WholeEpisode,
}
