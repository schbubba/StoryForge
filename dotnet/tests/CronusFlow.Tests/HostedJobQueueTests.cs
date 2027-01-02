using Microsoft.Data.SqlClient;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Queue;
using CronusFlow.HostedData.Scope;
using CronusFlow.HostedData.State;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedJobQueueTests
{
    private static readonly DateTimeOffset T0 = new(2026, 2, 1, 10, 0, 0, TimeSpan.Zero);

    [Phase3SqlServerFact]
    public async Task Enqueue_validates_explicit_scope_and_idempotency()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var queue = await CreateQueueAsync(scope);

        var tenant = await queue.EnqueueAsync(new HostedEnqueueJobRequest(
            "org_a",
            false,
            "runs",
            "run.resume",
            "{\"runId\":\"run_1\"}",
            IdempotencyKey: "idem_1"));
        Assert.Equal("org_a", tenant.OrganizationId);
        Assert.False(tenant.Trusted);
        Assert.Equal(HostedJobStates.Queued, tenant.State);

        var duplicate = await queue.EnqueueAsync(new HostedEnqueueJobRequest(
            "org_a",
            false,
            "runs",
            "run.resume",
            "{\"runId\":\"run_1\"}",
            IdempotencyKey: "idem_1"));
        Assert.Equal(tenant.JobId, duplicate.JobId);

        var otherTenant = await queue.EnqueueAsync(new HostedEnqueueJobRequest(
            "org_b",
            false,
            "runs",
            "run.resume",
            "{\"runId\":\"run_1\"}",
            IdempotencyKey: "idem_1"));
        Assert.NotEqual(tenant.JobId, otherTenant.JobId);

        var trusted = await queue.EnqueueAsync(new HostedEnqueueJobRequest(
            null,
            true,
            "backup",
            "backup.schedule",
            "{}"));
        Assert.True(trusted.Trusted);
        Assert.Null(trusted.OrganizationId);

        var missingScope = await Assert.ThrowsAsync<HostedDataException>(() =>
            queue.EnqueueAsync(new HostedEnqueueJobRequest(
                null,
                false,
                "runs",
                "run.resume",
                "{}")));
        Assert.Equal("job_scope_missing", missingScope.Code);

        var trustedWithTenant = await Assert.ThrowsAsync<HostedDataException>(() =>
            queue.EnqueueAsync(new HostedEnqueueJobRequest(
                "org_a",
                true,
                "backup",
                "backup.schedule",
                "{}")));
        Assert.Equal("job_scope_invalid", trustedWithTenant.Code);
    }

    [Phase3SqlServerFact]
    public async Task Concurrent_workers_claim_each_job_once()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var queue = await CreateQueueAsync(scope);
        await queue.EnqueueAsync(new HostedEnqueueJobRequest("org_a", false, "runs", "run.resume", "{}"));

        var first = queue.ClaimNextAsync("runs", "worker_1", T0, TimeSpan.FromMinutes(1));
        var second = queue.ClaimNextAsync("runs", "worker_2", T0, TimeSpan.FromMinutes(1));
        var claims = await Task.WhenAll(first, second);
        var claimed = claims.Where(job => job is not null).ToArray();
        Assert.Single(claimed);
        Assert.Equal(1, claimed[0]!.Attempts);
        Assert.Equal(HostedJobStates.Leased, claimed[0]!.State);

        Assert.Null(await queue.ClaimNextAsync("runs", "worker_3", T0.AddSeconds(30), TimeSpan.FromMinutes(1)));
    }

    [Phase3SqlServerFact]
    public async Task Lease_expiry_recovers_after_worker_crash()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var queue = await CreateQueueAsync(scope);
        await queue.EnqueueAsync(new HostedEnqueueJobRequest("org_a", false, "runs", "run.resume", "{}"));

        var first = await queue.ClaimNextAsync("runs", "worker_1", T0, TimeSpan.FromMinutes(1));
        Assert.NotNull(first);
        Assert.Null(await queue.ClaimNextAsync("runs", "worker_2", T0.AddSeconds(59), TimeSpan.FromMinutes(1)));

        var trusted = HostedSharedScope.ServerTrusted("background-worker");
        var recovered = await queue.RecoverExpiredLeasesAsync(trusted, "runs", T0.AddSeconds(61));
        Assert.Equal(1, recovered);
        var afterRecovery = await queue.GetAsync(trusted, first!.JobId);
        Assert.Equal(HostedJobStates.Retrying, afterRecovery!.State);
        Assert.Null(afterRecovery.LeaseOwner);

        var second = await queue.ClaimNextAsync("runs", "worker_2", T0.AddSeconds(62), TimeSpan.FromMinutes(1));
        Assert.NotNull(second);
        Assert.Equal(first.JobId, second!.JobId);
        Assert.Equal("worker_2", second.LeaseOwner);
        Assert.Equal(2, second.Attempts);
    }

    [Phase3SqlServerFact]
    public async Task Heartbeat_extends_lease_and_stale_owner_cannot_complete()
    {
        var trusted = HostedSharedScope.ServerTrusted("background-worker");
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var queue = await CreateQueueAsync(scope);
        await queue.EnqueueAsync(new HostedEnqueueJobRequest("org_a", false, "runs", "run.resume", "{}"));
        var claimed = await queue.ClaimNextAsync("runs", "worker_1", T0, TimeSpan.FromMinutes(1));
        Assert.NotNull(claimed);

        Assert.False(await queue.HeartbeatAsync(
            claimed!.JobId,
            "worker_2",
            T0.AddSeconds(20),
            T0.AddSeconds(100)));
        Assert.True(await queue.HeartbeatAsync(
            claimed.JobId,
            "worker_1",
            T0.AddSeconds(20),
            T0.AddSeconds(100)));
        Assert.False(await queue.CompleteAsync(claimed.JobId, "worker_2", T0.AddSeconds(30)));
        Assert.True(await queue.CompleteAsync(claimed.JobId, "worker_1", T0.AddSeconds(90)));
        var completed = await queue.GetAsync(trusted, claimed.JobId);
        Assert.Equal(HostedJobStates.Completed, completed!.State);
        Assert.Equal(T0.AddSeconds(90), completed.CompletedAt);
    }

    [Phase3SqlServerFact]
    public async Task Retry_backoff_and_max_attempts_dead_letter()
    {
        var trusted = HostedSharedScope.ServerTrusted("background-worker");
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var queue = await CreateQueueAsync(scope);
        await queue.EnqueueAsync(new HostedEnqueueJobRequest(
            "org_a",
            false,
            "email",
            "email.outbox",
            "{}",
            MaxAttempts: 2));

        var first = await queue.ClaimNextAsync("email", "worker_1", T0, TimeSpan.FromMinutes(1));
        Assert.NotNull(first);
        Assert.True(await queue.FailAsync(
            first!.JobId,
            "worker_1",
            T0.AddSeconds(1),
            "temporary_failure",
            T0.AddSeconds(10),
            deadLetter: false));
        var retrying = await queue.GetAsync(trusted, first.JobId);
        Assert.Equal(HostedJobStates.Retrying, retrying!.State);
        Assert.Equal(T0.AddSeconds(10), retrying.NextAttemptAt);
        Assert.Null(await queue.ClaimNextAsync("email", "worker_1", T0.AddSeconds(5), TimeSpan.FromMinutes(1)));

        var second = await queue.ClaimNextAsync("email", "worker_1", T0.AddSeconds(11), TimeSpan.FromMinutes(1));
        Assert.NotNull(second);
        Assert.Equal(2, second!.Attempts);
        Assert.True(await queue.FailAsync(
            second.JobId,
            "worker_1",
            T0.AddSeconds(12),
            "permanent_failure",
            null,
            deadLetter: false));
        var dead = await queue.GetAsync(trusted, second.JobId);
        Assert.Equal(HostedJobStates.DeadLetter, dead!.State);
        Assert.Equal("permanent_failure", dead.ErrorCode);
        Assert.Equal(0, await queue.GetDepthAsync(trusted, "email"));
        Assert.Equal(1, await queue.GetDeadLetterCountAsync(trusted, "email"));
        var metrics = await queue.GetMetricsAsync(trusted, "email");
        Assert.Equal(1, metrics.DeadLetter);
        Assert.Null(metrics.OldestActiveAt);
    }

    [Phase3SqlServerFact]
    public async Task Claim_preserves_enqueue_order_and_tenant_tags()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var time = new StepTimeProvider(T0, T0.AddSeconds(5), T0.AddSeconds(10), T0.AddSeconds(10));
        var queue = new HostedJobQueue(ConnectionFactory(scope), time, QueueEnv);
        await queue.InitializeAsync();
        var first = await queue.EnqueueAsync(new HostedEnqueueJobRequest("org_a", false, "runs", "run.resume", "{\"n\":1}"));
        var second = await queue.EnqueueAsync(new HostedEnqueueJobRequest("org_b", false, "runs", "run.resume", "{\"n\":2}"));

        var claimedFirst = await queue.ClaimNextAsync("runs", "worker_1", T0.AddSeconds(10), TimeSpan.FromMinutes(1));
        var claimedSecond = await queue.ClaimNextAsync("runs", "worker_1", T0.AddSeconds(10), TimeSpan.FromMinutes(1));
        Assert.Equal(first.JobId, claimedFirst!.JobId);
        Assert.Equal("org_a", claimedFirst.OrganizationId);
        Assert.Equal(second.JobId, claimedSecond!.JobId);
        Assert.Equal("org_b", claimedSecond.OrganizationId);
    }

    [Phase3SqlServerFact]
    public async Task Leased_worker_runs_default_off_and_carries_explicit_scope()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var queue = await CreateQueueAsync(scope);
        await queue.EnqueueAsync(new HostedEnqueueJobRequest("org_a", false, "runs", "run.resume", "{}"));

        var handler = new RecordingHandler("runs", "run.resume");
        var disabled = new HostedLeasedWorkerLoop(
            queue,
            "run_resume",
            "worker_1",
            [handler],
            environment: _ => null);
        var exception = await Assert.ThrowsAsync<HostedDataException>(() => disabled.RunOnceAsync());
        Assert.Equal("hosted_worker_disabled", exception.Code);
        Assert.Empty(handler.Seen);

        var enabled = new HostedLeasedWorkerLoop(
            queue,
            "run_resume",
            "worker_1",
            [handler],
            environment: Enabled("run_resume"));
        Assert.True(await enabled.RunOnceAsync());
        Assert.Single(handler.Seen);
        Assert.Equal("org_a", handler.Seen[0].Scope.OrganizationId);
        Assert.False(handler.Seen[0].Scope.Trusted);

        var trusted = HostedSharedScope.ServerTrusted("background-worker");
        var completed = await queue.GetAsync(trusted, handler.Seen[0].Job.JobId);
        Assert.Equal(HostedJobStates.Completed, completed!.State);
        Assert.False(await enabled.RunOnceAsync());
    }

    [Phase3SqlServerFact]
    public async Task Leased_worker_failure_retries_and_metrics_expose_failures()
    {
        var trusted = HostedSharedScope.ServerTrusted("background-worker");
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var queue = await CreateQueueAsync(scope);
        await queue.EnqueueAsync(new HostedEnqueueJobRequest("org_a", false, "runs", "run.resume", "{}"));
        var handler = new RecordingHandler("runs", "run.resume", fail: true);
        var worker = new HostedLeasedWorkerLoop(
            queue,
            "run_resume",
            "worker_1",
            [handler],
            environment: Enabled("run_resume"));
        Assert.True(await worker.RunOnceAsync());
        var stored = (await queue.GetAsync(trusted, handler.Seen[0].Job.JobId))!;
        Assert.Equal(HostedJobStates.Retrying, stored.State);
        Assert.Equal("handler_failed", stored.ErrorCode);
        var metrics = await queue.GetMetricsAsync(trusted, "runs");
        Assert.Equal(1, metrics.Retrying);
        Assert.Equal(1, metrics.Queued + metrics.Leased + metrics.Retrying);
    }

    [Fact]
    public void Background_loop_registrations_are_default_off_and_complete()
    {
        var names = HostedBackgroundWorkerCatalog.All.Select(loop => loop.Name).ToArray();
        Assert.Contains("run_resume", names);
        Assert.Contains("operations_outbox", names);
        Assert.Contains("webhooks_outbox", names);
        Assert.Contains("email_outbox", names);
        Assert.Contains("reporting_outbox", names);
        Assert.Contains("calendar_sync", names);
        Assert.Contains("organization_sync", names);
        Assert.Contains("diagnostics_retention", names);
        Assert.Contains("backup_schedule", names);
        Assert.Contains("usage_snapshot", names);
        Assert.False(HostedBackgroundWorkerCatalog.AnyEnabled(_ => null));

        var globalOnly = new Dictionary<string, string?> { [HostedWorkerFlags.GlobalFlag] = "true" };
        Assert.False(HostedWorkerFlags.IsEnabled("run_resume", key => globalOnly.GetValueOrDefault(key)));

        var both = new Dictionary<string, string?>
        {
            [HostedWorkerFlags.GlobalFlag] = "true",
            [HostedWorkerFlags.VariableName("run_resume")] = "true",
        };
        Assert.True(HostedWorkerFlags.IsEnabled("run_resume", key => both.GetValueOrDefault(key)));
        Assert.False(HostedWorkerFlags.IsEnabled("unknown_loop", key => both.GetValueOrDefault(key)));
    }

    private static Func<string, string?> Enabled(string loopName) => key =>
        key == HostedWorkerFlags.GlobalFlag || key == HostedWorkerFlags.VariableName(loopName)
            ? "true"
            : null;

    private static Func<string, string?> QueueEnv => key =>
        key == HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.JobQueue) ? "true" : null;

    private static Func<SqlConnection> ConnectionFactory(Phase3SqlServerTestScope scope) =>
        () => new SqlConnection(scope.OwnerOptions.CreateConnectionString());

    private static async Task<HostedJobQueue> CreateQueueAsync(Phase3SqlServerTestScope scope)
    {
        var queue = new HostedJobQueue(ConnectionFactory(scope), environment: QueueEnv);
        await queue.InitializeAsync();
        return queue;
    }

    private sealed class RecordingHandler : IHostedJobHandler
    {
        private readonly bool _fail;

        public RecordingHandler(string queue, string jobType, bool fail = false)
        {
            Queue = queue;
            JobType = jobType;
            _fail = fail;
        }

        public string Queue { get; }

        public string JobType { get; }

        public List<(HostedJobRecord Job, HostedJobScope Scope)> Seen { get; } = [];

        public Task HandleAsync(HostedJobRecord job, HostedJobScope scope, CancellationToken cancellationToken)
        {
            Seen.Add((job, scope));
            if (_fail)
            {
                throw new InvalidOperationException("boom");
            }

            return Task.CompletedTask;
        }
    }

    private sealed class StepTimeProvider : TimeProvider
    {
        private readonly Queue<DateTimeOffset> _times;

        public StepTimeProvider(params DateTimeOffset[] times)
        {
            _times = new Queue<DateTimeOffset>(times);
        }

        public override DateTimeOffset GetUtcNow() =>
            _times.Count > 1 ? _times.Dequeue() : _times.Peek();
    }
}
