using CronusFlow.Platform;

namespace CronusFlow.HostedData.Export;

public static class HostedTenantExportFormat
{
    public const string FormatName = "sfexport";
    public const int FormatVersion = 1;
    public const string MediaType = "application/vnd.cronusflow.sfexport";
    public const string FileExtension = ".sfexport";
}

/// <summary>
/// Host-owned configuration for per-tenant `.sfexport` v1 export/restore. The
/// service is disabled by default and remains off until an operator sets the
/// hosted export feature flag and encryption key.
/// </summary>
public sealed class HostedTenantExportOptions
{
    public const string EnableEnvironmentVariable = "CRONUSFLOW_HOSTED_TENANT_EXPORT_ENABLED";

    public bool Enabled { get; init; }

    /// <summary>At least 32 random bytes used to derive per-export AES-256-GCM keys.</summary>
    public byte[] ExportEncryptionKey { get; init; } = [];

    public string EncryptionKeyReference { get; init; } = "hosted-export-key:v1";

    public string SourceProvider { get; init; } = "sqlserver";

    public int SourceSchemaVersion { get; init; } = 1;

    public TimeSpan ExportLifetime { get; init; } = TimeSpan.FromHours(24);

    public TimeSpan DownloadUrlLifetime { get; init; } = TimeSpan.FromMinutes(15);

    public long MaxPackageBytes { get; init; } = 512L * 1024 * 1024;

    public int MaxRecordsPerStore { get; init; } = 100_000;

    public int MaxObjectsPerExport { get; init; } = 10_000;

    public IReadOnlyCollection<string> ExcludedStoreNames { get; init; } =
    [
        "platform",
        "control_plane",
        "identity",
        "secrets",
        "vault",
        "commercial",
        "runtime_state",
    ];

    public IReadOnlyCollection<string> ExcludedRecordTypes { get; init; } =
    [
        "secret",
        "credential",
        "oauth_state",
        "oauthstate",
        "idempotency",
        "rate_limit",
        "ratelimit",
        "lease",
        "queue",
        "job",
        "outbox",
        "session",
        "lock",
        "runtime_admission",
        "merge_state",
    ];

    public static bool IsEnabled(Func<string, string?>? environment = null)
    {
        var value = (environment ?? Environment.GetEnvironmentVariable)(EnableEnvironmentVariable)?.Trim();
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.Ordinal);
    }

    internal void Validate()
    {
        if (ExportEncryptionKey is null || ExportEncryptionKey.Length < 32 || ExportEncryptionKey.Length > 256)
        {
            throw new HostedDataException(
                "Hosted export encryption key must contain 32 to 256 bytes.",
                "hosted_export_configuration_invalid");
        }

        if (string.IsNullOrWhiteSpace(EncryptionKeyReference)
            || EncryptionKeyReference.Length > 128
            || EncryptionKeyReference.Any(char.IsControl))
        {
            throw new HostedDataException(
                "Hosted export encryption key reference is not valid.",
                "hosted_export_configuration_invalid");
        }

        if (string.IsNullOrWhiteSpace(SourceProvider) || SourceProvider.Length > 64)
        {
            throw new HostedDataException(
                "Hosted export source provider is not valid.",
                "hosted_export_configuration_invalid");
        }

        if (SourceSchemaVersion < 1)
        {
            throw new HostedDataException(
                "Hosted export source schema version must be positive.",
                "hosted_export_configuration_invalid");
        }

        if (ExportLifetime <= TimeSpan.Zero
            || ExportLifetime > TimeSpan.FromDays(30)
            || DownloadUrlLifetime <= TimeSpan.Zero
            || DownloadUrlLifetime > TimeSpan.FromHours(1)
            || DownloadUrlLifetime > ExportLifetime)
        {
            throw new HostedDataException(
                "Hosted export lifetimes are not valid.",
                "hosted_export_configuration_invalid");
        }

        if (MaxPackageBytes < 1024
            || MaxRecordsPerStore < 1
            || MaxObjectsPerExport < 0)
        {
            throw new HostedDataException(
                "Hosted export size limits are not valid.",
                "hosted_export_configuration_invalid");
        }
    }
}

public sealed record HostedTenantExportRecord(
    string RecordType,
    string RecordId,
    string PayloadJson);

public sealed record HostedTenantExportObject(
    string RelativeKey,
    string ContentType,
    byte[] Content,
    ObjectStorageRetentionClass RetentionClass = ObjectStorageRetentionClass.Temporary);

