using System.Text.Json;
using CronusFlow.HostedData.Queue;

namespace CronusFlow.HostedData.Usage;

/// <summary>
/// Leased worker handler for tenant usage snapshots. The job carries only the
/// tenant identifiers and idempotency key; no prompt, secret or provider content.
/// </summary>
public sealed class HostedUsageSnapshotJobHandler : IHostedJobHandler
{
    private static readonly JsonSerializerOptions JsonOptions = new(JsonSerializerDefaults.Web);

    private readonly HostedUsageSnapshotService _snapshots;
    private readonly TimeProvider _time;

    public HostedUsageSnapshotJobHandler(HostedUsageSnapshotService snapshots, TimeProvider? time = null)
    {
        _snapshots = snapshots ?? throw new ArgumentNullException(nameof(snapshots));
        _time = time ?? TimeProvider.System;
    }

    public string Queue => HostedUsageSnapshotConstants.JobQueue;

    public string JobType => HostedUsageSnapshotConstants.JobType;

    public static string SerializePayload(
        string accountId,
        string organizationId,
        string idempotencyKey) =>
        JsonSerializer.Serialize(
            new HostedUsageSnapshotJobPayload(accountId, organizationId, idempotencyKey),
            JsonOptions);

    public async Task HandleAsync(
        HostedJobRecord job,
        HostedJobScope scope,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(scope);
        if (scope.Trusted || string.IsNullOrWhiteSpace(scope.OrganizationId))
        {
            throw new HostedDataException(
                "Usage snapshots require an explicit tenant job scope.",
                "usage_snapshot_scope_invalid");
        }

        var payload = JsonSerializer.Deserialize<HostedUsageSnapshotJobPayload>(job.PayloadJson, JsonOptions)
            ?? throw new HostedDataException("The usage snapshot payload is not valid.", "usage_snapshot_invalid");
        if (!string.Equals(payload.OrganizationId, scope.OrganizationId, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The usage snapshot payload organization does not match the job scope.",
                "usage_snapshot_scope_mismatch");
        }

        await _snapshots.CaptureAsync(
                payload.AccountId,
                payload.OrganizationId,
                _time.GetUtcNow(),
                payload.IdempotencyKey,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public static HostedEnqueueJobRequest CreateJob(
        string accountId,
        string organizationId,
        string idempotencyKey) =>
        new(
            OrganizationId: organizationId,
            Trusted: false,
            Queue: HostedUsageSnapshotConstants.JobQueue,
            JobType: HostedUsageSnapshotConstants.JobType,
            PayloadJson: SerializePayload(accountId, organizationId, idempotencyKey),
            IdempotencyKey: idempotencyKey,
            MaxAttempts: 5);
}
