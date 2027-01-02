using CronusFlow.Platform;

namespace CronusFlow.HostedData;

/// <summary>Base error for hosted data-plane adapters and shared stores.</summary>
public class HostedDataException : Exception
{
    public HostedDataException(string message, string code)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Metadata for an immutable hosted object plus its current stream position.</summary>
public sealed record HostedObjectStream(
    ObjectStorageObject Info,
    Stream Content,
    long? RangeStart = null) : IAsyncDisposable
{
    public async ValueTask DisposeAsync()
    {
        await Content.DisposeAsync().ConfigureAwait(false);
    }
}

/// <summary>Short-lived tenant-bound download URL issued by the hosted object store.</summary>
public sealed record HostedSignedUrl(
    string Url,
    string AccountId,
    string OrganizationId,
    string RelativeKey,
    DateTimeOffset IssuedAt,
    DateTimeOffset ExpiresAt);

/// <summary>Tenant storage usage read from object metadata for quota and metering hooks.</summary>
public sealed record HostedStorageUsage(
    string AccountId,
    string OrganizationId,
    int ObjectCount,
    long TotalBytes);

/// <summary>
/// Hosted object-storage boundary. It extends the Phase 1 <see cref="IObjectStorage"/>
/// contract with streaming, signed URLs, quota and usage reads. Tenant prefixes and
/// path-traversal refusal are enforced by the adapter.
/// </summary>
public interface IHostedObjectStorage : IObjectStorage
{
    long DefaultQuotaBytes { get; }

    Task<HostedSignedUrl> CreateDownloadUrlAsync(
        ObjectStorageScope scope,
        string relativeKey,
        DateTimeOffset now,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default);

    Task<HostedObjectStream?> OpenReadAsync(
        ObjectStorageScope scope,
        string relativeKey,
        long? rangeStart = null,
        CancellationToken cancellationToken = default);

