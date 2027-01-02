using System.Text.Json;
using Microsoft.Data.SqlClient;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Queue;
using CronusFlow.HostedData.Scope;
using CronusFlow.HostedData.Usage;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedUsageSnapshotTests
{
    private static readonly DateTimeOffset T0 = new(2026, 3, 1, 8, 0, 0, TimeSpan.Zero);

    [Phase3SqlServerFact]
    public async Task Capture_is_idempotent_and_tenant_scoped()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var service = await CreateServiceAsync(
            scope,
            new FakeMetricsSource(),
            new FakeObjectStorage(3, 4096));
        var first = await service.CaptureAsync("acct_a", "org_a", T0, "snap_key_1");
        Assert.Equal("acct_a", first.AccountId);
        Assert.Equal("org_a", first.OrganizationId);
        Assert.Equal(12, first.Seats);
        Assert.Equal(4, first.Organizations);
        Assert.Equal(7, first.Projects);
        Assert.Equal(3, first.StoredObjects);
        Assert.Equal(4096, first.StoredBytes);
        Assert.Equal(15, first.Jobs);
        Assert.Equal(22, first.Runs);
        Assert.Equal(1000, first.ProviderInputTokens);
        Assert.Equal(500, first.ProviderOutputTokens);
        Assert.Equal(1.25m, first.ProviderEstimatedCostUsd);
        Assert.Equal(HostedUsageSnapshotConstants.SourceSchemaVersion, first.SourceSchemaVersion);

        var replay = await service.CaptureAsync("acct_a", "org_a", T0.AddMinutes(1), "snap_key_1");
        Assert.Equal(first.SnapshotId, replay.SnapshotId);
        var list = await service.ListAsync("acct_a", "org_a", 10);
        Assert.Single(list);

        var second = await service.CaptureAsync("acct_a", "org_a", T0.AddMinutes(2), "snap_key_2");
        Assert.NotEqual(first.SnapshotId, second.SnapshotId);
        var latest = await service.GetLatestAsync("acct_a", "org_a");
        Assert.Equal(second.SnapshotId, latest!.SnapshotId);

        Assert.Null(await service.GetLatestAsync("acct_a", "org_b"));
        Assert.Empty(await service.ListAsync("acct_a", "org_b", 10));
        Assert.Null(await service.GetLatestAsync("acct_b", "org_a"));
    }

    [Phase3SqlServerFact]
    public async Task Capture_requires_explicit_tenant_scope()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var service = await CreateServiceAsync(scope, new FakeMetricsSource(), null);
        var missing = await Assert.ThrowsAsync<HostedDataException>(() =>
            service.CaptureAsync("", "org_a", T0, "snap_key_1"));
        Assert.Equal("usage_snapshot_scope_invalid", missing.Code);
        var missingOrg = await Assert.ThrowsAsync<HostedDataException>(() =>
            service.CaptureAsync("acct_a", " ", T0, "snap_key_1"));
        Assert.Equal("usage_snapshot_scope_invalid", missingOrg.Code);
        var missingKey = await Assert.ThrowsAsync<HostedDataException>(() =>
            service.CaptureAsync("acct_a", "org_a", T0, ""));
        Assert.Equal("usage_snapshot_scope_invalid", missingKey.Code);
    }

    [Phase3SqlServerFact]
    public async Task Retention_cleanup_removes_old_snapshots_only()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var service = await CreateServiceAsync(scope, new FakeMetricsSource(), null);
        var old = await service.CaptureAsync("acct_a", "org_a", T0.AddDays(-100), "old_key");
        var recent = await service.CaptureAsync("acct_a", "org_a", T0, "recent_key");
        var otherTenant = await service.CaptureAsync("acct_a", "org_b", T0.AddDays(-100), "old_key");

        var deleted = await service.PurgeExpiredAsync(T0);
        Assert.Equal(2, deleted);
        var remainingA = await service.ListAsync("acct_a", "org_a", 10);
        Assert.Single(remainingA);
        Assert.Equal(recent.SnapshotId, remainingA[0].SnapshotId);
        Assert.Empty(await service.ListAsync("acct_a", "org_b", 10));
        _ = old;
        _ = otherTenant;
    }

    [Fact]
    public void Snapshots_and_job_payload_exclude_prompts_secrets_and_provider_content()
    {
        var propertyNames = typeof(HostedUsageSnapshot)
            .GetProperties()
            .Select(property => property.Name)
            .ToArray();
        foreach (var forbidden in new[] { "Prompt", "Secret", "Content", "Credential", "TokenValue", "Payload" })
        {
            Assert.DoesNotContain(propertyNames, name =>
                name.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }

        var payload = HostedUsageSnapshotJobHandler.SerializePayload("acct_a", "org_a", "idem_key_1");
        using var document = JsonDocument.Parse(payload);
        var names = document.RootElement.EnumerateObject().Select(property => property.Name).ToArray();
        Assert.Equal(
            ["accountId", "idempotencyKey", "organizationId"],
            names.OrderBy(name => name, StringComparer.Ordinal).ToArray());
        Assert.DoesNotContain("prompt", payload, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", payload, StringComparison.OrdinalIgnoreCase);

        var snapshotJson = JsonSerializer.Serialize(new HostedUsageSnapshot(
            "usg_1", "acct_a", "org_a", T0, 1, 1, 1, 1, 1, 1, 1, 1, 1, 1m,
            HostedUsageSnapshotConstants.SourceSchemaVersion, "key"));
        Assert.DoesNotContain("prompt", snapshotJson, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("secret", snapshotJson, StringComparison.OrdinalIgnoreCase);
    }

    [Phase3SqlServerFact]
    public async Task Usage_snapshot_worker_uses_leased_queue_and_explicit_tenant()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var connectionFactory = ConnectionFactory(scope);
        var queue = new HostedJobQueue(connectionFactory, environment: HostedEnv);
        await queue.InitializeAsync();
        var snapshots = await CreateServiceAsync(scope, new FakeMetricsSource(), new FakeObjectStorage(2, 8192));
        var handler = new HostedUsageSnapshotJobHandler(snapshots);
        await queue.EnqueueAsync(HostedUsageSnapshotJobHandler.CreateJob("acct_a", "org_a", "worker_key_1"));

        static string? Env(string key) =>
            key == HostedWorkerFlags.GlobalFlag
            || key == HostedWorkerFlags.VariableName("usage_snapshot")
                ? "true"
                : null;

        var worker = new HostedLeasedWorkerLoop(
            queue,
            "usage_snapshot",
            "worker_usage_1",
            [handler],
            environment: Env);
        Assert.True(await worker.RunOnceAsync());
        var snapshot = await snapshots.GetLatestAsync("acct_a", "org_a");
        Assert.NotNull(snapshot);
        Assert.Equal(2, snapshot!.StoredObjects);
        Assert.Equal(8192, snapshot.StoredBytes);
    }

    [Phase3SqlServerFact]
    public async Task Usage_snapshot_worker_rejects_payload_scope_mismatch()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var connectionFactory = ConnectionFactory(scope);
        var queue = new HostedJobQueue(connectionFactory, environment: HostedEnv);
        await queue.InitializeAsync();
        var snapshots = await CreateServiceAsync(scope, new FakeMetricsSource(), null);
        var handler = new HostedUsageSnapshotJobHandler(snapshots);
        var payload = HostedUsageSnapshotJobHandler.SerializePayload("acct_a", "org_b", "mismatch_key");
        await queue.EnqueueAsync(new HostedEnqueueJobRequest(
            "org_a",
            false,
            HostedUsageSnapshotConstants.JobQueue,
            HostedUsageSnapshotConstants.JobType,
            payload,
            IdempotencyKey: "mismatch_enqueue"));
        static string? Env(string key) =>
            key == HostedWorkerFlags.GlobalFlag
            || key == HostedWorkerFlags.VariableName("usage_snapshot")
                ? "true"
                : null;
        var worker = new HostedLeasedWorkerLoop(
            queue,
            "usage_snapshot",
            "worker_usage_1",
            [handler],
            environment: Env);
        Assert.True(await worker.RunOnceAsync());
        Assert.Null(await snapshots.GetLatestAsync("acct_a", "org_b"));
        var metrics = await queue.GetMetricsAsync(
            CronusFlow.HostedData.State.HostedSharedScope.ServerTrusted("background-worker"),
            HostedUsageSnapshotConstants.JobQueue);
        Assert.Equal(1, metrics.Retrying);
    }

    private static async Task<HostedUsageSnapshotService> CreateServiceAsync(
        Phase3SqlServerTestScope scope,
        IHostedUsageMetricsSource metrics,
        IHostedObjectStorage? storage)
    {
        var service = new HostedUsageSnapshotService(
            ConnectionFactory(scope),
            metrics,
            storage,
            new FixedTimeProvider(T0),
            HostedEnv);
        await service.InitializeAsync();
        return service;
    }

    private static Func<string, string?> HostedEnv => key =>
        key == HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.JobQueue)
        || key == HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.UsageSnapshots)
            ? "true"
            : null;

    private static Func<SqlConnection> ConnectionFactory(Phase3SqlServerTestScope scope) =>
        () => new SqlConnection(scope.OwnerOptions.CreateConnectionString());

    private sealed class FixedTimeProvider : TimeProvider
    {
        private readonly DateTimeOffset _now;

        public FixedTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;
    }

    private sealed class FakeMetricsSource : IHostedUsageMetricsSource
    {
        public Task<HostedUsageCounters> ReadAsync(
            string accountId,
            string organizationId,
            CancellationToken cancellationToken = default)
        {
            if (accountId == "acct_a" && organizationId == "org_a")
            {
                return Task.FromResult(new HostedUsageCounters(12, 4, 7, 15, 22, 1000, 500, 1.25m));
            }

            return Task.FromResult(new HostedUsageCounters(1, 1, 1, 1, 1, 10, 5, 0.1m));
        }
    }

    private sealed class FakeObjectStorage : IHostedObjectStorage
    {
        private readonly int _objects;
        private readonly long _bytes;

        public FakeObjectStorage(int objects, long bytes)
        {
            _objects = objects;
            _bytes = bytes;
        }

        public long DefaultQuotaBytes => 1_000_000;

        public Task<HostedStorageUsage> GetUsageAsync(
            ObjectStorageScope scope,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new HostedStorageUsage(scope.AccountId, scope.OrganizationId, _objects, _bytes));

        public Task<HostedSignedUrl> CreateDownloadUrlAsync(
            ObjectStorageScope scope,
            string relativeKey,
            DateTimeOffset now,
            TimeSpan lifetime,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<HostedObjectStream?> OpenReadAsync(
            ObjectStorageScope scope,
            string relativeKey,
            long? rangeStart = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ObjectStorageRead?> ReadSignedUrlAsync(
            string signedUrl,
            DateTimeOffset now,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<IReadOnlyList<ObjectStorageObject>> ListAsync(
            ObjectStorageScope scope,
            string? relativePrefix = null,
            int limit = 1000,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<int> DeleteTenantAsync(
            ObjectStorageScope scope,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ObjectStorageObject> PutAsync(
            ObjectStoragePutRequest request,
            string idempotencyKey,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ObjectStorageObject?> GetMetadataAsync(
            ObjectStorageScope scope,
            string relativeKey,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<ObjectStorageRead?> GetAsync(
            ObjectStorageScope scope,
            string relativeKey,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();

        public Task<bool> DeleteAsync(
            ObjectStorageScope scope,
            string relativeKey,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }
}
