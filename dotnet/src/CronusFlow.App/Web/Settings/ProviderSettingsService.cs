using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.HostedData;
using CronusFlow.Identity;
using InferencePlatform.Generated.Models;

namespace CronusFlow.App.Web.Settings;

/// <summary>
/// The provider settings rules: which providers exist, what a change means and
/// what the caller sees. It reads and writes through
/// <see cref="ProviderSettingsTransport"/> and never reads or returns a key.
/// Hosted mode stores provider credentials only in tenant-namespaced secrets
/// and never calls the runtime's global credential route.
/// </summary>
internal sealed class ProviderSettingsService : IDisposable
{
    private readonly ProviderSettingsTransport _transport;
    private readonly HostedProviderCredentialAdapter? _hostedCredentials;
    private readonly bool _hostedMode;

    public ProviderSettingsService(
        ProviderSettingsTransport transport,
        HostedProviderCredentialAdapter? hostedCredentials = null,
        bool hostedMode = false)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
        _hostedCredentials = hostedCredentials;
        _hostedMode = hostedMode || hostedCredentials is not null;
    }

    /// <summary>Every provider with its enabled, verified and credential state and model count.</summary>
    public async Task<IReadOnlyList<ProviderSettingsDto>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        var config = await _transport.ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        var counts = await ReadModelCountsAsync(cancellationToken).ConfigureAwait(false);
        var entries = Entries(config);
        if (!_hostedMode)
        {
            return entries
                .Select(entry => new ProviderSettingsDto(
                    entry.ProviderId,
                    entry.Enabled,
                    entry.Verified,
                    counts.GetValueOrDefault(entry.ProviderId),
                    entry.ApiKeySet,
                    entry.ApiKeySource,
                    entry.RestartRequired,
                    entry.Warning))
                .ToArray();
        }

        var credentials = RequireHostedCredentials();
        var organizationId = RequireHostedOrganization();
        var results = new List<ProviderSettingsDto>(entries.Count);
        foreach (var entry in entries)
        {
            try
            {
                var status = await credentials.GetStatusAsync(
                        organizationId,
                        entry.ProviderId,
                        cancellationToken)
                    .ConfigureAwait(false);
                results.Add(new ProviderSettingsDto(
                    entry.ProviderId,
                    entry.Enabled,
                    entry.Verified,
                    counts.GetValueOrDefault(entry.ProviderId),
                    status.SecretSet,
                    status.SecretSet ? "managed" : "unset",
                    RestartRequired: false,
                    Warning: null));
            }
            catch (HostedDataException exception)
            {
                throw MapHosted(exception);
            }
        }

        return results;
    }

    /// <summary>Sends the declared health route once and returns the record.</summary>
    public async Task<ProviderVerificationDto> VerifyAsync(
        string providerId,
        string? baseUrl,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        var config = await _transport.ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        EnsureKnown(providerId, config);
        ValidateBaseUrl(baseUrl);

        var response = await _transport.VerifyAsync(
                providerId,
                new IntegrationVerificationRequest { BaseUrl = baseUrl },
                cancellationToken)
            .ConfigureAwait(false);
        return ToDto(response);
    }

    /// <summary>Sets or removes one credential without returning or logging it.</summary>
    public async Task<ProviderCredentialStatusDto> UpdateCredentialAsync(
        string providerId,
        string? apiKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        if (apiKey is not null && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ProviderSettingsException(400, "apiKey must not be blank.");
        }

        var config = await _transport.ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        EnsureKnown(providerId, config);

        if (_hostedMode)
        {
            var credentials = RequireHostedCredentials();
            var organizationId = RequireHostedOrganization();
            try
            {
                var hosted = apiKey is null
                    ? await credentials.RemoveAsync(
                            organizationId,
                            providerId,
                            cancellationToken)
                        .ConfigureAwait(false)
                    : await credentials.SetAsync(
                            organizationId,
                            providerId,
                            apiKey,
                            cancellationToken)
                        .ConfigureAwait(false);
                return new ProviderCredentialStatusDto(
                    providerId,
                    hosted.SecretSet,
                    hosted.SecretSet ? "managed" : "unset",
                    RestartRequired: false,
                    Warning: null);
            }
            catch (HostedDataException exception)
            {
                throw MapHosted(exception);
            }
        }

        var response = await _transport
            .UpdateCredentialAsync(providerId, apiKey, cancellationToken)
            .ConfigureAwait(false);
        if (response.ApiKeySet is not bool apiKeySet
            || response.RestartRequired is not bool restartRequired
            || response.ApiKeySource is not { } source
            || SourceText(source) is not { } sourceText)
        {
            throw ProviderSettingsException.BadPayload();
        }

        return new ProviderCredentialStatusDto(
            providerId,
            apiKeySet,
            sourceText,
            restartRequired,
            string.IsNullOrWhiteSpace(response.Warning) ? null : response.Warning);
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
        var config = await _transport.ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        var current = EnsureKnown(providerId, config);

        var enabled = ProviderSettingsTransport.EnabledMap(config);
        if (request.Enabled is bool requested)
        {
            enabled[providerId] = requested;
        }

        var endpoints = ProviderSettingsTransport.EndpointMap(config);
        if (request.BaseUrl is string baseUrl)
        {
            endpoints[providerId] = baseUrl;
        }

        // Read the counts before the write: a failed read after a stored change
        // must not turn a successful change into an error.
        var counts = await ReadModelCountsAsync(cancellationToken).ConfigureAwait(false);

        // Send only the map this change touches. The runtime keeps a map the
        // request omits, and its verification gate reads every enabled provider
        // in a submitted providers map, so an endpoint move must not re-submit
        // the enable flags.
        var patch = new ProviderConfigPatch();
        if (request.Enabled is not null)
        {
            patch.Providers = ProviderSettingsTransport.ToProviders(enabled);
        }

        if (request.BaseUrl is not null)
        {
            patch.IntegrationEndpoints = ProviderSettingsTransport.ToEndpoints(endpoints);
        }

        await _transport.WriteConfigAsync(patch, cancellationToken).ConfigureAwait(false);

        // Re-read the state: the runtime clears a verification record when the
        // endpoint moves, so the pre-write snapshot can be stale. The change is
        // already stored, so a failed read reports the best known state instead
        // of turning a successful change into an error.
        try
        {
            var updated = await _transport.ReadConfigAsync(cancellationToken).ConfigureAwait(false);
            var entry = EnsureKnown(providerId, updated);
            return new ProviderSettingsDto(
                providerId,
                entry.Enabled,
                entry.Verified,
                counts.GetValueOrDefault(providerId),
                entry.ApiKeySet,
                entry.ApiKeySource,
                entry.RestartRequired,
                entry.Warning);
        }
        catch (ProviderSettingsException)
        {
            var moved = request.BaseUrl is not null
                && request.BaseUrl != ProviderSettingsTransport.EndpointMap(config)
                    .GetValueOrDefault(providerId);
            return new ProviderSettingsDto(
                providerId,
                enabled.GetValueOrDefault(providerId, current.Enabled),
                moved ? false : current.Verified,
                counts.GetValueOrDefault(providerId),
                current.ApiKeySet,
                current.ApiKeySource,
                current.RestartRequired,
                current.Warning);
        }
    }

    /// <summary>The models one enabled provider exposes.</summary>
    public async Task<ProviderModelList> ListModelsAsync(
        string providerId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        var config = await _transport.ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        EnsureEnabled(providerId, config);

        var response = await _transport
            .ReadProviderModelsAsync(providerId, cancellationToken)
            .ConfigureAwait(false);
        return new ProviderModelList(providerId, ToModels(response, providerId));
    }

    /// <summary>Every model the runtime knows.</summary>
    public async Task<RuntimeModelList> ListRuntimeModelsAsync(
        CancellationToken cancellationToken = default)
    {
        var response = await _transport
            .ReadModelsAsync(cancellationToken)
            .ConfigureAwait(false);
        return new RuntimeModelList(ToModels(response, null));
    }

    /// <summary>Loads one model and returns its new state.</summary>
    public async Task<ProviderModel> LoadModelAsync(
        string providerId,
        string modelId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);

        var config = await _transport.ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        EnsureEnabled(providerId, config);
        var current = await FindModelAsync(providerId, modelId, cancellationToken)
            .ConfigureAwait(false);
        if (current.State is ModelState.Loading or ModelState.Loaded)
        {
            throw new ProviderSettingsException(
                409,
                $"Model '{modelId}' is already {StateText(current.State)}.");
        }

        var loaded = await _transport
            .LoadModelAsync(providerId, modelId, cancellationToken)
            .ConfigureAwait(false);
        return ToDto(loaded, providerId, modelId);
    }

    /// <summary>Unloads one model and reports its new state.</summary>
    public async Task<ProviderModel> UnloadModelAsync(
        string providerId,
        string modelId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(providerId);
        ArgumentException.ThrowIfNullOrWhiteSpace(modelId);

        var config = await _transport.ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        EnsureEnabled(providerId, config);
        var current = await FindModelAsync(providerId, modelId, cancellationToken)
            .ConfigureAwait(false);

        await _transport
            .UnloadModelAsync(providerId, modelId, cancellationToken)
            .ConfigureAwait(false);

        // The runtime answers 204, so read the model back for its new state.
        var models = await ListModelsAsync(providerId, cancellationToken)
            .ConfigureAwait(false);
        return models.Models.FirstOrDefault(model => model.ModelId == modelId)
            ?? new ProviderModel(
                providerId,
                modelId,
                StateText(ModelState.Not_loaded),
                Capabilities(current));
    }

    public void Dispose() => _transport.Dispose();

    private async Task<Dictionary<string, int>> ReadModelCountsAsync(
        CancellationToken cancellationToken)
    {
        var report = await _transport.ReadCapabilitiesAsync(cancellationToken).ConfigureAwait(false);
        var counts = new Dictionary<string, int>(StringComparer.Ordinal);
        foreach (var entry in report.Providers ?? [])
        {
            if (!string.IsNullOrWhiteSpace(entry.ProviderId)
                && entry.ModelCount is int count)
            {
                counts[entry.ProviderId] = count;
            }
        }

        return counts;
    }

    private static IReadOnlyList<ProviderEntry> Entries(RuntimeConfigResponse config)
    {
        // A config without the integration list is not an empty provider list:
        // the runtime always sends it, so its absence is a payload this host
        // does not understand.
        if (config.Integrations is null)
        {
            throw ProviderSettingsException.BadPayload();
        }

        return config.Integrations
            .Where(entry => !string.IsNullOrWhiteSpace(entry.DefinitionId))
            .Select(entry => new ProviderEntry(
                entry.DefinitionId!,
                entry.Enabled ?? false,
                entry.Verified ?? false,
                entry.ApiKeySet ?? false,
                SourceText(entry.ApiKeySource) ?? "unset",
                entry.RestartRequired ?? false,
                string.IsNullOrWhiteSpace(entry.Warning) ? null : entry.Warning))
            .ToArray();
    }

    private static ProviderVerificationDto ToDto(IntegrationVerificationResponse response)
    {
        if (response.DefinitionId is null
            || response.BaseUrl is null
            || response.HealthMethod is null
            || response.HealthPath is null
            || response.StatusCode is not int status
            || response.LatencyMs is not double latency
            || response.VerifiedAt is not DateTimeOffset verifiedAt)
        {
            throw ProviderSettingsException.BadPayload();
        }

        return new ProviderVerificationDto(
            response.DefinitionId,
            response.BaseUrl,
            response.HealthMethod,
            response.HealthPath,
            status,
            latency,
            verifiedAt);
    }

    private static ProviderEntry EnsureKnown(string providerId, RuntimeConfigResponse config) =>
        Entries(config).FirstOrDefault(entry => entry.ProviderId == providerId)
        ?? throw new ProviderSettingsException(
            404, $"Unknown provider '{providerId}'.");

    private static ProviderEntry EnsureEnabled(string providerId, RuntimeConfigResponse config)
    {
        var entry = EnsureKnown(providerId, config);
        if (!entry.Enabled)
        {
            throw new ProviderSettingsException(
                409,
                $"Provider '{providerId}' is disabled. Enable it before managing its models.");
        }

        return entry;
    }

    private async Task<ModelInfo> FindModelAsync(
        string providerId,
        string modelId,
        CancellationToken cancellationToken)
    {
        var response = await _transport
            .ReadProviderModelsAsync(providerId, cancellationToken)
            .ConfigureAwait(false);
        return Models(response).FirstOrDefault(model => model.ModelId == modelId)
            ?? throw new ProviderSettingsException(
                404, $"Unknown model '{modelId}' for provider '{providerId}'.");
    }

    private static IReadOnlyList<ModelInfo> Models(ModelListResponse response) =>
        (response.Models ?? [])
            .Where(model => !string.IsNullOrWhiteSpace(model.ModelId))
            .ToArray();

    private static IReadOnlyList<ProviderModel> ToModels(
        ModelListResponse response,
        string? providerId) =>
        Models(response)
            .Select(model => ToDto(model, providerId, model.ModelId!))
            .ToArray();

    private static ProviderModel ToDto(
        ModelInfo model,
        string? providerId,
        string modelId) =>
        new(
            string.IsNullOrWhiteSpace(model.ProviderId)
                ? providerId ?? string.Empty
                : model.ProviderId,
            string.IsNullOrWhiteSpace(model.ModelId) ? modelId : model.ModelId,
            StateText(model.State),
            Capabilities(model));

    private static IReadOnlyList<string> Capabilities(ModelInfo model) =>
        model.Capabilities?.Values?.ToArray() ?? [];

    /// <summary>The runtime's wire spelling of a model state.</summary>
    private static string StateText(ModelState? state) => state switch
    {
        ModelState.Not_loaded => "not_loaded",
        ModelState.Loading => "loading",
        ModelState.Loaded => "loaded",
        ModelState.Unloading => "unloading",
        ModelState.Unmanaged => "unmanaged",
        ModelState.Error => "error",
        _ => "unknown",
    };

    private static string? SourceText(
        IntegrationCredentialStatusResponse_api_key_source source) => source switch
    {
        IntegrationCredentialStatusResponse_api_key_source.Managed => "managed",
        IntegrationCredentialStatusResponse_api_key_source.Environment => "environment",
        IntegrationCredentialStatusResponse_api_key_source.Unset => "unset",
        _ => null,
    };

    private static string? SourceText(
        IntegrationConfigView_api_key_source? source) => source switch
    {
        IntegrationConfigView_api_key_source.Managed => "managed",
        IntegrationConfigView_api_key_source.Environment => "environment",
        IntegrationConfigView_api_key_source.Unset => "unset",
        _ => null,
    };

    private HostedProviderCredentialAdapter RequireHostedCredentials() =>
        _hostedCredentials ?? throw new ProviderSettingsException(
            503,
            "Hosted provider credentials require the tenant secret manager.");

    private static string RequireHostedOrganization()
    {
        var organizationId = TenantContextScope.Current?.OrganizationId;
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            throw new ProviderSettingsException(
                403,
                "A verified organization scope is required for hosted provider credentials.");
        }

        return organizationId;
    }

    private static ProviderSettingsException MapHosted(HostedDataException exception) =>
        exception.Code switch
        {
            "tenant_scope_missing" or "tenant_scope_mismatch" or "secret_tenant_mismatch" =>
                new ProviderSettingsException(
                    403,
                    "The provider credential belongs to a different organization or lacks tenant scope."),
            "secret_name_invalid" or "secret_reference_invalid" or "secret_value_invalid" =>
                new ProviderSettingsException(400, "The provider credential value is not valid."),
            _ => new ProviderSettingsException(
                503,
                "Hosted provider credentials are not available."),
        };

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

    private sealed record ProviderEntry(
        string ProviderId,
        bool Enabled,
        bool Verified,
        bool ApiKeySet,
        string ApiKeySource,
        bool RestartRequired,
        string? Warning);
}
