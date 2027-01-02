using CronusFlow.Data.SqlServer;
using CronusFlow.HostedData.Export;
using CronusFlow.HostedData.Providers;
using CronusFlow.HostedData.Queue;
using CronusFlow.HostedData.Scope;
using CronusFlow.HostedData.Secrets;
using CronusFlow.HostedData.State;
using CronusFlow.HostedData.Storage;
using CronusFlow.HostedData.Usage;
using CronusFlow.Platform;
using CronusFlow.RawStore.SqlServer;
using Microsoft.Data.SqlClient;

namespace CronusFlow.HostedData.Hosting;

/// <summary>
/// Default-off composition root for the hosted data plane. When the explicit
/// host flag is unset, this runtime opens no database, reads no keys and exposes
/// no hosted adapter. When enabled, each area is constructed only behind its
/// own default-off flag and missing configuration fails closed.
/// </summary>
public sealed class HostedDataPlaneRuntime : IAsyncDisposable
{
    private readonly TimeProvider _time;
    private readonly Func<string, string?> _environment;
    private readonly List<HostedLeasedWorkerLoop> _workerLoops;
    private readonly HostedJobQueue? _jobQueue;
    private readonly IReadOnlyList<HostedBackgroundLoop> _enabledLoops;
    private readonly string _workerId;
    private readonly List<IHostedJobHandler> _registeredHandlers = [];

    private HostedDataPlaneRuntime(
        bool enabled,
        TimeProvider time,
        Func<string, string?> environment,
        HostedIdempotencyStore? sharedIdempotency,
        HostedRateLimitStore? sharedRateLimit,
        HostedOAuthStateStore? sharedOAuthStates,
        HostedSchedulerLockStore? schedulerLocks,
        HostedMergeEventStore? mergeEvents,
        HostedRuntimeAdmissionService? runtimeAdmission,
        HostedObjectStorageAdapter? objectStorage,
        TenantAwareSecretManager? secretManager,
        HostedJobQueue? jobQueue,
        HostedUsageSnapshotService? usageSnapshots,
        HostedTenantExportService? tenantExport,
        IReadOnlyList<IHostedTenantExportProvider> exportProviders,
        HostedPlatformDataExportRunner? exportJobRunner,
        IReadOnlyList<HostedLeasedWorkerLoop> workerLoops,
        IReadOnlyList<HostedBackgroundLoop> enabledLoops,
        string workerId,
        IReadOnlyList<HostedEnablementMatrixRow> enablementMatrix,
        IReadOnlyList<IHostedJobHandler>? initialHandlers = null)
    {
        Enabled = enabled;
        if (initialHandlers is not null)
        {
            _registeredHandlers.AddRange(initialHandlers);
        }

        _time = time;
        _environment = environment;
        SharedIdempotency = sharedIdempotency;
        SharedRateLimit = sharedRateLimit;
        SharedOAuthStates = sharedOAuthStates;
        SchedulerLocks = schedulerLocks;
        MergeEvents = mergeEvents;
        RuntimeAdmission = runtimeAdmission;
        ObjectStorage = objectStorage;
        SecretManager = secretManager;
        JobQueue = jobQueue;
        UsageSnapshots = usageSnapshots;
        TenantExport = tenantExport;
        ExportProviders = exportProviders;
        ExportJobRunner = exportJobRunner;
        _workerLoops = workerLoops.ToList();
        _jobQueue = jobQueue;
        _enabledLoops = enabledLoops;
        _workerId = string.IsNullOrWhiteSpace(workerId) ? "hosted-worker" : workerId.Trim();
        EnablementMatrix = enablementMatrix;
    }

    public bool Enabled { get; }

    public TimeProvider TimeProvider => _time;

    public Func<string, string?> Environment => _environment;

    public HostedIdempotencyStore? SharedIdempotency { get; }

    public HostedRateLimitStore? SharedRateLimit { get; }

    public HostedOAuthStateStore? SharedOAuthStates { get; }

    public HostedSchedulerLockStore? SchedulerLocks { get; }

    public HostedMergeEventStore? MergeEvents { get; }

    public HostedRuntimeAdmissionService? RuntimeAdmission { get; }

    public HostedObjectStorageAdapter? ObjectStorage { get; }

    public TenantAwareSecretManager? SecretManager { get; }

