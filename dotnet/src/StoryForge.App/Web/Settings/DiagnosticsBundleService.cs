using System.Globalization;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.App.Workflows;
using StoryForge.Core.Diagnostics;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Writes one diagnostics bundle under <c>data/diagnostics</c>: host facts, the
/// runtime health answer and the tail of each log, with secrets and absolute
/// home paths removed. A bundle expires after a day.
/// </summary>
internal sealed class DiagnosticsBundleService
{
    private const int MaxLogLines = 200;
    private const int MaxLogFiles = 10;
    private const int MaxRecentOccurrences = 20;
    private const int MaxFingerprints = 10;

    private static readonly TimeSpan Lifetime = TimeSpan.FromHours(24);
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    private static readonly HttpClient ProbeClient = new() { Timeout = ProbeTimeout };
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly string _dataDirectory;
    private readonly string _bundleDirectory;
    private readonly string _mode;
    private readonly string _host;
    private readonly string _bearerToken;
    private readonly Uri _inferenceBaseAddress;
    private readonly string[] _privatePaths;
    private readonly DiagnosticsOccurrenceReader? _occurrences;
    private int _port;

    public DiagnosticsBundleService(
        string dataDirectory,
        SecurityMode mode,
        string host,
        int port,
        Uri inferenceBaseAddress,
        string? bearerToken = null,
        DiagnosticsOccurrenceReader? occurrences = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentNullException.ThrowIfNull(inferenceBaseAddress);

        _dataDirectory = dataDirectory;
        _bundleDirectory = Path.Combine(dataDirectory, "diagnostics");
        _mode = mode == SecurityMode.Network ? "network" : "local";
        _host = host;
        _port = port;
        _inferenceBaseAddress = inferenceBaseAddress;
        _bearerToken = bearerToken ?? string.Empty;
        _privatePaths = PrivatePaths(dataDirectory);
        _occurrences = occurrences;
    }

    /// <summary>Reports the bound port after an ephemeral bind.</summary>
    public void SetBoundPort(int port)
    {
        if (port > 0)
        {
            _port = port;
        }
    }

    /// <summary>Writes one bundle, removes expired bundles and returns its metadata.</summary>
    public async Task<DiagnosticsBundleDto> CreateAsync(
        CancellationToken cancellationToken = default)
    {
        HostPermissions.RestrictDirectory(_bundleDirectory);
        ExpireOldBundles();

        var now = DateTimeOffset.UtcNow;
        var (state, detail) = await ProbeAsync(cancellationToken).ConfigureAwait(false);
        var content = new BundleContent(
            HostVersion.Current,
            _mode,
            _host,
            _port,
            RuntimeInformation.OSDescription,
            RuntimeInformation.ProcessArchitecture.ToString(),
            Environment.Version.ToString(),
            now,
            new BundleRuntime(_inferenceBaseAddress.ToString(), state, detail),
            ReadLogs(),
            ReadAuditLog(),
            await ReadOccurrenceSummaryAsync(now, cancellationToken).ConfigureAwait(false),
            FullInstanceBackupService.ReadStatusForDiagnostics(_dataDirectory));

        var stamp = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var suffix = RandomNumberGenerator.GetHexString(8, lowercase: true);
        var bundleId = $"diag-{stamp}-{suffix}";
        var path = Path.Combine(_bundleDirectory, bundleId + ".json");
        var temporary = path + ".tmp";
        File.WriteAllText(
            temporary,
            SecretRedaction.Redact(JsonSerializer.Serialize(content, Json)));
        File.Move(temporary, path, overwrite: true);
        HostPermissions.RestrictFile(path);

        return new DiagnosticsBundleDto(
            bundleId,
            now,
            new FileInfo(path).Length,
            $"/api/settings/diagnostics/{bundleId}");
    }

    /// <summary>
    /// The absolute path of one bundle, or null when the id is unsafe, the file
    /// is gone or the bundle has expired. An expired file is removed.
    /// </summary>
    public string? FindBundle(string bundleId)
    {
        if (!IsSafeId(bundleId))
        {
            return null;
        }

        var path = Path.GetFullPath(Path.Combine(_bundleDirectory, bundleId + ".json"));
        if (!File.Exists(path))
        {
            return null;
        }

        if (CreatedAt(bundleId, path) < DateTimeOffset.UtcNow - Lifetime)
        {
            TryDelete(path);
            return null;
        }

        return path;
    }

