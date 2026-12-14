using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;

namespace StoryForge.App.Web.Settings;

/// <summary>A runtime answer the provider routes pass to the caller as an error.</summary>
public sealed class ProviderSettingsException : Exception
{
    public ProviderSettingsException(int statusCode, string message)
        : base(message)
    {
        StatusCode = statusCode;
    }

    /// <summary>The status the host route answers with.</summary>
    public int StatusCode { get; }
}

/// <summary>
/// Reads and changes provider settings in the Python runtime. The runtime owns
/// the provider list, the key and the verification record; this client only
/// transports the request and maps the result. No key is read or returned.
/// </summary>
internal sealed class ProviderSettingsClient : IDisposable
{
    // Above the runtime's own 10 s health and discovery bound, so a slow but
    // valid probe reaches the runtime's typed answer instead of a host 504.
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly TimeSpan _timeout;

    public ProviderSettingsClient(
        Uri baseAddress,
        string? bearerToken = null,
        TimeSpan? timeout = null,
        HttpClient? httpClient = null)
    {
        ArgumentNullException.ThrowIfNull(baseAddress);

        _http = httpClient ?? new HttpClient(new HttpClientHandler
        {
            // A redirect would re-send the bearer token to another host.
            AllowAutoRedirect = false,
        });
        _ownsClient = httpClient is null;
        _http.BaseAddress = baseAddress;
        _timeout = timeout ?? DefaultTimeout;
        if (!string.IsNullOrWhiteSpace(bearerToken))
        {
            _http.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", bearerToken);
        }
    }

