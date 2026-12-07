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
    /// Default tokens per word. English prose usually lands near 1.3, but a live
    /// Colibri scene needed more than 1.5 when the model kept writing to its cap;
    /// 2.0 leaves enough headroom for the requested scene length to finish.
    /// </summary>
    public const double DefaultTokensPerWord = 2.0;

    /// <summary>
    /// Output tokens reserved for the outline above the final episode's prose
    /// budget. The planning response also carries the scene beats, so it keeps
    /// the drafting budget plus this allowance.
    /// </summary>
    public const int PlanOutlineTokens = 512;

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

    /// <summary>
    /// The output budget for one scene, based on its planned word target. Returns
    /// null when the scene has no target, leaving the service default in place.
    /// </summary>
    public int? EstimateSceneMaxTokens(int? targetWords)
    {
        if (targetWords is not int words || words <= 0)
        {
            return null;
        }

        var tokens = Math.Ceiling(words * TokensPerWord);
        return tokens >= int.MaxValue ? int.MaxValue : (int)tokens;
    }

    /// <summary>
    /// The planning output budget: the episode prose budget plus an outline
    /// allowance, or <see langword="null"/> when the brief asks for no length.
    /// </summary>
    public int? EstimatePlanMaxTokens(EpisodeBrief brief)
    {
        ArgumentNullException.ThrowIfNull(brief);

        if (EstimateMaxTokens(brief) is not int draftTokens)
        {
            return null;
        }

        var tokens = (long)draftTokens + PlanOutlineTokens;
        return tokens >= int.MaxValue ? int.MaxValue : (int)tokens;
    }
}