    Task<ObjectStorageRead?> ReadSignedUrlAsync(
        string signedUrl,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<HostedStorageUsage> GetUsageAsync(
        ObjectStorageScope scope,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<ObjectStorageObject>> ListAsync(
        ObjectStorageScope scope,
        string? relativePrefix = null,
        int limit = 1000,
        CancellationToken cancellationToken = default);

    Task<int> DeleteTenantAsync(
        ObjectStorageScope scope,
        CancellationToken cancellationToken = default);
}

/// <summary>Metadata for one tenant-namespaced hosted secret.</summary>
public sealed record HostedSecretMetadata(
    string OrganizationId,
    string Name,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RotatedAt,
    DateTimeOffset? RevokedAt);

/// <summary>A resolved secret value. Callers must not log or export the value.</summary>
public sealed record ResolvedHostedSecret(
    HostedSecretMetadata Metadata,
    byte[] Value) : IDisposable
{
    public void Dispose()
    {
        if (Value.Length > 0)
        {
            System.Security.Cryptography.CryptographicOperations.ZeroMemory(Value);
        }
    }
}

/// <summary>
/// Tenant-aware managed secret boundary for hosted credentials and provider secrets.
/// Every operation requires an explicit server-owned organization id and resolves
/// only inside that tenant namespace.
/// </summary>
public interface IHostedSecretManager
{
    static abstract bool IsSecretReference(string? value);

    Task<HostedSecretMetadata> PutAsync(
        string organizationId,
        string name,
        ReadOnlyMemory<byte> value,
        string? actorId,
        CancellationToken cancellationToken = default);

    Task<HostedSecretMetadata> RotateAsync(
        string organizationId,
        string name,
        ReadOnlyMemory<byte> newValue,
        string? actorId,
        CancellationToken cancellationToken = default);

    Task<HostedSecretMetadata> RevokeAsync(
        string organizationId,
        string name,
        string? actorId,
        CancellationToken cancellationToken = default);

    Task<ResolvedHostedSecret> ResolveAsync(
        string organizationId,
        string name,
        CancellationToken cancellationToken = default);

    Task<HostedSecretMetadata?> GetMetadataAsync(
        string organizationId,
        string name,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HostedSecretMetadata>> ListAsync(
        string organizationId,
        string? actorId,
        CancellationToken cancellationToken = default);
}

/// <summary>Queue/lease state of one hosted background job.</summary>
public sealed record HostedJobRecord(
    string JobId,
    string? OrganizationId,
    bool Trusted,
    string Queue,
    string JobType,
    string PayloadJson,
    string State,
    int Attempts,
    int MaxAttempts,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset? NextAttemptAt,
    string? ErrorCode,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt);

/// <summary>Request to enqueue one hosted job with explicit tenant or trusted tag.</summary>
public sealed record HostedEnqueueJobRequest(
    string? OrganizationId,
    bool Trusted,
    string Queue,
    string JobType,
    string PayloadJson,
    string? IdempotencyKey = null,
    int MaxAttempts = 3,
    DateTimeOffset? NextAttemptAt = null,
    string? JobId = null);

/// <summary>
/// Shared database-backed job/outbox queue with leases. Every job carries an
/// explicit tenant or trusted tag; claims are fenced by lease owner and expiry.
/// </summary>
public interface IHostedJobQueue
{
    Task<HostedJobRecord> EnqueueAsync(
        HostedEnqueueJobRequest request,
        CancellationToken cancellationToken = default);

    Task<HostedJobRecord?> ClaimNextAsync(
        string queue,
        string workerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default);

    Task<bool> HeartbeatAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        DateTimeOffset leaseExpiresAt,
        CancellationToken cancellationToken = default);

    Task<bool> CompleteAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);

    Task<bool> FailAsync(
        string jobId,
        string workerId,
        DateTimeOffset now,
        string errorCode,
        DateTimeOffset? retryAt,
        bool deadLetter,
        CancellationToken cancellationToken = default);

    Task<HostedJobRecord?> GetAsync(
        CronusFlow.HostedData.State.HostedSharedScope scope,
        string jobId,
        CancellationToken cancellationToken = default);

    Task<int> GetDepthAsync(
        CronusFlow.HostedData.State.HostedSharedScope scope,
        string queue,
        CancellationToken cancellationToken = default);

    Task<int> GetDeadLetterCountAsync(
        CronusFlow.HostedData.State.HostedSharedScope scope,
        string queue,
        CancellationToken cancellationToken = default);

    Task<int> RecoverExpiredLeasesAsync(
        CronusFlow.HostedData.State.HostedSharedScope scope,
        string queue,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}

/// <summary>Tenant-scoped usage/storage snapshot for later commercial metering.</summary>
public sealed record HostedUsageSnapshot(
    string SnapshotId,
    string AccountId,
    string OrganizationId,
    DateTimeOffset CapturedAt,
    int Seats,
    int Organizations,
    int Projects,
    int StoredObjects,
    long StoredBytes,
    int Jobs,
    int Runs,
    long ProviderInputTokens,
    long ProviderOutputTokens,
    decimal ProviderEstimatedCostUsd,
    string SourceSchemaVersion,
    string IdempotencyKey);

/// <summary>
/// Read-only hook and writer for tenant usage/storage snapshots. It contains no
/// prompts, secrets or raw provider content and does not implement billing.
/// </summary>
public interface IHostedUsageSnapshotService
{
    Task<HostedUsageSnapshot> CaptureAsync(
        string accountId,
        string organizationId,
        DateTimeOffset now,
        string idempotencyKey,
        CancellationToken cancellationToken = default);

    Task<HostedUsageSnapshot?> GetLatestAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken = default);

    Task<IReadOnlyList<HostedUsageSnapshot>> ListAsync(
        string accountId,
        string organizationId,
        int limit,
        CancellationToken cancellationToken = default);
}
