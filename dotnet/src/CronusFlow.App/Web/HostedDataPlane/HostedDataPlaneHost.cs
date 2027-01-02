using CronusFlow.App.Web.Calendar;
using CronusFlow.App.Web.Email;
using CronusFlow.Data.SqlServer;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Export;
using CronusFlow.HostedData.Hosting;
using CronusFlow.HostedData.Queue;
using CronusFlow.HostedData.Scope;
using CronusFlow.HostedData.Secrets;
using CronusFlow.HostedData.State;
using CronusFlow.HostedData.Storage;
using CronusFlow.HostedData.Usage;
using CronusFlow.Platform;

namespace CronusFlow.App.Web.HostedDataPlane;

/// <summary>
/// Thin host wrapper around the default-off hosted data-plane runtime. It adds
/// App-specific OAuth state bridges and request adapters without pulling SQL
/// Server composition into the App assembly.
/// </summary>
internal sealed class HostedDataPlaneHost : IAsyncDisposable
{
    private readonly HostedDataPlaneRuntime _runtime;

    private HostedDataPlaneHost(HostedDataPlaneRuntime runtime)
    {
        _runtime = runtime;
        RequestIdempotency = runtime.SharedIdempotency is null
            ? null
            : new HostedRequestIdempotencyAdapter(runtime.SharedIdempotency, runtime.TimeProvider);
        RequestRateLimiter = runtime.SharedRateLimit is null
            ? null
            : new HostedRequestRateLimitAdapter(runtime.SharedRateLimit);
    }

    public bool Enabled => _runtime.Enabled;

    public TimeProvider TimeProvider => _runtime.TimeProvider;

    public HostedIdempotencyStore? SharedIdempotency => _runtime.SharedIdempotency;

    public HostedRateLimitStore? SharedRateLimit => _runtime.SharedRateLimit;

    public HostedOAuthStateStore? SharedOAuthStates => _runtime.SharedOAuthStates;

    public HostedSchedulerLockStore? SchedulerLocks => _runtime.SchedulerLocks;

    public HostedMergeEventStore? MergeEvents => _runtime.MergeEvents;

    public HostedRuntimeAdmissionService? RuntimeAdmission => _runtime.RuntimeAdmission;

    public HostedObjectStorageAdapter? ObjectStorage => _runtime.ObjectStorage;

    public TenantAwareSecretManager? SecretManager => _runtime.SecretManager;

    public HostedJobQueue? JobQueue => _runtime.JobQueue;

    public HostedUsageSnapshotService? UsageSnapshots => _runtime.UsageSnapshots;

    public HostedTenantExportService? TenantExport => _runtime.TenantExport;

    public IReadOnlyList<IHostedTenantExportProvider> ExportProviders => _runtime.ExportProviders;

    public CronusFlow.HostedData.Providers.HostedPlatformDataExportRunner? ExportJobRunner =>
        _runtime.ExportJobRunner;

    public IHostedRequestIdempotency? RequestIdempotency { get; }

    public IHostedRequestRateLimiter? RequestRateLimiter { get; }

    public IReadOnlyList<HostedLeasedWorkerLoop> WorkerLoops => _runtime.WorkerLoops;

    public IReadOnlyList<IHostedJobHandler> RegisteredHandlers => _runtime.RegisteredHandlers;

    public IReadOnlyList<HostedEnablementMatrixRow> EnablementMatrix => _runtime.EnablementMatrix;

    public bool IsHostedLoopEnabled(string loopName) => _runtime.IsLoopEnabled(loopName);

    public bool TryResolveSignedObjectScope(
        string signedUrl,
        DateTimeOffset now,
        out ObjectStorageScope scope)
    {
        if (ObjectStorage is not null
            && ObjectStorage.TryResolveSignedUrlScope(signedUrl, now, out scope))
        {
            return true;
        }

        scope = null!;
        return false;
    }

    public void RegisterJobHandlers(IReadOnlyList<IHostedJobHandler> handlers) =>
        _runtime.RegisterJobHandlers(handlers);

    public static HostedDataPlaneHost CreateDisabled(Func<string, string?>? environment = null) =>
        new(HostedDataPlaneRuntime.CreateDisabled(environment));

    public static async Task<HostedDataPlaneHost> CreateAsync(
        HostedDataPlaneOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var runtimeOptions = new HostedDataPlaneRuntimeOptions
        {
            Enabled = options.Enabled,
            DataDirectory = options.DataDirectory,
            Environment = options.Environment,
            SqlServerConnectionString = options.SqlServerConnectionString,
            ObjectStorage = options.ObjectStorage,
            SecretManager = options.SecretManager,
            TenantExport = options.TenantExport,
            ExportProviders = options.ExportProviders,
            ExportJobs = options.ExportJobs,
            ExportClock = options.ExportClock,
            JobHandlers = options.JobHandlers,
            ExportAuditSink = options.ExportAuditSink,
            SecretAuditSink = options.SecretAuditSink,
            UsageMetrics = options.UsageMetrics,
            TimeProvider = options.TimeProvider,
            WorkerId = options.WorkerId,
            InitializeSchema = options.InitializeSchema,
        };
        var runtime = await HostedDataPlaneRuntime.CreateAsync(runtimeOptions, cancellationToken)
            .ConfigureAwait(false);
        return new HostedDataPlaneHost(runtime);
    }

    public CalendarOAuthStateStore CreateCalendarOAuthStateStore(string redirectUri)
    {
        if (SharedOAuthStates is null)
        {
            return new CalendarOAuthStateStore();
        }

        return new CalendarOAuthStateStore(
            new HostedCalendarOAuthBridge(SharedOAuthStates, redirectUri, _runtime.TimeProvider));
    }

    public EmailOAuthStateStore CreateEmailOAuthStateStore()
    {
        if (SharedOAuthStates is null)
        {
            return new EmailOAuthStateStore();
        }

        return new EmailOAuthStateStore(new HostedEmailOAuthBridge(SharedOAuthStates));
    }

    public Task RunWorkersAsync(CancellationToken cancellationToken) =>
        _runtime.RunWorkersAsync(cancellationToken);

    public ValueTask DisposeAsync() => _runtime.DisposeAsync();
}