    private static bool IsSafeId(string bundleId) =>
        bundleId.Length is > 0 and <= 80
        && bundleId.All(character => char.IsAsciiLetterOrDigit(character) || character == '-');

    private static DateTimeOffset CreatedAt(string bundleId, string path)
    {
        // The id starts with "diag-" and then the UTC creation stamp.
        if (bundleId.Length >= 21
            && DateTimeOffset.TryParseExact(
                bundleId.Substring(5, 16),
                "yyyyMMdd'T'HHmmss'Z'",
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var created))
        {
            return created;
        }

        return new DateTimeOffset(File.GetLastWriteTimeUtc(path), TimeSpan.Zero);
    }

    private void ExpireOldBundles()
    {
        foreach (var path in Directory.EnumerateFiles(_bundleDirectory, "*.json"))
        {
            var bundleId = Path.GetFileNameWithoutExtension(path);
            if (CreatedAt(bundleId, path) < DateTimeOffset.UtcNow - Lifetime)
            {
                TryDelete(path);
            }
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private IReadOnlyList<BundleLog> ReadLogs()
    {
        var directory = Path.Combine(_dataDirectory, "logs");
        if (!Directory.Exists(directory))
        {
            return [];
        }

        // A long-lived host writes one file per day and the runtime may write
        // its own JSONL file here. Keep the newest files, so a bundle stays
        // small while runtime logs are still included.
        var logs = new List<BundleLog>();
        foreach (var path in Directory
                     .EnumerateFiles(directory)
                     .Where(IsBundleLogFile)
                     .OrderByDescending(value => LastWrite(value))
                     .ThenByDescending(value => value, StringComparer.Ordinal)
                     .Take(MaxLogFiles)
                     .OrderBy(value => value, StringComparer.Ordinal))
        {
            try
            {
                // Keep only the tail, so a large log is not buffered whole. The
                // writer holds the file open, so share read and write.
                var tail = new Queue<string>(MaxLogLines);
                using var stream = new FileStream(
                    path,
                    FileMode.Open,
                    FileAccess.Read,
                    FileShare.ReadWrite);
                using var reader = new StreamReader(stream);
                while (reader.ReadLine() is { } line)
                {
                    if (tail.Count == MaxLogLines)
                    {
                        tail.Dequeue();
                    }

                    tail.Enqueue(RedactText(TerminalText.Sanitize(line)));
                }

                logs.Add(new BundleLog(Path.GetFileName(path), tail.ToArray()));
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }

        return logs;
    }

    private static bool IsBundleLogFile(string path)
    {
        var name = Path.GetFileName(path);
        return name.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
            || name.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase)
            || name.Contains(".log.", StringComparison.OrdinalIgnoreCase)
            || name.Contains(".jsonl.", StringComparison.OrdinalIgnoreCase);
    }

    private static DateTime LastWrite(string path)
    {
        try
        {
            return File.GetLastWriteTimeUtc(path);
        }
        catch (IOException)
        {
            return DateTime.MinValue;
        }
        catch (UnauthorizedAccessException)
        {
            return DateTime.MinValue;
        }
    }

    private BundleAuditLog? ReadAuditLog()
    {
        var path = Path.Combine(_dataDirectory, "auth.log");
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var tail = ReadTail(path);
            return tail.Count == 0 ? null : new BundleAuditLog("auth.log", tail);
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private IReadOnlyList<string> ReadTail(string path)
    {
        var tail = new Queue<string>(MaxLogLines);
        using var stream = new FileStream(
            path,
            FileMode.Open,
            FileAccess.Read,
            FileShare.ReadWrite | FileShare.Delete);
        using var reader = new StreamReader(stream);
        while (reader.ReadLine() is { } line)
        {
            if (tail.Count == MaxLogLines)
            {
                tail.Dequeue();
            }

            tail.Enqueue(RedactText(TerminalText.Sanitize(line)));
        }

        return tail.ToArray();
    }

    private async Task<BundleDiagnosticsSummary?> ReadOccurrenceSummaryAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        if (_occurrences is null)
        {
            return null;
        }

        var since = now.AddHours(-24);
        var baseQuery = new DiagnosticOccurrenceQuery
        {
            Since = since,
            Until = now,
        };
        try
        {
            var errors = await _occurrences
                .QueryAsync(baseQuery with { Severity = "error", Limit = 1 }, cancellationToken)
                .ConfigureAwait(false);
            var warnings = await _occurrences
                .QueryAsync(baseQuery with { Severity = "warning", Limit = 1 }, cancellationToken)
                .ConfigureAwait(false);
            var recent = await _occurrences
                .QueryAsync(
                    baseQuery with { Limit = MaxRecentOccurrences },
                    cancellationToken)
                .ConfigureAwait(false);
            var fingerprints = await _occurrences
                .FingerprintsAsync(
                    baseQuery with { Limit = MaxFingerprints },
                    cancellationToken)
                .ConfigureAwait(false);
            return new BundleDiagnosticsSummary(
                since,
                now,
                errors.Total,
                warnings.Total,
                fingerprints.Items
                    .Select(item => item with { Message = RedactText(item.Message) })
                    .ToArray(),
                recent.Items
                    .Select(item => item with
                    {
                        Message = RedactText(item.Message),
                        ModelId = item.ModelId is null
                            ? null
                            : RedactText(item.ModelId),
                        ExceptionType = item.ExceptionType is null
                            ? null
                            : RedactText(item.ExceptionType),
                    })
                    .ToArray(),
                null,
                errors.RuntimeUnavailable
                || warnings.RuntimeUnavailable
                || recent.RuntimeUnavailable
                || fingerprints.RuntimeUnavailable);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            return new BundleDiagnosticsSummary(
                since,
                now,
                0,
                0,
                [],
                [],
                "the occurrence store is unavailable",
                false);
        }
    }

    private string RedactText(string text)
    {
        foreach (var path in _privatePaths)
        {
            text = text.Replace(path, "~", StringComparison.OrdinalIgnoreCase);
        }

        return SecretRedaction.Redact(text);
    }

    private async Task<(string State, string? Detail)> ProbeAsync(
        CancellationToken cancellationToken)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        timeout.CancelAfter(ProbeTimeout);
        var result = await RuntimeHealthProbe
            .ProbeAsync(
                _inferenceBaseAddress,
                _bearerToken,
                ProbeClient,
                timeout.Token)
            .ConfigureAwait(false);
        return (result.State, result.Detail);
    }

    private static string[] PrivatePaths(string dataDirectory)
    {
        var paths = new List<string>();
        foreach (var candidate in new[]
                 {
                     Path.GetFullPath(dataDirectory),
                     Environment.GetFolderPath(Environment.SpecialFolder.UserProfile),
                     Environment.GetEnvironmentVariable("HOME") ?? string.Empty,
                     Environment.GetEnvironmentVariable("USERPROFILE") ?? string.Empty,
                 })
        {
            if (!string.IsNullOrWhiteSpace(candidate) && candidate.Length > 1)
            {
                paths.Add(candidate);
            }
        }

        return paths
            .Distinct(StringComparer.OrdinalIgnoreCase)
            .OrderByDescending(path => path.Length)
            .ToArray();
    }

    private sealed record BundleContent(
        string AppVersion,
        string Mode,
        string Host,
        int Port,
        string Os,
        string Architecture,
        string DotnetVersion,
        DateTimeOffset GeneratedAt,
        BundleRuntime Runtime,
        IReadOnlyList<BundleLog> Logs,
        BundleAuditLog? AuditLog,
        BundleDiagnosticsSummary? Diagnostics,
        FullBackupStatusDto? Backup);

    private sealed record BundleRuntime(string BaseAddress, string State, string? Detail);

    private sealed record BundleLog(string Name, IReadOnlyList<string> Lines);

    private sealed record BundleAuditLog(string Name, IReadOnlyList<string> Lines);

    private sealed record BundleDiagnosticsSummary(
        DateTimeOffset Since,
        DateTimeOffset Until,
        int ErrorCount,
        int WarningCount,
        IReadOnlyList<DiagnosticFingerprintSummaryDto> Fingerprints,
        IReadOnlyList<DiagnosticOccurrenceDto> Recent,
        string? Error,
        bool RuntimeUnavailable);
}
