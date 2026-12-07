using System.Text.Json;

namespace InferencePlatform.Contracts.Models;

/// <summary>One inference request, independent of any provider.</summary>
public sealed record InferenceRequest
{
    /// <summary>Conversation messages, oldest first.</summary>
    public IReadOnlyList<ChatMessage> Messages { get; init; } = Array.Empty<ChatMessage>();

    /// <summary>
    /// <c>model_id</c> or <c>provider_id:model_id</c>. Mutually exclusive with
    /// <see cref="Selection"/>; optional when exactly one model is resolvable.
    /// </summary>
    public string? Model { get; init; }

    public string? Provider { get; init; }

    public GenerationParameters Parameters { get; init; } = new();

    /// <summary>
    /// Server-side model selection criteria. Only valid when <see cref="Model"/> is unset;
    /// the service rejects the combination rather than silently ignoring one of them.
    /// </summary>
    public ModelSelectionCriteria? Selection { get; init; }

    public RequestExtensions? Extensions { get; init; }

    /// <summary>
    /// Correlation id. When omitted the service generates one and returns it in the
    /// response and the <c>x-request-id</c> header.
    /// </summary>
    public string? RequestId { get; init; }
}

/// <summary>One chat message.</summary>
public sealed record ChatMessage
{
    public required MessageRole Role { get; init; }
    public string? Content { get; init; }
    public string? Name { get; init; }
    public string? ToolCallId { get; init; }
    public IReadOnlyList<ToolCall> ToolCalls { get; init; } = Array.Empty<ToolCall>();
}

/// <summary>
/// Engine-agnostic generation parameters. Every field is optional; providers apply
/// their own defaults, and a parameter a provider cannot honour is rejected rather
/// than dropped.
/// </summary>
public sealed record GenerationParameters
{
    /// <summary>0.0–2.0.</summary>
    public double? Temperature { get; init; }

    /// <summary>Greater than 0.0 and at most 1.0.</summary>
    public double? TopP { get; init; }

    /// <summary>Zero or greater.</summary>
    public int? TopK { get; init; }

    /// <summary>One or greater.</summary>
    public int? MaxTokens { get; init; }

    /// <summary>At most 64 distinct stop sequences.</summary>
    public IReadOnlyList<string> Stop { get; init; } = Array.Empty<string>();

    public int? Seed { get; init; }

    /// <summary>-2.0–2.0.</summary>
    public double? PresencePenalty { get; init; }

    /// <summary>-2.0–2.0.</summary>
    public double? FrequencyPenalty { get; init; }

    public ResponseFormat? ResponseFormat { get; init; }

    public IReadOnlyList<ToolDefinition> Tools { get; init; } = Array.Empty<ToolDefinition>();

    public ToolChoice ToolChoice { get; init; } = ToolChoice.Auto;

    /// <summary>Surface separate reasoning text; off by default.</summary>
    public bool IncludeReasoning { get; init; }

    /// <summary>Surface token log probabilities; off by default.</summary>
    public bool IncludeLogprobs { get; init; }

    /// <summary>Alternatives per token, 0–8; requires <see cref="IncludeLogprobs"/>.</summary>
    public int TopLogprobs { get; init; }
}

/// <summary>Filter-and-rank criteria for server-side model selection.</summary>
public sealed record ModelSelectionCriteria
{
    public IReadOnlyList<Capability> RequiredCapabilities { get; init; } = Array.Empty<Capability>();

    public int? MinContextWindow { get; init; }

    public IReadOnlyList<string> PreferredModels { get; init; } = Array.Empty<string>();

    public IReadOnlyList<string> PreferredProviders { get; init; } = Array.Empty<string>();

    /// <summary>Soft locality preference; non-matching providers remain eligible.</summary>
    public Locality? PreferredLocality { get; init; }

    /// <summary>Hard locality constraint; non-matching providers are excluded.</summary>
    public Locality? RequiredLocality { get; init; }

    /// <summary>Skip providers whose health check does not report them available.</summary>
    public bool RequireProviderAvailability { get; init; } = true;

    /// <summary>Skip models whose known memory requirement exceeds known free memory.</summary>
    public bool RequireHardwareFit { get; init; } = true;

    public long? MaxModelSizeBytes { get; init; }

    /// <summary>Allow selecting a model that is not resident yet, if the provider can load it.</summary>
    public bool AllowLoading { get; init; } = true;

