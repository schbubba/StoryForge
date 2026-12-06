using InferencePlatform.Contracts.Models;
using StoryForge.Core.Episodes;

namespace StoryForge.Core.Drafts;

/// <summary>
/// Everything one drafting run produced, in a form that survives the process:
/// the brief, the final draft and its provenance, the lint result, which prompt
/// version produced it, and the attempts when a typed repair ran.
/// </summary>
public sealed record DraftRecord
{
    /// <summary>Version of this record shape, so old files stay readable.</summary>
    public const int CurrentSchemaVersion = 4;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    /// <summary>Identifier of this record; also the directory name.</summary>
    public required string Id { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    /// <summary>Prompt template version that produced the draft.</summary>
    public required string PromptVersion { get; init; }

    public required EpisodeBrief Brief { get; init; }

    public required EpisodeDraft Draft { get; init; }

    public required LintReport Lint { get; init; }

    /// <summary>
    /// Per-attempt provenance when one typed repair ran. Empty for runs that did
    /// not retry, including records written before attempts were recorded.
    /// </summary>
    public IReadOnlyList<DraftAttempt> Attempts { get; init; } = Array.Empty<DraftAttempt>();
}

/// <summary>Compact, text-free metadata for one completed drafting attempt.</summary>
public sealed record DraftAttempt
{
    /// <summary>One-based attempt number; the repair is attempt two.</summary>
    public required int Number { get; init; }

    /// <summary><c>initial</c> or <c>repair</c>.</summary>
    public required string Kind { get; init; }

    /// <summary>Prompt template version that produced this attempt.</summary>
    public required string PromptVersion { get; init; }

    public required string RequestId { get; init; }

    public required string ProviderId { get; init; }

    public required string ModelId { get; init; }

    public required FinishReason FinishReason { get; init; }

    public TokenUsage? Usage { get; init; }

    public string? PromptHash { get; init; }

    public required LintReport Lint { get; init; }
}
