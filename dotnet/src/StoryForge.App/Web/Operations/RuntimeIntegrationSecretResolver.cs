using StoryForge.App.Web.Settings;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Resolves Operations integration secrets from the runtime managed vault
/// through the admin-only runtime route. Every unavailable, missing, corrupt
/// or mismatched-organization result fails closed with no value and no log.
/// </summary>
internal sealed class RuntimeIntegrationSecretResolver : IIntegrationSecretResolver
{
    private readonly ProviderSettingsTransport _transport;

    public RuntimeIntegrationSecretResolver(ProviderSettingsTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public async Task<string?> ResolveSecretAsync(
        string organizationId,
        string connectionId,
        string secretReference,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(connectionId)
            || !IntegrationSecretReferences.TryParse(
                secretReference,
                out var referenceOrganizationId,
                out var referenceConnectionId)
            || !string.Equals(
                referenceOrganizationId,
                organizationId,
                StringComparison.Ordinal)
            || !string.Equals(
                referenceConnectionId,
                connectionId,
                StringComparison.Ordinal))
        {
            return null;
        }

        try
        {
            var resolved = await _transport
                .ResolveIntegrationSecretAsync(
                    organizationId,
                    connectionId,
                    cancellationToken)
                .ConfigureAwait(false);
            return string.IsNullOrWhiteSpace(resolved.Secret)
                ? null
                : resolved.Secret;
        }
        catch (ProviderSettingsException)
        {
            return null;
        }
    }
}
