using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.App.Web.Settings;
using CronusFlow.Data.SqlServer;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Queue;
using CronusFlow.HostedData.Scope;
using CronusFlow.HostedData.State;
using CronusFlow.Identity;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedLoopHandlerTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Default_off_worker_does_not_run_handlers()
    {
        var calls = 0;
        var handler = new TestLoopHandler(
            "runs",
            "run.resume",
            requireTenant: false,
            new HostedLoopHandlerOptions(),
            (_, _) =>
            {
                calls++;
                return Task.CompletedTask;
            });
        var loop = new HostedLeasedWorkerLoop(
            new NeverQueue(),
            "run_resume",
            "worker_off",
            [handler],
            environment: _ => null);

        var exception = await Assert.ThrowsAsync<HostedDataException>(() => loop.RunOnceAsync());
        Assert.Equal("hosted_worker_disabled", exception.Code);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Tenant_handler_sets_verified_context_and_mismatch_fails_closed()
    {
        TenantContext? seen = null;
        var calls = 0;
        var handler = new TestLoopHandler(
            "calendar",
            "calendar.sync",
            requireTenant: true,
            new HostedLoopHandlerOptions(),
            (context, _) =>
            {
                calls++;
                seen = TenantContextScope.Current;
                Assert.Equal("org_a", context.Scope.OrganizationId);
                Assert.Equal("calendar.sync", context.Job.JobType);
                return Task.CompletedTask;
            });
        var job = Job(
            "cal_job_1",
            "org_a",
            trusted: false,
            "calendar",
            "calendar.sync",
            """{"organizationId":"org_a","accountId":"acct_a","connectionId":"conn_a"}""");
        var scope = Scope(job);

        await handler.HandleAsync(job, scope, CancellationToken.None);

        Assert.Equal(1, calls);
        Assert.NotNull(seen);
        Assert.Equal("org_a", seen!.OrganizationId);
        Assert.Equal("acct_a", seen.AccountId);
        Assert.Equal("hosted-worker", seen.PrincipalId);
        Assert.Equal("service", seen.PrincipalType);
        Assert.Equal("cal_job_1", seen.RequestId);
        Assert.Equal("cal_job_1", seen.JobId);
        Assert.Null(TenantContextScope.Current);

        var mismatchJob = Job(
            "cal_job_2",
            "org_a",
            trusted: false,
            "calendar",
            "calendar.sync",
            """{"organizationId":"org_b"}""");
        var mismatch = await Assert.ThrowsAsync<HostedDataException>(() =>
            handler.HandleAsync(mismatchJob, Scope(mismatchJob), CancellationToken.None));
        Assert.Equal("loop_scope_mismatch", mismatch.Code);
        Assert.Equal(1, calls);
        Assert.Null(TenantContextScope.Current);

        var invalidPayload = Job(
            "cal_job_3",
            "org_a",
            trusted: false,
            "calendar",
            "calendar.sync",
            "not-json");
        var invalid = await Assert.ThrowsAsync<HostedDataException>(() =>
            handler.HandleAsync(invalidPayload, Scope(invalidPayload), CancellationToken.None));
        Assert.Equal("loop_payload_invalid", invalid.Code);
    }

    [Fact]
    public async Task Trusted_and_tenant_scope_requirements_fail_closed()
    {
        var calls = 0;
        var tenantHandler = new TestLoopHandler(
            "calendar",
            "calendar.sync",
            requireTenant: true,
            new HostedLoopHandlerOptions(),
            (_, _) =>
            {
                calls++;
                return Task.CompletedTask;
            });
        var trustedHandler = new TestLoopHandler(
            "runs",
            "run.resume",
            requireTenant: false,
            new HostedLoopHandlerOptions(),
            (_, _) =>
            {
                calls++;
                return Task.CompletedTask;
            });

        var trustedJob = Job("job_trusted", null, trusted: true, "runs", "run.resume", "{}");
        var calendarTrustedJob = Job(
            "job_trusted_cal", null, trusted: true, "calendar", "calendar.sync", "{}");
        var tenantRequired = await Assert.ThrowsAsync<HostedDataException>(() =>
            tenantHandler.HandleAsync(calendarTrustedJob, Scope(calendarTrustedJob), CancellationToken.None));
        Assert.Equal("loop_tenant_scope_required", tenantRequired.Code);

        var tenantJob = Job("job_tenant", "org_a", trusted: false, "runs", "run.resume", "{}");
        var trustedRequired = await Assert.ThrowsAsync<HostedDataException>(() =>
            trustedHandler.HandleAsync(tenantJob, Scope(tenantJob), CancellationToken.None));
        Assert.Equal("loop_trusted_scope_required", trustedRequired.Code);

        var forgedScope = new HostedJobScope("org_a", false, "other_job", "runs");
        var mismatch = await Assert.ThrowsAsync<HostedDataException>(() =>
            trustedHandler.HandleAsync(trustedJob, forgedScope, CancellationToken.None));
        Assert.Equal("loop_scope_mismatch", mismatch.Code);
        Assert.Equal(0, calls);
        Assert.Null(TenantContextScope.Current);

        await trustedHandler.HandleAsync(trustedJob, Scope(trustedJob), CancellationToken.None);
        Assert.Equal(1, calls);
        Assert.Null(TenantContextScope.Current);
    }

    [Phase3SqlServerFact]
    public async Task Shared_scheduler_merge_and_admission_guards_hold_for_loop_jobs()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        Func<string, string?> env = key =>
            key == HostedSharedStateFlags.VariableName(HostedSharedStateFlags.SchedulerLock)
            || key == HostedSharedStateFlags.VariableName(HostedSharedStateFlags.MergeEvent)
            || key == HostedSharedStateFlags.VariableName(HostedSharedStateFlags.RuntimeAdmission)
                ? "true"
                : null;
        var options = OptionsFor(scope);
        await HostedSharedStateSchema.InitializeAsync(options, CancellationToken.None, env);
        var schedulerLocks = new HostedSchedulerLockStore(options, env);
        var mergeEvents = new HostedMergeEventStore(options, env);
        var admission = new HostedRuntimeAdmissionService(options, env);
        var calls = 0;
        var handler = new TestLoopHandler(
            "calendar",
            "calendar.sync",
            requireTenant: true,
            new HostedLoopHandlerOptions
            {
                TimeProvider = new FixedTimeProvider(BaseTime),
                SchedulerLocks = schedulerLocks,
                MergeEvents = mergeEvents,
                RuntimeAdmission = admission,
                AdmissionMaxConcurrent = 1,
            },
            (_, _) =>
            {
                calls++;
                return Task.CompletedTask;
            });

        var first = Job(
            "loop_cal_1",
            "org_a",
            trusted: false,
            "calendar",
            "calendar.sync",
            """{"organizationId":"org_a","eventKey":"evt_1"}""");
        await handler.HandleAsync(first, Scope(first), CancellationToken.None);
        Assert.Equal(1, calls);

        var duplicate = Job(
            "loop_cal_2",
            "org_a",
            trusted: false,
            "calendar",
            "calendar.sync",
            """{"organizationId":"org_a","eventKey":"evt_1"}""");
        await handler.HandleAsync(duplicate, Scope(duplicate), CancellationToken.None);
        Assert.Equal(1, calls);

        var sharedScope = HostedSharedScope.Tenant("org_a");
        var held = await schedulerLocks.TryAcquireAsync(
            sharedScope,
            "hosted-loop",
            "calendar.org_a",
            "other_owner",
            BaseTime,
            TimeSpan.FromMinutes(1));
        Assert.NotNull(held);
        var busy = Job(
            "loop_cal_3",
            "org_a",
            trusted: false,
            "calendar",
            "calendar.sync",
            """{"organizationId":"org_a"}""");
        var lockError = await Assert.ThrowsAsync<HostedDataException>(() =>
            handler.HandleAsync(busy, Scope(busy), CancellationToken.None));
        Assert.Equal("loop_scheduler_lock_busy", lockError.Code);
        Assert.Equal(1, calls);
        Assert.True(await schedulerLocks.ReleaseAsync(
            sharedScope,
            "hosted-loop",
            "calendar.org_a",
            "other_owner"));

        var admissionHeld = await admission.AdmitAsync(
            sharedScope,
            "hosted-loop-calendar",
            1,
            "other_owner",
            BaseTime,
            TimeSpan.FromMinutes(1));
        var capped = Job(
            "loop_cal_4",
            "org_a",
            trusted: false,
            "calendar",
            "calendar.sync",
            """{"organizationId":"org_a"}""");
        var admissionError = await Assert.ThrowsAsync<HostedDataException>(() =>
            handler.HandleAsync(capped, Scope(capped), CancellationToken.None));
        Assert.Equal("runtime_admission_cap_reached", admissionError.Code);
        Assert.Equal(1, calls);
        Assert.True(await admission.ReleaseAsync(sharedScope, admissionHeld));
    }

    [Phase3SqlServerFact]
    public async Task Loop_producer_enqueues_one_idempotent_trusted_and_tenant_job_per_bucket()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var settings = Phase3SqlServerTestSettings.TryCreate()!;
        var dataDirectory = Path.Combine(
            Path.GetTempPath(),
            "cf-hosted-loop-producer-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        try
        {
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.JobQueue)] = "true",
                [HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.UsageSnapshots)] = "true",
                [HostedWorkerFlags.GlobalFlag] = "true",
                [HostedWorkerFlags.VariableName("backup_schedule")] = "true",
                [HostedWorkerFlags.VariableName("calendar_sync")] = "true",
                [HostedWorkerFlags.VariableName("usage_snapshot")] = "true",
                [HostedDataPlaneOptions.SqlServerHostVariable] = settings.Host,
                [HostedDataPlaneOptions.SqlServerPortVariable] = settings.Port.ToString(),
                [HostedDataPlaneOptions.SqlServerDatabaseVariable] = scope.Database,
                [HostedDataPlaneOptions.SqlServerUsernameVariable] = settings.Username,
                [HostedDataPlaneOptions.SqlServerPasswordVariable] = settings.Password,
                [HostedDataPlaneOptions.SqlServerTrustCertificateVariable] = "true",
            };
            Func<string, string?> read = name =>
                environment.TryGetValue(name, out var value) ? value : null;
            await using var host = await HostedDataPlaneHost.CreateAsync(new HostedDataPlaneOptions
            {
                Enabled = true,
                DataDirectory = dataDirectory,
                Environment = read,
                WorkerId = "phase3-producer-test",
                InitializeSchema = true,
            });
            host.RegisterJobHandlers(
            [
                new TestLoopHandler(
                    "backup",
                    "backup.schedule",
                    requireTenant: false,
                    new HostedLoopHandlerOptions(),
                    (_, _) => Task.CompletedTask),
                new TestLoopHandler(
                    "calendar",
                    "calendar.sync",
                    requireTenant: true,
                    new HostedLoopHandlerOptions(),
                    (_, _) => Task.CompletedTask),
            ]);
            // The runtime registers the real usage handler for the enabled
            // usage_snapshot loop; the producer must see it without the test
            // supplying a fake usage handler.
            Assert.Contains(
                host.RegisteredHandlers,
                handler => handler.Queue == "usage" && handler.JobType == "usage.snapshot");
            var producer = new HostedLoopProducer(
                host,
                () => ["org_a", "org_b"],
                _ => Task.FromResult<IReadOnlyList<HostedLoopTenant>>(
                [
                    new HostedLoopTenant("org_a", "acct_a"),
                    new HostedLoopTenant("org_b", null),
                ]));
            var now = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

            // backup (trusted) x1, calendar x2 tenants, usage x1 mapped tenant.
            Assert.Equal(4, await producer.ProduceOnceAsync(now, TimeSpan.FromSeconds(30)));
            Assert.Equal(4, await producer.ProduceOnceAsync(now.AddSeconds(5), TimeSpan.FromSeconds(30)));
            Assert.Equal(1, await host.JobQueue!.GetDepthAsync(
                HostedSharedScope.ServerTrusted("background-worker"),
                "backup",
                CancellationToken.None));
            Assert.Equal(1, await host.JobQueue.GetDepthAsync(
                HostedSharedScope.Tenant("org_b"),
                "calendar",
                CancellationToken.None));

            var trustedJob = await host.JobQueue.ClaimNextAsync(
                "backup",
                "producer-worker",
                now,
                TimeSpan.FromMinutes(1),
                CancellationToken.None);
            Assert.NotNull(trustedJob);
            Assert.True(trustedJob!.Trusted);
            Assert.Null(trustedJob!.OrganizationId);

            var tenantJob = await host.JobQueue.ClaimNextAsync(
                "calendar",
                "producer-worker",
                now,
                TimeSpan.FromMinutes(1),
                CancellationToken.None);
            Assert.NotNull(tenantJob);
            Assert.False(tenantJob!.Trusted);
            Assert.Equal("org_a", tenantJob!.OrganizationId);
            Assert.Contains("\"organizationId\":\"org_a\"", tenantJob.PayloadJson);

            var usageJob = await host.JobQueue.ClaimNextAsync(
                "usage",
                "producer-worker",
                now,
                TimeSpan.FromMinutes(1),
                CancellationToken.None);
            Assert.NotNull(usageJob);
            Assert.False(usageJob!.Trusted);
            Assert.Equal("org_a", usageJob!.OrganizationId);
            Assert.Contains("\"accountId\":\"acct_a\"", usageJob.PayloadJson);
            Assert.Contains("\"organizationId\":\"org_a\"", usageJob.PayloadJson);
            Assert.Contains("\"idempotencyKey\":\"loop:usage_snapshot:usage.snapshot:", usageJob.PayloadJson);
            Assert.DoesNotContain("secret", usageJob.PayloadJson, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("prompt", usageJob.PayloadJson, StringComparison.OrdinalIgnoreCase);
            Assert.Equal(1, await host.JobQueue.GetDepthAsync(
                HostedSharedScope.Tenant("org_a"),
                "usage",
                CancellationToken.None));
            Assert.Equal(0, await host.JobQueue.GetDepthAsync(
                HostedSharedScope.Tenant("org_b"),
                "usage",
                CancellationToken.None));
        }
        finally
        {
            try
            {
                Directory.Delete(dataDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }

    [Fact]
    public void Handler_registration_only_uses_supplied_services()
    {
        Assert.Empty(HostedLoopHandlers.Create(new HostedLoopServices()));

        var directory = Path.Combine(
            Path.GetTempPath(),
            "cf-hosted-loop-backup-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(directory);
        try
        {
            var handlers = HostedLoopHandlers.Create(new HostedLoopServices
            {
                FullInstanceBackup = new FullInstanceBackupService(
                    directory,
                    new BackupPolicy { Enabled = false }),
            });
            var handler = Assert.Single(handlers);
            Assert.Equal("backup", handler.Queue);
            Assert.Equal("backup.schedule", handler.JobType);
        }
        finally
        {
            Directory.Delete(directory, recursive: true);
        }
    }

    private static CronusFlowSqlServerOptions OptionsFor(Phase3SqlServerTestScope scope)
    {
        var settings = Phase3SqlServerTestSettings.TryCreate()
            ?? throw new InvalidOperationException("SQL Server test settings are not configured.");
        return new CronusFlowSqlServerOptions(
            settings.Host,
            settings.Port,
            scope.Database,
            settings.Username,
            settings.Password,
            encrypt: true,
            trustServerCertificate: true,
            pooling: true,
            maxPoolSize: 40,
            connectTimeoutSeconds: 5,
            commandTimeoutSeconds: 30,
            applicationName: "phase3-loop-handlers");
    }

    private static HostedJobRecord Job(
        string jobId,
        string? organizationId,
        bool trusted,
        string queue,
        string jobType,
        string payload) =>
        new(
            jobId,
            organizationId,
            trusted,
            queue,
            jobType,
            payload,
            HostedJobStates.Leased,
            1,
            3,
            "worker_test",
            BaseTime.AddMinutes(1),
            null,
            null,
            BaseTime,
            BaseTime,
            null);

    private static HostedJobScope Scope(HostedJobRecord job) => HostedJobScope.FromJob(job);

    private sealed class TestLoopHandler : HostedLoopHandlerBase
    {
        private readonly Func<HostedLoopContext, CancellationToken, Task> _callback;

        public TestLoopHandler(
            string queue,
            string jobType,
            bool requireTenant,
            HostedLoopHandlerOptions options,
            Func<HostedLoopContext, CancellationToken, Task> callback)
            : base(queue, jobType, requireTenant, options)
        {
            _callback = callback;
        }

        protected override Task ExecuteAsync(
            HostedLoopContext context,
            CancellationToken cancellationToken) => _callback(context, cancellationToken);
    }

    private sealed class NeverQueue : IHostedJobQueue
    {
        public Task<HostedJobRecord> EnqueueAsync(
            HostedEnqueueJobRequest request,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HostedJobRecord?> ClaimNextAsync(
            string queue,
            string workerId,
            DateTimeOffset now,
            TimeSpan leaseDuration,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<HostedJobRecord?>(null);

        public Task<bool> HeartbeatAsync(
            string jobId,
            string workerId,
            DateTimeOffset now,
            DateTimeOffset leaseExpiresAt,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> CompleteAsync(
            string jobId,
            string workerId,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<bool> FailAsync(
            string jobId,
            string workerId,
            DateTimeOffset now,
            string errorCode,
            DateTimeOffset? retryAt,
            bool deadLetter,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(false);

        public Task<HostedJobRecord?> GetAsync(
            HostedSharedScope scope,
            string jobId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<HostedJobRecord?>(null);

        public Task<int> GetDepthAsync(
            HostedSharedScope scope,
            string queue,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> GetDeadLetterCountAsync(
            HostedSharedScope scope,
            string queue,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(0);

        public Task<int> RecoverExpiredLeasesAsync(
            HostedSharedScope scope,
            string queue,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(0);
    }

    private sealed class FixedTimeProvider(DateTimeOffset now) : TimeProvider
    {
        public override DateTimeOffset GetUtcNow() => now;
    }
}
