using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Context;
using StoryForge.Core.Episodes;
using StoryForge.Core.Jobs;
using StoryForge.Core.Qa;

namespace StoryForge.App;

/// <summary>
/// Runs one durable draft job. The plan and draft stages are checkpointed, so a
/// resumed job skips completed work. QA always runs deterministic checks after a
/// completed draft; the report is append-only.
/// </summary>
public sealed class DraftJobRunner
{
    private readonly DraftCommand _drafting;
    private readonly JobStore _jobs;
    private readonly QaTargetReader _targets;
    private readonly QaReportStore _reports;
    private readonly TimeProvider _clock;

    public DraftJobRunner(
        DraftCommand drafting,
        JobStore jobs,
        QaTargetReader targets,
        QaReportStore reports,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(drafting);
        ArgumentNullException.ThrowIfNull(jobs);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(clock);

        _drafting = drafting;
        _jobs = jobs;
        _targets = targets;
        _reports = reports;
        _clock = clock;
    }

    public async Task<DraftJob> RunAsync(
        DraftJob job,
        DraftStore store,
        DraftRecordScope scope,
        DraftArtifactRecorder? artifacts,
        EpisodeContextBundle? context,
        InferenceTarget target,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(error);

        if (job.Status == JobStatus.Completed)
        {
            return job;
        }

        if (job.Status == JobStatus.Cancelled)
        {
            return job;
        }

        if (job.CancelRequested)
        {
            return await UpdateAsync(
                    job.Id,
                    current => current.CancelRequested
                        ? current.SetStatus(JobStatus.Cancelled, _clock.GetUtcNow())
                        : current,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        job = await UpdateAsync(
                job.Id,
                current => current.CancelRequested
                    ? current
                    : current.SetStatus(JobStatus.Running, _clock.GetUtcNow()),
                cancellationToken)
            .ConfigureAwait(false);
        if (job.CancelRequested)
        {
            return job;
        }

        try
        {
            var planComplete = job.Stage(JobStageKind.Plan).Status
                == JobStageStatus.Completed;
            job = planComplete && job.PlanDirectory is not null
                ? await StartStageAsync(job.Id, JobStageKind.Draft, cancellationToken)
                    .ConfigureAwait(false)
                : await StartStageAsync(job.Id, JobStageKind.Plan, cancellationToken)
                    .ConfigureAwait(false);

            var checkpoint = new DraftJobCheckpoint
            {
                ResumePlanDirectory = planComplete ? job.PlanDirectory : null,
                PlanCompleted = async stored =>
                {
                    var timestamp = _clock.GetUtcNow();
                    await UpdateAsync(
                            job.Id,
                            current =>
                            {
                                if (current.CancelRequested)
                                {
                                    throw new OperationCanceledException(
                                        $"Job '{current.Id}' was cancelled before drafting.");
                                }

                                return current
                                    .SetStage(
                                        new JobStage
                                        {
                                            Kind = JobStageKind.Plan,
                                            Status = JobStageStatus.Completed,
                                            StartedAt = current.Stage(JobStageKind.Plan).StartedAt,
                                            CompletedAt = timestamp,
                                        },
                                        timestamp)
                                    .SetStage(
                                        new JobStage
                                        {
                                            Kind = JobStageKind.Draft,
                                            Status = JobStageStatus.Running,
                                            StartedAt = timestamp,
                                        },
                                        timestamp) with
                                {
                                    PlanDirectory = stored.Directory,
                                };
                            },
                            cancellationToken)
                        .ConfigureAwait(false);
                },
                DraftCompleted = async stored =>
                {
                    var timestamp = _clock.GetUtcNow();
                    await UpdateAsync(
                            job.Id,
                            current => current
                                .SetStage(
                                    new JobStage
                                    {
                                        Kind = JobStageKind.Draft,
                                        Status = JobStageStatus.Completed,
                                        StartedAt = current.Stage(JobStageKind.Draft).StartedAt,
                                        CompletedAt = timestamp,
                                        Usage = stored.Record.TotalUsage,
                                    },
                                    timestamp) with
                                {
                                    RecordId = stored.Record.Id,
                                    DraftDirectory = stored.Directory,
                                },
                            cancellationToken)
                        .ConfigureAwait(false);
                },
            };

            var brief = BriefFile.Parse(job.BriefJson);
            var exitCode = await _drafting.ExecuteAsync(
                    brief,
                    target,
                    store,
                    scope,
                    artifacts,
                    context,
                    TextWriter.Null,
                    error,
                    cancellationToken,
                    checkpoint)
                .ConfigureAwait(false);
            if (exitCode != 0)
            {
                throw new InvalidDataException(
                    "The draft stream ended without a completed draft.");
            }

            job = await ThrowIfCancelledAsync(job.Id, cancellationToken)
                .ConfigureAwait(false);
            job = await StartStageAsync(job.Id, JobStageKind.Qa, cancellationToken)
                .ConfigureAwait(false);

            var qaTarget = await _targets
                .LoadAsync(store, job.RecordId!, cancellationToken: cancellationToken)
                .ConfigureAwait(false);
            var artifact = QaArtifact.Create(
                qaTarget.ArtifactId,
                qaTarget.ArtifactType,
                qaTarget.ContentHash,
                qaTarget.Version,
                qaTarget.RecordId);
            var report = await _reports
                .WriteAsync(
                    qaTarget.Directory,
                    artifact,
                    qaTarget.Deterministic,
                    judgment: null,
                    cancellationToken)
                .ConfigureAwait(false);

            var completedAt = _clock.GetUtcNow();
            job = await UpdateAsync(
                    job.Id,
                    current => current.CancelRequested
                        ? current
                        : current
                            .SetStage(
                                new JobStage
                                {
                                    Kind = JobStageKind.Qa,
                                    Status = JobStageStatus.Completed,
                                    StartedAt = current.Stage(JobStageKind.Qa).StartedAt,
                                    CompletedAt = completedAt,
                                },
                                completedAt)
                            .SetStatus(JobStatus.Completed, completedAt) with
                        {
                            QaReportPath = report.Path,
                        },
                    cancellationToken)
                .ConfigureAwait(false);
            if (job.CancelRequested)
            {
                throw new OperationCanceledException(
                    $"Job '{job.Id}' was cancelled while QA completed.");
            }

            return job;
        }
        catch (OperationCanceledException)
        {
            await UpdateAsync(
                    job.Id,
                    current => Stop(current, JobStageStatus.Cancelled, "Cancelled.")
                        .SetStatus(JobStatus.Cancelled, _clock.GetUtcNow()),
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        catch (Exception exception)
        {
            var message = $"{exception.GetType().Name}: {exception.Message}";
            await UpdateAsync(
                    job.Id,
                    current => Stop(current, JobStageStatus.Failed, message)
                        .SetStatus(JobStatus.Failed, _clock.GetUtcNow(), message),
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
    }

    private Task<DraftJob> UpdateAsync(
        string jobId,
        Func<DraftJob, DraftJob> update,
        CancellationToken cancellationToken) =>
        _jobs.UpdateAsync(jobId, update, cancellationToken);

    private async Task<DraftJob> StartStageAsync(
        string jobId,
        JobStageKind kind,
        CancellationToken cancellationToken)
    {
        var timestamp = _clock.GetUtcNow();
        var job = await UpdateAsync(
                jobId,
                current =>
                {
                    if (current.CancelRequested)
                    {
                        throw new OperationCanceledException(
                            $"Job '{current.Id}' was cancelled before stage '{kind}'.");
                    }

                    return current
                        .SetStage(
                            new JobStage
                            {
                                Kind = kind,
                                Status = JobStageStatus.Running,
                                StartedAt = timestamp,
                            },
                            timestamp)
                        .SetStatus(JobStatus.Running, timestamp);
                },
                cancellationToken)
            .ConfigureAwait(false);
        return job;
    }

    private async Task<DraftJob> ThrowIfCancelledAsync(
        string jobId,
        CancellationToken cancellationToken)
    {
        var current = await _jobs.ReadAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (current.CancelRequested)
        {
            throw new OperationCanceledException(
                $"Job '{jobId}' was cancelled before its next stage.");
        }

        return current;
    }

    private DraftJob Stop(DraftJob job, JobStageStatus status, string message)
    {
        if (job.Status is JobStatus.Completed or JobStatus.Cancelled)
        {
            return job;
        }

        var running = job.Stages.FirstOrDefault(stage =>
            stage.Status == JobStageStatus.Running);
        if (running is null)
        {
            return job with { Error = message };
        }

        var timestamp = _clock.GetUtcNow();
        return job.SetStage(
            new JobStage
            {
                Kind = running.Kind,
                Status = status,
                StartedAt = running.StartedAt,
                CompletedAt = timestamp,
                Error = message,
            },
            timestamp);
    }
}
