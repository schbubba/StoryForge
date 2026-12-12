using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Jobs;
using StoryForge.ShortDrama.Qa;

namespace StoryForge.App;

/// <summary>Creates, inspects, cancels and resumes durable draft jobs.</summary>
public sealed class JobCommand
{
    private readonly ProjectWorkspaceResolver _workspaces;
    private readonly DraftCommand _drafting;
    private readonly QaTargetReader _targets;
    private readonly QaReportStore _reports;
    private readonly EpisodeContextProvider? _contexts;
    private readonly IQaJudge? _judge;
    private readonly TimeProvider _clock;

    public JobCommand(
        ProjectWorkspaceResolver workspaces,
        DraftCommand drafting,
        QaTargetReader targets,
        QaReportStore reports,
        TimeProvider clock,
        EpisodeContextProvider? contexts = null,
        IQaJudge? judge = null)
    {
        ArgumentNullException.ThrowIfNull(workspaces);
        ArgumentNullException.ThrowIfNull(drafting);
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(reports);
        ArgumentNullException.ThrowIfNull(clock);

        _workspaces = workspaces;
        _drafting = drafting;
        _targets = targets;
        _reports = reports;
        _clock = clock;
        _contexts = contexts;
        _judge = judge;
    }

    /// <summary>Creates and runs one job for a brief file.</summary>
    public async Task<int> StartAsync(
        string projectId,
        string? episodeId,
        string briefPath,
        InferenceTarget target,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var job = await CreateAsync(
                projectId,
                episodeId,
                briefPath,
                batchId: null,
                cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync($"job={job.Id}").ConfigureAwait(false);
        await output.WriteLineAsync("status=pending").ConfigureAwait(false);

        try
        {
            job = await RunAsync(projectId, job, target, error, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            var workspace = await _workspaces
                .ResolveAsync(projectId, episodeId, forWriting: false, CancellationToken.None)
                .ConfigureAwait(false);
            var jobs = new JobStore(workspace.Project.Directory, _clock);
            await WriteSummaryAsync(
                    job.Id,
                    await jobs.ReadAsync(job.Id, CancellationToken.None).ConfigureAwait(false),
                    output)
                .ConfigureAwait(false);
            throw;
        }

        await WriteSummaryAsync(job.Id, job, output).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Creates a pending job without starting it.</summary>
    public async Task<DraftJob> CreateAsync(
        string projectId,
        string? episodeId,
        string briefPath,
        string? batchId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(briefPath);

        var briefJson = await File.ReadAllTextAsync(briefPath, cancellationToken)
            .ConfigureAwait(false);
        _ = BriefFile.Parse(briefJson);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId, forWriting: true, cancellationToken)
            .ConfigureAwait(false);
        var jobs = new JobStore(workspace.Project.Directory, _clock);
        return await jobs
            .CreateAsync(
                workspace.Project.Project.Id,
                workspace.Episode?.Id,
                briefPath,
                briefJson,
                batchId,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Runs a pending job and returns its durable final state.</summary>
    public async Task<DraftJob> RunAsync(
        string projectId,
        DraftJob job,
        InferenceTarget target,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(job);
        ArgumentNullException.ThrowIfNull(error);

        var workspace = await _workspaces
            .ResolveAsync(projectId, job.EpisodeId, forWriting: true, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(job.ProjectId, workspace.Project.Project.Id, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Job '{job.Id}' belongs to project '{job.ProjectId}', not '{projectId}'.");
        }

        var jobs = new JobStore(workspace.Project.Directory, _clock);
        return await RunStoredAsync(jobs, job, workspace, target, error, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Resumes a pending, running or failed job from its last checkpoint.</summary>
    public async Task<int> ResumeAsync(
        string projectId,
        string jobId,
        InferenceTarget target,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: true, cancellationToken)
            .ConfigureAwait(false);
        var jobs = new JobStore(workspace.Project.Directory, _clock);
        var job = await jobs.ReadAsync(jobId, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(job.ProjectId, workspace.Project.Project.Id, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Job '{jobId}' belongs to project '{job.ProjectId}', not "
                + $"'{workspace.Project.Project.Id}'.");
        }

        if (NeedsSampledReview(job))
        {
            // A sampled review spends engine time, so it takes the same
            // single-owner lease as a full run. Re-read under the lease: a peer
            // may have completed the review between our read and this point.
            using var lease = jobs.AcquireExecutionLease(job.Id);
            job = await jobs.ReadAsync(job.Id, cancellationToken).ConfigureAwait(false);
            if (NeedsSampledReview(job))
            {
                job = await ResumeSampleAsync(projectId, job, target, cancellationToken)
                    .ConfigureAwait(false);
            }

            await WriteSummaryAsync(job.Id, job, output).ConfigureAwait(false);
            return 0;
        }

        if (job.Status is JobStatus.Completed or JobStatus.Cancelled)
        {
            await WriteSummaryAsync(job.Id, job, output).ConfigureAwait(false);
            return 0;
        }

        job = await RunAsync(projectId, job, target, error, cancellationToken)
            .ConfigureAwait(false);
        await WriteSummaryAsync(job.Id, job, output).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Prints one job and its stage checkpoints.</summary>
    public async Task<int> StatusAsync(
        string projectId,
        string jobId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var jobs = new JobStore(workspace.Project.Directory, _clock);
        var job = await jobs.ReadAsync(jobId, cancellationToken).ConfigureAwait(false);
        await WriteSummaryAsync(job.Id, job, output).ConfigureAwait(false);
        return 0;
    }

    /// <summary>Lists jobs in one project, oldest first.</summary>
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
        var jobs = new JobStore(workspace.Project.Directory, _clock);
        var all = await jobs.ListAsync(cancellationToken).ConfigureAwait(false);
        if (all.Count == 0)
        {
            await output.WriteLineAsync("jobs=0").ConfigureAwait(false);
            return 0;
        }

        foreach (var job in all)
        {
            var episode = job.EpisodeId ?? "-";
            await output.WriteLineAsync(
                    $"job={job.Id} status={Name(job.Status)} progress={job.Progress} "
                    + $"episode={episode} updated={job.UpdatedAt:O}")
                .ConfigureAwait(false);
        }

        return 0;
    }

    /// <summary>Requests cancellation; a running process stops before its next stage.</summary>
    public async Task<int> CancelAsync(
        string projectId,
        string jobId,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        ArgumentNullException.ThrowIfNull(output);

        var workspace = await _workspaces
            .ResolveAsync(projectId, episodeId: null, forWriting: false, cancellationToken)
            .ConfigureAwait(false);
        var jobs = new JobStore(workspace.Project.Directory, _clock);
        var job = await jobs.RequestCancelAsync(jobId, cancellationToken)
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"job={job.Id} status={Name(job.Status)} cancelRequested="
                + job.CancelRequested.ToString().ToLowerInvariant())
            .ConfigureAwait(false);
        return 0;
    }

    private async Task<DraftJob> ResumeSampleAsync(
        string projectId,
        DraftJob job,
        InferenceTarget target,
        CancellationToken cancellationToken)
    {
        if (_judge is null)
        {
            throw new InvalidOperationException("No QA judge is configured.");
        }

        if (job.RecordId is null)
        {
            throw new InvalidDataException(
                $"Completed job '{job.Id}' has no draft record for sampled review.");
        }

        var workspace = await _workspaces
            .ResolveAsync(projectId, job.EpisodeId, forWriting: true, cancellationToken)
            .ConfigureAwait(false);
        var jobs = new JobStore(workspace.Project.Directory, _clock);
        var drafts = new DraftStore(
            new DraftStoreOptions { Directory = workspace.DraftsDirectory },
            _clock);
        var qa = new QaCommand(_targets, _reports, _judge);
        try
        {
            await qa.JudgeAsync(
                    drafts,
                    job.RecordId,
                    sceneId: null,
                    target,
                    TextWriter.Null,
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
                    job.Id,
                    current => current with
                    {
                        QaSampleStatus = QaSampleStatus.Failed,
                        QaSampleError = $"{exception.GetType().Name}: {exception.Message}",
                    },
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }

        return await jobs.UpdateAsync(
                job.Id,
                current => current with
                {
                    QaSampleStatus = QaSampleStatus.Completed,
                    QaSampleError = null,
                },
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<DraftJob> RunStoredAsync(
        JobStore jobs,
        DraftJob job,
        ProjectWorkspace workspace,
        InferenceTarget target,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var runner = NewRunner(jobs);
        var drafts = new DraftStore(
            new DraftStoreOptions { Directory = workspace.DraftsDirectory },
            _clock);
        var context = await LoadContextAsync(job, workspace, cancellationToken)
            .ConfigureAwait(false);
        var artifacts = new DraftArtifactRecorder(new ArtifactGraphRepository(
            new ProjectDatabase(workspace.Project.Directory)));
        return await runner
            .RunAsync(
                job,
                drafts,
                workspace.DraftScope(),
                artifacts,
                context,
                target,
                error,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<EpisodeContextBundle?> LoadContextAsync(
        DraftJob job,
        ProjectWorkspace workspace,
        CancellationToken cancellationToken)
    {
        if (workspace.Episode is null || _contexts is null)
        {
            return null;
        }

        var brief = BriefFile.Parse(job.BriefJson);
        return await _contexts
            .LoadAsync(
                brief,
                workspace.Project.Project.Id,
                workspace.Episode,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private DraftJobRunner NewRunner(JobStore jobs) =>
        new(_drafting, jobs, _targets, _reports, _clock);

    private static async Task WriteSummaryAsync(
        string jobId,
        DraftJob job,
        TextWriter output)
    {
        await output.WriteLineAsync($"job={jobId} status={Name(job.Status)} progress={job.Progress}")
            .ConfigureAwait(false);
        var current = job.CurrentStage?.ToString().ToLowerInvariant() ?? "-";
        await output.WriteLineAsync(
                $"current={current} "
                + $"cancelRequested={job.CancelRequested.ToString().ToLowerInvariant()}")
            .ConfigureAwait(false);
        var sample = job.QaSampleStatus.ToString().ToLowerInvariant();
        await output.WriteLineAsync($"qaSample={sample}").ConfigureAwait(false);
        if (job.QaSampleReason is not null)
        {
            await output.WriteLineAsync($"qaSampleReason={job.QaSampleReason}")
                .ConfigureAwait(false);
        }

        if (job.QaSampleError is not null)
        {
            await output.WriteLineAsync($"qaSampleError={job.QaSampleError}")
                .ConfigureAwait(false);
        }
        foreach (var stage in job.Stages)
        {
            var error = stage.Error is null ? string.Empty : $" error={stage.Error}";
            await output.WriteLineAsync(
                    $"stage={stage.Kind.ToString().ToLowerInvariant()} "
                    + $"status={Name(stage.Status)}{error}")
                .ConfigureAwait(false);
        }

        if (job.PlanDirectory is not null)
        {
            await output.WriteLineAsync($"plan={job.PlanDirectory}").ConfigureAwait(false);
        }

        if (job.DraftDirectory is not null)
        {
            await output.WriteLineAsync($"draft={job.DraftDirectory}").ConfigureAwait(false);
        }

        if (job.QaReportPath is not null)
        {
            await output.WriteLineAsync($"qa={job.QaReportPath}").ConfigureAwait(false);
        }

        if (job.Error is not null)
        {
            await output.WriteLineAsync($"error={job.Error}").ConfigureAwait(false);
        }
    }

    private static bool NeedsSampledReview(DraftJob job) =>
        job.Status == JobStatus.Completed
        && job.QaSampleStatus is QaSampleStatus.Pending or QaSampleStatus.Failed;

    private static string Name(JobStatus status) => status.ToString().ToLowerInvariant();

    private static string Name(JobStageStatus status) => status.ToString().ToLowerInvariant();
}
