using System.Text.Json;

namespace InferencePlatform.Contracts.Models;

/// <summary>
/// The normalised error envelope returned by the service.
/// </summary>
/// <remarks>
/// Provider diagnostics stay in the service's logs; this is the stable, safe part.
/// Unknown detail keys are preserved as raw JSON so a newer service is not lossy.
/// </remarks>
public sealed record ServiceError
{
    public required string Code { get; init; }
    public required string Message { get; init; }
    public string? ProviderId { get; init; }
    public string? ModelId { get; init; }
    public bool Retryable { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Details { get; init; } =
        new Dictionary<string, JsonElement>();
}

/// <summary>One Server-Sent Event frame of a streaming inference response.</summary>
public sealed record InferenceStreamEvent
{
    public required StreamEventKind Kind { get; init; }
    public required string RequestId { get; init; }
    public string? ProviderId { get; init; }
    public string? ModelId { get; init; }

    /// <summary>Zero-based index within the stream.</summary>
    public int Index { get; init; }

    /// <summary>Text produced by this frame; empty for non-delta frames.</summary>
    public string Delta { get; init; } = string.Empty;

    /// <summary>Separate reasoning delta, when requested.</summary>
    public string ReasoningDelta { get; init; } = string.Empty;

    public IReadOnlyList<TokenLogprob> Logprobs { get; init; } =
        Array.Empty<TokenLogprob>();

    /// <summary>Set on the terminal <see cref="StreamEventKind.Done"/> frame.</summary>
    public FinishReason? FinishReason { get; init; }

    /// <summary>Token usage, when the provider reported it on the terminal frame.</summary>
    public TokenUsage? Usage { get; init; }

    /// <summary>Set on the terminal <see cref="StreamEventKind.Error"/> frame.</summary>
    public ServiceError? Error { get; init; }

    /// <summary>
    /// Provider selection and provenance keys from the metadata frame; empty on
    /// the other frames.
    /// </summary>
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; init; } =
        new Dictionary<string, JsonElement>();

    public DateTimeOffset? CreatedAt { get; init; }
    public required string ContractVersion { get; init; }
}
