namespace CronusFlow.HostedData.Usage;

/// <summary>Counters read from existing tenant services; no prompts or secrets.</summary>
public sealed record HostedUsageCounters(
    int Seats,
    int Organizations,
    int Projects,
    int Jobs,
    int Runs,
    long ProviderInputTokens,
    long ProviderOutputTokens,
    decimal ProviderEstimatedCostUsd);

/// <summary>
/// Read-only source for usage counts owned by other modules. Implementations
/// must require explicit tenant scope and must not return prompt, secret or raw
/// provider content.
/// </summary>
public interface IHostedUsageMetricsSource
{
    Task<HostedUsageCounters> ReadAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken = default);
}

public sealed class EmptyHostedUsageMetricsSource : IHostedUsageMetricsSource
{
    public Task<HostedUsageCounters> ReadAsync(
        string accountId,
        string organizationId,
        CancellationToken cancellationToken = default) =>
        Task.FromResult(new HostedUsageCounters(0, 0, 0, 0, 0, 0, 0, 0m));
}

/// <summary>Payload for the leased usage snapshot job. It contains references only.</summary>
public sealed record HostedUsageSnapshotJobPayload(
    string AccountId,
    string OrganizationId,
    string IdempotencyKey);

public static class HostedUsageSnapshotConstants
{
    public const string JobQueue = "usage";
    public const string JobType = "usage.snapshot";
    public const string SourceSchemaVersion = "phase3-usage-v1";
    public const int DefaultRetentionDays = 90;
    public const int MaxSnapshotsPerTenant = 10_000;
    public static readonly TimeSpan DefaultRetention = TimeSpan.FromDays(DefaultRetentionDays);
}
