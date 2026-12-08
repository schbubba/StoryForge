using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.Core.Jobs;

namespace StoryForge.App.Storage;

/// <summary>
/// Stores one JSON document per job under <c>jobs/</c> inside a project
/// directory. Writes replace the document atomically, so an interrupted write
/// never leaves a half-readable job.
/// </summary>
public sealed class JobStore
{
    private const string JobsDirectoryName = "jobs";
    private const string JobFileName = "job.json";
    private const string ExecutionLockFileName = "run.lock";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly string _root;
    private readonly TimeProvider _clock;

    public JobStore(string projectDirectory, TimeProvider clock)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(clock);

        _root = Path.Combine(Path.GetFullPath(projectDirectory), JobsDirectoryName);
        _clock = clock;
    }

    /// <summary>Absolute directory containing this project's jobs.</summary>
    public string Directory => _root;

    /// <summary>Creates and persists a pending job.</summary>
    public async Task<DraftJob> CreateAsync(
        string projectId,
        string? episodeId,
        string briefPath,
        string briefJson,
        string? batchId = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(briefPath);
        ArgumentException.ThrowIfNullOrWhiteSpace(briefJson);

        var now = _clock.GetUtcNow();
        var job = new DraftJob
        {
            Id = $"job-{now.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}-{Guid.NewGuid():N}",
            ProjectId = projectId,
            EpisodeId = string.IsNullOrWhiteSpace(episodeId) ? null : episodeId.Trim(),
            BriefPath = Path.GetFullPath(briefPath),
            BriefJson = briefJson,
            Status = JobStatus.Pending,
            CreatedAt = now,
            UpdatedAt = now,
            Stages = DraftJob.InitialStages(),
            BatchId = string.IsNullOrWhiteSpace(batchId) ? null : batchId.Trim(),
        };

        await WriteAsync(job, cancellationToken).ConfigureAwait(false);
        return job;
    }

    /// <summary>Reads one job by id.</summary>
    /// <exception cref="FileNotFoundException">No job has that id.</exception>
    public async Task<DraftJob> ReadAsync(
        string jobId,
        CancellationToken cancellationToken = default)
    {
        var path = JobPath(jobId);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException($"No job '{jobId}' exists at '{path}'.", path);
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var job = JsonSerializer.Deserialize<DraftJob>(json, JsonOptions)
                ?? throw new InvalidDataException($"Job '{path}' is empty.");
            job.Validate();
            return job;
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read job '{path}': {exception.Message}", exception);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or NullReferenceException)
        {
            throw new InvalidDataException(
                $"Cannot read job '{path}': {exception.Message}", exception);
        }
    }

    /// <summary>Lists every job in this project, oldest first.</summary>
    public async Task<IReadOnlyList<DraftJob>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        if (!System.IO.Directory.Exists(_root))
        {
            return Array.Empty<DraftJob>();
        }

        var jobs = new List<DraftJob>();
        foreach (var path in System.IO.Directory
            .EnumerateFiles(_root, JobFileName, SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            jobs.Add(await ReadAsync(Path.GetFileName(Path.GetDirectoryName(path)!), cancellationToken)
                .ConfigureAwait(false));
        }

        return jobs
            .OrderBy(job => job.CreatedAt)
            .ThenBy(job => job.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Writes a job atomically under its per-job mutation lock.</summary>
    public async Task WriteAsync(
        DraftJob job,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(job);
        job.Validate();

        using var lease = await AcquireLockAsync(job.Id, cancellationToken)
            .ConfigureAwait(false);
        await WriteCoreAsync(job, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Applies one mutation to the latest durable job state under a per-job lock.
    /// This prevents a runner checkpoint and a cancellation request from
    /// overwriting each other.
    /// </summary>
    public async Task<DraftJob> UpdateAsync(
        string jobId,
        Func<DraftJob, DraftJob> update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        using var lease = await AcquireLockAsync(jobId, cancellationToken)
            .ConfigureAwait(false);
        var current = await ReadAsync(jobId, cancellationToken).ConfigureAwait(false);
        var changed = update(current)
            ?? throw new InvalidOperationException($"Job '{jobId}' update returned null.");
        await WriteCoreAsync(changed, cancellationToken).ConfigureAwait(false);
        return changed;
    }

    /// <summary>
    /// Records a cancellation request. A running process observes it before its
    /// next stage; a job that is not running becomes cancelled immediately.
    /// </summary>
    public Task<DraftJob> RequestCancelAsync(
        string jobId,
        CancellationToken cancellationToken = default) =>
        UpdateAsync(
            jobId,
            job =>
            {
                if (job.Status is JobStatus.Completed or JobStatus.Cancelled)
                {
                    return job;
                }

                var now = _clock.GetUtcNow();
                return job.Status is JobStatus.Pending or JobStatus.Failed
                    ? job.SetStatus(JobStatus.Cancelled, now)
                    : job with
                    {
                        CancelRequested = true,
                        UpdatedAt = now,
                    };
            },
            cancellationToken);

    /// <summary>
    /// Takes the exclusive right to execute this job for as long as the lease is
    /// held. Unlike the per-write lock it never waits: a second runner has to be
    /// told the job is already running instead of queueing behind it.
    /// </summary>
    /// <exception cref="JobAlreadyRunningException">Another process owns it.</exception>
    public JobExecutionLease AcquireExecutionLease(string jobId)
    {
        var path = JobPath(jobId);
        var directory = Path.GetDirectoryName(path)!;
        System.IO.Directory.CreateDirectory(directory);

        try
        {
            var stream = new FileStream(
                Path.Combine(directory, ExecutionLockFileName),
                FileMode.OpenOrCreate,
                FileAccess.ReadWrite,
                FileShare.None,
                bufferSize: 1,
                FileOptions.Asynchronous);
            return new JobExecutionLease(jobId, stream);
        }
        catch (IOException exception)
        {
            throw new JobAlreadyRunningException(jobId, exception);
        }
        catch (UnauthorizedAccessException exception)
        {
            throw new JobAlreadyRunningException(jobId, exception);
        }
    }

    private async Task WriteCoreAsync(
        DraftJob job,
        CancellationToken cancellationToken)
    {
        var path = JobPath(job.Id);
        var directory = Path.GetDirectoryName(path)!;
        System.IO.Directory.CreateDirectory(directory);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");

        try
        {
            await File.WriteAllTextAsync(
                    temporary,
                    JsonSerializer.Serialize(job, JsonOptions),
                    cancellationToken)
                .ConfigureAwait(false);
            File.Move(temporary, path, overwrite: true);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }
    }

    private async Task<FileStream> AcquireLockAsync(
        string jobId,
        CancellationToken cancellationToken)
    {
        var path = JobPath(jobId);
        var directory = Path.GetDirectoryName(path)!;
        System.IO.Directory.CreateDirectory(directory);
        var lockPath = Path.Combine(directory, ".lock");
        for (var attempt = 0; attempt < 100; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    lockPath,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.Asynchronous);
            }
            catch (IOException) when (attempt < 99)
            {
                await Task.Delay(10, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new IOException($"Could not lock job '{jobId}'.");
    }

    private string JobPath(string jobId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(jobId);
        if (jobId.Length > DraftJob.IdMaxLength
            || jobId is "." or ".."
            || Path.GetFileName(jobId) != jobId
            || jobId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"'{jobId}' is not a job id.", nameof(jobId));
        }

        var path = Path.GetFullPath(Path.Combine(_root, jobId, JobFileName));
        var root = _root.EndsWith(Path.DirectorySeparatorChar)
            ? _root
            : _root + Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? path
            : throw new ArgumentException($"'{jobId}' is not a job id.", nameof(jobId));
    }
}