    /// <summary>Ranking objective; balanced preserves the original scoring.</summary>
    public SelectionObjective Objective { get; init; } = SelectionObjective.Balanced;

    /// <summary>Caller-supplied measurements, keyed by model or provider:model.</summary>
    public IReadOnlyDictionary<string, ModelScore> ModelScores { get; init; } =
        new Dictionary<string, ModelScore>();

    /// <summary>Quality floor for the quality objective; unscored models are excluded.</summary>
    public double? MinQualityScore { get; init; }
}

/// <summary>Measured model quality, price and latency supplied by the caller.</summary>
public sealed record ModelScore
{
    public double? Quality { get; init; }
    public double? InputCostPerMillion { get; init; }
    public double? OutputCostPerMillion { get; init; }
    public double? LatencyMs { get; init; }
}

/// <summary>Explicitly recognised request extensions.</summary>
/// <remarks>Unknown keys are rejected by the service, so a value cannot be lost silently.</remarks>
public sealed record RequestExtensions
{
    public string? TraceId { get; init; }
}

/// <summary>Requested response shape.</summary>
public sealed record ResponseFormat
{
    public ResponseFormatType Type { get; init; } = ResponseFormatType.Text;

    /// <summary>JSON Schema used when <see cref="Type"/> is <see cref="ResponseFormatType.JsonSchema"/>.</summary>
    public JsonElement? JsonSchema { get; init; }
}

/// <summary>A tool the model may call, expressed as a JSON Schema function.</summary>
public sealed record ToolDefinition
{
    public required string Name { get; init; }
    public string? Description { get; init; }

    /// <summary>JSON Schema object for the tool's arguments; omitted means the service default.</summary>
    public JsonElement? Parameters { get; init; }
}

/// <summary>A tool call returned by the model.</summary>
public sealed record ToolCall
{
    public required string Id { get; init; }
    public required string Name { get; init; }

    /// <summary>Decoded arguments, when the provider returned valid JSON.</summary>
    public JsonElement? Arguments { get; init; }

    /// <summary>
    /// Raw arguments when the provider returned something that is not valid JSON.
    /// Set instead of <see cref="Arguments"/>, never alongside it, so malformed
    /// output stays visible.
    /// </summary>
    public string? RawArguments { get; init; }
}

/// <summary>A completed inference response.</summary>
public sealed record InferenceResult
{
    public required string RequestId { get; init; }
    public required string ProviderId { get; init; }
    public required string ModelId { get; init; }
    public required InferenceOutput Output { get; init; }
    public required FinishReason FinishReason { get; init; }
    public required TokenUsage Usage { get; init; }
    public double? LatencyMs { get; init; }
    public DateTimeOffset? CreatedAt { get; init; }
    public required string ContractVersion { get; init; }
    public IReadOnlyDictionary<string, JsonElement> Metadata { get; init; } =
        new Dictionary<string, JsonElement>();
}

/// <summary>Generated content plus any structured or tool-call output.</summary>
public sealed record InferenceOutput
{
    public string Text { get; init; } = string.Empty;

    /// <summary>Structured output as returned by the service, preserved verbatim.</summary>
    public JsonElement? Structured { get; init; }

    public IReadOnlyList<ToolCall> ToolCalls { get; init; } = Array.Empty<ToolCall>();

    /// <summary>Provider reasoning, separate from user-visible text.</summary>
    public string? Reasoning { get; init; }

    public IReadOnlyList<TokenLogprob>? Logprobs { get; init; }
}

/// <summary>One generated token's log probability and bounded alternatives.</summary>
public sealed record TokenLogprob
{
    public required string Token { get; init; }
    public double Logprob { get; init; }
    public IReadOnlyList<TokenAlternative> TopLogprobs { get; init; } =
        Array.Empty<TokenAlternative>();
}

public sealed record TokenAlternative
{
    public required string Token { get; init; }
    public double Logprob { get; init; }
}

/// <summary>Token accounting for one request.</summary>
public sealed record TokenUsage
{
    public int PromptTokens { get; init; }
    public int CompletionTokens { get; init; }
    public int TotalTokens { get; init; }

    /// <summary>Estimated spend when the service had a configured price; otherwise null.</summary>
    public double? EstimatedCostUsd { get; init; }

    /// <summary>The pricing entry the service matched, if any.</summary>
    public string? PricingModel { get; init; }
}
