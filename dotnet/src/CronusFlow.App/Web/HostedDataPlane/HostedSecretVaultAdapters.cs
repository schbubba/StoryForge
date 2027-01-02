using System.Text;
using CronusFlow.App.Web.Calendar;
using CronusFlow.App.Web.Databases;
using CronusFlow.App.Web.Email;
using CronusFlow.App.Web.Operations;
using CronusFlow.App.Web.Webhooks;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Secrets;
using CronusFlow.Identity;
using CronusFlow.Operations;
using CronusFlow.Webhooks;

namespace CronusFlow.App.Web.HostedDataPlane;

/// <summary>Safe status for a tenant-scoped hosted provider credential.</summary>
internal sealed record HostedProviderCredentialStatus(
    bool SecretSet,
    bool Revoked,
    int? Version,
    DateTimeOffset? UpdatedAt);

/// <summary>
/// Bundle of hosted vault adapters. Returns null when no hosted secret manager
/// is configured so self-hosted paths keep their existing vault behavior.
/// </summary>
internal sealed class HostedSecretVaults
{
    private HostedSecretVaults(TenantAwareSecretManager manager)
    {
        Manager = manager;
        Database = new HostedDatabaseSecretVault(manager);
        Email = new HostedEmailSecretVault(manager);
        Webhook = new HostedWebhookSecretVault(manager);
        Calendar = new HostedCalendarSecretVault(manager);
        IntegrationVault = new HostedIntegrationSecretVault(manager);
        IntegrationResolver = new HostedIntegrationSecretResolver(manager);
        ProviderCredentials = new HostedProviderCredentialAdapter(manager);
    }

    public TenantAwareSecretManager Manager { get; }

    public IDatabaseSecretVault Database { get; }

    public IEmailSecretVault Email { get; }

    public IWebhookSecretVault Webhook { get; }

    public ICalendarSecretVault Calendar { get; }

    public HostedIntegrationSecretVault IntegrationVault { get; }

    public IIntegrationSecretResolver IntegrationResolver { get; }

    public HostedProviderCredentialAdapter ProviderCredentials { get; }

    public static HostedSecretVaults? TryCreate(TenantAwareSecretManager? manager) =>
        manager is null ? null : new HostedSecretVaults(manager);
}

internal static class HostedSecretTenant
{
    public static string RequireOrganization(string? organizationId)
    {
        var context = TenantContextScope.Current;
        if (context is null || string.IsNullOrWhiteSpace(context.OrganizationId))
        {
            throw new HostedDataException(
                "Hosted credential access requires a verified tenant context.",
                "tenant_scope_missing");
        }

        var verified = HostedSecretNames.RequireOrganizationId(context.OrganizationId);
        if (!string.IsNullOrWhiteSpace(organizationId)
            && !string.Equals(organizationId, verified, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The requested organization does not match the verified tenant context.",
                "tenant_scope_mismatch");
        }

        return verified;
    }

    public static string? Actor()
    {
        var principal = TenantContextScope.Current?.PrincipalId;
        if (string.IsNullOrWhiteSpace(principal))
        {
            return null;
        }

        try
        {
            return HostedSecretNames.RequireActor(principal);
        }
        catch (HostedDataException)
        {
            return null;
        }
    }

    public static async Task<HostedSecretMetadata> UpsertAsync(
        TenantAwareSecretManager manager,
        string organizationId,
        string secretName,
        string secret,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrEmpty(secret))
        {
            throw new HostedDataException("A hosted secret value is required.", "secret_value_invalid");
        }

