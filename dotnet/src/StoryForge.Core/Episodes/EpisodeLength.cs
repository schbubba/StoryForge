namespace StoryForge.Core.Episodes;

/// <summary>
/// Requested length for one episode, in runtime or words. Either, both or
/// neither may be set; the prompt states whichever are present as guidance.
/// </summary>
public sealed record EpisodeLength
{
    public EpisodeLength(int? targetMinutes = null, int? targetWords = null)
    {
        if (targetMinutes.HasValue && targetMinutes.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetMinutes), targetMinutes, "TargetMinutes must be positive when set.");
        }

        if (targetWords.HasValue && targetWords.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetWords), targetWords, "TargetWords must be positive when set.");
        }

        TargetMinutes = targetMinutes;
        TargetWords = targetWords;
    }

    public int? TargetMinutes { get; }

    public int? TargetWords { get; }
}
