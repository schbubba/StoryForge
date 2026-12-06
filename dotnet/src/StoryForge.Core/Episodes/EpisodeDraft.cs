using InferencePlatform.Contracts.Models;

namespace StoryForge.Core.Episodes;

/// <summary>
/// One completed episode draft, together with the brief it came from and who
/// produced it.
/// </summary>
/// <remarks>
/// The brief is carried so a later quality evaluator can grade the draft
/// without reading application state. Provenance is recorded per draft because
/// the service chooses the provider and model server-side.
/// </remarks>
public sealed record EpisodeDraft
{
    public required EpisodeBrief Brief { get; init; }

    /// <summary>The generated episode text, exactly as streamed.</summary>
    public required string Text { get; init; }

    public required string ProviderId { get; init; }

    public required string ModelId { get; init; }

    /// <summary>Correlation id assigned by the inference service.</summary>
    public required string RequestId { get; init; }

    public required FinishReason FinishReason { get; init; }

    public TokenUsage? Usage { get; init; }

    /// <summary>Output budget sent with the request, when the brief implied one.</summary>
    public int? RequestedMaxTokens { get; init; }

    /// <summary>Sampling temperature sent with the request, when configured.</summary>
    public double? Temperature { get; init; }

    /// <summary>Sampling seed sent with the request, when configured.</summary>
    public int? Seed { get; init; }

    /// <summary>SHA-256 of the assembled prompt, lowercase hex.</summary>
    public string? PromptHash { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}