    public HostedJobQueue? JobQueue { get; }

    public HostedUsageSnapshotService? UsageSnapshots { get; }

    public HostedTenantExportService? TenantExport { get; }

    public IReadOnlyList<IHostedTenantExportProvider> ExportProviders { get; }

    public HostedPlatformDataExportRunner? ExportJobRunner { get; }

    public IReadOnlyList<HostedLeasedWorkerLoop> WorkerLoops => _workerLoops;

    public IReadOnlyList<IHostedJobHandler> RegisteredHandlers => _registeredHandlers;

    public IReadOnlyList<HostedEnablementMatrixRow> EnablementMatrix { get; }

    public bool IsLoopEnabled(string loopName) =>
        Enabled && _enabledLoops.Any(loop => string.Equals(loop.Name, loopName, StringComparison.Ordinal));

    /// <summary>
    /// Adds concrete job handlers after construction and creates any enabled
    /// leased worker loops that now have handlers. Called by the host once its
    /// services exist; ignored when the hosted plane is disabled.
    /// </summary>
    public void RegisterJobHandlers(IReadOnlyList<IHostedJobHandler> handlers)
    {
        ArgumentNullException.ThrowIfNull(handlers);
        if (!Enabled || handlers.Count == 0)
        {
            return;
        }

        _registeredHandlers.AddRange(handlers);
        var handlerMap = new Dictionary<string, IHostedJobHandler>(StringComparer.Ordinal);
        foreach (var handler in _registeredHandlers)
        {
            handlerMap[handler.Queue + "|" + handler.JobType] = handler;
        }

        foreach (var loop in _enabledLoops)
        {
            if (_workerLoops.Any(existing => string.Equals(
                    existing.Loop.Name,
                    loop.Name,
                    StringComparison.Ordinal)))
            {
                continue;
            }

            var loopHandlers = handlerMap.Values
                .Where(handler => string.Equals(handler.Queue, loop.Queue, StringComparison.Ordinal))
                .ToArray();
            if (loopHandlers.Length == 0)
            {
                continue;
            }

            if (_jobQueue is null)
            {
                throw ConfigurationError(
                    "Hosted workers require a shared job queue and its SQL Server connection.");
            }

            _workerLoops.Add(new HostedLeasedWorkerLoop(
                _jobQueue,
                loop.Name,
                $"{_workerId}:{loop.Name}",
                loopHandlers,
                time: _time,
                environment: _environment));
        }
    }

    public static HostedDataPlaneRuntime CreateDisabled(Func<string, string?>? environment = null) =>
        new(
            false,
            TimeProvider.System,
            environment ?? System.Environment.GetEnvironmentVariable,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            null,
            [],
            null,
            [],
            [],
            "hosted-worker",
            []);