    /// <summary>Every provider with its enabled and verified state and model count.</summary>
    public async Task<IReadOnlyList<ProviderSettingsDto>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        var snapshot = await ReadSnapshotAsync(cancellationToken).ConfigureAwait(false);
        using var capabilities = await SendAsync(
                HttpMethod.Get, "/v1/capabilities", null, cancellationToken)
            .ConfigureAwait(false);
        var counts = ModelCounts(capabilities.RootElement);
        return snapshot.Entries
            .Select(entry => new ProviderSettingsDto(
                entry.ProviderId,
                entry.Enabled,
                entry.Verified,
                counts.GetValueOrDefault(entry.ProviderId)))
            .ToArray();
    }

    /// <summary>Sends the declared health route once and returns the record.</summary>
    public async Task<ProviderVerificationDto> VerifyAsync(
        string providerId,
        string? baseUrl,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        var snapshot = await ReadSnapshotAsync(cancellationToken).ConfigureAwait(false);
        EnsureKnown(providerId, snapshot);
        ValidateBaseUrl(baseUrl);

        var body = baseUrl is null
            ? new Dictionary<string, string>()
            : new Dictionary<string, string> { ["base_url"] = baseUrl };
        using var document = await SendAsync(
                HttpMethod.Post,
                $"/v1/admin/integrations/{Uri.EscapeDataString(providerId)}/verify",
                body,
                cancellationToken)
            .ConfigureAwait(false);
        return ReadVerification(document.RootElement);
    }

    /// <summary>Enables a provider or moves its endpoint, then reports its new state.</summary>
    /// <remarks>
    /// The runtime replaces the free-form <c>providers</c> and
    /// <c>integration_endpoints</c> maps whole. A change is therefore merged
    /// into the maps read from the runtime, so one provider's edit never clears
    /// another provider's override.
    /// </remarks>
    public async Task<ProviderSettingsDto> UpdateAsync(
        string providerId,
        ProviderUpdateRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(request);

        if (request.Enabled is null && request.BaseUrl is null)
        {
            throw new ProviderSettingsException(
                400, "The body must set 'enabled' or 'baseUrl'.");
        }

        ValidateBaseUrl(request.BaseUrl);
        var snapshot = await ReadSnapshotAsync(cancellationToken).ConfigureAwait(false);
        var current = EnsureKnown(providerId, snapshot);

        var enabled = new Dictionary<string, bool>(
            snapshot.Enabled,
            StringComparer.Ordinal);
        if (request.Enabled is bool requested)
        {
            enabled[providerId] = requested;
        }

        var endpoints = new Dictionary<string, string>(
            snapshot.Endpoints,
            StringComparer.Ordinal);
        if (request.BaseUrl is string baseUrl)
        {
            endpoints[providerId] = baseUrl;
        }

        // Read the counts before the write: a failed read after a stored change
        // must not turn a successful change into an error.
        var counts = await CountsAsync(cancellationToken).ConfigureAwait(false);

        // Send only the map this change touches. The runtime keeps a map the
        // request omits, and its verification gate reads every enabled provider
        // in a submitted providers map, so an endpoint move must not re-submit
        // the enable flags.
        var body = new Dictionary<string, object>(StringComparer.Ordinal);
        if (request.Enabled is not null)
        {
            body["providers"] = enabled;
        }

        if (request.BaseUrl is not null)
        {
            body["integration_endpoints"] = endpoints;
        }
        using (await SendAsync(
                HttpMethod.Put, "/v1/admin/config", body, cancellationToken)
            .ConfigureAwait(false))
        {
        }

        // Re-read the state: the runtime clears a verification record when the
        // endpoint moves, so the pre-write snapshot can be stale. The change is
        // already stored, so a failed read reports the best known state instead
        // of turning a successful change into an error.
        try
        {
            var updated = await ReadSnapshotAsync(cancellationToken).ConfigureAwait(false);
            var entry = EnsureKnown(providerId, updated);
            return new ProviderSettingsDto(
                providerId,
                entry.Enabled,
                entry.Verified,
                ModelCount(counts, providerId));
        }
        catch (ProviderSettingsException)
        {
            var moved = request.BaseUrl is not null
                && request.BaseUrl != snapshot.Endpoints.GetValueOrDefault(providerId);
            return new ProviderSettingsDto(
                providerId,
                enabled.GetValueOrDefault(providerId, current.Enabled),
                moved ? false : current.Verified,
                ModelCount(counts, providerId));
        }
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }

    private static Dictionary<string, int> ModelCounts(JsonElement root)
    {
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        if (!root.TryGetProperty("providers", out var providers)
            || providers.ValueKind != JsonValueKind.Array)
        {
            return counts;
        }

        foreach (var entry in providers.EnumerateArray())
        {
            var providerId = ReadString(entry, "provider_id");
            if (providerId is not null
                && entry.TryGetProperty("model_count", out var count)
                && count.TryGetInt32(out var value))
            {
                counts[providerId] = value;
            }
        }

        return counts;
    }

    private async Task<Dictionary<string, int>> CountsAsync(
        CancellationToken cancellationToken)
    {
        using var capabilities = await SendAsync(
                HttpMethod.Get, "/v1/capabilities", null, cancellationToken)
            .ConfigureAwait(false);
        return ModelCounts(capabilities.RootElement);
    }

    private static int ModelCount(
        IReadOnlyDictionary<string, int> counts,
        string providerId) =>
        counts.GetValueOrDefault(providerId);

    private async Task<Snapshot> ReadSnapshotAsync(CancellationToken cancellationToken)
    {
        using var document = await SendAsync(
                HttpMethod.Get, "/v1/admin/config", null, cancellationToken)
            .ConfigureAwait(false);
        var root = document.RootElement;
        if (!root.TryGetProperty("integrations", out var integrations)
            || integrations.ValueKind != JsonValueKind.Array)
        {
            throw BadPayload();
        }

        var entries = new List<ProviderEntry>();
        foreach (var entry in integrations.EnumerateArray())
        {
            var providerId = ReadString(entry, "definition_id");
            if (providerId is null)
            {
                continue;
            }

            entries.Add(new ProviderEntry(
                providerId,
                entry.TryGetProperty("enabled", out var enabled)
                    && enabled.ValueKind == JsonValueKind.True,
                entry.TryGetProperty("verified", out var verified)
                    && verified.ValueKind == JsonValueKind.True));
        }

        var config = root.TryGetProperty("config", out var configElement)
            && configElement.ValueKind == JsonValueKind.Object
            ? configElement
            : default;
        return new Snapshot(
            entries,
            ReadBoolMap(config, "providers"),
            ReadStringMap(config, "integration_endpoints"));
    }

    private static Dictionary<string, bool> ReadBoolMap(JsonElement config, string name)
    {
        var values = new Dictionary<string, bool>(StringComparer.Ordinal);
        if (config.ValueKind != JsonValueKind.Object
            || !config.TryGetProperty(name, out var map)
            || map.ValueKind != JsonValueKind.Object)
        {
            return values;
        }

        foreach (var entry in map.EnumerateObject())
        {
            values[entry.Name] = entry.Value.ValueKind == JsonValueKind.True;
        }

        return values;
    }

    private static Dictionary<string, string> ReadStringMap(JsonElement config, string name)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        if (config.ValueKind != JsonValueKind.Object
            || !config.TryGetProperty(name, out var map)
            || map.ValueKind != JsonValueKind.Object)
        {
            return values;
        }

        foreach (var entry in map.EnumerateObject())
        {
            if (entry.Value.ValueKind == JsonValueKind.String
                && entry.Value.GetString() is { } value)
            {
                values[entry.Name] = value;
            }
        }

        return values;
    }

    private static ProviderVerificationDto ReadVerification(JsonElement root)
    {
        var providerId = ReadString(root, "definition_id");
        var baseUrl = ReadString(root, "base_url");
        var method = ReadString(root, "health_method");
        var path = ReadString(root, "health_path");
        if (providerId is null
            || baseUrl is null
            || method is null
            || path is null
            || !root.TryGetProperty("status_code", out var statusCode)
            || !statusCode.TryGetInt32(out var status)
            || !root.TryGetProperty("latency_ms", out var latency)
            || !latency.TryGetDouble(out var latencyMs)
            || !root.TryGetProperty("verified_at", out var verifiedAt)
            || !verifiedAt.TryGetDateTimeOffset(out var recordedAt))
        {
            throw BadPayload();
        }

        return new ProviderVerificationDto(
            providerId, baseUrl, method, path, status, latencyMs, recordedAt);
    }

    private static string? ReadString(JsonElement element, string name) =>
        element.TryGetProperty(name, out var value)
            && value.ValueKind == JsonValueKind.String
            ? value.GetString()
            : null;

    private static ProviderEntry EnsureKnown(string providerId, Snapshot snapshot) =>
        snapshot.Entries.FirstOrDefault(entry => entry.ProviderId == providerId)
        ?? throw new ProviderSettingsException(
            404, $"Unknown provider '{providerId}'.");

    private static void ValidateBaseUrl(string? baseUrl)
    {
        if (baseUrl is null)
        {
            return;
        }

        if (!Uri.TryCreate(baseUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
        {
            throw new ProviderSettingsException(
                400, "baseUrl must be an absolute http or https URL.");
        }
    }

    private async Task<JsonDocument> SendAsync(
        HttpMethod method,
        string path,
        object? body,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);

        string text;
        HttpStatusCode status;
        try
        {
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            status = response.StatusCode;
            text = await response.Content
                .ReadAsStringAsync(timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ProviderSettingsException(
                (int)HttpStatusCode.GatewayTimeout,
                $"The inference service did not answer within {_timeout}.");
        }
        catch (HttpRequestException exception)
        {
            throw new ProviderSettingsException(
                (int)HttpStatusCode.BadGateway,
                $"The inference service could not be reached: {exception.Message}");
        }
        catch (IOException exception)
        {
            throw new ProviderSettingsException(
                (int)HttpStatusCode.BadGateway,
                $"The inference service connection failed: {exception.Message}");
        }

        if ((int)status is 401 or 403)
        {
            throw new ProviderSettingsException(
                (int)HttpStatusCode.Forbidden,
                "The inference service refused the request. The host token needs "
                + "the runtime's admin scope to read or change providers.");
        }

        if ((int)status < 200 || (int)status > 299)
        {
            throw new ProviderSettingsException(
                (int)status,
                ReadError(text)
                    ?? $"The inference service returned HTTP {(int)status}.");
        }

        try
        {
            return JsonDocument.Parse(text);
        }
        catch (JsonException)
        {
            throw BadPayload();
        }
    }

    private static string? ReadError(string body)
    {
        if (string.IsNullOrWhiteSpace(body))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(body);
            return document.RootElement.TryGetProperty("error", out var error)
                && error.ValueKind == JsonValueKind.Object
                ? ReadString(error, "message")
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ProviderSettingsException BadPayload() =>
        new(
            (int)HttpStatusCode.BadGateway,
            "The inference service returned a provider payload this host does not understand.");

    private sealed record ProviderEntry(string ProviderId, bool Enabled, bool Verified);

    private sealed record Snapshot(
        IReadOnlyList<ProviderEntry> Entries,
        Dictionary<string, bool> Enabled,
        Dictionary<string, string> Endpoints);
}
