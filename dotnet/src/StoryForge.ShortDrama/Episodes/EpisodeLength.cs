namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// Requested length for one episode, in runtime or words. Either, both or
/// neither may be set; the prompt states whichever are present as guidance.
/// </summary>
public sealed record EpisodeLength
{
    /// <summary>
    /// Words per minute assumed when a brief gives only a runtime. An estimate,
    /// not a measured property of any model or voice; callers that need another
    /// rate pass their own.
    /// </summary>
    public const int DefaultWordsPerMinute = 140;

    /// <summary>
    /// Longest accepted runtime, one day. The bound keeps the converted word
    /// target inside <see cref="int"/> and inside <see cref="MaxWords"/> at the
    /// default rate.
    /// </summary>
    public const int MaxMinutes = 24 * 60;

    /// <summary>
    /// Largest accepted word target, explicit or converted: one day at
    /// <see cref="DefaultWordsPerMinute"/>.
    /// </summary>
    public const int MaxWords = MaxMinutes * DefaultWordsPerMinute;

    public EpisodeLength(int? targetMinutes = null, int? targetWords = null)
    {
        if (targetMinutes.HasValue && targetMinutes.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetMinutes), targetMinutes, "TargetMinutes must be positive when set.");
        }

        if (targetMinutes.HasValue && targetMinutes.Value > MaxMinutes)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetMinutes),
                targetMinutes,
                $"TargetMinutes must be {MaxMinutes} or less (24 hours) when set.");
        }

        if (targetWords.HasValue && targetWords.Value <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetWords), targetWords, "TargetWords must be positive when set.");
        }

        if (targetWords.HasValue && targetWords.Value > MaxWords)
        {
            throw new ArgumentOutOfRangeException(
                nameof(targetWords),
                targetWords,
                $"TargetWords must be {MaxWords} or less when set.");
        }

        TargetMinutes = targetMinutes;
        TargetWords = targetWords;
    }

    public int? TargetMinutes { get; }

    public int? TargetWords { get; }

    /// <summary>
    /// The word target this length implies: the explicit word count when given,
    /// otherwise the runtime converted at <paramref name="wordsPerMinute"/>, or
    /// <see langword="null"/> when neither is set.
    /// </summary>
    public int? WordsAt(int wordsPerMinute)
    {
        if (wordsPerMinute <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(wordsPerMinute), wordsPerMinute, "WordsPerMinute must be positive.");
        }

        if (TargetWords is int words)
        {
            return words;
        }

        if (TargetMinutes is not int minutes)
        {
            return null;
        }

        // Long first: a caller's rate can push the product past int even when the
        // runtime is at the supported maximum.
        var converted = (long)Math.Round(
            minutes * (double)wordsPerMinute, MidpointRounding.AwayFromZero);
        if (converted > MaxWords)
        {
            throw new ArgumentOutOfRangeException(
                nameof(wordsPerMinute),
                wordsPerMinute,
                $"At {wordsPerMinute} words per minute, {minutes} minutes gives "
                + $"{converted} words, above the supported maximum of {MaxWords}.");
        }

        return (int)converted;
    }
}