    public static async Task<HostedDataPlaneRuntime> CreateAsync(
        HostedDataPlaneRuntimeOptions options,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        var environment = options.Environment ?? System.Environment.GetEnvironmentVariable;
        var enabled = options.Enabled || HostedDataPlaneRuntimeOptions.IsEnabled(environment);
        if (!enabled)
        {
            return CreateDisabled(environment);
        }

        var time = options.TimeProvider ?? TimeProvider.System;
        var clock = () => time.GetUtcNow();
        var objectStorageFlag = HostedDataPlaneFlags.IsEnabled(HostedDataPlaneFlags.ObjectStorage, environment)
            || options.ObjectStorage?.Enabled == true;
        var secretFlag = HostedDataPlaneFlags.IsEnabled(HostedDataPlaneFlags.SecretManager, environment);
        var usageFlag = HostedDataPlaneFlags.IsEnabled(HostedDataPlaneFlags.UsageSnapshots, environment);
        var exportFlag = HostedTenantExportOptions.IsEnabled(environment)
            || options.TenantExport?.Enabled == true;
        var queueFlag = HostedDataPlaneFlags.IsEnabled(HostedDataPlaneFlags.JobQueue, environment);
        var idempotencyFlag = HostedSharedStateFlags.IsEnabled(HostedSharedStateFlags.Idempotency, environment);
        var rateLimitFlag = HostedSharedStateFlags.IsEnabled(HostedSharedStateFlags.RateLimit, environment);
        var oauthFlag = HostedSharedStateFlags.IsEnabled(HostedSharedStateFlags.OAuthState, environment);
        var schedulerFlag = HostedSharedStateFlags.IsEnabled(HostedSharedStateFlags.SchedulerLock, environment);
        var mergeFlag = HostedSharedStateFlags.IsEnabled(HostedSharedStateFlags.MergeEvent, environment);
        var admissionFlag = HostedSharedStateFlags.IsEnabled(HostedSharedStateFlags.RuntimeAdmission, environment);
        var enabledLoops = HostedLeasedWorkerLoop.EnabledLoops(environment);
        var workersFlag = enabledLoops.Count > 0;

        var anySql = secretFlag || usageFlag || queueFlag || workersFlag
            || idempotencyFlag || rateLimitFlag || oauthFlag
            || schedulerFlag || mergeFlag || admissionFlag || exportFlag;
        CronusFlowSqlServerOptions? sql = null;
        if (anySql)
        {
            sql = ResolveSqlOptions(environment);
        }

        var connectionString = options.SqlServerConnectionString;
        if (anySql && connectionString is null && sql is not null)
        {
            connectionString = BuildConnectionStringFromEnvironment(environment);
        }

        Func<SqlConnection>? connectionFactory = null;
        if (!string.IsNullOrWhiteSpace(connectionString))
        {
            var captured = connectionString;
            connectionFactory = () => new SqlConnection(captured);
        }

        if (anySql && sql is null)
        {
            throw ConfigurationError(
                "Hosted data-plane SQL Server host, database, username and password are required when SQL-backed areas are enabled.");
        }

        if ((usageFlag || queueFlag || workersFlag)
            && connectionFactory is null
            && string.IsNullOrWhiteSpace(options.SqlServerConnectionString))
        {
            throw ConfigurationError(
                "Hosted queue and usage paths require an explicit SQL Server connection string or environment settings.");
        }

        if (anySql && options.InitializeSchema
            && (idempotencyFlag || rateLimitFlag || oauthFlag
                || schedulerFlag || mergeFlag || admissionFlag))
        {
            await HostedSharedStateSchema.InitializeAsync(sql!, cancellationToken, environment)
                .ConfigureAwait(false);
        }

        var sharedIdempotency = idempotencyFlag
            ? new HostedIdempotencyStore(sql!, clock, environment)
            : null;
        var sharedRateLimit = rateLimitFlag
            ? new HostedRateLimitStore(sql!, environment)
            : null;
        var sharedOAuthStates = oauthFlag
            ? new HostedOAuthStateStore(sql!, environment)
            : null;
        var schedulerLocks = schedulerFlag
            ? new HostedSchedulerLockStore(sql!, environment)
            : null;
        var mergeEvents = mergeFlag
            ? new HostedMergeEventStore(sql!, environment)
            : null;
        var runtimeAdmission = admissionFlag
            ? new HostedRuntimeAdmissionService(sql!, environment)
            : null;

        HostedObjectStorageAdapter? objectStorage = null;
        if (objectStorageFlag)
        {
            var objectOptions = options.ObjectStorage ?? ResolveObjectStorageOptions(options, environment);
            if (!objectOptions.Enabled)
            {
                throw ConfigurationError(
                    "Hosted object storage options are present but not enabled.");
            }

            objectStorage = new HostedObjectStorageAdapter(objectOptions, time);
        }

        TenantAwareSecretManager? secretManager = null;
        if (secretFlag)
        {
            var secretOptions = options.SecretManager ?? ResolveSecretOptions(environment);
            if (options.InitializeSchema)
            {
                await TenantAwareSecretManager.InitializeSchemaAsync(sql!, cancellationToken, environment)
                    .ConfigureAwait(false);
            }

            var maxConnections = Math.Clamp(sql!.MaxPoolSize, 1, 100);
            var pool = new CronusFlowSqlServerTenantPool(
                sql,
                "hosted-secrets",
                maxConnections,
                maxConnections,
                acquisitionTimeout: TimeSpan.FromSeconds(10));
            secretManager = new TenantAwareSecretManager(
                pool,
                secretOptions,
                options.SecretAuditSink,
                time,
                environment);
        }

        HostedTenantExportService? tenantExport = null;
        IReadOnlyList<IHostedTenantExportProvider> exportProviders = [];
        HostedPlatformDataExportRunner? exportJobRunner = null;
        if (exportFlag)
        {
            if (objectStorage is null)
            {
                throw ConfigurationError(
                    "Hosted tenant export requires hosted object storage to be enabled.");
            }

            var exportOptions = options.TenantExport ?? ResolveTenantExportOptions(environment);
            if (!exportOptions.Enabled)
            {
                throw ConfigurationError(
                    "Hosted tenant export options are present but not enabled.");
            }

            exportProviders = ResolveExportProviders(
                options,
                environment,
                connectionString,
                objectStorage);
            tenantExport = new HostedTenantExportService(
                objectStorage,
                exportProviders,
                exportOptions,
                options.ExportAuditSink,
                time);
            if (options.ExportJobs is not null)
            {
                exportJobRunner = new HostedPlatformDataExportRunner(
                    tenantExport,
                    options.ExportJobs,
                    options.ExportClock,
                    exportOptions.DownloadUrlLifetime);
            }
        }

        HostedUsageSnapshotService? usageSnapshots = null;
        if (usageFlag)
        {
            if (connectionFactory is null)
            {
                throw ConfigurationError(
                    "Hosted usage snapshots require a SQL Server connection factory.");
            }

            usageSnapshots = new HostedUsageSnapshotService(
                connectionFactory,
                options.UsageMetrics,
                objectStorage,
                time,
                environment);
            if (options.InitializeSchema)
            {
                await usageSnapshots.InitializeAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        HostedJobQueue? jobQueue = null;
        if (queueFlag || workersFlag)
        {
            if (connectionFactory is null)
            {
                throw ConfigurationError(
                    "Hosted job queue requires a SQL Server connection factory.");
            }

            jobQueue = new HostedJobQueue(connectionFactory, time, environment);
            if (options.InitializeSchema)
            {
                await jobQueue.InitializeAsync(cancellationToken).ConfigureAwait(false);
            }
        }

        var handlers = new List<IHostedJobHandler>(options.JobHandlers);
        if (usageSnapshots is not null)
        {
            handlers.Add(new HostedUsageSnapshotJobHandler(usageSnapshots, time));
        }

        var handlerMap = new Dictionary<string, IHostedJobHandler>(StringComparer.Ordinal);
        foreach (var handler in handlers)
        {
            handlerMap[handler.Queue + "|" + handler.JobType] = handler;
        }

        var workerLoops = new List<HostedLeasedWorkerLoop>();
        foreach (var loop in enabledLoops)
        {
            if (jobQueue is null)
            {
                throw ConfigurationError(
                    "Hosted workers require a shared job queue and its SQL Server connection.");
            }

            var loopHandlers = handlerMap.Values
                .Where(handler => string.Equals(handler.Queue, loop.Queue, StringComparison.Ordinal))
                .ToArray();
            if (loopHandlers.Length == 0)
            {
                // Do not claim and fail jobs for loops whose handlers have not
                // been registered yet. The host calls RegisterJobHandlers once
                // its services exist.
                continue;
            }

            workerLoops.Add(new HostedLeasedWorkerLoop(
                jobQueue,
                loop.Name,
                $"{options.WorkerId}:{loop.Name}",
                loopHandlers,
                time: time,
                environment: environment));
        }

        return new HostedDataPlaneRuntime(
            true,
            time,
            environment,
            sharedIdempotency,
            sharedRateLimit,
            sharedOAuthStates,
            schedulerLocks,
            mergeEvents,
            runtimeAdmission,
            objectStorage,
            secretManager,
            jobQueue,
            usageSnapshots,
            tenantExport,
            exportProviders,
            exportJobRunner,
            workerLoops,
            enabledLoops,
            options.WorkerId,
            HostedDataPlaneFlags.BuildEnablementMatrix(environment),
            handlers);
    }

    /// <summary>Runs the enabled shared worker loops until the host stops.</summary>
    public async Task RunWorkersAsync(CancellationToken cancellationToken)
    {
        if (WorkerLoops.Count == 0)
        {
            return;
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            var processed = false;
            foreach (var loop in WorkerLoops)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    processed |= await loop.RunOnceAsync(cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
                catch (HostedDataException)
                {
                    // A closed flag or transient queue failure must not stop
                    // the host; the next tick rechecks the shared queue.
                }
            }

            if (!processed)
            {
                try
                {
                    await Task.Delay(TimeSpan.FromSeconds(1), _time, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    return;
                }
            }
        }
    }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;

    private static CronusFlowSqlServerOptions ResolveSqlOptions(Func<string, string?> environment)
    {
        var host = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerHostVariable);
        var database = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerDatabaseVariable);
        var username = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerUsernameVariable);
        var password = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerPasswordVariable);
        var port = 1433;
        var portText = ReadOptional(environment, HostedDataPlaneRuntimeOptions.SqlServerPortVariable);
        if (portText is not null
            && (!int.TryParse(portText, out port) || port is < 1 or > 65535))
        {
            throw ConfigurationError("Hosted SQL Server port is not valid.");
        }

