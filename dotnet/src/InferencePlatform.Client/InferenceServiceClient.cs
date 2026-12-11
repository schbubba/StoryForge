using System.Net;
using System.Net.Http.Headers;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using InferencePlatform.Client.Internal;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using InferencePlatform.Generated;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Microsoft.Kiota.Abstractions;
using Microsoft.Kiota.Abstractions.Authentication;
using Microsoft.Kiota.Abstractions.Serialization;
using Microsoft.Kiota.Http.HttpClientLibrary;
using G = InferencePlatform.Generated.Models;

namespace InferencePlatform.Client;

/// <summary>
/// HTTP implementation of <see cref="IInferenceServiceClient"/>.
/// </summary>
/// <remarks>
/// <para>
/// Request URLs, query parameters, headers and request bodies come from the
/// Kiota-generated client, so the wire shape is defined by the published
/// OpenAPI document rather than by hand. Execution uses a small transport
/// instead of Kiota's request adapter because this client promises timing and
/// termination behaviour the adapter does not express:
/// </para>
/// <list type="bullet">
///   <item>a non-streaming call has one budget covering the body read, while a
///   stream has an idle budget between frames; the adapter only knows
///   <c>HttpClient.Timeout</c>, which stops at the headers once the body is read
///   incrementally;</item>
///   <item>iteration ends only after a terminal event, so an idle or truncated
///   stream fails rather than looking complete;</item>
///   <item>a malformed success body is reported with its status and a bounded
///   excerpt, not as a generic deserialisation failure.</item>
/// </list>
/// <para>
/// Neither of the usual assumptions about the adapter applies here: for a
/// <c>Stream</c> response it sends with <c>ResponseHeadersRead</c> and returns the
/// live stream, and for declared error statuses it throws the generated
/// <c>ErrorResponse</c> envelope. Neither is a reason for this transport.
/// </para>
/// <para>No prompt or generated content is logged.</para>
/// </remarks>
public sealed class InferenceServiceClient : IInferenceServiceClient
{
    private const string EventStreamContentType = "text/event-stream";
    private const string RequestIdHeader = "x-request-id";

    private readonly HttpClient _http;
    private readonly InferenceServiceOptions _options;
    private readonly ILogger<InferenceServiceClient> _logger;
    private readonly InferenceApiClient _api;
    private readonly string _baseUrl;

    public InferenceServiceClient(
        HttpClient httpClient,
        InferenceServiceOptions options,
        ILogger<InferenceServiceClient>? logger = null)
    {
        ArgumentNullException.ThrowIfNull(httpClient);
        ArgumentNullException.ThrowIfNull(options);
        options.Validate();

        _http = httpClient;
        _options = options;
        _logger = logger ?? NullLogger<InferenceServiceClient>.Instance;

        _baseUrl = options.BaseAddress.GetLeftPart(UriPartial.Path).TrimEnd('/');
        // The generated client registers Kiota's JSON serializer and deserializer,
        // which the projections below rely on.
        _api = new InferenceApiClient(new HttpClientRequestAdapter(
            new AnonymousAuthenticationProvider(),
            httpClient: httpClient)
        {
            BaseUrl = _baseUrl,
        });
    }

    public async Task<ServiceHealth> GetHealthAsync(CancellationToken cancellationToken = default)
    {
        var request = _api.V1.Health.ToGetRequestInformation();
        // 503 is the service's documented way of reporting that it is unhealthy;
        // the diagnostic body is the answer, not a transport failure.
        var model = await GetJsonAsync<G.ServiceHealthResponse>(
            request,
            "get health",
            cancellationToken,
            HttpStatusCode.ServiceUnavailable).ConfigureAwait(false);
        return WireMapper.ToContract(model);
    }

    public async Task<IReadOnlyList<ProviderDescriptor>> ListProvidersAsync(
        CancellationToken cancellationToken = default)
    {
        var request = _api.V1.Providers.ToGetRequestInformation();
        var model = await GetJsonAsync<G.ProviderListResponse>(
            request, "list providers", cancellationToken).ConfigureAwait(false);
        return WireMapper.ToContract(model);
    }