public sealed record HostedTenantExportStoreSnapshot(
    string StoreName,
    string SchemaVersion,
    IReadOnlyList<HostedTenantExportRecord> Records,
    IReadOnlyList<HostedTenantExportObject> Objects);

public sealed record HostedTenantRestoreTargetInspection(
    bool IsEmpty,
    bool HasPartialContent);

/// <summary>
/// Isolated staging handle for one provider. The provider must not change its
/// canonical store until <see cref="CommitAsync"/> is called, and disposal
/// without commit must discard all staged data.
/// </summary>
public interface IHostedTenantRestoreStaging : IAsyncDisposable
{
    Task CommitAsync(CancellationToken cancellationToken);

    /// <summary>
    /// Best-effort compensation after a later provider or object commit fails.
    /// Providers that cannot compensate must fail closed before commit and keep
    /// all changes inside an uncommitted transaction until <see cref="CommitAsync"/>.
    /// </summary>
    Task RollbackAsync(CancellationToken cancellationToken) => Task.CompletedTask;
}

/// <summary>Module or raw-store adapter that exports one tenant-owned store.</summary>
public interface IHostedTenantExportProvider
{
    string StoreName { get; }

    string SchemaVersion { get; }

    Task<HostedTenantExportStoreSnapshot> ExportAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken);

    Task<HostedTenantRestoreTargetInspection> InspectRestoreTargetAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken);

    Task<IHostedTenantRestoreStaging> StageRestoreAsync(
        HostedTenantExportStoreSnapshot snapshot,
        string accountId,
        string organizationId,
        CancellationToken cancellationToken);
}

public sealed record HostedExportAuditEvent(
    string EventId,
    DateTimeOffset OccurredAt,
    string Action,
    string Outcome,
    string AccountId,
    string OrganizationId,
    string ExportId,
    string? Reason = null);

public interface IHostedExportAuditSink
{
    Task RecordAsync(HostedExportAuditEvent auditEvent, CancellationToken cancellationToken = default);
}

public sealed class InMemoryHostedExportAuditSink : IHostedExportAuditSink
{
    private readonly object _sync = new();
    private readonly List<HostedExportAuditEvent> _events = [];

    public IReadOnlyList<HostedExportAuditEvent> Events
    {
        get
        {
            lock (_sync)
            {
                return _events.ToArray();
            }
        }
    }

    public Task RecordAsync(HostedExportAuditEvent auditEvent, CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        cancellationToken.ThrowIfCancellationRequested();
        lock (_sync)
        {
            _events.Add(auditEvent);
        }

        return Task.CompletedTask;
    }
}

public sealed record HostedExportManifest(
    string Format,
    int FormatVersion,
    string ExportId,
    DateTimeOffset GeneratedAt,
    string AccountId,
    string OrganizationId,
    string SourceProvider,
    int SourceSchemaVersion,
    IReadOnlyList<HostedExportStoreManifest> Stores,
    int TotalRecords,
    int TotalObjects,
    string ContentSha256);

public sealed record HostedExportStoreManifest(
    string StoreName,
    string SchemaVersion,
    int RecordCount,
    string RecordsSha256,
    IReadOnlyList<HostedExportObjectManifest> Objects);

public sealed record HostedExportObjectManifest(
    string RelativeKey,
    string TenantObjectKey,
    string ContentType,
    long SizeBytes,
    string Sha256,
    string EntryName,
    ObjectStorageRetentionClass RetentionClass);

public sealed record HostedTenantExportRequest(
    string AccountId,
    string OrganizationId,
    string? ExportId = null,
    TimeSpan? Lifetime = null,
    TimeSpan? DownloadLifetime = null);

public sealed record HostedTenantExportResult(
    string ExportId,
    string Format,
    int FormatVersion,
    string AccountId,
    string OrganizationId,
    string RelativeKey,
    string TenantObjectKey,
    long SizeBytes,
    string PackageSha256,
    string EncryptionKeyRef,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    HostedSignedUrl SignedUrl,
    HostedExportManifest Manifest);

public sealed record HostedTenantExportJob(
    string ExportId,
    string AccountId,
    string OrganizationId,
    string State,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    string? RelativeObjectKey,
    string? ErrorCode);

public sealed record HostedTenantRestoreRequest(
    string AccountId,
    string OrganizationId,
    string RelativeObjectKey,
    string? IdempotencyKey = null);

public sealed record HostedTenantRestoreResult(
    bool Restored,
    bool IdempotentReplay,
    string ExportId,
    string AccountId,
    string OrganizationId,
    int StoresRestored,
    int RecordsRestored,
    int ObjectsRestored,
    string ManifestHash);
