using CronusFlow.HostedData.Export;
using CronusFlow.HostedData.Queue;
using CronusFlow.HostedData.Secrets;
using CronusFlow.HostedData.Storage;
using CronusFlow.HostedData.Usage;
using CronusFlow.Platform;
using CronusFlow.RawStore.SqlServer;

namespace CronusFlow.HostedData.Hosting;

/// <summary>
/// Host-independent options for the optional Phase 3 hosted data plane. The
/// whole plane is disabled by default and every area stays off until an explicit
/// operator flag enables it.
/// </summary>
public sealed class HostedDataPlaneRuntimeOptions
{
    public const string EnableEnvironmentVariable = "CRONUSFLOW_HOSTED_DATA_PLANE_ENABLED";
    public const string SqlServerHostVariable = "CRONUSFLOW_HOSTED_SQLSERVER_HOST";
    public const string SqlServerPortVariable = "CRONUSFLOW_HOSTED_SQLSERVER_PORT";
    public const string SqlServerDatabaseVariable = "CRONUSFLOW_HOSTED_SQLSERVER_DATABASE";
    public const string SqlServerUsernameVariable = "CRONUSFLOW_HOSTED_SQLSERVER_USERNAME";
    public const string SqlServerPasswordVariable = "CRONUSFLOW_HOSTED_SQLSERVER_PASSWORD";
    public const string SqlServerTrustCertificateVariable =
        "CRONUSFLOW_HOSTED_SQLSERVER_TRUST_SERVER_CERTIFICATE";
    public const string ObjectStorageRootVariable = "CRONUSFLOW_HOSTED_OBJECT_STORAGE_ROOT";
    public const string ObjectStorageSigningKeyVariable = "CRONUSFLOW_HOSTED_OBJECT_STORAGE_SIGNING_KEY";
    public const string ObjectStoragePublicBaseUrlVariable =
        "CRONUSFLOW_HOSTED_OBJECT_STORAGE_PUBLIC_BASE_URL";
    public const string SecretKeyIdVariable = "CRONUSFLOW_HOSTED_SECRET_KEY_ID";
    public const string SecretKeyVariable = "CRONUSFLOW_HOSTED_SECRET_KEY";
    public const string ExportEncryptionKeyVariable = "CRONUSFLOW_HOSTED_EXPORT_ENCRYPTION_KEY";
    public const string RawStorePlatformDatabaseVariable =
        "CRONUSFLOW_HOSTED_RAWSTORE_PLATFORM_DATABASE";
    public const string RawStoreTenantDatabaseVariable =
        "CRONUSFLOW_HOSTED_RAWSTORE_TENANT_DATABASE";

    public bool Enabled { get; init; }

    public string DataDirectory { get; init; } = "data";

    public Func<string, string?>? Environment { get; init; }

    public string? SqlServerConnectionString { get; init; }

    public HostedObjectStorageOptions? ObjectStorage { get; init; }

    public HostedSecretManagerOptions? SecretManager { get; init; }

    public HostedTenantExportOptions? TenantExport { get; init; }

    public IReadOnlyList<IHostedTenantExportProvider> ExportProviders { get; init; } = [];

    /// <summary>
    /// Optional explicit raw-store SQL Server configuration. When omitted, the
    /// runtime derives it from the hosted SQL settings plus the raw-store
    /// platform/tenant database variables when both are present.
    /// </summary>
    public RawStoreSqlServerOptions? RawStore { get; init; }

    /// <summary>
    /// Optional Platform durable export job service. When supplied with hosted
    /// tenant export enabled, the runtime exposes a Platform export job runner.
    /// </summary>
    public DataExportJobService? ExportJobs { get; init; }

    public IPlatformClock? ExportClock { get; init; }

    public IReadOnlyList<IHostedJobHandler> JobHandlers { get; init; } = [];

    public IHostedExportAuditSink? ExportAuditSink { get; init; }

    public IHostedSecretAuditSink? SecretAuditSink { get; init; }

    public IHostedUsageMetricsSource? UsageMetrics { get; init; }

    public TimeProvider? TimeProvider { get; init; }

    public string WorkerId { get; init; } = "hosted-worker";

    public bool InitializeSchema { get; init; } = true;

    public static bool IsEnabled(Func<string, string?>? environment = null)
    {
        var value = (environment ?? System.Environment.GetEnvironmentVariable)(EnableEnvironmentVariable)?.Trim();
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.Ordinal);
    }
}