        var value = Encoding.UTF8.GetBytes(secret);
        try
        {
            var metadata = await manager.GetMetadataAsync(organizationId, secretName, cancellationToken)
                .ConfigureAwait(false);
            if (metadata is null)
            {
                return await manager.PutAsync(
                        organizationId,
                        secretName,
                        value,
                        Actor(),
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            return metadata.RevokedAt is not null
                ? await manager.ReactivateAsync(
                        organizationId,
                        secretName,
                        value,
                        Actor(),
                        cancellationToken)
                    .ConfigureAwait(false)
                : await manager.RotateAsync(
                        organizationId,
                        secretName,
                        value,
                        Actor(),
                        cancellationToken)
                    .ConfigureAwait(false);
        }
        finally
        {
            Array.Clear(value);
        }
    }

    public static async Task<bool> RevokeAsync(
        TenantAwareSecretManager manager,
        string organizationId,
        string secretName,
        CancellationToken cancellationToken)
    {
        try
        {
            _ = await manager.RevokeAsync(
                    organizationId,
                    secretName,
                    Actor(),
                    cancellationToken)
                .ConfigureAwait(false);
            return true;
        }
        catch (HostedDataException exception) when (exception.Code == "secret_not_found")
        {
            return false;
        }
    }

    public static async Task<string?> ResolveValueAsync(
        TenantAwareSecretManager manager,
        string organizationId,
        string secretName,
        bool missingIsNull,
        CancellationToken cancellationToken)
    {
        try
        {
            using var resolved = await manager.ResolveAsync(organizationId, secretName, cancellationToken)
                .ConfigureAwait(false);
            return Encoding.UTF8.GetString(resolved.Value);
        }
        catch (HostedDataException exception)
            when (missingIsNull && exception.Code is "secret_not_found" or "secret_revoked")
        {
            return null;
        }
    }

}

internal sealed class HostedDatabaseSecretVault : IDatabaseSecretVault
{
    private readonly TenantAwareSecretManager _manager;

    public HostedDatabaseSecretVault(TenantAwareSecretManager manager)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
    }