        var trust = string.Equals(
            ReadOptional(environment, HostedDataPlaneRuntimeOptions.SqlServerTrustCertificateVariable),
            "true",
            StringComparison.OrdinalIgnoreCase)
            || ReadOptional(environment, HostedDataPlaneRuntimeOptions.SqlServerTrustCertificateVariable) == "1";
        return new CronusFlowSqlServerOptions(
            host,
            port,
            database,
            username,
            password,
            encrypt: true,
            trustServerCertificate: trust,
            pooling: true,
            maxPoolSize: 50,
            applicationName: "cronusflow-host");
    }

    private static string BuildConnectionStringFromEnvironment(Func<string, string?> environment)
    {
        var host = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerHostVariable);
        var database = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerDatabaseVariable);
        var username = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerUsernameVariable);
        var password = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerPasswordVariable);
        var port = 1433;
        var portText = ReadOptional(environment, HostedDataPlaneRuntimeOptions.SqlServerPortVariable);
        if (portText is not null
            && (!int.TryParse(portText, out port) || port is < 1 or > 65535))
        {
            throw ConfigurationError("Hosted SQL Server port is not valid.");
        }

        var trustText = ReadOptional(environment, HostedDataPlaneRuntimeOptions.SqlServerTrustCertificateVariable);
        var trust = string.Equals(trustText, "true", StringComparison.OrdinalIgnoreCase)
            || trustText == "1";
        return new SqlConnectionStringBuilder
        {
            DataSource = port == 1433 ? host : $"{host},{port}",
            InitialCatalog = database,
            UserID = username,
            Password = password,
            ApplicationName = "cronusflow-host",
            Pooling = true,
            MaxPoolSize = 50,
            MinPoolSize = 0,
            ConnectTimeout = 5,
            CommandTimeout = 30,
            Encrypt = true,
            TrustServerCertificate = trust,
            MultipleActiveResultSets = false,
        }.ConnectionString;
    }

    private static IReadOnlyList<IHostedTenantExportProvider> ResolveExportProviders(
        HostedDataPlaneRuntimeOptions options,
        Func<string, string?> environment,
        string? connectionString,
        IHostedObjectStorage objectStorage)
    {
        if (options.ExportProviders.Count > 0)
        {
            return options.ExportProviders;
        }

        if (string.IsNullOrWhiteSpace(connectionString))
        {
            throw ConfigurationError(
                "Hosted tenant export requires a SQL Server connection for default module providers.");
        }

        var captured = connectionString;
        var providers = HostedModuleExportProviders
            .CreateAll(_ => new SqlConnection(captured))
            .ToList();
        var rawStore = ResolveRawStoreOptions(options, environment);
        if (rawStore is not null)
        {
            providers.Add(new HostedRawStoreExportProvider(rawStore, objectStorage));
        }

        if (providers.Count == 0)
        {
            throw ConfigurationError(
                "Hosted tenant export requires at least one configured export provider.");
        }

        return providers;
    }

    private static RawStoreSqlServerOptions? ResolveRawStoreOptions(
        HostedDataPlaneRuntimeOptions options,
        Func<string, string?> environment)
    {
        if (options.RawStore is not null)
        {
            return options.RawStore;
        }

        var platformDatabase = ReadOptional(
            environment,
            HostedDataPlaneRuntimeOptions.RawStorePlatformDatabaseVariable);
        var tenantDatabase = ReadOptional(
            environment,
            HostedDataPlaneRuntimeOptions.RawStoreTenantDatabaseVariable);
        if (platformDatabase is null && tenantDatabase is null)
        {
            return null;
        }

        if (platformDatabase is null || tenantDatabase is null)
        {
            throw ConfigurationError(
                "Hosted raw-store export requires both platform and tenant database names when either is configured.");
        }

        var host = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerHostVariable);
        var port = 1433;
        var portText = ReadOptional(environment, HostedDataPlaneRuntimeOptions.SqlServerPortVariable);
        if (portText is not null
            && (!int.TryParse(portText, out port) || port is < 1 or > 65535))
        {
            throw ConfigurationError("Hosted SQL Server port is not valid.");
        }

        var username = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerUsernameVariable);
        var password = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SqlServerPasswordVariable);
        var trustText = ReadOptional(
            environment,
            HostedDataPlaneRuntimeOptions.SqlServerTrustCertificateVariable);
        var trust = string.Equals(trustText, "true", StringComparison.OrdinalIgnoreCase)
            || trustText == "1";
        return new RawStoreSqlServerOptions(
            new RawStoreSqlServerEndpoint(
                host,
                port,
                platformDatabase,
                username,
                password,
                encrypt: true,
                trustServerCertificate: trust,
                pooling: true),
            new RawStoreSqlServerEndpoint(
                host,
                port,
                tenantDatabase,
                username,
                password,
                encrypt: true,
                trustServerCertificate: trust,
                pooling: true));
    }

    private static HostedObjectStorageOptions ResolveObjectStorageOptions(
        HostedDataPlaneRuntimeOptions options,
        Func<string, string?> environment)
    {
        var root = ReadOptional(environment, HostedDataPlaneRuntimeOptions.ObjectStorageRootVariable);
        if (string.IsNullOrWhiteSpace(root))
        {
            root = Path.Combine(options.DataDirectory, "hosted-objects");
        }

        var keyText = ReadRequired(environment, HostedDataPlaneRuntimeOptions.ObjectStorageSigningKeyVariable);
        byte[] signingKey;
        try
        {
            signingKey = Convert.FromBase64String(keyText);
        }
        catch (FormatException)
        {
            throw ConfigurationError("Hosted object storage signing key must be base64.");
        }

        var publicBaseUrl = ReadOptional(environment, HostedDataPlaneRuntimeOptions.ObjectStoragePublicBaseUrlVariable)
            ?? "https://objects.cronusflow.invalid";
        return new HostedObjectStorageOptions
        {
            Enabled = true,
            RootDirectory = root,
            SigningKey = signingKey,
            PublicBaseUrl = publicBaseUrl,
        };
    }

    private static HostedSecretManagerOptions ResolveSecretOptions(Func<string, string?> environment)
    {
        var keyId = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SecretKeyIdVariable);
        var keyText = ReadRequired(environment, HostedDataPlaneRuntimeOptions.SecretKeyVariable);
        byte[] key;
        try
        {
            key = Convert.FromBase64String(keyText);
        }
        catch (FormatException)
        {
            throw ConfigurationError("Hosted secret manager key must be base64.");
        }

        return new HostedSecretManagerOptions(
            keyId,
            new Dictionary<string, byte[]>(StringComparer.Ordinal) { [keyId] = key });
    }

    private static HostedTenantExportOptions ResolveTenantExportOptions(Func<string, string?> environment)
    {
        var keyText = ReadRequired(environment, HostedDataPlaneRuntimeOptions.ExportEncryptionKeyVariable);
        byte[] key;
        try
        {
            key = Convert.FromBase64String(keyText);
        }
        catch (FormatException)
        {
            throw ConfigurationError("Hosted export encryption key must be base64.");
        }

        return new HostedTenantExportOptions
        {
            Enabled = true,
            ExportEncryptionKey = key,
        };
    }

    private static string? ReadOptional(Func<string, string?> environment, string name)
    {
        var value = environment(name);
        return string.IsNullOrWhiteSpace(value) ? null : value.Trim();
    }

    private static string ReadRequired(Func<string, string?> environment, string name) =>
        ReadOptional(environment, name)
        ?? throw ConfigurationError($"Hosted data-plane setting '{name}' is required.");

    private static HostedDataException ConfigurationError(string message) =>
        new(message, "hosted_data_plane_configuration_invalid");
}