    public async Task<ProviderDescriptor> GetProviderAsync(
        string providerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

        var request = _api.V1.Providers[providerId].ToGetRequestInformation();
        var model = await GetJsonAsync<G.ProviderInfo>(
            request, "get provider", cancellationToken).ConfigureAwait(false);
        return WireMapper.ToContract(model);
    }

    public async Task<IReadOnlyList<ModelDescriptor>> ListModelsAsync(
        string? providerId = null,
        bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        var request = _api.V1.Models.ToGetRequestInformation(configuration =>
        {
            configuration.QueryParameters.ProviderId = providerId;
            configuration.QueryParameters.Refresh = refresh;
        });
        var model = await GetJsonAsync<G.ModelListResponse>(
            request, "list models", cancellationToken).ConfigureAwait(false);
        return WireMapper.ToContract(model);
    }

    public async Task<IReadOnlyList<ModelDescriptor>> ListProviderModelsAsync(
        string providerId,
        bool refresh = false,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);

        var request = _api.V1.Providers[providerId].Models.ToGetRequestInformation(configuration =>
            configuration.QueryParameters.Refresh = refresh);
        var model = await GetJsonAsync<G.ModelListResponse>(
            request, "list provider models", cancellationToken).ConfigureAwait(false);
        return WireMapper.ToContract(model);
    }

    public async Task<ModelDescriptor> GetModelAsync(
        string modelId,
        string? providerId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);

        var request = _api.V1.Models[modelId].ToGetRequestInformation(configuration =>
            configuration.QueryParameters.Provider = providerId);
        var model = await GetJsonAsync<G.ModelInfo>(
            request, "get model", cancellationToken).ConfigureAwait(false);
        return WireMapper.ToContract(model);
    }

    public async Task<ModelDescriptor> LoadModelAsync(
        string providerId,
        string modelId,
        ModelLoadOptions? options = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);

        var request = _api.V1.Providers[providerId].Models[modelId].Load
            .ToPostRequestInformation(WireMapper.ToWire(options));
        var model = await GetJsonAsync<G.ModelInfo>(
            request, "load model", cancellationToken).ConfigureAwait(false);
        return WireMapper.ToContract(model);
    }

    public async Task UnloadModelAsync(
        string providerId,
        string modelId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);

        var request = _api.V1.Providers[providerId].Models[modelId].Unload
            .ToPostRequestInformation();
        using var timeout = CreateTimeout(_options.RequestTimeout, cancellationToken);
        using var response = await SendCoreAsync(
            request, "unload model", timeout.Token, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateExceptionAsync(
                response, "unload model", timeout.Token, cancellationToken).ConfigureAwait(false);
        }
    }

    public async Task<CapabilityReport> GetCapabilitiesAsync(
        CancellationToken cancellationToken = default)
    {
        var request = _api.V1.Capabilities.ToGetRequestInformation();
        var model = await GetJsonAsync<G.CapabilityReport>(
            request, "get capabilities", cancellationToken).ConfigureAwait(false);
        return WireMapper.ToContract(model);
    }

    public async Task<InferenceResult> InferAsync(
        InferenceRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var information = _api.V1.Inference.ToPostRequestInformation(WireMapper.ToWire(request));
        var model = await GetJsonAsync<G.InferenceResponse>(
            information, "infer", cancellationToken).ConfigureAwait(false);
        var result = WireMapper.ToContract(model);

        _logger.LogInformation(
            "Inference completed: request={RequestId} provider={ProviderId} model={ModelId} finish={FinishReason} tokens={TotalTokens}",
            result.RequestId,
            result.ProviderId,
            result.ModelId,
            result.FinishReason,
            result.Usage.TotalTokens);

        return result;
    }

    public async IAsyncEnumerable<InferenceStreamEvent> StreamAsync(
        InferenceRequest request,
        [EnumeratorCancellation] CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var information = _api.V1.Inference.Stream.ToPostRequestInformation(WireMapper.ToWire(request));

        HttpResponseMessage response;
        using (var connectTimeout = CreateTimeout(_options.RequestTimeout, cancellationToken))
        {
            response = await SendCoreAsync(
                information, "stream inference", connectTimeout.Token, cancellationToken)
                .ConfigureAwait(false);
        }

        using (response)
        {
            if (!response.IsSuccessStatusCode)
            {
                // The connect budget is spent, so the error body gets a fresh one.
                // A server that stalls here must not hang the caller.
                using var bodyTimeout = CreateTimeout(_options.RequestTimeout, cancellationToken);
                var body = await ReadBodyBoundedAsync(
                        response, "stream inference", "error body",
                        bodyTimeout.Token, cancellationToken)
                    .ConfigureAwait(false);
                throw await CreateExceptionAsync(
                        response, "stream inference", body, cancellationToken)
                    .ConfigureAwait(false);
            }

            var mediaType = response.Content.Headers.ContentType?.MediaType;
            if (!string.Equals(mediaType, EventStreamContentType, StringComparison.OrdinalIgnoreCase))
            {
                using var bodyTimeout = CreateTimeout(_options.RequestTimeout, cancellationToken);
                var body = await ReadBodyBoundedAsync(
                        response, "stream inference", "body",
                        bodyTimeout.Token, cancellationToken)
                    .ConfigureAwait(false);
                throw new InferenceServiceException(
                    $"The inference service returned '{mediaType ?? "no content type"}' for 'stream inference'; "
                    + $"the contract requires '{EventStreamContentType}'.",
                    statusCode: (int)response.StatusCode,
                    requestId: ReadHeader(response),
                    responseSnippet: Truncate(body));
            }

            string? requestId = ReadHeader(response);
            await using var stream = await response.Content
                .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
            using var reader = new StreamReader(stream, Encoding.UTF8, detectEncodingFromByteOrderMarks: false);
            var sse = new SseReader(reader);

            _logger.LogDebug(
                "Inference stream opened: request={RequestId}", requestId ?? "(server generated)");

            while (true)
            {
                SseFrame? frame;
                using (var idleTimeout = CreateTimeout(_options.StreamIdleTimeout, cancellationToken))
                {
                    try
                    {
                        frame = await sse.ReadFrameAsync(idleTimeout.Token).ConfigureAwait(false);
                    }
                    catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
                    {
                        throw new InferenceStreamException(
                            $"The inference stream was idle for {_options.StreamIdleTimeout} and was abandoned.",
                            requestId);
                    }
                }

                if (frame is null)
                {
                    // Closing the connection is not completion: only a terminal event is.
                    throw new InferenceStreamException(
                        "The inference stream ended before a terminal 'done' or 'error' event; "
                        + "the generation was not reported as complete.",
                        requestId);
                }

                var streamEvent = StreamEventParser.Parse(frame, requestId);
                requestId = streamEvent.RequestId;

                if (streamEvent.Kind == StreamEventKind.Done)
                {
                    _logger.LogInformation(
                        "Inference stream completed: request={RequestId} finish={FinishReason} tokens={TotalTokens}",
                        streamEvent.RequestId,
                        streamEvent.FinishReason,
                        streamEvent.Usage?.TotalTokens ?? 0);
                    yield return streamEvent;
                    yield break;
                }

                if (streamEvent.Kind == StreamEventKind.Error)
                {
                    _logger.LogWarning(
                        "Inference stream failed: request={RequestId} code={ErrorCode} retryable={Retryable}",
                        streamEvent.RequestId,
                        streamEvent.Error?.Code,
                        streamEvent.Error?.Retryable);
                    yield return streamEvent;
                    throw new InferenceStreamException(
                        streamEvent.Error is null
                            ? "The inference stream reported an error."
                            : $"The inference stream reported '{streamEvent.Error.Code}': {streamEvent.Error.Message}",
                        streamEvent.RequestId,
                        streamEvent.Error);
                }

                yield return streamEvent;
            }
        }
    }

    public async Task<MediaGenerationResult> GenerateMediaAsync(
        MediaGenerationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        var information = _api.V1.Media.Generate
            .ToPostRequestInformation(WireMapper.ToWire(request));
        var model = await GetJsonAsync<G.MediaResponse>(
            information,
            "generate media",
            cancellationToken,
            guard: RequireMediaFields).ConfigureAwait(false);
        var result = WireMapper.ToContract(model);

        _logger.LogInformation(
            "Media generated: request={RequestId} engine={EngineId} modality={Modality} artifacts={ArtifactCount}",
            result.RequestId,
            result.Provenance.EngineId,
            result.Modality,
            result.Artifacts.Count);

        return result;
    }

    public async Task<string> GetMetricsAsync(CancellationToken cancellationToken = default)
    {
        var request = _api.V1.Metrics.ToGetRequestInformation();
        using var timeout = CreateTimeout(_options.RequestTimeout, cancellationToken);
        using var response = await SendCoreAsync(
            request, "get metrics", timeout.Token, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw await CreateExceptionAsync(
                response, "get metrics", timeout.Token, cancellationToken).ConfigureAwait(false);
        }

        return await ReadBodyBoundedAsync(
                response, "get metrics", "body", timeout.Token, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<T> GetJsonAsync<T>(
        RequestInformation information,
        string operation,
        CancellationToken cancellationToken,
        HttpStatusCode? acceptedStatus = null,
        Action<JsonElement>? guard = null)
        where T : IParsable
    {
        using var timeout = CreateTimeout(_options.RequestTimeout, cancellationToken);
        using var response = await SendCoreAsync(
            information, operation, timeout.Token, cancellationToken).ConfigureAwait(false);
        if (!response.IsSuccessStatusCode && response.StatusCode != acceptedStatus)
        {
            throw await CreateExceptionAsync(
                response, operation, timeout.Token, cancellationToken).ConfigureAwait(false);
        }

        var body = await ReadBodyBoundedBytesAsync(
                response, operation, "body", timeout.Token, cancellationToken)
            .ConfigureAwait(false);
        return await DeserializeAsync<T>(response, operation, body, cancellationToken, guard)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// A media response must name its status and where it ran. The generated model
    /// defaults both, so an absent field would read as a succeeded local result;
    /// the guard checks the received JSON instead of the filled-in defaults.
    /// </summary>
    private static void RequireMediaFields(JsonElement response)
    {
        if (response.ValueKind != JsonValueKind.Object)
        {
            throw new InferenceServiceException("The media response is not a JSON object.");
        }

        if (!response.TryGetProperty("status", out var status)
            || status.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(status.GetString()))
        {
            throw new InferenceServiceException(
                "The media response is missing 'status'; a result is never assumed to "
                + "have succeeded.");
        }

        if (!response.TryGetProperty("provenance", out var provenance)
            || provenance.ValueKind != JsonValueKind.Object
            || !provenance.TryGetProperty("execution", out var execution)
            || execution.ValueKind != JsonValueKind.String
            || string.IsNullOrWhiteSpace(execution.GetString()))
        {
            throw new InferenceServiceException(
                "The media response is missing 'provenance.execution'.");
        }
    }

    private async Task<HttpResponseMessage> SendCoreAsync(
        RequestInformation information,
        string operation,
        CancellationToken cancellationToken,
        CancellationToken callerToken)
    {
        // `cancellationToken` is the linked request timeout; `callerToken` is the
        // operator's token. A timeout does not cancel the caller token, so only
        // the caller token can turn a cancellation into a user abort.
        // Kiota's request adapter normally injects the base URL into the request
        // before resolving the URI; without this the generated builders cannot
        // build an absolute address.
        information.PathParameters["baseurl"] = _baseUrl;

        using var message = new HttpRequestMessage(new HttpMethod(information.HttpMethod.ToString()), information.URI);
        if (information.Content is not null)
        {
            // Kiota's RequestInformation carries the serialised body as a stream;
            // wrapping it here is what its own adapter does.
            message.Content = new StreamContent(information.Content);
        }

        foreach (var header in information.Headers)
        {
            if (!message.Headers.TryAddWithoutValidation(header.Key, header.Value))
            {
                message.Content?.Headers.TryAddWithoutValidation(header.Key, header.Value);
            }
        }

        if (!string.IsNullOrWhiteSpace(_options.BearerToken))
        {
            message.Headers.Authorization =
                new AuthenticationHeaderValue("Bearer", _options.BearerToken);
        }

        try
        {
            // Always stream the response: a non-streaming call reads the body
            // explicitly, and buffering here would break SSE.
            var response = await _http
                .SendAsync(message, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
                .ConfigureAwait(false);
            _logger.LogDebug(
                "Inference service {Operation} returned {StatusCode}",
                operation,
                (int)response.StatusCode);
            return response;
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The inference service did not answer '{operation}' within {_options.RequestTimeout}.");
        }
    }

    private static async Task<T> DeserializeAsync<T>(
        HttpResponseMessage response,
        string operation,
        byte[] body,
        CancellationToken cancellationToken,
        Action<JsonElement>? guard = null)
        where T : IParsable
    {
        if (body.Length == 0)
        {
            throw EmptyBody(response, operation);
        }

        try
        {
            if (guard is not null)
            {
                using var document = JsonDocument.Parse(body);
                guard(document.RootElement);
            }

            await using var stream = new MemoryStream(body, writable: false);
            return await KiotaJsonSerializer.DeserializeAsync<T>(stream, cancellationToken).ConfigureAwait(false)
                ?? throw EmptyBody(response, operation);
        }
        catch (Exception ex) when (ex is JsonException or FormatException or InvalidOperationException)
        {
            throw new InferenceServiceException(
                $"The inference service returned a body that does not match the {InferenceContract.Version} "
                + $"contract for '{operation}'.",
                statusCode: (int)response.StatusCode,
                requestId: ReadHeader(response),
                responseSnippet: Snippet(body),
                innerException: ex);
        }
    }

    /// <summary>
    /// The start of a body for a diagnostic snippet. Only the first few kilobytes
    /// are decoded, so a large body does not become a large string to keep 512
    /// characters.
    /// </summary>
    private static string? Snippet(byte[] body)
    {
        const int limit = 2048;
        return Truncate(Encoding.UTF8.GetString(body, 0, Math.Min(body.Length, limit)));
    }

    private static InferenceServiceException EmptyBody(HttpResponseMessage response, string operation) =>
        new(
            $"The inference service returned an empty body for '{operation}'.",
            statusCode: (int)response.StatusCode,
            requestId: ReadHeader(response));

    /// <summary>
    /// Reads a response body after the headers arrived, under the caller's
    /// request budget and the same size limit as every other body, and reports a
    /// stall as a timeout rather than hanging.
    /// </summary>
    private async Task<string> ReadBodyBoundedAsync(
        HttpResponseMessage response,
        string operation,
        string what,
        CancellationToken timeoutToken,
        CancellationToken callerToken) =>
        Encoding.UTF8.GetString(
            await ReadBodyBoundedBytesAsync(
                    response, operation, what, timeoutToken, callerToken)
                .ConfigureAwait(false));

    private async Task<byte[]> ReadBodyBoundedBytesAsync(
        HttpResponseMessage response,
        string operation,
        string what,
        CancellationToken timeoutToken,
        CancellationToken callerToken)
    {
        try
        {
            return await ReadBodyAsync(response, operation, timeoutToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!callerToken.IsCancellationRequested)
        {
            throw new TimeoutException(
                $"The inference service did not send the {what} for '{operation}' "
                + $"within {_options.RequestTimeout}.");
        }
    }

    private async Task<InferenceServiceException> CreateExceptionAsync(
        HttpResponseMessage message,
        string operation,
        CancellationToken timeoutToken,
        CancellationToken callerToken)
    {
        var body = await ReadBodyBoundedAsync(
                message, operation, "error body", timeoutToken, callerToken)
            .ConfigureAwait(false);
        return await CreateExceptionAsync(message, operation, body, callerToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Reads a response body as a bounded stream. The whole body is buffered only
    /// after it fits the configured limit, so a misconfigured or hostile service
    /// cannot exhaust memory with a success or an error response.
    /// </summary>
    /// <exception cref="InferenceServiceException">The body is larger than the limit.</exception>
    private async Task<byte[]> ReadBodyAsync(
        HttpResponseMessage response,
        string operation,
        CancellationToken cancellationToken)
    {
        var limit = _options.MaxResponseBodyBytes;
        if (response.Content.Headers.ContentLength is long declared && declared > limit)
        {
            throw BodyTooLarge(response, operation, limit);
        }

        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken).ConfigureAwait(false);
        var buffer = new byte[8192];
        await using var body = new MemoryStream();
        while (true)
        {
            var read = await stream.ReadAsync(buffer, cancellationToken).ConfigureAwait(false);
            if (read == 0)
            {
                return body.ToArray();
            }

            if (body.Length + read > limit)
            {
                throw BodyTooLarge(response, operation, limit);
            }

            body.Write(buffer, 0, read);
        }
    }

    private static InferenceServiceException BodyTooLarge(
        HttpResponseMessage response,
        string operation,
        long limit) =>
        new(
            $"The inference service returned a body larger than {limit} bytes for "
            + $"'{operation}'; the client stops reading at that limit.",
            statusCode: (int)response.StatusCode,
            requestId: ReadHeader(response));

    private static async Task<InferenceServiceException> CreateExceptionAsync(
        HttpResponseMessage message,
        string operation,
        string body,
        CancellationToken cancellationToken)
    {
        ServiceError? error = null;
        if (!string.IsNullOrWhiteSpace(body))
        {
            try
            {
                await using var stream = new MemoryStream(Encoding.UTF8.GetBytes(body));
                var envelope = await KiotaJsonSerializer
                    .DeserializeAsync<G.ErrorResponse>(stream, cancellationToken)
                    .ConfigureAwait(false);
                if (envelope?.Error is not null)
                {
                    error = WireMapper.ToContract(envelope.Error);
                }
            }
            catch (Exception)
            {
                // Not the normalised envelope (a proxy error, a truncated body).
                // The status line and a bounded snippet still reach the caller.
            }
        }

        var status = (int)message.StatusCode;
        var exceptionMessage = error?.Message
            ?? $"The inference service returned HTTP {status} ({message.ReasonPhrase}) for '{operation}'.";

        return new InferenceServiceException(
            exceptionMessage,
            error,
            status,
            ReadHeader(message),
            ReadRetryAfter(message),
            error is null ? Truncate(body) : null);
    }

    private static TimeSpan? ReadRetryAfter(HttpResponseMessage message)
    {
        var header = message.Headers.RetryAfter;
        if (header?.Delta is { } delta)
        {
            return delta;
        }

        if (header?.Date is { } date)
        {
            var wait = date - DateTimeOffset.UtcNow;
            return wait > TimeSpan.Zero ? wait : TimeSpan.Zero;
        }

        return null;
    }

    private static string? ReadHeader(HttpResponseMessage message)
    {
        return message.Headers.TryGetValues(RequestIdHeader, out var values)
            ? values.FirstOrDefault()
            : null;
    }

    private static string? Truncate(string? body)
    {
        if (string.IsNullOrEmpty(body))
        {
            return null;
        }

        const int limit = 512;
        return body.Length <= limit ? body : body[..limit];
    }

    private static CancellationTokenSource CreateTimeout(TimeSpan timeout, CancellationToken cancellationToken)
    {
        var source = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (timeout != Timeout.InfiniteTimeSpan)
        {
            source.CancelAfter(timeout);
        }

        return source;
    }
}
