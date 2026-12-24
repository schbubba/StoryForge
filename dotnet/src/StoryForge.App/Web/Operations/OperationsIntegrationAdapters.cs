using System.Net;
using System.Net.Http;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

public interface IIntegrationSecretResolver
{
    string? ResolveSecret(string organizationId, string secretReference);
}

/// <summary>
/// Host secret-injection boundary. Real deployments map the vault reference to
/// a host-provided secret; tests and future vault integrations replace this
/// resolver. Secret values never enter operations.db, API responses or logs.
/// </summary>
internal sealed class HostIntegrationSecretResolver : IIntegrationSecretResolver
{
    public string? ResolveSecret(string organizationId, string secretReference)
    {
        if (!secretReference.StartsWith("vault://", StringComparison.Ordinal))
        {
            return null;
        }

        var name = secretReference["vault://".Length..]
            .Replace('/', '_').Replace('-', '_').Replace('.', '_')
            .ToUpperInvariant();
        var value = Environment.GetEnvironmentVariable($"STORYFORGE_INTEGRATION_SECRET_{name}");
        return string.IsNullOrWhiteSpace(value) ? null : value;
    }
}

public sealed record IntegrationVerificationRequest(
    IntegrationEndpointRecord Endpoint,
    IntegrationConnectionRecord Connection,
    IReadOnlyDictionary<string, string> Headers,
    byte[] Body,
    string Secret,
    DateTimeOffset Now);

public sealed record IntegrationVerificationResult(
    bool Valid,
    string? ReasonCode,
    string? ProviderEventId,
    string? EventType);

public sealed record IntegrationAdapterRequest(
    IntegrationActionRecord Action,
    IntegrationConnectionRecord Connection,
    string PayloadJson,
    string IdempotencyKey,
    int TimeoutSeconds,
    string Secret);

public sealed record IntegrationAdapterResult(
    bool Succeeded,
    bool Retryable,
    bool Unknown,
    string? ReasonCode,
    string? Detail,
    string? ExternalId,
    DateTimeOffset? FreshnessAt,
    int? ResponseStatus,
    string? ResponseJson)
{
    public static IntegrationAdapterResult Success(
        string? externalId = null,
        DateTimeOffset? freshnessAt = null,
        int? responseStatus = null,
        string responseJson = "{}") =>
        new(true, false, false, null, null, externalId, freshnessAt, responseStatus, responseJson);

    public static IntegrationAdapterResult Failure(
        string reasonCode,
        string detail,
        bool retryable = false,
        int? responseStatus = null) =>
        new(false, retryable, false, reasonCode, detail, null, null, responseStatus, null);

    public static IntegrationAdapterResult UnknownOutcome(
        string reasonCode,
        string detail) =>
        new(false, false, true, reasonCode, detail, null, null, null, null);
}

public interface IIntegrationAdapter
{
    string Kind { get; }

    Task<IntegrationVerificationResult> VerifyInboundAsync(
        IntegrationVerificationRequest request,
        CancellationToken cancellationToken);

    Task<IntegrationAdapterResult> DispatchAsync(
        IntegrationAdapterRequest request,
        CancellationToken cancellationToken);
}

/// <summary>{adapter contract}: signed webhook verification and action dispatch.</summary>
internal sealed class WebhookIntegrationAdapter : IIntegrationAdapter
{
    private readonly HttpClient _http;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> _addressResolver;

    public WebhookIntegrationAdapter(
        HttpClient? http = null,
        Func<DateTimeOffset>? clock = null,
        string kind = IntegrationAdapterKinds.SignedWebhook,
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>>? addressResolver = null)
    {
        _addressResolver = addressResolver ?? WebhookDestinationPolicy.DefaultResolver;
        _http = http ?? CreateDefaultClient(_addressResolver);
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        Kind = kind;
    }

    internal static SocketsHttpHandler CreateDefaultHandler(
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver) =>
        new()
        {
            AllowAutoRedirect = false,
            ConnectCallback = (context, cancellationToken) =>
                new ValueTask<Stream>(WebhookDestinationPolicy.ConnectPublicAsync(
                    context.DnsEndPoint.Host,
                    context.DnsEndPoint.Port,
                    resolver,
                    cancellationToken)),
        };

    internal static HttpClient CreateDefaultClient(
        Func<string, CancellationToken, Task<IReadOnlyList<IPAddress>>> resolver) =>
        new(CreateDefaultHandler(resolver));

    public string Kind { get; }

    public Task<IntegrationVerificationResult> VerifyInboundAsync(
        IntegrationVerificationRequest request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!TryHeader(request.Headers, "X-StoryForge-Event-Id", out var eventId)
            || !OperationsDefinitionValidator.IsSafeToken(eventId, 128))
        {
            return Task.FromResult(new IntegrationVerificationResult(
                false, "event-id.missing", null, null));
        }

        if (!TryHeader(request.Headers, "X-StoryForge-Timestamp", out var timestampText)
            || !long.TryParse(timestampText, out var timestampSeconds))
        {
            return Task.FromResult(new IntegrationVerificationResult(
                false, "timestamp.invalid", eventId, null));
        }

        DateTimeOffset timestamp;
        try
        {
            timestamp = DateTimeOffset.FromUnixTimeSeconds(timestampSeconds);
        }
        catch (ArgumentOutOfRangeException)
        {
            return Task.FromResult(new IntegrationVerificationResult(
                false, "timestamp.invalid", eventId, null));
        }

        if (Math.Abs((request.Now - timestamp).TotalSeconds) > request.Endpoint.ReplayWindowSeconds)
        {
            return Task.FromResult(new IntegrationVerificationResult(
                false, "timestamp.expired", eventId, null));
        }

