using InferencePlatform.Contracts.Models;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// One completed episode draft, together with the brief it came from and who
/// produced it.
/// </summary>
/// <remarks>
/// The brief is carried so a later quality evaluator can grade the draft
/// without reading application state. Provenance is recorded per draft because
/// the service chooses the provider and model server-side; the requested
/// selection is kept separately from the provider and model that actually ran.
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

    /// <summary>Provider requested by the caller, or null for service selection.</summary>
    public string? RequestedProviderId { get; init; }

    /// <summary>Model requested by the caller, or null for service selection.</summary>
    public string? RequestedModelId { get; init; }

    public required FinishReason FinishReason { get; init; }

    public TokenUsage? Usage { get; init; }

    /// <summary>Wall-clock time from request start to the completed frame, in milliseconds.</summary>
    public double? DurationMs { get; init; }

    /// <summary>Time from request start to the first non-empty text delta, in milliseconds.</summary>
    public double? FirstTokenMs { get; init; }

    /// <summary>Engine or provider version reported by the service, when known.</summary>
    public string? ProviderVersion { get; init; }

    /// <summary>Inference backend reported by the provider, when known.</summary>
    public string? Backend { get; init; }

    /// <summary>Device reported by the provider, when known.</summary>
    public string? Device { get; init; }

    /// <summary>Output budget sent with the request, when the brief implied one.</summary>
    public int? RequestedMaxTokens { get; init; }

    /// <summary>Character limit applied while assembling this draft.</summary>
    public int? MaxDraftCharacters { get; init; }

    /// <summary>Sampling temperature sent with the request, when configured.</summary>
    public double? Temperature { get; init; }

    /// <summary>Sampling seed sent with the request, when configured.</summary>
    public int? Seed { get; init; }

    /// <summary>SHA-256 of the assembled prompt, lowercase hex.</summary>
    public string? PromptHash { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }
}
