using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.ShortDrama.Qa;

namespace StoryForge.App.Storage;

/// <summary>A QA report and where it was persisted.</summary>
public sealed record StoredQaReport(string Directory, string Path, QaReport Report);

/// <summary>
/// Stores one JSON file per QA report under <c>qa/</c> in the evaluated draft
/// or episode directory. Report ids are unique and files are created with
/// <see cref="FileMode.CreateNew"/>, so a later run can never replace an earlier
/// report.
/// </summary>
public sealed class QaReportStore
{
    private const string QaDirectoryName = "qa";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters = { new JsonStringEnumConverter(JsonNamingPolicy.CamelCase) },
    };

    private readonly TimeProvider _clock;

    public QaReportStore(TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(clock);
        _clock = clock;
    }

    /// <summary>Writes a new report and returns its durable path.</summary>
    /// <exception cref="InvalidOperationException">A report with that id already exists.</exception>
    public async Task<StoredQaReport> WriteAsync(
        string artifactDirectory,
        QaArtifact artifact,
        QaDeterministicReport deterministic,
        QaJudgment? judgment = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactDirectory);
        ArgumentNullException.ThrowIfNull(artifact);
        ArgumentNullException.ThrowIfNull(deterministic);

        var directory = Path.Combine(Path.GetFullPath(artifactDirectory), QaDirectoryName);
        System.IO.Directory.CreateDirectory(directory);
        var now = _clock.GetUtcNow();
        var reportId = NewReportId(now);
        var report = QaReport.Create(reportId, now, artifact, deterministic, judgment);
        var path = Path.Combine(directory, reportId + ".json");
        var temporary = path + ".tmp-" + Guid.NewGuid().ToString("N");

        try
        {
            await using (var stream = new FileStream(
                temporary,
                FileMode.CreateNew,
                FileAccess.Write,
                FileShare.None,
                bufferSize: 4096,
                useAsync: true))
            {
                await JsonSerializer
                    .SerializeAsync(stream, report, JsonOptions, cancellationToken)
                    .ConfigureAwait(false);
                await stream.FlushAsync(cancellationToken).ConfigureAwait(false);
            }

            File.Move(temporary, path, overwrite: false);
        }
        catch (IOException exception) when (File.Exists(path))
        {
            throw new InvalidOperationException(
                $"QA report '{reportId}' already exists at '{path}'.", exception);
        }
        finally
        {
            if (File.Exists(temporary))
            {
                File.Delete(temporary);
            }
        }

        return new StoredQaReport(directory, path, report);
    }

    /// <summary>Loads every report for one artifact directory, oldest first.</summary>
    public Task<IReadOnlyList<StoredQaReport>> ReadAllAsync(
        string artifactDirectory,
        CancellationToken cancellationToken = default) =>
        ReadAllAsync(artifactDirectory, artifactId: null, cancellationToken);

    /// <summary>
    /// Loads reports for one artifact id, oldest first. A directory can hold
    /// reports for its complete draft and individual scenes, so callers that
    /// show one artifact must scope by id.
    /// </summary>
    public async Task<IReadOnlyList<StoredQaReport>> ReadAllAsync(
        string artifactDirectory,
        string? artifactId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactDirectory);

        var directory = Path.Combine(Path.GetFullPath(artifactDirectory), QaDirectoryName);
        if (!System.IO.Directory.Exists(directory))
        {
            return Array.Empty<StoredQaReport>();
        }

        var reports = new List<StoredQaReport>();
        foreach (var path in System.IO.Directory
            .EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            reports.Add(await ReadFileAsync(directory, path, cancellationToken)
                .ConfigureAwait(false));
        }

        return reports
            .Where(stored => artifactId is null
                || string.Equals(
                    stored.Report.Artifact.ArtifactId,
                    artifactId,
                    StringComparison.Ordinal))
            .OrderBy(stored => stored.Report.CreatedAt)
            .ThenBy(stored => stored.Report.ReportId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Loads every report under a drafts root, oldest first.</summary>
    public async Task<IReadOnlyList<StoredQaReport>> ReadAllUnderAsync(
        string draftsRoot,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(draftsRoot);
        var root = Path.GetFullPath(draftsRoot);
        if (!System.IO.Directory.Exists(root))
        {
            return Array.Empty<StoredQaReport>();
        }

        var reports = new List<StoredQaReport>();
        foreach (var directory in System.IO.Directory
            .EnumerateDirectories(root, QaDirectoryName, SearchOption.AllDirectories))
        {
            foreach (var path in System.IO.Directory
                .EnumerateFiles(directory, "*.json", SearchOption.TopDirectoryOnly))
            {
                cancellationToken.ThrowIfCancellationRequested();
                reports.Add(await ReadFileAsync(directory, path, cancellationToken)
                    .ConfigureAwait(false));
            }
        }

        return reports
            .OrderBy(stored => stored.Report.CreatedAt)
            .ThenBy(stored => stored.Report.ReportId, StringComparer.Ordinal)
            .ToArray();
    }

    /// <summary>Loads the newest report for one artifact id, or null.</summary>
    public async Task<StoredQaReport?> ReadLatestAsync(
        string artifactDirectory,
        string artifactId,
        CancellationToken cancellationToken = default)
    {
        var reports = await ReadAllAsync(artifactDirectory, artifactId, cancellationToken)
            .ConfigureAwait(false);
        return reports.Count == 0 ? null : reports[^1];
    }

    private static async Task<StoredQaReport> ReadFileAsync(
        string directory,
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken)
                .ConfigureAwait(false);
            var report = JsonSerializer.Deserialize<QaReport>(json, JsonOptions)
                ?? throw new InvalidDataException($"QA report '{path}' is empty.");
            report.Validate();
            var expected = report.ReportId + ".json";
            if (!string.Equals(Path.GetFileName(path), expected, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"QA report '{path}' does not match its report id.");
            }

            return new StoredQaReport(directory, path, report);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read QA report '{path}': {exception.Message}", exception);
        }
    }

    private static string NewReportId(DateTimeOffset now)
    {
        var stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'");
        return $"qa-{stamp}-{Guid.NewGuid():N}";
    }
}
