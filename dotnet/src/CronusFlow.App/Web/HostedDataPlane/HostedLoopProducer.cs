using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Queue;
using CronusFlow.HostedData.Usage;

namespace CronusFlow.App.Web.HostedDataPlane;

/// <summary>One active tenant mapping used to produce tenant-scoped loop jobs.</summary>
internal sealed record HostedLoopTenant(string OrganizationId, string? AccountId = null);

/// <summary>
/// Produces idempotent shared queue jobs for each enabled hosted background
/// loop. Production is safe across hosts: every loop/job/tenant/bucket uses one
/// queue idempotency key so concurrent producers create at most one job per
/// interval. Disabled loops and disabled hosts enqueue nothing.
/// </summary>
internal sealed class HostedLoopProducer
{
    private readonly HostedDataPlaneHost _host;
    private readonly Func<IReadOnlyList<string>> _organizations;
    private readonly Func<CancellationToken, Task<IReadOnlyList<HostedLoopTenant>>> _usageTenants;
    private readonly TimeProvider _time;

    public HostedLoopProducer(
        HostedDataPlaneHost host,
        Func<IReadOnlyList<string>> organizations,
        Func<CancellationToken, Task<IReadOnlyList<HostedLoopTenant>>> usageTenants,
        TimeProvider? time = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _organizations = organizations ?? throw new ArgumentNullException(nameof(organizations));
        _usageTenants = usageTenants ?? throw new ArgumentNullException(nameof(usageTenants));
        _time = time ?? TimeProvider.System;
    }

    public async Task<int> ProduceOnceAsync(
        DateTimeOffset now,
        TimeSpan interval,
        CancellationToken cancellationToken = default)
    {
        if (!_host.Enabled || _host.JobQueue is null)
        {
            return 0;
        }

        var bucket = (long)Math.Floor(
            now.ToUnixTimeMilliseconds() / Math.Max(1d, interval.TotalMilliseconds));
        var created = 0;
        foreach (var loop in HostedBackgroundLoopCatalog.Loops)
        {
            if (!_host.IsHostedLoopEnabled(loop.Name))
            {
                continue;
            }

            var handlers = _host.RegisteredHandlers
                .Where(handler => string.Equals(handler.Queue, loop.Queue, StringComparison.Ordinal))
                .ToArray();
            if (handlers.Length == 0)
            {
                continue;
            }

            foreach (var handler in handlers)
            {
                if (string.Equals(loop.Name, "usage_snapshot", StringComparison.Ordinal))
                {
                    foreach (var tenant in await _usageTenants(cancellationToken)
                                 .ConfigureAwait(false))
                    {
                        if (string.IsNullOrWhiteSpace(tenant.OrganizationId)
                            || string.IsNullOrWhiteSpace(tenant.AccountId))
                        {
                            // A usage snapshot needs both a verified account and
                            // organization mapping; never guess the account.
                            continue;
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        var suffix = $"{tenant.AccountId}/{tenant.OrganizationId}";
                        var idempotencyKey = IdempotencyKey(
                            loop.Name,
                            handler.JobType,
                            suffix,
                            bucket);
                        var payload = HostedUsageSnapshotJobHandler.SerializePayload(
                            tenant.AccountId,
                            tenant.OrganizationId,
                            idempotencyKey);
                        var request = new HostedEnqueueJobRequest(
                            tenant.OrganizationId,
                            Trusted: false,
                            handler.Queue,
                            handler.JobType,
                            payload,
                            IdempotencyKey: idempotencyKey);
                        _ = await _host.JobQueue
                            .EnqueueAsync(request, cancellationToken)
                            .ConfigureAwait(false);
                        created++;
                    }
                }
                else if (RequiresTenant(loop.Name))
                {
                    foreach (var organizationId in _organizations())
                    {
                        if (string.IsNullOrWhiteSpace(organizationId))
                        {
                            continue;
                        }

                        cancellationToken.ThrowIfCancellationRequested();
                        var idempotencyKey = IdempotencyKey(
                            loop.Name,
                            handler.JobType,
                            organizationId,
                            bucket);
                        var payload = JsonSerializer.Serialize(
                            new { organizationId });
                        var request = new HostedEnqueueJobRequest(
                            organizationId,
                            Trusted: false,
                            handler.Queue,
                            handler.JobType,
                            payload,
                            IdempotencyKey: idempotencyKey);
                        _ = await _host.JobQueue
                            .EnqueueAsync(request, cancellationToken)
                            .ConfigureAwait(false);
                        created++;
                    }
                }
                else
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var request = new HostedEnqueueJobRequest(
                        null,
                        Trusted: true,
                        handler.Queue,
                        handler.JobType,
                        "{}",
                        IdempotencyKey: IdempotencyKey(loop.Name, handler.JobType, null, bucket));
                    _ = await _host.JobQueue
                        .EnqueueAsync(request, cancellationToken)
                        .ConfigureAwait(false);
                    created++;
                }
            }
        }

        return created;
    }

    public async Task RunAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                _ = await ProduceOnceAsync(_time.GetUtcNow(), interval, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                // A transient queue/database failure must not stop the producer
                // task. The next tick retries with a fresh idempotency bucket.
            }

            try
            {
                await Task.Delay(interval, _time, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private static bool RequiresTenant(string loopName) =>
        string.Equals(loopName, "calendar_sync", StringComparison.Ordinal)
        || string.Equals(loopName, "usage_snapshot", StringComparison.Ordinal);

    private static string IdempotencyKey(
        string loopName,
        string jobType,
        string? organizationId,
        long bucket)
    {
        var suffix = organizationId is null ? "trusted" : organizationId;
        var hash = Convert.ToHexString(
            SHA256.HashData(Encoding.UTF8.GetBytes(suffix)))[..16];
        return $"loop:{loopName}:{jobType}:{hash}:{bucket}";
    }
}
