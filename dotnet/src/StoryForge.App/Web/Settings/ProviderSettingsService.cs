using InferencePlatform.Generated.Models;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// The provider settings rules: which providers exist, what a change means and
/// what the caller sees. It reads and writes through
/// <see cref="ProviderSettingsTransport"/> and never reads or returns a key.
/// </summary>
internal sealed class ProviderSettingsService : IDisposable
{
    private readonly ProviderSettingsTransport _transport;

    public ProviderSettingsService(ProviderSettingsTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    /// <summary>Every provider with its enabled and verified state and model count.</summary>
    public async Task<IReadOnlyList<ProviderSettingsDto>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        var config = await _transport.ReadConfigAsync(cancellationToken).ConfigureAwait(false);
        var counts = await ReadModelCountsAsync(cancellationToken).ConfigureAwait(false);
        return Entries(config)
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
                counts.GetValueOrDefault(providerId));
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
                counts.GetValueOrDefault(providerId));
        }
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
                entry.Verified ?? false))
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

    private sealed record ProviderEntry(string ProviderId, bool Enabled, bool Verified);
}
