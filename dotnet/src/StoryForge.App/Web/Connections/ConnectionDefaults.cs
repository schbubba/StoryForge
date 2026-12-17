using InferencePlatform.Generated.Models;
using StoryForge.App.Web.Settings;

namespace StoryForge.App.Web.Connections;

/// <summary>
/// One synchronized view of the runtime catalog and its installation defaults.
/// </summary>
internal sealed record PublicConfigFieldSpec(
    string Name,
    string? Type,
    IReadOnlyList<string> Allowed);

internal sealed record ConnectionCatalogSnapshot(
    IReadOnlyDictionary<string, bool> SecretSet,
    IReadOnlySet<string> KeyedInferenceDefinitions,
    IReadOnlySet<string> KeyedMediaDefinitions,
    IReadOnlyDictionary<string, IReadOnlyList<PublicConfigFieldSpec>> PublicConfigFields)
{
    public IReadOnlyList<PublicConfigFieldSpec> PublicConfigFor(string serviceKind) =>
        PublicConfigFields.TryGetValue(serviceKind, out var fields) ? fields : [];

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

    public static bool IsUnboundDefault(ConnectionException exception, string connectionId) =>
        exception.StatusCode == 404 && IsDefaultConnectionId(connectionId);

    public static string DefaultConnectionId(string serviceKind)
    {
        var separator = serviceKind.IndexOf(':', StringComparison.Ordinal);
        if (separator <= 0 || separator != serviceKind.LastIndexOf(':'))
        {
            throw new ConnectionException(
                400,
                $"Service kind '{serviceKind}' is invalid for a workflow connection.",
                "workflow_connection_invalid");
        }

        var category = serviceKind[..separator];
        var definitionId = serviceKind[(separator + 1)..];
        return category switch
        {
            "inference" => InferencePrefix + definitionId,
            "media" => MediaPrefix + definitionId,
            _ => throw new ConnectionException(
                400,
                $"Service kind '{serviceKind}' is not a provider or media service.",
                "workflow_connection_invalid"),
        };
    }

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
        var publicConfigFields =
            new Dictionary<string, IReadOnlyList<PublicConfigFieldSpec>>(StringComparer.Ordinal);

        foreach (var entry in config.Integrations)
        {
            if (string.IsNullOrWhiteSpace(entry.DefinitionId)
                || entry.AcceptsApiKey != true)
            {
                continue;
            }

            var definitionId = entry.DefinitionId!;
            var serviceKind = "inference:" + definitionId;
            var connectionId = InferencePrefix + definitionId;
            inferenceDefinitions.Add(definitionId);
            publicConfigFields[serviceKind] = ToPublicConfigFields(entry.PublicConfig);
            currentDefaultIds.Add(connectionId);
            _store.UpsertInstallationDefault(new ConnectionRecord(
                connectionId,
                null,
                serviceKind,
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
            var serviceKind = "media:" + definitionId;
            var connectionId = MediaPrefix + definitionId;
            mediaDefinitions.Add(definitionId);
            publicConfigFields[serviceKind] = ToPublicConfigFields(entry.PublicConfig);
            currentDefaultIds.Add(connectionId);
            _store.UpsertInstallationDefault(new ConnectionRecord(
                connectionId,
                null,
                serviceKind,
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
            mediaDefinitions,
            publicConfigFields);
    }

    private static IReadOnlyList<PublicConfigFieldSpec> ToPublicConfigFields(
        IReadOnlyList<PublicConfigFieldView>? fields)
    {
        if (fields is null)
        {
            return [];
        }

        return fields
            .Where(field => !string.IsNullOrWhiteSpace(field.Name))
            .Select(field => new PublicConfigFieldSpec(
                field.Name!,
                field.Type switch
                {
                    PublicConfigFieldView_type.String => "string",
                    PublicConfigFieldView_type.Integer => "integer",
                    PublicConfigFieldView_type.Number => "number",
                    PublicConfigFieldView_type.Boolean => "boolean",
                    _ => null,
                },
                field.Allowed?.ToArray() ?? []))
            .ToArray();
    }
}
