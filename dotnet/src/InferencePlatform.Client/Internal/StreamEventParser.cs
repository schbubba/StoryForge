using System.Reflection;
using System.Text.Json;
using System.Text.Json.Serialization;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;

namespace InferencePlatform.Client.Internal;

/// <summary>
/// Parses the JSON payload of one SSE frame into an application-facing event.
/// </summary>
/// <remarks>
/// The <c>StreamEvent</c> schema cannot be generated: Kiota only emits models
/// reachable from JSON media types, and this schema is only published on
/// <c>text/event-stream</c>. The wire shape is therefore mirrored here and pinned
/// by the contract tests against <c>openapi.json</c>.
/// </remarks>
internal static class StreamEventParser
{
    private static readonly JsonSerializerOptions Options = new()
    {
        PropertyNameCaseInsensitive = false,
        NumberHandling = JsonNumberHandling.AllowReadingFromString,
    };

    public static InferenceStreamEvent Parse(SseFrame frame, string? fallbackRequestId)
    {
        StreamEventWire? wire;
        try
        {
            wire = JsonSerializer.Deserialize<StreamEventWire>(frame.Data, Options);
        }
        catch (JsonException ex)
        {
            throw new InferenceStreamException(
                "The inference stream contained a frame that is not valid StreamEvent JSON.",
                fallbackRequestId,
                innerException: ex);
        }

        if (wire is null || string.IsNullOrEmpty(wire.Type))
        {
            throw new InferenceStreamException(
                "The inference stream contained a frame without an event type.",
                fallbackRequestId);
        }

        var requestId = wire.RequestId;
        if (string.IsNullOrEmpty(requestId))
        {
            if (string.IsNullOrEmpty(fallbackRequestId))
            {
                throw new InferenceStreamException(
                    $"The inference stream frame '{wire.Type}' is missing 'request_id'.");
            }

            requestId = fallbackRequestId;
        }

        if (frame.EventName is { Length: > 0 } eventName && !string.Equals(eventName, wire.Type, StringComparison.Ordinal))
        {
            throw new InferenceStreamException(
                $"The inference stream announced event '{eventName}' but its payload is '{wire.Type}'.",
                requestId);
        }

        var kind = wire.Type switch
        {
            "metadata" => StreamEventKind.Metadata,
            "delta" => StreamEventKind.Delta,
            "done" => StreamEventKind.Done,
            "error" => StreamEventKind.Error,
            _ => throw new InferenceStreamException(
                $"The inference stream contained an unknown event type '{wire.Type}'.", requestId),
        };

        return new InferenceStreamEvent
        {
            Kind = kind,
            RequestId = requestId,
            ProviderId = wire.ProviderId,
            ModelId = wire.ModelId,
            Index = wire.Index ?? 0,
            Delta = wire.Delta ?? string.Empty,
            ReasoningDelta = wire.ReasoningDelta ?? string.Empty,
            Logprobs = wire.Logprobs is null
                ? Array.Empty<TokenLogprob>()
                : wire.Logprobs.Select(entry => new TokenLogprob
                {
                    Token = entry.Token ?? string.Empty,
                    Logprob = entry.Logprob ?? 0,
                    TopLogprobs = (entry.TopLogprobs ?? new List<LogprobAlternativeWire>())
                        .Select(alternative => new TokenAlternative
                        {
                            Token = alternative.Token ?? string.Empty,
                            Logprob = alternative.Logprob ?? 0,
                        }).ToArray(),
                }).ToArray(),
            FinishReason = wire.FinishReason is null ? null : ParseFinishReason(wire.FinishReason, requestId),
            Usage = wire.Usage is null
                ? null
                : new TokenUsage
                {
                    PromptTokens = wire.Usage.PromptTokens ?? 0,
                    CompletionTokens = wire.Usage.CompletionTokens ?? 0,
                    TotalTokens = wire.Usage.TotalTokens ?? 0,
                    EstimatedCostUsd = wire.Usage.EstimatedCostUsd,
                    PricingModel = wire.Usage.PricingModel,
                },
            Error = wire.Error is null ? null : ParseError(wire.Error, requestId),
            Metadata = wire.Metadata is null
                ? new Dictionary<string, JsonElement>()
                : wire.Metadata.ToDictionary(
                    pair => pair.Key,
                    pair => pair.Value.Clone(),
                    StringComparer.Ordinal),
            CreatedAt = wire.CreatedAt,
            ContractVersion = wire.ContractVersion ?? InferenceContract.Version,
        };
    }

