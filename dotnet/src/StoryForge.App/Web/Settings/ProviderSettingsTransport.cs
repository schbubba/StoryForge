using System.Net;
using System.Net.Http.Headers;
using System.Text.Json;
using InferencePlatform.Generated.Models;
using Microsoft.Kiota.Abstractions.Serialization;
using Microsoft.Kiota.Serialization.Json;
using StoryForge.App.Security;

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

    /// <summary>A runtime body this host cannot read as the provider shapes.</summary>
    public static ProviderSettingsException BadPayload() =>
        new(
            (int)HttpStatusCode.BadGateway,
            "The inference service returned a provider payload this host does not understand.");
}

/// <summary>
/// The HTTP boundary to the Python runtime's admin API. It sends one request,
/// maps the status to <see cref="ProviderSettingsException"/> and parses the
/// body with the checked-in Kiota models, so a renamed runtime field fails at
/// compile time instead of at run time.
/// </summary>
internal sealed class ProviderSettingsTransport : IDisposable
{
    // Above the runtime's own 10 s health and discovery bound, so a slow but
    // valid probe reaches the runtime's typed answer instead of a host 504.
    private static readonly TimeSpan DefaultTimeout = TimeSpan.FromSeconds(15);

    private readonly HttpClient _http;
    private readonly bool _ownsClient;
    private readonly TimeSpan _timeout;
    private readonly string? _bearerToken;

    public ProviderSettingsTransport(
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
        _bearerToken = string.IsNullOrWhiteSpace(bearerToken) ? null : bearerToken;
    }

