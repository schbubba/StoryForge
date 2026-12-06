namespace StoryForge.Core.Episodes;

/// <summary>
/// Settings that decide how much output to ask the model for.
/// </summary>
/// <remarks>
/// <see cref="EstimateMaxTokens"/> assumes <see cref="Validate"/> has been called.
/// The service rejects a budget above the chosen model's own output limit, which
/// is deliberate: shrinking it silently would produce the short drafts this
/// estimate exists to prevent.
/// </remarks>
public sealed record DraftingOptions
{
    /// <summary>
    /// Default tokens per word. English prose usually lands near 1.3; 1.5 leaves
    /// headroom so a draft is not cut off just under the requested runtime.
    /// </summary>
    public const double DefaultTokensPerWord = 1.5;

    public double TokensPerWord { get; set; } = DefaultTokensPerWord;

    /// <summary>Sampling temperature, or <see langword="null"/> for the provider default.</summary>
    public double? Temperature { get; set; }

    /// <summary>Sampling seed, or <see langword="null"/> for the provider default.</summary>
    public int? Seed { get; set; }

    /// <summary>Throws when a setting cannot be used.</summary>
    public void Validate()
    {
        if (!double.IsFinite(TokensPerWord) || TokensPerWord <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(TokensPerWord),
                TokensPerWord,
                "TokensPerWord must be a positive, finite number.");
        }

        if (Temperature is double temperature && (temperature is < 0 or > 2))
        {
            throw new ArgumentOutOfRangeException(
                nameof(Temperature),
                temperature,
                "Temperature must be between 0 and 2 when set.");
        }
    }

    /// <summary>
    /// The output budget implied by the brief's target length, or
    /// <see langword="null"/> when it asks for no particular length.
    /// </summary>
    public int? EstimateMaxTokens(EpisodeBrief brief)
    {
        ArgumentNullException.ThrowIfNull(brief);

        var words = brief.Length?.WordsAt(EpisodeLength.DefaultWordsPerMinute);
        if (words is null)
        {
            return null;
        }

        var tokens = Math.Ceiling(words.Value * TokensPerWord);
        return tokens >= int.MaxValue ? int.MaxValue : (int)tokens;
    }
}
