using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;

namespace StoryForge.App.Web.Diagnostics;

/// <summary>
/// Local, bounded diagnostics health signals: recent errors, occurrence store
/// write failures, log directory size and retention cleanup state. No paths or
/// secrets leave this type.
/// </summary>
internal sealed class DiagnosticsHealth
{
    private const long MaxHealthyLogBytes = 256L * 1024 * 1024;
    private const int MaxHealthyRecentErrors = 100;

    private readonly string _dataDirectory;
    private readonly object _gate = new();
    private DateTimeOffset? _lastCleanupAt;
    private int _lastCleanupDeleted;
    private string _cleanupStatus = "not-run";

    public DiagnosticsHealth(string dataDirectory)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _dataDirectory = Path.GetFullPath(dataDirectory);
    }

    public void RecordCleanup(int deleted, bool failed)
    {
        lock (_gate)
        {
            _lastCleanupAt = DateTimeOffset.UtcNow;
            _lastCleanupDeleted = Math.Max(0, deleted);
            _cleanupStatus = failed ? "failed" : "ok";
        }
    }

    public DiagnosticsHealthSnapshot Snapshot(
        WorkflowRunStore? store,
        DateTimeOffset? now = null)
    {
        var at = now ?? DateTimeOffset.UtcNow;
        var recentErrors = 0;
        var storeReadable = true;
        if (store is not null)
        {
            try
            {
                recentErrors = store.QueryDiagnosticOccurrences(
                        new DiagnosticOccurrenceQuery
                        {
                            Since = at.AddHours(-24),
                            Until = at,
                            Severity = "error",
                            Limit = 1,
                            Offset = 0,
                        })
                    .Total;
            }
            catch (Exception exception) when (
                exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or Microsoft.Data.Sqlite.SqliteException)
            {
                storeReadable = false;
            }
        }

        var writeFailures = store?.DiagnosticWriteFailureCount ?? 0;
        var logBytes = LogDirectorySize();
        DateTimeOffset? lastCleanupAt;
        int lastCleanupDeleted;
        string cleanupStatus;
        lock (_gate)
        {
            lastCleanupAt = _lastCleanupAt;
            lastCleanupDeleted = _lastCleanupDeleted;
            cleanupStatus = _cleanupStatus;
        }

        var degradedMessage = !storeReadable
            ? "the occurrence store cannot be read"
            : writeFailures > 0
                ? "an occurrence write failed"
                : cleanupStatus == "failed"
                    ? "the last occurrence cleanup failed"
                    : logBytes > MaxHealthyLogBytes
                        ? "the log directory is larger than the healthy limit"
                        : recentErrors > MaxHealthyRecentErrors
                            ? "there are many recent errors"
                            : null;
        return new DiagnosticsHealthSnapshot(
            degradedMessage is null ? "ok" : "degraded",
            degradedMessage,
            recentErrors,
            writeFailures,
            logBytes,
            cleanupStatus,
            lastCleanupAt,
            lastCleanupDeleted);
    }

    private long LogDirectorySize()
    {
        var directory = Path.Combine(_dataDirectory, "logs");
        if (!Directory.Exists(directory))
        {
            return 0;
        }

        long total = 0;
        try
        {
            foreach (var file in Directory.EnumerateFiles(
                         directory,
                         "*",
                         SearchOption.TopDirectoryOnly))
            {
                try
                {
                    total += new FileInfo(file).Length;
                }
                catch (IOException)
                {
                }
                catch (UnauthorizedAccessException)
                {
                }
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }

        return total;
    }

    /// <summary>Best-effort cleanup used at startup and on the daily loop.</summary>
    public static void RunCleanup(
        WorkflowRunStore store,
        DiagnosticsHealth health,
        DateTimeOffset? now = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(health);
        try
        {
            var at = now ?? DateTimeOffset.UtcNow;
            var failuresBefore = store.DiagnosticWriteFailureCount;
            var deleted = store.CleanupDiagnosticOccurrences(
                at.AddDays(-30),
                maxRows: 50000);
            health.RecordCleanup(
                deleted,
                failed: store.DiagnosticWriteFailureCount > failuresBefore);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            health.RecordCleanup(0, failed: true);
        }
    }
}

internal sealed record DiagnosticsHealthSnapshot(
    string Status,
    string? Detail,
    int RecentErrorCount,
    long StoreWriteFailureCount,
    long LogDirectoryBytes,
    string CleanupStatus,
    DateTimeOffset? LastCleanupAt,
    int LastCleanupDeleted);