    /// <summary>The effective runtime configuration, with the integration views.</summary>
    public Task<RuntimeConfigResponse> ReadConfigAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Get,
            "/v1/admin/config",
            null,
            RuntimeConfigResponse.CreateFromDiscriminatorValue,
            cancellationToken);

    /// <summary>What each provider can do, including its model count.</summary>
    public Task<CapabilityReport> ReadCapabilitiesAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Get,
            "/v1/capabilities",
            null,
            CapabilityReport.CreateFromDiscriminatorValue,
            cancellationToken);

    /// <summary>Writes the maps the patch sets and keeps every map it omits.</summary>
    public Task<RuntimeConfigUpdateResponse> WriteConfigAsync(
        ProviderConfigPatch patch,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(patch);
        return SendAsync(
            HttpMethod.Put,
            "/v1/admin/config",
            patch,
            RuntimeConfigUpdateResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Sends the declared health route once and returns the record.</summary>
    public Task<IntegrationVerificationResponse> VerifyAsync(
        string providerId,
        IntegrationVerificationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentNullException.ThrowIfNull(request);
        return SendAsync(
            HttpMethod.Post,
            $"/v1/admin/integrations/{Uri.EscapeDataString(providerId)}/verify",
            request,
            IntegrationVerificationResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Sends one user connection's declared health route through the vault secret.</summary>
    public Task<ConnectionVerificationResponse> VerifyConnectionAsync(
        string connectionId,
        string serviceKind,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(serviceKind);
        var request = new ConnectionVerificationRequest
        {
            ServiceKind = serviceKind,
        };
        return SendAsync(
            HttpMethod.Post,
            $"/v1/admin/connections/{Uri.EscapeDataString(connectionId)}/verify",
            request,
            ConnectionVerificationResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Reads whether one user connection has a managed vault secret.</summary>
    public Task<IntegrationCredentialStatusResponse> ReadConnectionCredentialAsync(
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        return SendAsync(
            HttpMethod.Get,
            $"/v1/admin/connections/{Uri.EscapeDataString(connectionId)}/credential",
            null,
            IntegrationCredentialStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Sets or removes one user connection secret through the vault route.</summary>
    public Task<IntegrationCredentialStatusResponse> UpdateConnectionCredentialAsync(
        string connectionId,
        string? apiKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["api_key"] = apiKey,
            });
        return SendWithContentAsync(
            HttpMethod.Put,
            $"/v1/admin/connections/{Uri.EscapeDataString(connectionId)}/credential",
            payload,
            IntegrationCredentialStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Stores or removes one calendar secret in the runtime managed vault.</summary>
    public Task<CalendarSecretStatusResponse> UpdateCalendarSecretAsync(
        string organizationId,
        string connectionId,
        string? secret,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["secret"] = secret,
            });
        return SendWithContentAsync(
            HttpMethod.Put,
            $"/v1/admin/calendar/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret",
            payload,
            CalendarSecretStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Resolves one calendar secret for host provider dispatch only.</summary>
    public Task<CalendarSecretValueResponse> ResolveCalendarSecretAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        return SendWithContentAsync(
            HttpMethod.Post,
            $"/v1/admin/calendar/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret/resolve",
            null,
            CalendarSecretValueResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Stores or removes one Operations integration secret in the managed vault.</summary>
    public Task<IntegrationSecretStatusResponse> UpdateIntegrationSecretAsync(
        string organizationId,
        string connectionId,
        string? secret,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["secret"] = secret,
            });
        return SendWithContentAsync(
            HttpMethod.Put,
            $"/v1/admin/integrations/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret",
            payload,
            IntegrationSecretStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Resolves one Operations integration secret for host dispatch only.</summary>
    public Task<IntegrationSecretValueResponse> ResolveIntegrationSecretAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        return SendWithContentAsync(
            HttpMethod.Post,
            $"/v1/admin/integrations/connections/{Uri.EscapeDataString(organizationId)}/"
            + $"{Uri.EscapeDataString(connectionId)}/secret/resolve",
            null,
            IntegrationSecretValueResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Sets or removes one credential. Only that field is sent.</summary>
    public Task<IntegrationCredentialStatusResponse> UpdateCredentialAsync(
        string providerId,
        string? apiKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        // The wire body always carries api_key, including an explicit null that
        // removes the managed key. System.Text.Json keeps null by default.
        var payload = JsonSerializer.SerializeToUtf8Bytes(
            new Dictionary<string, string?>(StringComparer.Ordinal)
            {
                ["api_key"] = apiKey,
            });
        return SendWithContentAsync(
            HttpMethod.Put,
            $"/v1/admin/integrations/{Uri.EscapeDataString(providerId)}/credential",
            payload,
            IntegrationCredentialStatusResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>The models one provider exposes, as the runtime reports them.</summary>
    public Task<ModelListResponse> ReadProviderModelsAsync(
        string providerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        return SendAsync(
            HttpMethod.Get,
            $"/v1/providers/{Uri.EscapeDataString(providerId)}/models",
            null,
            ModelListResponse.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Every model the runtime knows.</summary>
    public Task<ModelListResponse> ReadModelsAsync(
        CancellationToken cancellationToken = default) =>
        SendAsync(
            HttpMethod.Get,
            "/v1/models",
            null,
            ModelListResponse.CreateFromDiscriminatorValue,
            cancellationToken);

    /// <summary>Asks a provider to load one model and returns its new record.</summary>
    public Task<ModelInfo> LoadModelAsync(
        string providerId,
        string modelId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        return SendAsync(
            HttpMethod.Post,
            $"/v1/providers/{Uri.EscapeDataString(providerId)}/models/"
            + $"{Uri.EscapeDataString(modelId)}/load",
            null,
            ModelInfo.CreateFromDiscriminatorValue,
            cancellationToken);
    }

    /// <summary>Asks a provider to unload one model. The runtime answers 204.</summary>
    public Task UnloadModelAsync(
        string providerId,
        string modelId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);
        return SendNoContentAsync(
            HttpMethod.Post,
            $"/v1/providers/{Uri.EscapeDataString(providerId)}/models/"
            + $"{Uri.EscapeDataString(modelId)}/unload",
            cancellationToken);
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _http.Dispose();
        }
    }

    /// <summary>Reads the enable map as plain values, away from Kiota's open bag.</summary>
    internal static Dictionary<string, bool> EnabledMap(RuntimeConfigResponse config)
    {
        var values = new Dictionary<string, bool>(StringComparer.Ordinal);
        var additional = config.Config?.Providers?.AdditionalData;
        if (additional is null)
        {
            return values;
        }

        foreach (var (key, value) in additional)
        {
            values[key] = AsBool(value);
        }

        return values;
    }

    /// <summary>Reads the endpoint map as plain values, away from Kiota's open bag.</summary>
    internal static Dictionary<string, string> EndpointMap(RuntimeConfigResponse config)
    {
        var values = new Dictionary<string, string>(StringComparer.Ordinal);
        var additional = config.Config?.IntegrationEndpoints?.AdditionalData;
        if (additional is null)
        {
            return values;
        }

        foreach (var (key, value) in additional)
        {
            if (AsString(value) is { } endpoint)
            {
                values[key] = endpoint;
            }
        }

        return values;
    }

    /// <summary>Builds the wire model for an enable map.</summary>
    internal static RuntimeConfig_providers ToProviders(IReadOnlyDictionary<string, bool> values)
    {
        var model = new RuntimeConfig_providers();
        foreach (var (key, value) in values)
        {
            model.AdditionalData[key] = value;
        }

        return model;
    }

    /// <summary>Builds the wire model for an endpoint map.</summary>
    internal static RuntimeConfig_integration_endpoints ToEndpoints(
        IReadOnlyDictionary<string, string> values)
    {
        var model = new RuntimeConfig_integration_endpoints();
        foreach (var (key, value) in values)
        {
            model.AdditionalData[key] = value;
        }

        return model;
    }

    private static bool AsBool(object? value) => value switch
    {
        bool flag => flag,
        JsonElement element => element.ValueKind == JsonValueKind.True,
        _ => false,
    };

    private static string? AsString(object? value) => value switch
    {
        string text => text,
        JsonElement { ValueKind: JsonValueKind.String } element => element.GetString(),
        _ => null,
    };

    /// <summary>
    /// Sends one request and maps the transport and status failures. A caller
    /// that parses no body, such as an unload, uses this directly.
    /// </summary>
    private async Task<byte[]> SendCoreAsync(
        HttpMethod method,
        string path,
        byte[]? content,
        CancellationToken cancellationToken)
    {
        using var request = new HttpRequestMessage(method, path);
        if (_bearerToken is not null)
        {
            request.Headers.Authorization = new AuthenticationHeaderValue(
                "Bearer",
                _bearerToken);
        }

        if (HostDelegationContext.Encode(HostDelegationContext.Current) is { } delegated)
        {
            request.Headers.TryAddWithoutValidation(
                "X-StoryForge-Delegated-Actor",
                delegated);
        }

        if (content is not null)
        {
            request.Content = new ByteArrayContent(content);
            request.Content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(_timeout);

        HttpStatusCode status;
        byte[] payload;
        try
        {
            using var response = await _http
                .SendAsync(request, HttpCompletionOption.ResponseHeadersRead, timeout.Token)
                .ConfigureAwait(false);
            status = response.StatusCode;
            payload = await response.Content
                .ReadAsByteArrayAsync(timeout.Token)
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
                await ReadErrorAsync(payload).ConfigureAwait(false)
                    ?? $"The inference service returned HTTP {(int)status}.");
        }

        return payload;
    }

    private Task<T> SendAsync<T>(
        HttpMethod method,
        string path,
        IParsable? body,
        ParsableFactory<T> factory,
        CancellationToken cancellationToken)
        where T : IParsable =>
        SendWithContentAsync(
            method,
            path,
            body is null ? null : Serialize(body),
            factory,
            cancellationToken);

    private async Task<T> SendWithContentAsync<T>(
        HttpMethod method,
        string path,
        byte[]? content,
        ParsableFactory<T> factory,
        CancellationToken cancellationToken)
        where T : IParsable
    {
        var payload = await SendCoreAsync(method, path, content, cancellationToken)
            .ConfigureAwait(false);

        try
        {
            return await DeserializeAsync(payload, factory, cancellationToken).ConfigureAwait(false)
                ?? throw ProviderSettingsException.BadPayload();
        }
        catch (Exception exception)
            when (exception is JsonException or FormatException or InvalidOperationException)
        {
            throw ProviderSettingsException.BadPayload();
        }
    }

    /// <summary>Sends one request whose success carries no body, such as an unload.</summary>
    private Task SendNoContentAsync(
        HttpMethod method,
        string path,
        CancellationToken cancellationToken) =>
        SendCoreAsync(method, path, null, cancellationToken);

    /// <summary>
    /// Serialises a model with Kiota's JSON writer. The transport does not use
    /// Kiota's request adapter, so it registers no serializer factory and calls
    /// the writer directly.
    /// </summary>
    private static byte[] Serialize(IParsable body)
    {
        using var writer = new JsonSerializationWriter();
        writer.WriteObjectValue(null, body);
        using var content = writer.GetSerializedContent();
        using var buffer = new MemoryStream();
        content.CopyTo(buffer);
        return buffer.ToArray();
    }

    private static async Task<T?> DeserializeAsync<T>(
        byte[] payload,
        ParsableFactory<T> factory,
        CancellationToken cancellationToken)
        where T : IParsable
    {
        var nodeFactory = new JsonParseNodeFactory();
        await using var stream = new MemoryStream(payload, writable: false);
        var node = await nodeFactory
            .GetRootParseNodeAsync("application/json", stream, cancellationToken)
            .ConfigureAwait(false);
        return node.GetObjectValue(factory);
    }

    private static async Task<string?> ReadErrorAsync(byte[] payload)
    {
        if (payload.Length == 0)
        {
            return null;
        }

        try
        {
            var envelope = await DeserializeAsync(
                    payload,
                    ErrorResponse.CreateFromDiscriminatorValue,
                    CancellationToken.None)
                .ConfigureAwait(false);
            return envelope?.Error?.Message;
        }
        catch (Exception exception)
            when (exception is JsonException or FormatException or InvalidOperationException)
        {
            return null;
        }
    }
}

/// <summary>
/// The part of the runtime config a change sends. The runtime replaces a
/// submitted map whole and keeps an omitted one, so the patch carries only the
/// map the request touches.
/// </summary>
internal sealed class ProviderConfigPatch : IParsable
{
    public RuntimeConfig_providers? Providers { get; set; }

    public RuntimeConfig_integration_endpoints? IntegrationEndpoints { get; set; }

    // Nothing reads a patch: the deserializers exist because IParsable requires
    // them. Only Serialize defines the request body.
    public IDictionary<string, Action<IParseNode>> GetFieldDeserializers() =>
        new Dictionary<string, Action<IParseNode>>
        {
            {
                "providers",
                node => Providers = node.GetObjectValue<RuntimeConfig_providers>(
                    RuntimeConfig_providers.CreateFromDiscriminatorValue)
            },
            {
                "integration_endpoints",
                node => IntegrationEndpoints = node.GetObjectValue<RuntimeConfig_integration_endpoints>(
                    RuntimeConfig_integration_endpoints.CreateFromDiscriminatorValue)
            },
        };

    public void Serialize(ISerializationWriter writer)
    {
        ArgumentNullException.ThrowIfNull(writer);
        writer.WriteObjectValue("providers", Providers);
        writer.WriteObjectValue("integration_endpoints", IntegrationEndpoints);
    }
}
