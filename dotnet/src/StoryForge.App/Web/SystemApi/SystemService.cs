using System.Diagnostics;
using System.Net.Http.Headers;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web.Settings;

namespace StoryForge.App.Web.SystemApi;

/// <summary>
/// Host facts for the health, readiness and info routes. Every answer is safe
/// to show: no secret, no absolute path and no provider key.
/// </summary>
internal sealed class SystemService : IDisposable
{
    private static readonly TimeSpan ProbeTimeout = TimeSpan.FromSeconds(2);

    private static readonly string[] Capabilities =
    [
        "runs",
        "batches",
        "projects",
        "uploads",
        "exports",
        "artifacts",
        "qa",
        "settings",
        "diagnostics",
        "backups",
        "tls",
        "models",
    ];

    private readonly string _dataDirectory;
    private readonly string _workflowsDirectory;
    private readonly Uri _inferenceBaseAddress;
    private readonly string _bearerToken;
    private readonly string _mode;
    private readonly Stopwatch _uptime = Stopwatch.StartNew();
    private readonly HttpClient _probe = new() { Timeout = ProbeTimeout };

    public SystemService(
        string dataDirectory,
        string workflowsDirectory,
        Uri inferenceBaseAddress,
        string? bearerToken,
        SecurityMode mode)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowsDirectory);
        ArgumentNullException.ThrowIfNull(inferenceBaseAddress);

        _dataDirectory = Path.GetFullPath(dataDirectory);
        _workflowsDirectory = Path.GetFullPath(workflowsDirectory);
        _inferenceBaseAddress = inferenceBaseAddress;
        _bearerToken = bearerToken ?? string.Empty;
        _mode = mode == SecurityMode.Network ? "network" : "local";
    }

    /// <summary>The host is alive. It does not touch the database or the runtime.</summary>
    public HealthDto Health() => new(
        "ok",
        HostVersion.Current,
        _uptime.Elapsed.Ticks / TimeSpan.TicksPerSecond);

    /// <summary>Product facts for the UI.</summary>
    public InfoDto Info() => new(
        "StoryForge",
        HostVersion.Current,
        _mode,
        Capabilities);

    /// <summary>Checks the host, the database, the catalogs and the runtime.</summary>
    public async Task<ReadinessDto> ReadyAsync(CancellationToken cancellationToken = default)
    {
        var checks = new List<HealthCheckDto>
        {
            new("host", "ok", null),
            Database(),
            Catalogs(),
            await RuntimeAsync(cancellationToken).ConfigureAwait(false),
        };
        var status = checks.All(check => check.Status == "ok") ? "ready" : "degraded";
        return new ReadinessDto(status, checks);
    }

    public void Dispose() => _probe.Dispose();

    private HealthCheckDto Database()
    {
        var path = Path.Combine(_dataDirectory, "runs.db");
        if (!File.Exists(path))
        {
            return new HealthCheckDto("database", "degraded", "the run database is missing");
        }

        try
        {
            using var connection = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = path,
                    Mode = SqliteOpenMode.ReadOnly,
                    Pooling = false,
                }.ToString());
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA schema_version;";
            command.ExecuteScalar();
            return new HealthCheckDto("database", "ok", null);
        }
        catch (SqliteException)
        {
            // The message can carry a path, so it stays out of the answer.
            return new HealthCheckDto("database", "degraded", "the run database cannot be read");
        }
    }

    private HealthCheckDto Catalogs() =>
        Directory.Exists(_workflowsDirectory)
            ? new HealthCheckDto("catalogs", "ok", null)
            : new HealthCheckDto("catalogs", "degraded", "the workflow directory is missing");

    private async Task<HealthCheckDto> RuntimeAsync(CancellationToken cancellationToken)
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
            using var response = await _probe
                .SendAsync(request, timeout.Token)
                .ConfigureAwait(false);
            var code = (int)response.StatusCode;
            return code < 400
                ? new HealthCheckDto("runtime", "ok", null)
                : new HealthCheckDto(
                    "runtime",
                    "degraded",
                    $"the runtime health route answered {code}");
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            return new HealthCheckDto("runtime", "degraded", "the runtime did not answer in time");
        }
        catch (Exception exception) when (
            exception is HttpRequestException or InvalidOperationException)
        {
            return new HealthCheckDto("runtime", "degraded", "the runtime is unreachable");
        }
    }
}
