using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Jobs;

namespace StoryForge.App;

/// <summary>
/// Creates one job per brief in a manifest and runs them with bounded
/// concurrency. A failed or invalid episode is reported without stopping the
/// rest of the batch. The report is persisted from the first manifest read and
/// can be resumed after an interruption.
/// </summary>
public sealed class BatchCommand
{
    private const string ReportFileName = "batch.json";

    private readonly JobCommand _jobs;
    private readonly QaCommand _qa;
    private readonly ProjectWorkspaceResolver _workspaces;
    private readonly IProviderCapacityResolver _capacity;
    private readonly BatchScheduler _scheduler;
    private readonly TimeProvider _clock;

    public BatchCommand(
        JobCommand jobs,
        QaCommand qa,
        ProjectWorkspaceResolver workspaces,
        IProviderCapacityResolver capacity,
        BatchScheduler scheduler,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(qa);
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(capacity);
        ArgumentNullException.ThrowIfNull(scheduler);
        ArgumentNullException.ThrowIfNull(clock);

        _jobs = jobs;
        _qa = qa;
        _workspaces = workspaces;
        _capacity = capacity;
        _scheduler = scheduler;
        _clock = clock;
    }

    /// <summary>Creates and runs every brief in a manifest.</summary>
    public async Task<int> StartAsync(
        string projectId,
        string manifestPath,
        int requestedConcurrency,
        QaSamplingPlan qaSampling,
        InferenceTarget target,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(manifestPath);
        ArgumentNullException.ThrowIfNull(qaSampling);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);
        if (requestedConcurrency < 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(requestedConcurrency),
                requestedConcurrency,
                "Concurrency must be at least one.");
        }

        var manifest = await BatchManifest.LoadAsync(manifestPath, cancellationToken)
            .ConfigureAwait(false);
        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: true, cancellationToken)
            .ConfigureAwait(false);
        var providerCapacity = await _capacity
            .GetMaxConcurrencyAsync(target, cancellationToken)
            .ConfigureAwait(false);
        var concurrency = providerCapacity is int maximum
            ? Math.Min(requestedConcurrency, maximum)
            : requestedConcurrency;
        var batchId = NewBatchId();
        var jobs = new JobStore(workspace.Project.Directory, _clock);
        var reports = NewReportStore(workspace);
        var decisions = qaSampling
            .Select(manifest.Briefs.Select(brief => brief.EpisodeId).ToArray())
            .ToDictionary(decision => decision.ItemId, StringComparer.Ordinal);
        var report = await reports.CreateAsync(
                NewReport(
                    batchId,
                    projectId,
                    manifest.SeasonId,
                    requestedConcurrency,
                    concurrency,
                    qaSampling.Label,
                    manifest.Briefs,
                    decisions,
                    _clock.GetUtcNow()),
                cancellationToken)
            .ConfigureAwait(false);

        var season = manifest.SeasonId ?? "-";
        await output.WriteLineAsync($"batch={batchId}").ConfigureAwait(false);
        await output.WriteLineAsync($"report={ReportPath(reports, batchId)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"season={season}").ConfigureAwait(false);
        await output.WriteLineAsync($"jobs={manifest.Briefs.Count}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"concurrency={concurrency} requested={requestedConcurrency}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"qaSample={qaSampling.Label}").ConfigureAwait(false);

        var prepared = new List<PreparedBatchItem>(manifest.Briefs.Count);
        foreach (var brief in manifest.Briefs)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var decision = decisions[brief.EpisodeId];
            try
            {
                var job = await _jobs
                    .CreateAsync(
                        projectId,
                        brief.EpisodeId,
                        brief.BriefPath,
                        batchId,
                        cancellationToken)
                    .ConfigureAwait(false);
                job = await jobs.UpdateAsync(
                        job.Id,
                        current => current with
                        {
                            QaSampleStatus = decision.Sampled
                                ? QaSampleStatus.Pending
                                : QaSampleStatus.NotSampled,
                            QaSampleReason = decision.Reason,
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
                await reports.UpdateItemAsync(
                        batchId,
                        brief.EpisodeId,
                        current => current with
                        {
                            JobId = job.Id,
                            Status = BatchItemStatus.Pending,
                            QaSampleStatus = job.QaSampleStatus,
                            QaSampleReason = job.QaSampleReason,
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
                prepared.Add(new PreparedBatchItem(brief, job, decision, Error: null));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                var text = $"{exception.GetType().Name}: {exception.Message}";
                await reports.UpdateItemAsync(
                        batchId,
                        brief.EpisodeId,
                        current => current with
                        {
                            Status = BatchItemStatus.Failed,
                            Error = text,
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
                prepared.Add(new PreparedBatchItem(brief, Job: null, decision, text));
            }
        }

        var runnable = prepared
            .Where(item => item.Job is not null)
            .ToArray();
        await _scheduler
            .RunAsync(
                runnable,
                concurrency,
                (item, token) => RunItemAsync(
                    projectId,
                    batchId,
                    item,
                    jobs,
                    reports,
                    workspace,
                    target,
                    token),
                cancellationToken)
            .ConfigureAwait(false);

        var final = await reports.ReadAsync(batchId, cancellationToken).ConfigureAwait(false);
        await WriteReportAsync(final, output).ConfigureAwait(false);
        return ReportExitCode(final);
    }

    /// <summary>
    /// Resumes incomplete items in a persisted batch. Failed preparation is
    /// retried from the report's brief path, failed jobs resume their last
    /// checkpoint, and sampled jobs complete a pending judge review.
    /// </summary>
    public async Task<int> ResumeAsync(
        string projectId,
        string batchId,
        InferenceTarget target,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: true, cancellationToken)
            .ConfigureAwait(false);
        var reports = NewReportStore(workspace);
        var report = await reports.ReadAsync(batchId, cancellationToken).ConfigureAwait(false);
        var jobs = new JobStore(workspace.Project.Directory, _clock);
        var allJobs = await jobs.ListAsync(cancellationToken).ConfigureAwait(false);

        await output.WriteLineAsync($"batch={batchId} mode=resume").ConfigureAwait(false);
        await output.WriteLineAsync($"report={ReportPath(reports, batchId)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"concurrency={report.Concurrency} qaSample={report.QaSamplePlan}")
            .ConfigureAwait(false);

        var work = new List<ResumeBatchItem>();
        foreach (var item in report.Items)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var job = FindJob(allJobs, batchId, item.EpisodeId);
            if (job is null && item.JobId is not null)
            {
                try
                {
                    job = await jobs.ReadAsync(item.JobId, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (FileNotFoundException)
                {
                    job = null;
                }
            }

            if (job is null)
            {
                try
                {
                    job = await _jobs
                        .CreateAsync(
                            projectId,
                            item.EpisodeId,
                            item.BriefPath,
                            batchId,
                            cancellationToken)
                        .ConfigureAwait(false);
                    job = await jobs.UpdateAsync(
                            job.Id,
                            current => current with
                            {
                                QaSampleStatus = item.QaSampleStatus == QaSampleStatus.NotSampled
                                    ? QaSampleStatus.NotSampled
                                    : QaSampleStatus.Pending,
                                QaSampleReason = item.QaSampleReason,
                            },
                            cancellationToken)
                        .ConfigureAwait(false);
                    await reports.UpdateItemAsync(
                            batchId,
                            item.EpisodeId,
                            current => current with
                            {
                                JobId = job.Id,
                                Status = BatchItemStatus.Pending,
                                Error = null,
                            },
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    throw;
                }
                catch (Exception exception)
                {
                    await reports.UpdateItemAsync(
                            batchId,
                            item.EpisodeId,
                            current => current with
                            {
                                Status = BatchItemStatus.Failed,
                                Error = $"{exception.GetType().Name}: {exception.Message}",
                            },
                            cancellationToken)
                        .ConfigureAwait(false);
                    continue;
                }
            }

            if (job.Status == JobStatus.Cancelled)
            {
                await SyncItemAsync(
                        reports,
                        batchId,
                        job,
                        error: null,
                        cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            if (job.Status == JobStatus.Completed
                && job.QaSampleStatus is QaSampleStatus.NotSampled
                    or QaSampleStatus.Completed)
            {
                await SyncItemAsync(
                        reports,
                        batchId,
                        job,
                        error: null,
                        cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            work.Add(new ResumeBatchItem(item, job));
        }

        var drafts = new DraftStore(
            new DraftStoreOptions { Directory = workspace.DraftsDirectory },
            _clock);
        await _scheduler
            .RunAsync(
                work,
                report.Concurrency,
                async (item, token) =>
                {
                    try
                    {
                        await _jobs
                            .ResumeAsync(
                                projectId,
                                item.Job.Id,
                                target,
                                TextWriter.Null,
                                TextWriter.Null,
                                token)
                            .ConfigureAwait(false);
                        var current = await jobs
                            .ReadAsync(item.Job.Id, token)
                            .ConfigureAwait(false);
                        if (current.Status == JobStatus.Completed
                            && current.QaSampleStatus is QaSampleStatus.Pending
                                or QaSampleStatus.Failed)
                        {
                            await _jobs
                                .ResumeAsync(
                                    projectId,
                                    current.Id,
                                    target,
                                    TextWriter.Null,
                                    TextWriter.Null,
                                    token)
                                .ConfigureAwait(false);
                            current = await jobs
                                .ReadAsync(current.Id, token)
                                .ConfigureAwait(false);
                        }

                        await SyncItemAsync(
                                reports,
                                batchId,
                                current,
                                error: null,
                                cancellationToken: token)
                            .ConfigureAwait(false);
                    }
                    finally
                    {
                        var current = await jobs
                            .ReadAsync(item.Job.Id, CancellationToken.None)
                            .ConfigureAwait(false);
                        await SyncItemAsync(
                                reports,
                                batchId,
                                current,
                                error: null,
                                CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                },
                cancellationToken)
            .ConfigureAwait(false);

        var final = await reports.ReadAsync(batchId, cancellationToken).ConfigureAwait(false);
        await WriteReportAsync(final, output).ConfigureAwait(false);
        return ReportExitCode(final);
    }

    /// <summary>Prints a persisted batch report.</summary>
    public async Task<int> StatusAsync(
        string projectId,
        string batchId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var reports = NewReportStore(workspace);
        BatchReport report;
        try
        {
            report = await reports.ReadAsync(batchId, cancellationToken).ConfigureAwait(false);
        }
        catch (FileNotFoundException)
        {
            return await LegacyStatusAsync(
                    workspace,
                    batchId,
                    output,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        await WriteReportAsync(report, output).ConfigureAwait(false);
        return ReportExitCode(report);
    }

    /// <summary>Lists persisted batches, oldest first.</summary>
    public async Task<int> ListAsync(
        string projectId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var reports = await NewReportStore(workspace)
            .ListAsync(cancellationToken)
            .ConfigureAwait(false);
        if (reports.Count > 0)
        {
            foreach (var report in reports)
            {
                await WriteReportStatusAsync(report, output).ConfigureAwait(false);
            }

            return 0;
        }

        return await LegacyListAsync(workspace, output, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task RunItemAsync(
        string projectId,
        string batchId,
        PreparedBatchItem item,
        JobStore jobs,
        BatchReportStore reports,
        ProjectWorkspace workspace,
        InferenceTarget target,
        CancellationToken cancellationToken)
    {
        await reports.UpdateItemAsync(
                batchId,
                item.Brief.EpisodeId,
                current => current with { Status = BatchItemStatus.Running },
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var completed = await _jobs
                .RunAsync(projectId, item.Job!, target, TextWriter.Null, cancellationToken)
                .ConfigureAwait(false);
            if (!item.Decision.Sampled)
            {
                return;
            }

            if (completed.Status != JobStatus.Completed)
            {
                await jobs.UpdateAsync(
                        completed.Id,
                        current => current with
                        {
                            QaSampleStatus = QaSampleStatus.Failed,
                            QaSampleError = "The draft job failed before sampled review.",
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
                return;
            }

            var drafts = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory },
                _clock);
            try
            {
                await _qa
                    .JudgeAsync(
                        drafts,
                        completed.RecordId!,
                        sceneId: null,
                        target,
                        TextWriter.Null,
                        cancellationToken)
                    .ConfigureAwait(false);
                await jobs.UpdateAsync(
                        completed.Id,
                        current => current with
                        {
                            QaSampleStatus = QaSampleStatus.Completed,
                            QaSampleError = null,
                        },
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
                when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                await jobs.UpdateAsync(
                        completed.Id,
                        current => current with
                        {
                            QaSampleStatus = QaSampleStatus.Failed,
                            QaSampleError = $"{exception.GetType().Name}: {exception.Message}",
                        },
                        CancellationToken.None)
                    .ConfigureAwait(false);
            }
        }
        finally
        {
            var current = await jobs
                .ReadAsync(item.Job!.Id, CancellationToken.None)
                .ConfigureAwait(false);
            await SyncItemAsync(
                    reports,
                    batchId,
                    current,
                    error: null,
                    CancellationToken.None)
                .ConfigureAwait(false);
        }
    }

    private async Task<int> LegacyStatusAsync(
        ProjectWorkspace workspace,
        string batchId,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        var jobs = await new JobStore(workspace.Project.Directory, _clock)
            .ListAsync(cancellationToken)
            .ConfigureAwait(false);
        var batch = jobs
            .Where(job => string.Equals(job.BatchId, batchId, StringComparison.Ordinal))
            .OrderBy(job => job.CreatedAt)
            .ThenBy(job => job.Id, StringComparer.Ordinal)
            .ToArray();
        if (batch.Length == 0)
        {
            throw new InvalidDataException(
                $"No batch '{batchId}' exists in project '{workspace.Project.Project.Id}'.");
        }

        await WriteBatchStatusAsync(batchId, batch, output).ConfigureAwait(false);
        foreach (var job in batch)
        {
            await WriteJobAsync(job.EpisodeId ?? "-", job, detail: null, output)
                .ConfigureAwait(false);
        }

        return batch.Any(job =>
            job.Status is JobStatus.Failed or JobStatus.Cancelled
            || job.QaSampleStatus == QaSampleStatus.Failed)
            ? 3
            : 0;
    }

    private async Task<int> LegacyListAsync(
        ProjectWorkspace workspace,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        var jobs = await new JobStore(workspace.Project.Directory, _clock)
            .ListAsync(cancellationToken)
            .ConfigureAwait(false);
        var batches = jobs
            .Where(job => job.BatchId is not null)
            .GroupBy(job => job.BatchId!, StringComparer.Ordinal)
            .OrderBy(group => group.Min(job => job.CreatedAt))
            .ThenBy(group => group.Key, StringComparer.Ordinal)
            .ToArray();
        if (batches.Length == 0)
        {
            await output.WriteLineAsync("batches=0").ConfigureAwait(false);
            return 0;
        }

        foreach (var batch in batches)
        {
            await WriteBatchStatusAsync(batch.Key, batch.ToArray(), output)
                .ConfigureAwait(false);
        }

        return 0;
    }

    private static async Task SyncItemAsync(
        BatchReportStore reports,
        string batchId,
        DraftJob job,
        string? error,
        CancellationToken cancellationToken)
    {
        var episodeId = job.EpisodeId
            ?? throw new InvalidDataException(
                $"Job '{job.Id}' has no episode id for batch '{batchId}'.");
        await reports.UpdateItemAsync(
                batchId,
                episodeId,
                current => current with
                {
                    JobId = job.Id,
                    Status = MapStatus(job.Status),
                    QaSampleStatus = job.QaSampleStatus,
                    QaSampleReason = job.QaSampleReason,
                    QaSampleError = job.QaSampleError,
                    Error = error ?? job.Error,
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static BatchReport NewReport(
        string batchId,
        string projectId,
        string? seasonId,
        int requestedConcurrency,
        int concurrency,
        string qaSamplePlan,
        IReadOnlyList<BatchBrief> briefs,
        IReadOnlyDictionary<string, QaSampleDecision> decisions,
        DateTimeOffset now)
    {
        return new BatchReport
        {
            Id = batchId,
            ProjectId = projectId,
            SeasonId = seasonId,
            RequestedConcurrency = requestedConcurrency,
            Concurrency = concurrency,
            QaSamplePlan = qaSamplePlan,
            CreatedAt = now,
            UpdatedAt = now,
            Items = briefs.Select(brief =>
            {
                var decision = decisions[brief.EpisodeId];
                return new BatchReportItem
                {
                    EpisodeId = brief.EpisodeId,
                    BriefPath = brief.BriefPath,
                    QaSampleStatus = decision.Sampled
                        ? QaSampleStatus.Pending
                        : QaSampleStatus.NotSampled,
                    QaSampleReason = decision.Reason,
                };
            }).ToArray(),
        };
    }

    private static DraftJob? FindJob(
        IReadOnlyList<DraftJob> jobs,
        string batchId,
        string episodeId) =>
        jobs.Where(job =>
                string.Equals(job.BatchId, batchId, StringComparison.Ordinal)
                && string.Equals(job.EpisodeId, episodeId, StringComparison.Ordinal))
            .OrderByDescending(job => job.CreatedAt)
            .ThenByDescending(job => job.Id, StringComparer.Ordinal)
            .FirstOrDefault();

    private BatchReportStore NewReportStore(ProjectWorkspace workspace) =>
        new(workspace.Project.Directory, _clock);

    private static string ReportPath(BatchReportStore reports, string batchId) =>
        Path.Combine(reports.Directory, batchId, ReportFileName);

    private static async Task WriteReportAsync(BatchReport report, TextWriter output)
    {
        await WriteReportStatusAsync(report, output).ConfigureAwait(false);
        foreach (var item in report.Items)
        {
            await WriteReportItemAsync(item, output).ConfigureAwait(false);
        }
    }

    private static async Task WriteReportStatusAsync(BatchReport report, TextWriter output)
    {
        var completed = report.Items.Count(item => item.Status == BatchItemStatus.Completed);
        var failed = report.Items.Count(item => item.Status == BatchItemStatus.Failed);
        var cancelled = report.Items.Count(item => item.Status == BatchItemStatus.Cancelled);
        var sampled = report.Items.Count(item =>
            item.QaSampleStatus != QaSampleStatus.NotSampled);
        var sampleFailed = report.Items.Count(item =>
            item.QaSampleStatus == QaSampleStatus.Failed);
        await output.WriteLineAsync(
                $"batch={report.Id} jobs={report.Items.Count} completed={completed} "
                + $"failed={failed} cancelled={cancelled} sampled={sampled} "
                + $"unsampled={report.Items.Count - sampled} sampleFailed={sampleFailed}")
            .ConfigureAwait(false);
    }

    private static async Task WriteReportItemAsync(BatchReportItem item, TextWriter output)
    {
        var job = item.JobId ?? "-";
        var sample = item.QaSampleStatus.ToString().ToLowerInvariant();
        var reason = item.QaSampleReason is null
            ? string.Empty
            : $" qaSampleReason={item.QaSampleReason}";
        var sampleError = item.QaSampleError is null
            ? string.Empty
            : $" qaSampleError={item.QaSampleError}";
        var error = item.Error is null ? string.Empty : $" error={item.Error}";
        await output.WriteLineAsync(
                $"episode={item.EpisodeId} job={job} "
                + $"status={item.Status.ToString().ToLowerInvariant()} "
                + $"qaSample={sample}{reason}{sampleError}{error}")
            .ConfigureAwait(false);
    }

    private static async Task WriteBatchStatusAsync(
        string batchId,
        IReadOnlyList<DraftJob> jobs,
        TextWriter output)
    {
        var completed = jobs.Count(job => job.Status == JobStatus.Completed);
        var failed = jobs.Count(job => job.Status == JobStatus.Failed);
        var cancelled = jobs.Count(job => job.Status == JobStatus.Cancelled);
        var sampled = jobs.Count(job => job.QaSampleStatus != QaSampleStatus.NotSampled);
        var sampleFailed = jobs.Count(job => job.QaSampleStatus == QaSampleStatus.Failed);
        await output.WriteLineAsync(
                $"batch={batchId} jobs={jobs.Count} completed={completed} "
                + $"failed={failed} cancelled={cancelled} sampled={sampled} "
                + $"unsampled={jobs.Count - sampled} sampleFailed={sampleFailed}")
            .ConfigureAwait(false);
    }

    private static async Task WriteJobAsync(
        string episodeId,
        DraftJob job,
        string? detail,
        TextWriter output)
    {
        var error = detail ?? job.Error;
        var suffix = error is null ? string.Empty : $" error={error}";
        var sample = job.QaSampleStatus.ToString().ToLowerInvariant();
        var reason = job.QaSampleReason is null
            ? string.Empty
            : $" qaSampleReason={job.QaSampleReason}";
        var sampleError = job.QaSampleError is null
            ? string.Empty
            : $" qaSampleError={job.QaSampleError}";
        await output.WriteLineAsync(
                $"episode={episodeId} job={job.Id} "
                + $"status={job.Status.ToString().ToLowerInvariant()} "
                + $"qaSample={sample}{reason}{sampleError}{suffix}")
            .ConfigureAwait(false);
    }

    private static BatchItemStatus MapStatus(JobStatus status) => status switch
    {
        JobStatus.Pending => BatchItemStatus.Pending,
        JobStatus.Running => BatchItemStatus.Running,
        JobStatus.Completed => BatchItemStatus.Completed,
        JobStatus.Failed => BatchItemStatus.Failed,
        JobStatus.Cancelled => BatchItemStatus.Cancelled,
        _ => throw new InvalidOperationException($"Unknown job status {status}."),
    };

    private static int ReportExitCode(BatchReport report) =>
        report.Items.Any(item =>
            item.Status is BatchItemStatus.Failed or BatchItemStatus.Cancelled
            || item.QaSampleStatus == QaSampleStatus.Failed)
            ? 3
            : 0;

    private string NewBatchId()
    {
        var now = _clock.GetUtcNow();
        return $"batch-{now.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}-{Guid.NewGuid():N}";
    }

    private sealed record PreparedBatchItem(
        BatchBrief Brief,
        DraftJob? Job,
        QaSampleDecision Decision,
        string? Error);

    private sealed record ResumeBatchItem(BatchReportItem Report, DraftJob Job);
}
