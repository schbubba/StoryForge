namespace CronusFlow.HostedData.Queue;

/// <summary>Handles one job type inside a shared leased worker loop.</summary>
public interface IHostedJobHandler
{
    string Queue { get; }

    string JobType { get; }

    Task HandleAsync(
        HostedJobRecord job,
        HostedJobScope scope,
        CancellationToken cancellationToken);
}

/// <summary>
/// Shared worker loop that leases jobs, renews the lease with heartbeats and
/// completes or retries them. Hosted workers are default-off and each handler
/// receives the job's explicit tenant or trusted scope (never ambient client
/// input). Self-hosted mode does not construct this loop.
/// </summary>
public sealed class HostedLeasedWorkerLoop
{
    private readonly IHostedJobQueue _queue;
    private readonly IReadOnlyDictionary<string, IHostedJobHandler> _handlers;
    private readonly TimeProvider _time;
    private readonly Func<string, string?>? _environment;

    public HostedLeasedWorkerLoop(
        IHostedJobQueue queue,
        string loopName,
        string workerId,
        IEnumerable<IHostedJobHandler> handlers,
        TimeSpan? leaseDuration = null,
        TimeSpan? heartbeatInterval = null,
        TimeProvider? time = null,
        Func<string, string?>? environment = null)
    {
        _queue = queue ?? throw new ArgumentNullException(nameof(queue));
        var loop = HostedBackgroundLoopCatalog.Find(loopName);
        Loop = loop;
        WorkerId = HostedJobQueueValidation.RequireId(workerId, nameof(workerId));
        _time = time ?? TimeProvider.System;
        _environment = environment;
        LeaseDuration = leaseDuration ?? TimeSpan.FromSeconds(60);
        HeartbeatInterval = heartbeatInterval ?? TimeSpan.FromSeconds(20);
        if (LeaseDuration <= TimeSpan.Zero || LeaseDuration > TimeSpan.FromHours(24))
        {
            throw new HostedDataException("The worker lease duration is not valid.", "worker_configuration_invalid");
        }

        if (HeartbeatInterval <= TimeSpan.Zero || HeartbeatInterval >= LeaseDuration)
        {
            throw new HostedDataException(
                "The heartbeat interval must be positive and smaller than the lease duration.",
                "worker_configuration_invalid");
        }

        var map = new Dictionary<string, IHostedJobHandler>(StringComparer.Ordinal);
        foreach (var handler in handlers ?? throw new ArgumentNullException(nameof(handlers)))
        {
            if (!string.Equals(handler.Queue, loop.Queue, StringComparison.Ordinal))
            {
                throw new HostedDataException(
                    $"Handler queue '{handler.Queue}' does not match loop queue '{loop.Queue}'.",
                    "worker_configuration_invalid");
            }

            if (!map.TryAdd(handler.JobType, handler))
            {
                throw new HostedDataException(
                    $"A handler for job type '{handler.JobType}' is already registered.",
                    "worker_configuration_invalid");
            }
        }

        _handlers = map;
    }

    public HostedBackgroundLoop Loop { get; }

    public string WorkerId { get; }

    public TimeSpan LeaseDuration { get; }

    public TimeSpan HeartbeatInterval { get; }

    public static IReadOnlyList<HostedBackgroundLoop> EnabledLoops(Func<string, string?>? environment = null) =>
        HostedBackgroundLoopCatalog.Loops
            .Where(loop => HostedWorkerFlags.IsEnabled(loop.Name, environment))
            .ToArray();

    /// <summary>Claims and processes one job. Returns false when no job is due.</summary>
    public async Task<bool> RunOnceAsync(CancellationToken cancellationToken = default)
    {
        HostedWorkerFlags.EnsureEnabled(Loop.Name, _environment);
        var now = _time.GetUtcNow();
        var job = await _queue
            .ClaimNextAsync(Loop.Queue, WorkerId, now, LeaseDuration, cancellationToken)
            .ConfigureAwait(false);
        if (job is null)
        {
            return false;
        }

        if (!string.Equals(job.Queue, Loop.Queue, StringComparison.Ordinal))
        {
            await _queue.FailAsync(
                    job.JobId,
                    WorkerId,
                    _time.GetUtcNow(),
                    "queue_mismatch",
                    null,
                    deadLetter: true,
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw new HostedDataException("The claimed job is from a different queue.", "worker_queue_mismatch");
        }

        HostedJobScope scope;
        try
        {
            scope = HostedJobScope.FromJob(job);
        }
        catch (HostedDataException)
        {
            await _queue.FailAsync(
                    job.JobId,
                    WorkerId,
                    _time.GetUtcNow(),
                    "job_scope_invalid",
                    null,
                    deadLetter: true,
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }

        if (!_handlers.TryGetValue(job.JobType, out var handler))
        {
            await _queue.FailAsync(
                    job.JobId,
                    WorkerId,
                    _time.GetUtcNow(),
                    "handler_missing",
                    null,
                    deadLetter: true,
                    CancellationToken.None)
                .ConfigureAwait(false);
            return true;
        }

        using var heartbeatCts = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        var heartbeatTask = RunHeartbeatAsync(job.JobId, heartbeatCts.Token);
        try
        {
            await handler.HandleAsync(job, scope, cancellationToken).ConfigureAwait(false);
            await heartbeatCts.CancelAsync().ConfigureAwait(false);
            await heartbeatTask.ConfigureAwait(false);
            await _queue.CompleteAsync(job.JobId, WorkerId, _time.GetUtcNow(), CancellationToken.None)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            heartbeatCts.Cancel();
            throw;
        }
        catch (Exception)
        {
            await heartbeatCts.CancelAsync().ConfigureAwait(false);
            await heartbeatTask.ConfigureAwait(false);
            await _queue.FailAsync(
                    job.JobId,
                    WorkerId,
                    _time.GetUtcNow(),
                    "handler_failed",
                    retryAt: null,
                    deadLetter: false,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }

        return true;
    }

    private async Task RunHeartbeatAsync(string jobId, CancellationToken cancellationToken)
    {
        try
        {
            while (!cancellationToken.IsCancellationRequested)
            {
                await Task.Delay(HeartbeatInterval, _time, cancellationToken).ConfigureAwait(false);
                var now = _time.GetUtcNow();
                var renewed = await _queue
                    .HeartbeatAsync(jobId, WorkerId, now, now.Add(LeaseDuration), cancellationToken)
                    .ConfigureAwait(false);
                if (!renewed)
                {
                    return;
                }
            }
        }
        catch (OperationCanceledException)
        {
        }
    }
}

/// <summary>
/// Registration list for hosted leased workers. The host constructs these only
/// in hosted mode; every loop remains disabled until global and per-loop flags
/// are explicitly enabled.
/// </summary>
public static class HostedBackgroundWorkerCatalog
{
    public static IReadOnlyList<HostedBackgroundLoop> All => HostedBackgroundLoopCatalog.Loops;

    public static bool AnyEnabled(Func<string, string?>? environment = null) =>
        HostedBackgroundLoopCatalog.Loops.Any(loop => HostedWorkerFlags.IsEnabled(loop.Name, environment));
}
