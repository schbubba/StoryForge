using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Queue;

namespace CronusFlow.App.Web.HostedDataPlane;

/// <summary>
/// Produces idempotent shared queue jobs for each enabled hosted background
/// loop. Production is safe across hosts: every loop/job/tenant/bucket uses one
/// queue idempotency key so concurrent producers create at most one job per
/// interval. Disabled loops and disabled hosts enqueue nothing.
/// </summary>
internal sealed class HostedLoopProducer
{
    private readonly HostedDataPlaneHost _host;
    private readonly Func<IReadOnlyList<string>> _organizationIds;
    private readonly TimeProvider _time;

    public HostedLoopProducer(
        HostedDataPlaneHost host,
        Func<IReadOnlyList<string>> organizationIds,
        TimeProvider? time = null)
    {
        _host = host ?? throw new ArgumentNullException(nameof(host));
        _organizationIds = organizationIds ?? throw new ArgumentNullException(nameof(organizationIds));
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
            if (!_host.IsHostedLoopEnabled(loop.Name)
                || string.Equals(loop.Name, "usage_snapshot", StringComparison.Ordinal))
            {
                // Usage snapshots need an account id plus organization id. The
                // host has no account mapping in this batch, so producing a
                // guessed scope would be invalid; skip instead of dead-lettering.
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
                if (RequiresTenant(loop.Name))
                {
                    foreach (var organizationId in _organizationIds())
                    {
                        cancellationToken.ThrowIfCancellationRequested();
                        var payload = JsonSerializer.Serialize(new { organizationId });
                        var request = new HostedEnqueueJobRequest(
                            organizationId,
                            Trusted: false,
                            handler.Queue,
                            handler.JobType,
                            payload,
                            IdempotencyKey: IdempotencyKey(loop.Name, handler.JobType, organizationId, bucket));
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
        string.Equals(loopName, "calendar_sync", StringComparison.Ordinal);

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
