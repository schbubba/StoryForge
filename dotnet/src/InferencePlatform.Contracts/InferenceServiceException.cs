using System.Text.Json;
using InferencePlatform.Contracts.Models;

namespace InferencePlatform.Contracts;

/// <summary>
/// A failure reported by the inference service, or an unusable response from it.
/// </summary>
/// <remarks>
/// The service's normalised envelope is preserved field by field. Nothing is
/// retried implicitly, and no partial success is represented by this type.
/// </remarks>
public class InferenceServiceException : Exception
{
    internal InferenceServiceException(
        string message,
        ServiceError? error = null,
        int? statusCode = null,
        string? requestId = null,
        TimeSpan? retryAfter = null,
        string? responseSnippet = null,
        Exception? innerException = null)
        : base(message, innerException)
    {
        Error = error;
        StatusCode = statusCode;
        ErrorCode = error?.Code;
        ProviderId = error?.ProviderId;
        ModelId = error?.ModelId;
        Retryable = error?.Retryable ?? false;
        Details = error?.Details ?? new Dictionary<string, JsonElement>();
        RequestId = requestId;
        RetryAfter = retryAfter;
        ResponseSnippet = responseSnippet;
    }

    /// <summary>Service error envelope, when one was returned.</summary>
    public ServiceError? Error { get; }

    /// <summary>HTTP status of the failed response, when the failure came from a response.</summary>
    public int? StatusCode { get; }

    /// <summary>Stable service error code, for example <c>model_not_found</c>.</summary>
    public string? ErrorCode { get; }

    public string? ProviderId { get; }

    public string? ModelId { get; }

    /// <summary>Whether the service considers the same request worth retrying.</summary>
    public bool Retryable { get; }

    /// <summary>Per-request detail map published by the service (already redacted server-side).</summary>
    public IReadOnlyDictionary<string, JsonElement> Details { get; }

    /// <summary>Correlation id, when the service returned one.</summary>
    public string? RequestId { get; }

    /// <summary>Delay requested by <c>Retry-After</c>, when present.</summary>
    public TimeSpan? RetryAfter { get; }

    /// <summary>
    /// Bounded excerpt of an unparseable error body. Never logged by the client,
    /// and never populated when the service returned its normalised envelope.
    /// </summary>
    public string? ResponseSnippet { get; }
}

/// <summary>
/// A streaming inference request that did not complete.
/// </summary>
/// <remarks>
/// Raised for a terminal <c>error</c> event, for a stream that closed before any
/// terminal event, for an idle timeout, and for a frame that violates the
/// published stream contract. A caller that receives this never received a
/// successful completion.
/// </remarks>
public sealed class InferenceStreamException : InferenceServiceException
{
    internal InferenceStreamException(
        string message,
        string? requestId = null,
        ServiceError? error = null,
        Exception? innerException = null)
        : base(message, error, statusCode: null, requestId: requestId, innerException: innerException)
    {
    }
}

/// <summary>Values that identify the wire contract this client was built against.</summary>
public static class InferenceContract
{
    /// <summary>OpenAPI <c>info.version</c> and the <c>contract_version</c> echoed by responses.</summary>
    public const string Version = "1.0.0";
}
