using InferencePlatform.Generated.Models;
using StoryForge.App.Web.Settings;

namespace StoryForge.App.Web.Connections;

/// <summary>
/// One synchronized view of the runtime catalog and its installation defaults.
/// </summary>
internal sealed record ConnectionCatalogSnapshot(
    IReadOnlyDictionary<string, bool> SecretSet,
    IReadOnlySet<string> KeyedInferenceDefinitions,
    IReadOnlySet<string> KeyedMediaDefinitions)
{
    public bool IsKnownServiceKind(string serviceKind)
    {
        const string inferencePrefix = "inference:";
        const string mediaPrefix = "media:";
        if (serviceKind.StartsWith(inferencePrefix, StringComparison.Ordinal))
        {
            return KeyedInferenceDefinitions.Contains(
                serviceKind[inferencePrefix.Length..]);
        }

        if (serviceKind.StartsWith(mediaPrefix, StringComparison.Ordinal))
        {
            return KeyedMediaDefinitions.Contains(serviceKind[mediaPrefix.Length..]);
        }

        return false;
    }
}

/// <summary>
/// Materializes installation-owned default connections from runtime provider
/// configuration. Defaults hold only the existing definition id as secretRef;
/// no secret value is copied, and stale defaults are disabled with their grants
/// revoked.
/// </summary>
internal sealed class ConnectionDefaults
{
    public const string InferencePrefix = "default-inference-";
    public const string MediaPrefix = "default-media-";

    private readonly ConnectionStore _store;
    private readonly ProviderSettingsTransport _transport;

    public ConnectionDefaults(
        ConnectionStore store,
        ProviderSettingsTransport transport)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(transport);
        _store = store;
        _transport = transport;
    }

    public static bool IsDefaultConnectionId(string connectionId) =>
        connectionId.StartsWith(InferencePrefix, StringComparison.Ordinal)
        || connectionId.StartsWith(MediaPrefix, StringComparison.Ordinal);

    public async Task<ConnectionCatalogSnapshot> SyncAsync(
        CancellationToken cancellationToken = default)
    {
        RuntimeConfigResponse config;
        try
        {
            config = await _transport.ReadConfigAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderSettingsException exception)
        {
            throw new ConnectionException(exception.StatusCode, exception.Message);
        }

        if (config.Integrations is null)
        {
            throw ConnectionException.BadPayload();
        }

        var now = DateTimeOffset.UtcNow;
        var secretSet = new Dictionary<string, bool>(StringComparer.Ordinal);
        var inferenceDefinitions = new HashSet<string>(StringComparer.Ordinal);
        var mediaDefinitions = new HashSet<string>(StringComparer.Ordinal);
        var currentDefaultIds = new HashSet<string>(StringComparer.Ordinal);

        foreach (var entry in config.Integrations)
        {
            if (string.IsNullOrWhiteSpace(entry.DefinitionId)
                || entry.AcceptsApiKey != true)
            {
                continue;
            }

            var definitionId = entry.DefinitionId!;
            var connectionId = InferencePrefix + definitionId;
            inferenceDefinitions.Add(definitionId);
            currentDefaultIds.Add(connectionId);
            _store.UpsertInstallationDefault(new ConnectionRecord(
                connectionId,
                null,
                "inference:" + definitionId,
                string.IsNullOrWhiteSpace(entry.DisplayName)
                    ? definitionId
                    : entry.DisplayName!,
                null,
                "bearer",
                "{}",
                definitionId,
                entry.Enabled == true ? "active" : "disabled",
                now,
                now,
                entry.VerifiedAt));
            secretSet[connectionId] = entry.ApiKeySet == true;
        }

        foreach (var entry in config.MediaIntegrations ?? [])
        {
            if (string.IsNullOrWhiteSpace(entry.DefinitionId))
            {
                continue;
            }

            var definitionId = entry.DefinitionId!;
            var connectionId = MediaPrefix + definitionId;
            mediaDefinitions.Add(definitionId);
            currentDefaultIds.Add(connectionId);
            _store.UpsertInstallationDefault(new ConnectionRecord(
                connectionId,
                null,
                "media:" + definitionId,
                string.IsNullOrWhiteSpace(entry.DisplayName)
                    ? definitionId
                    : entry.DisplayName!,
                null,
                "none",
                "{}",
                definitionId,
                "active",
                now,
                now,
                null));
            secretSet[connectionId] = entry.ApiKeySet == true;
        }

        foreach (var stale in _store.ListConnections())
        {
            if (stale.OwnerUserId is null
                && IsDefaultConnectionId(stale.ConnectionId)
                && !currentDefaultIds.Contains(stale.ConnectionId))
            {
                _store.DisableInstallationDefault(stale.ConnectionId, now);
            }
        }

        return new ConnectionCatalogSnapshot(
            secretSet,
            inferenceDefinitions,
            mediaDefinitions);
    }
}
