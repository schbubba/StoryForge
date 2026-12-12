using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.ShortDrama.Jobs;

namespace StoryForge.App.Storage;

/// <summary>
/// Stores one JSON report per batch under <c>batches/</c> inside a project
/// directory. Writes replace the report atomically, so an interrupted update
/// never leaves a half-readable batch. A lock file beside the report serialises
/// read-modify-write across processes, not just threads.
/// </summary>
public sealed class BatchReportStore
{
    private const string BatchesDirectoryName = "batches";
    private const string ReportFileName = "batch.json";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> Locks =
        new(StringComparer.OrdinalIgnoreCase);

    private readonly string _root;
    private readonly TimeProvider _clock;
    private readonly TimeSpan _lockTimeout;

    public BatchReportStore(
        string projectDirectory,
        TimeProvider clock,
        TimeSpan? lockTimeout = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(clock);
        var timeout = lockTimeout ?? PathLock.DefaultTimeout;
        if (timeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(lockTimeout));
        }

        _root = Path.Combine(Path.GetFullPath(projectDirectory), BatchesDirectoryName);
        _clock = clock;
        _lockTimeout = timeout;
    }

    /// <summary>Absolute directory containing this project's batch reports.</summary>
    public string Directory => _root;

    /// <summary>Creates a report; an existing report with that id is refused.</summary>
    public async Task<BatchReport> CreateAsync(
        BatchReport report,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(report);
        var path = ReportPath(report.Id);
        var directory = Path.GetDirectoryName(path)!;
        var gate = Locks.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var lease = await AcquireProcessLockAsync(
                    directory, cancellationToken)
                .ConfigureAwait(false);
            if (File.Exists(path))
            {
                throw new InvalidOperationException($"Batch '{report.Id}' already exists.");
            }

            await WriteCoreAsync(report, path, cancellationToken).ConfigureAwait(false);
            return report;
        }
        finally
        {
            gate.Release();
        }
    }

    /// <summary>Reads a report by id.</summary>
    public async Task<BatchReport> ReadAsync(
        string batchId,
        CancellationToken cancellationToken = default)
    {
        var path = ReportPath(batchId);
        if (!File.Exists(path))
        {
            throw new FileNotFoundException(
                $"No batch report '{batchId}' exists at '{path}'.", path);
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<BatchReport>(json, JsonOptions)
                ?? throw new InvalidDataException($"Batch report '{path}' is empty.");
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read batch report '{path}': {exception.Message}", exception);
        }
        catch (Exception exception) when (
            exception is InvalidOperationException or NullReferenceException)
        {
            throw new InvalidDataException(
                $"Cannot read batch report '{path}': {exception.Message}", exception);
        }
    }

    /// <summary>Lists every batch report, oldest first.</summary>
    public async Task<IReadOnlyList<BatchReport>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        if (!System.IO.Directory.Exists(_root))
        {
            return Array.Empty<BatchReport>();
        }

        var reports = new List<BatchReport>();
        foreach (var path in System.IO.Directory
            .EnumerateFiles(_root, ReportFileName, SearchOption.AllDirectories)
            .Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            reports.Add(await ReadAsync(
                    Path.GetFileName(Path.GetDirectoryName(path)!),
                    cancellationToken)
                .ConfigureAwait(false));
        }

        return reports
            .OrderBy(report => report.CreatedAt)
            .ThenBy(report => report.Id, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Replaces one item and updates the report timestamp.</summary>
    public async Task<BatchReport> UpdateItemAsync(
        string batchId,
        string episodeId,
        Func<BatchReportItem, BatchReportItem> update,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(update);

        var path = ReportPath(batchId);
        var directory = Path.GetDirectoryName(path)!;
        var gate = Locks.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            await using var lease = await AcquireProcessLockAsync(
                    directory, cancellationToken)
                .ConfigureAwait(false);
            var current = await ReadAsync(batchId, cancellationToken).ConfigureAwait(false);
            var item = current.Item(episodeId);
            var changed = update(item)
                ?? throw new InvalidOperationException(
                    $"Batch '{batchId}' item '{episodeId}' update returned null.");
            var report = current.SetItem(changed, _clock.GetUtcNow());
            await WriteCoreAsync(report, path, cancellationToken).ConfigureAwait(false);
            return report;
        }
        finally
        {
            gate.Release();
        }
    }

    private async Task<PathLock> AcquireProcessLockAsync(
        string directory,
        CancellationToken cancellationToken)
    {
        return await PathLock
            .AcquireDirectoryAsync(directory, _lockTimeout, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task WriteCoreAsync(
        BatchReport report,
        string path,
        CancellationToken cancellationToken)
    {
        var directory = Path.GetDirectoryName(path)!;
        System.IO.Directory.CreateDirectory(directory);
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");

        try
        {
            await File.WriteAllTextAsync(
                    temporary,
                    JsonSerializer.Serialize(report, JsonOptions),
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

    private string ReportPath(string batchId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        if (batchId.Length > BatchReport.IdMaxLength
            || batchId is "." or ".."
            || Path.GetFileName(batchId) != batchId
            || batchId.IndexOfAny(Path.GetInvalidFileNameChars()) >= 0)
        {
            throw new ArgumentException($"'{batchId}' is not a batch id.", nameof(batchId));
        }

        var path = Path.GetFullPath(Path.Combine(_root, batchId, ReportFileName));
        var root = _root.EndsWith(Path.DirectorySeparatorChar)
            ? _root
            : _root + Path.DirectorySeparatorChar;
        return path.StartsWith(root, StringComparison.OrdinalIgnoreCase)
            ? path
            : throw new ArgumentException($"'{batchId}' is not a batch id.", nameof(batchId));
    }
}
