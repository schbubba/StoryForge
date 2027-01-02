using System.Text.RegularExpressions;
using CronusFlow.Data.SqlServer;

namespace CronusFlow.HostedData.State;

/// <summary>
/// Shared run scheduler claim boundary. Locks are tenant/trusted scoped leased
/// records keyed by a scheduler kind and target id, so only one host claims a
/// run at a time and expired claims recover after a crash.
/// </summary>
public sealed class HostedSchedulerLockStore
{
    private static readonly Regex LockKindPattern = new(
        "^[a-z0-9][a-z0-9_.-]{0,31}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private readonly HostedSharedLeaseStore _leases;

    public HostedSchedulerLockStore(
        CronusFlowSqlServerOptions options,
        Func<string, string?>? environment = null)
    {
        HostedSharedStateFlags.EnsureEnabled(HostedSharedStateFlags.SchedulerLock, environment);
        _leases = new HostedSharedLeaseStore(options, environment);
    }

    public Task<HostedLeaseRecord?> TryAcquireAsync(
        HostedSharedScope scope,
        string? lockKind,
        string? targetId,
        string? ownerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default) =>
        _leases.TryAcquireAsync(
            scope,
            ResourceType(lockKind),
            targetId,
            ownerId,
            now,
            leaseDuration,
            cancellationToken);

    public Task<bool> RenewAsync(
        HostedSharedScope scope,
        string? lockKind,
        string? targetId,
        string? ownerId,
        DateTimeOffset now,
        TimeSpan leaseDuration,
        CancellationToken cancellationToken = default) =>
        _leases.RenewAsync(
            scope,
            ResourceType(lockKind),
            targetId,
            ownerId,
            now,
            leaseDuration,
            cancellationToken);

    public Task<bool> ReleaseAsync(
        HostedSharedScope scope,
        string? lockKind,
        string? targetId,
        string? ownerId,
        CancellationToken cancellationToken = default) =>
        _leases.ReleaseAsync(
            scope,
            ResourceType(lockKind),
            targetId,
            ownerId,
            cancellationToken);

    public Task<HostedLeaseRecord?> GetAsync(
        HostedSharedScope scope,
        string? lockKind,
        string? targetId,
        CancellationToken cancellationToken = default) =>
        _leases.GetAsync(scope, ResourceType(lockKind), targetId, cancellationToken);

    public Task<int> RecoverExpiredAsync(
        HostedSharedScope scope,
        DateTimeOffset now,
        CancellationToken cancellationToken = default) =>
        _leases.RecoverExpiredAsync(scope, now, cancellationToken);

    private static string ResourceType(string? lockKind)
    {
        var normalized = (lockKind ?? string.Empty).Trim().ToLowerInvariant();
        if (!LockKindPattern.IsMatch(normalized))
        {
            throw new HostedDataException(
                "The scheduler lock kind must be a bounded lower-case identifier.",
                "scheduler_lock_kind_invalid");
        }

        return "scheduler:" + normalized;
    }
}
