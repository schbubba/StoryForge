using System.Security.Cryptography;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.HostedData.Storage;
using CronusFlow.Identity;
using CronusFlow.Platform;

namespace CronusFlow.App.Web.HostedDataPlane;

/// <summary>
/// Hosted artifact, document, report and project export content backend. Every
/// object stays under the tenant prefix in the hosted object-storage adapter;
/// no local filesystem path is written or returned. Self-hosted mode never
/// creates this backend and keeps the existing local filesystem behavior.
/// </summary>
public sealed class HostedArtifactContentBackend : IArtifactContentBackend
{
    private readonly HostedObjectStorageAdapter _storage;
    private readonly Func<string, string?> _accountForOrganization;
    private readonly Func<string, IReadOnlyList<string>> _accountsForOrganization;

    public HostedArtifactContentBackend(
        HostedObjectStorageAdapter storage,
        Func<string, string?> accountForOrganization,
        Func<string, IReadOnlyList<string>>? accountsForOrganization = null)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
        _accountForOrganization = accountForOrganization
            ?? throw new ArgumentNullException(nameof(accountForOrganization));
        _accountsForOrganization = accountsForOrganization ?? (organizationId =>
        {
            var accountId = accountForOrganization(organizationId);
            return string.IsNullOrWhiteSpace(accountId) ? [] : [accountId];
        });
    }

    public void Put(
        string organizationId,
        string relativeKey,
        byte[] bytes,
        string contentType)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        var scope = ResolveScope(organizationId);
        var key = HostedArtifactReference.RequireRelativeKey(relativeKey);
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var mediaType = string.IsNullOrWhiteSpace(contentType)
            ? "application/octet-stream"
            : contentType.Trim();
        var idempotencyDigest = Convert.ToHexString(SHA256.HashData(
                System.Text.Encoding.UTF8.GetBytes(
                    $"{scope.AccountId}\n{scope.OrganizationId}\n{key}\n{mediaType}\n{digest}")))
            .ToLowerInvariant();
        _ = _storage.PutAsync(
                new ObjectStoragePutRequest(
                    scope,
                    key,
                    bytes,
                    mediaType,
                    ObjectStorageRetentionClass.Temporary),
                $"artifact:{idempotencyDigest}",
                CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
    }

    public byte[]? Get(string organizationId, string relativeKey)
    {
        var scope = ResolveScope(organizationId);
        var key = HostedArtifactReference.RequireRelativeKey(relativeKey);
        var read = _storage.GetAsync(scope, key, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
        return read?.Content;
    }

    public bool Delete(string organizationId, string relativeKey)
    {
        var scope = ResolveScope(organizationId);
        var key = HostedArtifactReference.RequireRelativeKey(relativeKey);
        return _storage.DeleteAsync(scope, key, CancellationToken.None)
            .ConfigureAwait(false)
            .GetAwaiter()
            .GetResult();
    }

    /// <summary>
    /// Deletes every hosted object, metadata entry and idempotency record for
    /// one organization. The lookup includes inactive account links so removal
    /// still purges objects written before an account link was deactivated.
    /// </summary>
    public async Task<int> PurgeOrganizationAsync(
        string organizationId,
        CancellationToken cancellationToken = default)
    {
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            return 0;
        }

        var org = PlatformRules.RequireId(organizationId, nameof(organizationId));
        var removed = 0;
        foreach (var accountId in _accountsForOrganization(org))
        {
            if (string.IsNullOrWhiteSpace(accountId))
            {
                continue;
            }

            removed += await _storage.DeleteTenantAsync(
                    new ObjectStorageScope(
                        PlatformRules.RequireId(accountId, "accountId"),
                        org),
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return removed;
    }

    private ObjectStorageScope ResolveScope(string organizationId)
    {
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            throw new UnauthorizedAccessException(
                "Hosted artifact storage requires an explicit organization id.");
        }

        var org = PlatformRules.RequireId(organizationId, nameof(organizationId));
        var context = TenantContextScope.Current;
        if (context is not null
            && !string.IsNullOrWhiteSpace(context.OrganizationId)
            && !string.Equals(context.OrganizationId, org, StringComparison.Ordinal))
        {
            throw new UnauthorizedAccessException(
                "The artifact organization does not match the verified tenant context.");
        }

        if (context is not null
            && !string.IsNullOrWhiteSpace(context.AccountId)
            && !string.IsNullOrWhiteSpace(context.OrganizationId))
        {
            return new ObjectStorageScope(
                PlatformRules.RequireId(context.AccountId, "accountId"),
                org);
        }

        var accountId = _accountForOrganization(org);
        if (string.IsNullOrWhiteSpace(accountId))
        {
            throw new UnauthorizedAccessException(
                "The hosted organization has no active account link.");
        }

        return new ObjectStorageScope(
            PlatformRules.RequireId(accountId, "accountId"),
            org);
    }
}
