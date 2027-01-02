using CronusFlow.HostedData.Export;
using CronusFlow.Platform;

namespace CronusFlow.HostedData.Providers;

/// <summary>
/// Runs a durable Platform <see cref="DataExportJobRecord"/> through the hosted
/// per-tenant `.sfexport` service and records the resulting object key, size,
/// hash, expiry and encryption-key reference on the Platform job. Platform job
/// records and audit stay the durable source of export status across hosts.
/// </summary>
public sealed class HostedPlatformDataExportRunner
{
    private readonly HostedTenantExportService _exports;
    private readonly DataExportJobService _jobs;
    private readonly IPlatformClock _clock;
    private readonly TimeSpan? _downloadLifetime;

    public HostedPlatformDataExportRunner(
        HostedTenantExportService exports,
        DataExportJobService jobs,
        IPlatformClock? clock = null,
        TimeSpan? downloadLifetime = null)
    {
        _exports = exports ?? throw new ArgumentNullException(nameof(exports));
        _jobs = jobs ?? throw new ArgumentNullException(nameof(jobs));
        _clock = clock ?? new SystemPlatformClock();
        _downloadLifetime = downloadLifetime;
    }

    public async Task<DataExportJobRecord> RunAsync(
        string exportId,
        DateTimeOffset expiresAt,
        CancellationToken cancellationToken = default)
    {
        var id = PlatformRules.RequireId(exportId, nameof(exportId));
        var job = await _jobs.GetAsync(id, cancellationToken).ConfigureAwait(false);
        if (job.Status == DataExportJobStatuses.Ready)
        {
            return job;
        }

        if (job.Status == DataExportJobStatuses.Failed)
        {
            throw new PlatformInvalidTransitionException(
                "A failed export job cannot be restarted by the worker.",
                job.Status,
                DataExportJobStatuses.Running);
        }

        var now = _clock.UtcNow;
        if (expiresAt <= now)
        {
            throw new PlatformValidationException("Export expiry must be in the future.");
        }

        var worker = PlatformActor.System("hosted-tenant-export-worker");
        var running = await _jobs.StartAsync(
                new DataExportJobActionRequest(worker, id),
                cancellationToken)
            .ConfigureAwait(false);
        _ = running;
        try
        {
            var result = await _exports.ExportAsync(
                    new HostedTenantExportRequest(
                        job.AccountId,
                        job.OrganizationId,
                        ExportId: job.ExportId,
                        Lifetime: expiresAt - now,
                        DownloadLifetime: _downloadLifetime),
                    cancellationToken)
                .ConfigureAwait(false);
            return await _jobs.CompleteAsync(
                    new CompleteDataExportJobRequest(
                        worker,
                        id,
                        result.TenantObjectKey,
                        result.SizeBytes,
                        result.PackageSha256,
                        result.ExpiresAt,
                        result.EncryptionKeyRef),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception exception)
        {
            var code = exception switch
            {
                HostedDataException hosted => hosted.Code,
                PlatformValidationException validation => validation.Code,
                PlatformConflictException conflict => conflict.Code,
                _ => "export_failed",
            };
            try
            {
                await _jobs.FailAsync(
                        new FailDataExportJobRequest(
                            worker,
                            id,
                            code,
                            Truncate(exception.Message, PlatformLimits.MaxErrorSummaryLength)),
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                // The original export failure is the useful error.
            }

            throw;
        }
    }

    private static string Truncate(string value, int limit) =>
        value.Length <= limit ? value : value[..limit];
}