        var bodyText = Encoding.UTF8.GetString(request.Body);
        var signed = $"{timestampText}.{bodyText}";
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(request.Secret));
        var expected = Convert.ToHexString(hmac.ComputeHash(Encoding.UTF8.GetBytes(signed)))
            .ToLowerInvariant();
        if (!TryHeader(request.Headers, "X-StoryForge-Signature", out var signature)
            || !constantTimeEquals(signature.StartsWith("sha256=", StringComparison.OrdinalIgnoreCase)
                ? signature["sha256=".Length..].ToLowerInvariant()
                : signature.ToLowerInvariant(), expected))
        {
            return Task.FromResult(new IntegrationVerificationResult(
                false, "signature.invalid", eventId, null));
        }

        var eventType = TryHeader(request.Headers, "X-StoryForge-Event-Type", out var type)
            ? type
            : null;
        return Task.FromResult(new IntegrationVerificationResult(
            true, null, eventId, eventType));
    }

    public async Task<IntegrationAdapterResult> DispatchAsync(
        IntegrationAdapterRequest request,
        CancellationToken cancellationToken)
    {
        Uri endpointUrl;
        try
        {
            using var config = JsonDocument.Parse(request.Connection.ConfigJson);
            if (!config.RootElement.TryGetProperty("endpointUrl", out var urlElement)
                || urlElement.ValueKind != JsonValueKind.String)
            {
                return IntegrationAdapterResult.Failure(
                    "config.missing", "endpointUrl is not configured.");
            }

            if (!IntegrationValidation.TryParseOutboundEndpointUrl(
                    urlElement.GetString(),
                    out var parsed,
                    out _))
            {
                return IntegrationAdapterResult.Failure(
                    "destination.blocked",
                    "The webhook destination is not a public https address.");
            }

            endpointUrl = parsed!;
        }
        catch (Exception)
        {
            return IntegrationAdapterResult.Failure(
                "config.invalid", "Hook configuration is invalid.");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(request.TimeoutSeconds, 1, 60)));
        var sent = false;
        try
        {
            if (!await WebhookDestinationPolicy.IsAllowedForDispatchAsync(
                    endpointUrl, _addressResolver, timeout.Token)
                .ConfigureAwait(false))
            {
                return IntegrationAdapterResult.Failure(
                    "destination.blocked",
                    "The webhook destination is not a public address.");
            }

            using var message = new HttpRequestMessage(HttpMethod.Post, endpointUrl)
            {
                Content = new StringContent(request.PayloadJson, Encoding.UTF8, "application/json"),
            };
            var timestamp = _clock().ToUnixTimeSeconds()
                .ToString(System.Globalization.CultureInfo.InvariantCulture);
            using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(request.Secret ?? string.Empty));
            var signature = Convert.ToHexString(hmac.ComputeHash(
                    Encoding.UTF8.GetBytes($"{timestamp}.{request.PayloadJson}")))
                .ToLowerInvariant();
            message.Headers.TryAddWithoutValidation("Idempotency-Key", request.IdempotencyKey);
            message.Headers.TryAddWithoutValidation(
                "X-StoryForge-Operation", request.Action.Operation);
            message.Headers.TryAddWithoutValidation("X-StoryForge-Timestamp", timestamp);
            message.Headers.TryAddWithoutValidation(
                "X-StoryForge-Signature", $"sha256={signature}");
            sent = true;
            using var response = await _http.SendAsync(
                message, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            var status = (int)response.StatusCode;
            if (status is >= 300 and < 400)
            {
                return IntegrationAdapterResult.Failure(
                    "provider.redirect",
                    "The provider redirect was refused.",
                    retryable: false,
                    responseStatus: status);
            }

            if (status is >= 200 and < 300)
            {
                var externalId = response.Headers.TryGetValues("X-External-Id", out var ids)
                    ? ids.FirstOrDefault()
                    : null;
                if (externalId is not null
                    && !OperationsDefinitionValidator.IsSafeToken(externalId, 128))
                {
                    externalId = null;
                }

                DateTimeOffset? freshness = null;
                if (response.Headers.TryGetValues("X-Freshness-At", out var freshnessValues)
                    && DateTimeOffset.TryParse(
                        freshnessValues.FirstOrDefault(), out var parsedFreshness))
                {
                    freshness = parsedFreshness;
                }

                var safeResponse = JsonSerializer.Serialize(new Dictionary<string, object?>
                {
                    ["status"] = status,
                }, OperationsJson.Options);
                return IntegrationAdapterResult.Success(
                    externalId, freshness, status, safeResponse);
            }

            if (status is >= 500 and < 600)
            {
                return IntegrationAdapterResult.Failure(
                    "provider.unavailable", $"Provider returned HTTP {status}.",
                    retryable: true, responseStatus: status);
            }

            return IntegrationAdapterResult.Failure(
                "provider.rejected", $"Provider returned HTTP {status}.",
                retryable: false, responseStatus: status);
        }
        catch (WebhookDestinationBlockedException)
        {
            return IntegrationAdapterResult.Failure(
                "destination.blocked",
                "The webhook destination is not a public address.");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            if (!sent)
            {
                return IntegrationAdapterResult.Failure(
                    "timeout",
                    "The webhook destination could not be validated before the action timeout.",
                    retryable: true);
            }

            return IntegrationAdapterResult.UnknownOutcome(
                "timeout", "The provider outcome is unknown after the action timeout.");
        }
        catch (HttpRequestException)
        {
            return IntegrationAdapterResult.UnknownOutcome(
                "transport.error", "The provider outcome is unknown after a transport error.");
        }
    }

    private static bool TryHeader(
        IReadOnlyDictionary<string, string> headers,
        string name,
        out string value)
    {
        foreach (var pair in headers)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value.Trim();
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static bool constantTimeEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(left), Encoding.UTF8.GetBytes(right));
}
