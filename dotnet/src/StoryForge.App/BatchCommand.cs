using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Episodes;
using StoryForge.Core.Jobs;

namespace StoryForge.App;

/// <summary>
/// Creates one job per brief in a manifest and runs them with bounded
/// concurrency. A failed or invalid episode is reported without stopping the
/// rest of the batch.
/// </summary>
public sealed class BatchCommand
{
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

        var season = manifest.SeasonId ?? "-";
        await output.WriteLineAsync($"batch={batchId}").ConfigureAwait(false);
        await output.WriteLineAsync($"season={season}").ConfigureAwait(false);
        await output.WriteLineAsync($"jobs={manifest.Briefs.Count}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"concurrency={concurrency} requested={requestedConcurrency}")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"qaSample={qaSampling.Label}").ConfigureAwait(false);

        var decisions = qaSampling
            .Select(manifest.Briefs.Select(brief => brief.EpisodeId).ToArray())
            .ToDictionary(decision => decision.ItemId, StringComparer.Ordinal);
        var drafts = new DraftStore(
            new DraftStoreOptions { Directory = workspace.DraftsDirectory },
            _clock);
        var prepared = new List<PreparedBatchItem>(manifest.Briefs.Count);
        foreach (var brief in manifest.Briefs)
        {
            cancellationToken.ThrowIfCancellationRequested();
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
                var decision = decisions[brief.EpisodeId];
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
                prepared.Add(new PreparedBatchItem(brief, job, decision, Error: null));
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                prepared.Add(new PreparedBatchItem(
                    brief,
                    Job: null,
                    decisions[brief.EpisodeId],
                    $"{exception.GetType().Name}: {exception.Message}"));
            }
        }

        var runnable = prepared
            .Where(item => item.Job is not null)
            .ToArray();
        var results = await _scheduler
            .RunAsync(
                runnable,
                concurrency,
                async (item, token) =>
                {
                    var completed = await _jobs
                        .RunAsync(projectId, item.Job!, target, TextWriter.Null, token)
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
                                    QaSampleError =
                                        "The draft job failed before sampled review.",
                                },
                                token)
                            .ConfigureAwait(false);
                        return;
                    }

                    try
                    {
                        await _qa
                            .JudgeAsync(
                                drafts,
                                completed.RecordId!,
                                sceneId: null,
                                target,
                                TextWriter.Null,
                                token)
                            .ConfigureAwait(false);
                        await jobs.UpdateAsync(
                                completed.Id,
                                current => current with
                                {
                                    QaSampleStatus = QaSampleStatus.Completed,
                                    QaSampleError = null,
                                },
                                token)
                            .ConfigureAwait(false);
                    }
                    catch (OperationCanceledException)
                        when (token.IsCancellationRequested)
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
                                    QaSampleError =
                                        $"{exception.GetType().Name}: {exception.Message}",
                                },
                                CancellationToken.None)
                            .ConfigureAwait(false);
                    }
                },
                cancellationToken)
            .ConfigureAwait(false);

        var scheduled = runnable
            .Select((item, index) => (item, results[index]))
            .ToDictionary(pair => pair.item, pair => pair.Item2);

        var completed = 0;
        var failed = 0;
        var cancelled = 0;
        var sampled = 0;
        var unsampled = 0;
        var sampleFailed = 0;
        foreach (var item in prepared)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (item.Job is null)
            {
                failed++;
                await WriteFailureAsync(item.Brief.EpisodeId, item.Error!, output)
                    .ConfigureAwait(false);
                continue;
            }

            var current = await jobs.ReadAsync(item.Job.Id, cancellationToken)
                .ConfigureAwait(false);
            if (current.QaSampleStatus == QaSampleStatus.NotSampled)
            {
                unsampled++;
            }
            else
            {
                sampled++;
                if (current.QaSampleStatus == QaSampleStatus.Failed)
                {
                    sampleFailed++;
                }
            }

            switch (current.Status)
            {
                case JobStatus.Completed:
                    completed++;
                    break;
                case JobStatus.Cancelled:
                    cancelled++;
                    break;
                default:
                    failed++;
                    break;
            }

            var detail = scheduled.TryGetValue(item, out var result)
                ? result.Error
                : null;
            await WriteJobAsync(item.Brief.EpisodeId, current, detail, output)
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync(
                $"completed={completed} failed={failed} cancelled={cancelled} "
                + $"sampled={sampled} unsampled={unsampled} sampleFailed={sampleFailed}")
            .ConfigureAwait(false);
        return failed == 0 && cancelled == 0 && sampleFailed == 0 ? 0 : 3;
    }

    /// <summary>Prints every job in one batch and its aggregate counts.</summary>
    public async Task<int> StatusAsync(
        string projectId,
        string batchId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        ArgumentNullException.ThrowIfNull(output);

        var jobs = await ReadBatchJobsAsync(projectId, batchId, cancellationToken)
            .ConfigureAwait(false);
        if (jobs.Count == 0)
        {
            throw new InvalidDataException(
                $"No batch '{batchId}' exists in project '{projectId}'.");
        }

        await WriteBatchStatusAsync(batchId, jobs, output).ConfigureAwait(false);
        foreach (var job in jobs)
        {
            await WriteJobAsync(job.EpisodeId ?? "-", job, detail: null, output)
                .ConfigureAwait(false);
        }

        var unhealthy = jobs.Any(job =>
            job.Status is JobStatus.Failed or JobStatus.Cancelled
            || job.QaSampleStatus == QaSampleStatus.Failed);
        return unhealthy ? 3 : 0;
    }

    /// <summary>Lists batches in a project, oldest first.</summary>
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

    private async Task<IReadOnlyList<DraftJob>> ReadBatchJobsAsync(
        string projectId,
        string batchId,
        CancellationToken cancellationToken)
    {
        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var jobs = await new JobStore(workspace.Project.Directory, _clock)
            .ListAsync(cancellationToken)
            .ConfigureAwait(false);
        return jobs
            .Where(job => string.Equals(job.BatchId, batchId, StringComparison.Ordinal))
            .OrderBy(job => job.CreatedAt)
            .ThenBy(job => job.Id, StringComparer.Ordinal)
            .ToArray();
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
        var jobId = job.Id;
        var sample = job.QaSampleStatus.ToString().ToLowerInvariant();
        var reason = job.QaSampleReason is null
            ? string.Empty
            : $" qaSampleReason={job.QaSampleReason}";
        var sampleError = job.QaSampleError is null
            ? string.Empty
            : $" qaSampleError={job.QaSampleError}";
        await output.WriteLineAsync(
                $"episode={episodeId} job={jobId} "
                + $"status={job.Status.ToString().ToLowerInvariant()} "
                + $"qaSample={sample}{reason}{sampleError}{suffix}")
            .ConfigureAwait(false);
    }

    private static async Task WriteFailureAsync(
        string episodeId,
        string error,
        TextWriter output) =>
        await output.WriteLineAsync(
                $"episode={episodeId} job=- status=failed error={error}")
            .ConfigureAwait(false);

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
}