    private static FinishReason ParseFinishReason(string value, string requestId) => value switch
    {
        "stop" => FinishReason.Stop,
        "length" => FinishReason.Length,
        "tool_calls" => FinishReason.ToolCalls,
        "content_filter" => FinishReason.ContentFilter,
        "error" => FinishReason.Error,
        "unknown" => FinishReason.Unknown,
        _ => throw new InferenceStreamException(
            $"The inference stream reported an unknown finish reason '{value}'.", requestId),
    };

    private static ServiceError ParseError(ErrorWire wire, string requestId)
    {
        if (string.IsNullOrEmpty(wire.Code) || string.IsNullOrEmpty(wire.Message))
        {
            throw new InferenceStreamException(
                "The inference stream reported an error frame without a code or message.", requestId);
        }

        return new ServiceError
        {
            Code = wire.Code,
            Message = wire.Message,
            ProviderId = wire.ProviderId,
            ModelId = wire.ModelId,
            Retryable = wire.Retryable ?? false,
            Details = wire.Details is null
                ? new Dictionary<string, JsonElement>()
                : wire.Details.ToDictionary(pair => pair.Key, pair => pair.Value.Clone(), StringComparer.Ordinal),
        };
    }

    /// <summary>
    /// Property names of the mirrored wire frame. The contract tests compare
    /// this set with the published <c>StreamEvent</c> schema so the mirror
    /// cannot drift silently.
    /// </summary>
    internal static IReadOnlyList<string> WirePropertyNames()
    {
        return typeof(StreamEventWire).GetProperties()
            .Select(property => property.GetCustomAttribute<JsonPropertyNameAttribute>()?.Name)
            .Where(name => name is not null)
            .Select(name => name!)
            .ToList();
    }

    private sealed class StreamEventWire
    {
        [JsonPropertyName("type")] public string? Type { get; init; }
        [JsonPropertyName("request_id")] public string? RequestId { get; init; }
        [JsonPropertyName("provider_id")] public string? ProviderId { get; init; }
        [JsonPropertyName("model_id")] public string? ModelId { get; init; }
        [JsonPropertyName("index")] public int? Index { get; init; }
        [JsonPropertyName("delta")] public string? Delta { get; init; }
        [JsonPropertyName("reasoning_delta")] public string? ReasoningDelta { get; init; }
        [JsonPropertyName("logprobs")] public List<LogprobWire>? Logprobs { get; init; }
        [JsonPropertyName("finish_reason")] public string? FinishReason { get; init; }
        [JsonPropertyName("usage")] public UsageWire? Usage { get; init; }
        [JsonPropertyName("metadata")] public Dictionary<string, JsonElement>? Metadata { get; init; }
        [JsonPropertyName("error")] public ErrorWire? Error { get; init; }
        [JsonPropertyName("created_at")] public DateTimeOffset? CreatedAt { get; init; }
        [JsonPropertyName("contract_version")] public string? ContractVersion { get; init; }
    }

    private sealed class UsageWire
    {
        [JsonPropertyName("prompt_tokens")] public int? PromptTokens { get; init; }
        [JsonPropertyName("completion_tokens")] public int? CompletionTokens { get; init; }
        [JsonPropertyName("total_tokens")] public int? TotalTokens { get; init; }
        [JsonPropertyName("estimated_cost_usd")] public double? EstimatedCostUsd { get; init; }
        [JsonPropertyName("pricing_model")] public string? PricingModel { get; init; }
    }

    private sealed class LogprobWire
    {
        [JsonPropertyName("token")] public string? Token { get; init; }
        [JsonPropertyName("logprob")] public double? Logprob { get; init; }
        [JsonPropertyName("top_logprobs")] public List<LogprobAlternativeWire>? TopLogprobs { get; init; }
    }

    private sealed class LogprobAlternativeWire
    {
        [JsonPropertyName("token")] public string? Token { get; init; }
        [JsonPropertyName("logprob")] public double? Logprob { get; init; }
    }

    private sealed class ErrorWire
    {
        [JsonPropertyName("code")] public string? Code { get; init; }
        [JsonPropertyName("message")] public string? Message { get; init; }
        [JsonPropertyName("provider_id")] public string? ProviderId { get; init; }
        [JsonPropertyName("model_id")] public string? ModelId { get; init; }
        [JsonPropertyName("retryable")] public bool? Retryable { get; init; }
        [JsonPropertyName("details")] public Dictionary<string, JsonElement>? Details { get; init; }
    }
}
