using CronusFlow.Platform;

namespace CronusFlow.HostedData.Storage;

/// <summary>
/// Optional tenant-bound signed-URL verification boundary. Host routes that
/// receive a signed URL must pass the caller's server-verified scope so a URL
/// issued for one tenant cannot be presented by another tenant.
/// </summary>
public interface IHostedTenantBoundSignedUrls
{
    Task<ObjectStorageRead?> ReadSignedUrlAsync(
        string signedUrl,
        ObjectStorageScope callerScope,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}
