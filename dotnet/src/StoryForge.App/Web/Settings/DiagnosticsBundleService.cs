using System.Globalization;
using System.Net.Http.Headers;
using System.Runtime.InteropServices;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.RegularExpressions;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Writes one diagnostics bundle under <c>data/diagnostics</c>: host facts, the
/// runtime health answer and the tail of each log, with secrets and absolute
/// home paths removed. A bundle expires after a day.
/// </summary>
internal sealed partial class DiagnosticsBundleService
{
    private const int MaxLogLines = 200;
    private const int MaxLogFiles = 7;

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
    private int _port;

    public DiagnosticsBundleService(
        string dataDirectory,
        SecurityMode mode,
        string host,
        int port,
        Uri inferenceBaseAddress,
        string? bearerToken = null)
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
            ReadLogs());

        var stamp = now.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);
        var suffix = RandomNumberGenerator.GetHexString(8, lowercase: true);
        var bundleId = $"diag-{stamp}-{suffix}";
        var path = Path.Combine(_bundleDirectory, bundleId + ".json");
        var temporary = path + ".tmp";
        File.WriteAllText(temporary, RedactSecrets(JsonSerializer.Serialize(content, Json)));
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

        // A long-lived host writes one file per day. Keep the newest files, so
        // a bundle stays small.
        var logs = new List<BundleLog>();
        foreach (var path in Directory
                     .EnumerateFiles(directory)
                     .Where(path => path.EndsWith(".log", StringComparison.OrdinalIgnoreCase)
                         || path.EndsWith(".jsonl", StringComparison.OrdinalIgnoreCase))
                     .OrderByDescending(value => value, StringComparer.Ordinal)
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

    private string RedactText(string text)
    {
        foreach (var path in _privatePaths)
        {
            text = text.Replace(path, "~", StringComparison.OrdinalIgnoreCase);
        }

        return RedactSecrets(text);
    }

    private static string RedactSecrets(string text)
    {
        text = SetupTokenPattern().Replace(text, "setup token: ***");
        text = ProviderKeyPattern().Replace(text, "sk-***");
        text = HostTokenPattern().Replace(text, "sf_***");
        text = SecretFieldPattern().Replace(
            text,
            match => "\"" + match.Groups["name"].Value + "\": \"***\"");
        text = BearerPattern().Replace(text, "Bearer ***");
        text = PairingCodePattern().Replace(
            text,
            match => match.Groups["prefix"].Value + "***");
        return CookiePattern().Replace(
            text,
            match => match.Groups["name"].Value + "=***");
    }

    private async Task<(string State, string? Detail)> ProbeAsync(
        CancellationToken cancellationToken)
    {
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(_inferenceBaseAddress, "/health"));
            if (!string.IsNullOrWhiteSpace(_bearerToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Bearer",
                    _bearerToken);
            }

            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(ProbeTimeout);
            using var response = await ProbeClient
                .SendAsync(request, timeout.Token)
                .ConfigureAwait(false);
            var code = (int)response.StatusCode;
            return code < 400
                ? ($"ok ({code})", null)
                : ($"reachable ({code})", "the health route refused the request; check the token");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return ("unreachable", "timeout");
        }
        catch (Exception exception) when (
            exception is HttpRequestException
            or InvalidOperationException
            or OperationCanceledException)
        {
            return ("unreachable", TerminalText.Sanitize(exception.Message, singleLine: true));
        }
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

    [GeneratedRegex(@"(?i)setup[\s_-]*token\s*[:=]\s*\S+", RegexOptions.CultureInvariant)]
    private static partial Regex SetupTokenPattern();

    [GeneratedRegex(@"sk-[A-Za-z0-9_\-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex ProviderKeyPattern();

    [GeneratedRegex(@"sf_[A-Za-z0-9_\-]{8,}", RegexOptions.CultureInvariant)]
    private static partial Regex HostTokenPattern();

    [GeneratedRegex(
        @"""(?<name>api_key|apiKey|token|access_token|password|secret|setup_token|cookie)""\s*:\s*""[^""]*""",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex SecretFieldPattern();

    [GeneratedRegex(
        @"Bearer\s+[A-Za-z0-9._~+/=\-]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex BearerPattern();

    [GeneratedRegex(
        @"(?<name>sf_session|sf_csrf)=[^;\s""]+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex CookiePattern();

    // A pairing code travels in the query string, and request logging records
    // the full URL.
    [GeneratedRegex(
        @"(?<prefix>[?&]code=)[^&\s""']+",
        RegexOptions.IgnoreCase | RegexOptions.CultureInvariant)]
    private static partial Regex PairingCodePattern();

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
        IReadOnlyList<BundleLog> Logs);

    private sealed record BundleRuntime(string BaseAddress, string State, string? Detail);

    private sealed record BundleLog(string Name, IReadOnlyList<string> Lines);
}