    public async Task<DatabaseVaultStatus> GetStatusAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            var name = DatabaseName(org, connectionId);
            var metadata = await _manager.GetMetadataAsync(org, name, cancellationToken).ConfigureAwait(false);
            return Status(metadata);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    public async Task<DatabaseVaultStatus> SetAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken)
    {
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(secret);
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            var metadata = await HostedSecretTenant.UpsertAsync(
                    _manager, org, DatabaseName(org, connectionId), secret, cancellationToken)
                .ConfigureAwait(false);
            return Status(metadata);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    public async Task<DatabaseVaultStatus> RemoveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            var removed = await HostedSecretTenant.RevokeAsync(
                    _manager, org, DatabaseName(org, connectionId), cancellationToken)
                .ConfigureAwait(false);
            return new DatabaseVaultStatus(false, removed, false, null);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    public async Task<string?> ResolveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            return await HostedSecretTenant.ResolveValueAsync(
                    _manager, org, DatabaseName(org, connectionId), missingIsNull: true, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    private static string DatabaseName(string organizationId, string connectionId) =>
        $"vault://databases/{organizationId}/{RequireId(connectionId)}";

    private static string RequireId(string connectionId) =>
        HostedSecretNames.RequireName(connectionId);

    private static DatabaseVaultStatus Status(HostedSecretMetadata? metadata) =>
        new(
            metadata is not null && metadata.RevokedAt is null,
            metadata?.RevokedAt is not null,
            RestartRequired: false,
            Warning: null);

    private static DatabaseVaultException Map(HostedDataException exception) =>
        exception.Code is "tenant_scope_missing"
            or "tenant_scope_mismatch"
            or "secret_name_invalid"
            or "secret_reference_invalid"
            or "secret_value_invalid"
            or "secret_tenant_mismatch"
            ? new DatabaseVaultException("The credential vault reference is invalid.")
            : new DatabaseVaultException("The credential vault is not available.");
}

internal sealed class HostedEmailSecretVault : IEmailSecretVault
{
    private readonly TenantAwareSecretManager _manager;

    public HostedEmailSecretVault(TenantAwareSecretManager manager)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
    }

    public async Task<EmailSecretVaultStatus> GetStatusAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            var metadata = await _manager.GetMetadataAsync(
                    org, EmailName(org, connectionId), cancellationToken)
                .ConfigureAwait(false);
            return Status(metadata);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    public async Task<EmailSecretVaultStatus> SetAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken)
    {
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(secret);
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            var metadata = await HostedSecretTenant.UpsertAsync(
                    _manager, org, EmailName(org, connectionId), secret, cancellationToken)
                .ConfigureAwait(false);
            return Status(metadata);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    public async Task<EmailSecretVaultStatus> RemoveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            var removed = await HostedSecretTenant.RevokeAsync(
                    _manager, org, EmailName(org, connectionId), cancellationToken)
                .ConfigureAwait(false);
            return new EmailSecretVaultStatus(false, removed, false, null);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    public async Task<string?> ResolveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            return await HostedSecretTenant.ResolveValueAsync(
                    _manager, org, EmailName(org, connectionId), missingIsNull: true, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    private static string EmailName(string organizationId, string connectionId) =>
        $"vault://email/{organizationId}/{HostedSecretNames.RequireName(connectionId)}";

    private static EmailSecretVaultStatus Status(HostedSecretMetadata? metadata) =>
        new(
            metadata is not null && metadata.RevokedAt is null,
            metadata?.RevokedAt is not null,
            RestartRequired: false,
            Warning: null);

    private static EmailVaultException Map(HostedDataException exception) =>
        exception.Code is "tenant_scope_missing"
            or "tenant_scope_mismatch"
            or "secret_name_invalid"
            or "secret_reference_invalid"
            or "secret_value_invalid"
            or "secret_tenant_mismatch"
            ? new EmailVaultException("The credential vault reference is invalid.")
            : new EmailVaultException("The credential vault is not available.");
}

internal sealed class HostedWebhookSecretVault : IWebhookSecretVault
{
    private readonly TenantAwareSecretManager _manager;

    public HostedWebhookSecretVault(TenantAwareSecretManager manager)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
    }

    public async Task<WebhookSecretVaultStatus> GetStatusAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken)
    {
        try
        {
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            var metadata = await _manager.GetMetadataAsync(
                    org, WebhookName(kind, org, webhookId), cancellationToken)
                .ConfigureAwait(false);
            return Status(metadata);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    public async Task<WebhookSecretVaultStatus> SetAsync(
        string kind,
        string organizationId,
        string webhookId,
        string secret,
        CancellationToken cancellationToken)
    {
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(secret);
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            var metadata = await HostedSecretTenant.UpsertAsync(
                    _manager, org, WebhookName(kind, org, webhookId), secret, cancellationToken)
                .ConfigureAwait(false);
            return Status(metadata);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    public async Task<WebhookSecretVaultStatus> RemoveAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken)
    {
        try
        {
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            var removed = await HostedSecretTenant.RevokeAsync(
                    _manager, org, WebhookName(kind, org, webhookId), cancellationToken)
                .ConfigureAwait(false);
            return new WebhookSecretVaultStatus(false, removed, false, null);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    public async Task<string?> ResolveAsync(
        string kind,
        string organizationId,
        string webhookId,
        CancellationToken cancellationToken)
    {
        try
        {
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            return await HostedSecretTenant.ResolveValueAsync(
                    _manager, org, WebhookName(kind, org, webhookId), missingIsNull: true, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    private static string WebhookName(string kind, string organizationId, string webhookId)
    {
        if (!WebhookSecretReferences.IsValidKind(kind))
        {
            throw new HostedDataException(
                "The webhook secret kind is not valid.", "secret_reference_invalid");
        }

        if (!WebhookSecretReferences.IsSafeId(webhookId))
        {
            throw new HostedDataException(
                "The webhook secret reference is not valid.", "secret_reference_invalid");
        }

        return kind == WebhookSecretReferences.SubscriptionsKind
            ? WebhookSecretReferences.ForSubscription(organizationId, webhookId)
            : WebhookSecretReferences.ForInboundEndpoint(organizationId, webhookId);
    }

    private static WebhookSecretVaultStatus Status(HostedSecretMetadata? metadata) =>
        new(
            metadata is not null && metadata.RevokedAt is null,
            metadata?.RevokedAt is not null,
            RestartRequired: false,
            Warning: null);

    private static WebhooksVaultException Map(HostedDataException exception) =>
        exception.Code is "tenant_scope_missing"
            or "tenant_scope_mismatch"
            or "secret_name_invalid"
            or "secret_reference_invalid"
            or "secret_value_invalid"
            or "secret_tenant_mismatch"
            ? new WebhooksVaultException("The credential vault reference is invalid.")
            : new WebhooksVaultException("The credential vault is not available.");
}

internal sealed class HostedCalendarSecretVault : ICalendarSecretVault
{
    private readonly TenantAwareSecretManager _manager;

    public HostedCalendarSecretVault(TenantAwareSecretManager manager)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
    }

    public async Task<string> StoreAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken)
    {
        try
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(secret);
            var org = HostedSecretTenant.RequireOrganization(organizationId);
            var connection = HostedSecretNames.RequireName(connectionId);
            var reference = CalendarReference(org, connection);
            _ = await HostedSecretTenant.UpsertAsync(
                    _manager, org, reference, secret, cancellationToken)
                .ConfigureAwait(false);
            return reference;
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    public async Task<string?> ResolveAsync(string reference, CancellationToken cancellationToken)
    {
        try
        {
            if (!TryParseReference(reference, out var org, out var name))
            {
                throw new HostedDataException(
                    "The calendar vault reference is invalid.", "secret_reference_invalid");
            }

            var verified = HostedSecretTenant.RequireOrganization(org);
            return await HostedSecretTenant.ResolveValueAsync(
                    _manager, verified, name, missingIsNull: false, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HostedDataException exception)
        {
            if (exception.Code is "secret_not_found" or "secret_revoked")
            {
                throw new CalendarVaultException(
                    "The credential vault has no connection secret.");
            }

            throw Map(exception);
        }
    }

    public async Task<bool> RemoveAsync(string reference, CancellationToken cancellationToken)
    {
        try
        {
            if (!TryParseReference(reference, out var org, out var name))
            {
                throw new HostedDataException(
                    "The calendar vault reference is invalid.", "secret_reference_invalid");
            }

            var verified = HostedSecretTenant.RequireOrganization(org);
            return await HostedSecretTenant.RevokeAsync(
                    _manager, verified, name, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HostedDataException exception)
        {
            throw Map(exception);
        }
    }

    private static string CalendarReference(string organizationId, string connectionId)
    {
        var legacy = CalendarSecretReferences.BuildReference(organizationId, connectionId);
        if (CalendarSecretReferences.TryParse(legacy, out var org, out var id)
            && string.Equals(org, organizationId, StringComparison.Ordinal)
            && string.Equals(id, connectionId, StringComparison.Ordinal))
        {
            return legacy;
        }

        return HostedSecretNames.ForTenant(organizationId, $"calendar/{connectionId}");
    }

    private static bool TryParseReference(
        string? reference,
        out string organizationId,
        out string secretName)
    {
        organizationId = string.Empty;
        secretName = string.Empty;
        if (string.IsNullOrWhiteSpace(reference))
        {
            return false;
        }

        if (reference.StartsWith(HostedSecretNames.HostedPrefix, StringComparison.OrdinalIgnoreCase))
        {
            if (!HostedSecretNames.TryGetEmbeddedOrganization(reference, out organizationId))
            {
                return false;
            }

            secretName = reference.Trim();
            return true;
        }

        if (!CalendarSecretReferences.TryParse(reference, out organizationId, out var connectionId))
        {
            return false;
        }

        secretName = CalendarSecretReferences.BuildReference(organizationId, connectionId);
        return true;
    }

    private static CalendarVaultException Map(HostedDataException exception) =>
        exception.Code is "tenant_scope_missing"
            or "tenant_scope_mismatch"
            or "secret_name_invalid"
            or "secret_reference_invalid"
            or "secret_value_invalid"
            or "secret_tenant_mismatch"
            ? new CalendarVaultException("The calendar vault reference is invalid.")
            : new CalendarVaultException("The credential vault is not available.");
}

internal sealed class HostedIntegrationSecretVault
{
    private readonly TenantAwareSecretManager _manager;

    public HostedIntegrationSecretVault(TenantAwareSecretManager manager)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
    }

    public async Task<string> SetAsync(
        string organizationId,
        string connectionId,
        string secret,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(secret);
        var org = HostedSecretTenant.RequireOrganization(organizationId);
        var reference = IntegrationName(org, connectionId);
        _ = await HostedSecretTenant.UpsertAsync(
                _manager, org, reference, secret, cancellationToken)
            .ConfigureAwait(false);
        return reference;
    }

    public async Task<bool> RemoveAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        var org = HostedSecretTenant.RequireOrganization(organizationId);
        return await HostedSecretTenant.RevokeAsync(
                _manager, org, IntegrationName(org, connectionId), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<string?> ResolveValueAsync(
        string organizationId,
        string connectionId,
        CancellationToken cancellationToken)
    {
        var org = HostedSecretTenant.RequireOrganization(organizationId);
        return await HostedSecretTenant.ResolveValueAsync(
                _manager, org, IntegrationName(org, connectionId), missingIsNull: true, cancellationToken)
            .ConfigureAwait(false);
    }

    private static string IntegrationName(string organizationId, string connectionId) =>
        IntegrationSecretReferences.BuildReference(
            organizationId,
            HostedSecretNames.RequireName(connectionId));
}

internal sealed class HostedIntegrationSecretResolver : IIntegrationSecretResolver
{
    private readonly TenantAwareSecretManager _manager;

    public HostedIntegrationSecretResolver(TenantAwareSecretManager manager)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
    }

    public async Task<string?> ResolveSecretAsync(
        string organizationId,
        string connectionId,
        string secretReference,
        CancellationToken cancellationToken = default)
    {
        try
        {
            if (string.IsNullOrWhiteSpace(connectionId)
                || !IntegrationSecretReferences.TryParse(
                    secretReference, out var refOrg, out var refConnection)
                || !string.Equals(refOrg, organizationId, StringComparison.Ordinal)
                || !string.Equals(refConnection, connectionId, StringComparison.Ordinal))
            {
                return null;
            }

            var org = HostedSecretTenant.RequireOrganization(organizationId);
            return await HostedSecretTenant.ResolveValueAsync(
                    _manager,
                    org,
                    IntegrationSecretReferences.BuildReference(org, connectionId),
                    missingIsNull: true,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (HostedDataException)
        {
            return null;
        }
    }
}

internal sealed class HostedProviderCredentialAdapter
{
    private readonly TenantAwareSecretManager _manager;

    public HostedProviderCredentialAdapter(TenantAwareSecretManager manager)
    {
        _manager = manager ?? throw new ArgumentNullException(nameof(manager));
    }

    public async Task<HostedProviderCredentialStatus> GetStatusAsync(
        string organizationId,
        string providerId,
        CancellationToken cancellationToken)
    {
        var org = HostedSecretTenant.RequireOrganization(organizationId);
        var metadata = await _manager.GetMetadataAsync(
                org, ProviderName(org, providerId), cancellationToken)
            .ConfigureAwait(false);
        return Status(metadata);
    }

    public async Task<HostedProviderCredentialStatus> SetAsync(
        string organizationId,
        string providerId,
        string credential,
        CancellationToken cancellationToken)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(credential);
        var org = HostedSecretTenant.RequireOrganization(organizationId);
        var metadata = await HostedSecretTenant.UpsertAsync(
                _manager, org, ProviderName(org, providerId), credential, cancellationToken)
            .ConfigureAwait(false);
        return Status(metadata);
    }

    public async Task<HostedProviderCredentialStatus> RemoveAsync(
        string organizationId,
        string providerId,
        CancellationToken cancellationToken)
    {
        var org = HostedSecretTenant.RequireOrganization(organizationId);
        var removed = await HostedSecretTenant.RevokeAsync(
                _manager, org, ProviderName(org, providerId), cancellationToken)
            .ConfigureAwait(false);
        return new HostedProviderCredentialStatus(false, removed, null, null);
    }

    public async Task<string?> ResolveAsync(
        string organizationId,
        string providerId,
        CancellationToken cancellationToken)
    {
        var org = HostedSecretTenant.RequireOrganization(organizationId);
        return await HostedSecretTenant.ResolveValueAsync(
                _manager,
                org,
                ProviderName(org, providerId),
                missingIsNull: true,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static string ProviderName(string organizationId, string providerId) =>
        HostedSecretNames.ForTenant(
            organizationId,
            $"providers/{HostedSecretNames.RequireName(providerId)}/credential");

    private static HostedProviderCredentialStatus Status(HostedSecretMetadata? metadata) =>
        new(
            metadata is not null && metadata.RevokedAt is null,
            metadata?.RevokedAt is not null,
            metadata?.Version,
            metadata?.RotatedAt ?? metadata?.CreatedAt);
}
