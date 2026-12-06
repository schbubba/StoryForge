namespace StoryForge.Core.Drafts;

/// <summary>
/// The fields a comparison needs from one stored draft, read without loading the
/// full record. Older records without request parameters remain readable.
/// </summary>
public sealed record DraftRecordSummary
{
    public required string Id { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required string Title { get; init; }

    /// <summary>Project selected for a project-scoped draft; absent in flat mode.</summary>
    public string? ProjectId { get; init; }

    /// <summary>Episode selected for a project-scoped draft, when one was chosen.</summary>
    public string? EpisodeId { get; init; }

    public string? ProviderId { get; init; }

    public string? ModelId { get; init; }

    public required int WordCount { get; init; }

    public int? TargetWordCount { get; init; }

    public required bool LintPassed { get; init; }

    public int ErrorCount { get; init; }

    public int WarningCount { get; init; }

    public string? FinishReason { get; init; }

    public int? TotalTokens { get; init; }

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
