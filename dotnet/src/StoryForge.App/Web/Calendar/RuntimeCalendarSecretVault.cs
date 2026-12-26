using StoryForge.App.Web.Settings;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Calendar secret adapter backed by the runtime's managed encrypted vault.
/// Only the opaque <c>vault://calendar/...</c> reference is stored by the host;
/// secret values cross the admin runtime transport only when stored or resolved
/// for provider dispatch. Failures fail closed and never include secret values.
/// </summary>
internal sealed class RuntimeCalendarSecretVault : ICalendarSecretVault
{
    private readonly ProviderSettingsTransport _transport;

    public RuntimeCalendarSecretVault(ProviderSettingsTransport transport)
    {
        ArgumentNullException.ThrowIfNull(transport);
        _transport = transport;
    }

    public async Task<string> StoreAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        var reference = CalendarSecretReferences.BuildReference(
            organizationId,
            connectionId);
        if (!CalendarSecretReferences.TryParse(
                reference,
                out var orgSegment,
                out var connectionSegment))
        {
            throw new CalendarVaultException("The calendar vault reference is invalid.");
        }

        try
        {
            var status = await _transport
                .UpdateCalendarSecretAsync(
                    orgSegment,
                    connectionSegment,
                    secret,
                    cancellationToken)
                .ConfigureAwait(false);
            if (status.SecretSet != true)
            {
                throw new CalendarVaultException("The credential vault is not available.");
            }
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception, resolving: false);
        }

        return reference;
    }

    public async Task<string?> ResolveAsync(
        string reference,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CalendarSecretReferences.TryParse(
                reference,
                out var organizationId,
                out var connectionId))
        {
            throw new CalendarVaultException("The calendar vault reference is invalid.");
        }

        try
        {
            var resolved = await _transport
                .ResolveCalendarSecretAsync(
                    organizationId,
                    connectionId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (string.IsNullOrWhiteSpace(resolved.Secret))
            {
                throw new CalendarVaultException(
                    "The credential vault has no connection secret.");
            }

            return resolved.Secret;
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception, resolving: true);
        }
    }

    public async Task<bool> RemoveAsync(
        string reference,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!CalendarSecretReferences.TryParse(
                reference,
                out var organizationId,
                out var connectionId))
        {
            throw new CalendarVaultException("The calendar vault reference is invalid.");
        }

        try
        {
            var status = await _transport
                .UpdateCalendarSecretAsync(
                    organizationId,
                    connectionId,
                    secret: null,
                    cancellationToken)
                .ConfigureAwait(false);
            if (status.SecretSet == true)
            {
                throw new CalendarVaultException("The credential vault is not available.");
            }

            return status.Removed == true;
        }
        catch (ProviderSettingsException exception)
        {
            throw MapFailure(exception, resolving: false);
        }
    }

    private static CalendarVaultException MapFailure(
        ProviderSettingsException exception,
        bool resolving) =>
        exception.StatusCode switch
        {
            400 => new CalendarVaultException("The calendar vault reference is invalid."),
            404 when resolving => new CalendarVaultException(
                "The credential vault has no connection secret."),
            _ => new CalendarVaultException("The credential vault is not available."),
        };
}
