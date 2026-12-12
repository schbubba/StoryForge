namespace StoryForge.ShortDrama.Drafts;

/// <summary>
/// The fields a comparison needs from one stored draft, read without loading the
/// full record. Older records without request parameters remain readable.
/// </summary>
public sealed record DraftRecordSummary
{
    public required string Id { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required string Title { get; init; }

    /// <summary>Project scope; absent in flat drafts and records written before schema 6.</summary>
    public string? ProjectId { get; init; }

    /// <summary>Episode scope, when one was selected.</summary>
    public string? EpisodeId { get; init; }

    /// <summary>Artifact type; absent in records written before schema 7.</summary>
    public string? ArtifactType { get; init; }

    /// <summary>Own artifact family id; absent in flat drafts and before schema 8.</summary>
    public string? ArtifactId { get; init; }

    /// <summary>Own artifact version; absent in flat drafts and before schema 8.</summary>
    public int? ArtifactVersion { get; init; }

    /// <summary>Parent artifact id; absent when no lineage was recorded.</summary>
    public string? ParentArtifactId { get; init; }

    /// <summary>Parent artifact version; absent when no lineage was recorded.</summary>
    public int? ParentArtifactVersion { get; init; }

    public string? ProviderId { get; init; }

    public string? ModelId { get; init; }

    public required int WordCount { get; init; }

    public int? TargetWordCount { get; init; }

    public required bool LintPassed { get; init; }

    public int ErrorCount { get; init; }

    public int WarningCount { get; init; }

    public string? FinishReason { get; init; }

    public int? TotalTokens { get; init; }

    /// <summary>Estimated spend; null means pricing is unknown, never zero.</summary>
    public double? EstimatedCostUsd { get; init; }

    public string? PricingModel { get; init; }

    /// <summary>Requested output budget; absent in records written before schema 2.</summary>
    public int? MaxTokens { get; init; }

    /// <summary>Wall-clock generation time; absent in records written before schema 3.</summary>
    public double? DurationMs { get; init; }

    /// <summary>Time to the first text delta; absent in records written before schema 3.</summary>
    public double? FirstTokenMs { get; init; }

    public string? ProviderVersion { get; init; }

    public string? Backend { get; init; }

    public string? Device { get; init; }

    /// <summary>Human score, once the draft has been rated.</summary>
    public int? Rating { get; init; }

    public required string PromptVersion { get; init; }
}
