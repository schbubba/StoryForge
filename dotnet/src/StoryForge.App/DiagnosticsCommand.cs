using System.Diagnostics;
using System.Reflection;
using System.Text.Json;
using StoryForge.App.Web.Diagnostics;
using StoryForge.App.Web.Settings;
using StoryForge.App.Workflows;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Workflows;

namespace StoryForge.App;

/// <summary>Options for <c>StoryForge.App diagnostics</c>.</summary>
public sealed record DiagnosticsOptions
{
    /// <summary>Directory that holds the run database.</summary>
    public string DataDirectory { get; init; } = "data";

    /// <summary>Directory that holds the workflow packages.</summary>
    public string WorkflowsDirectory { get; init; } = "workflows";

    /// <summary>Write one JSON object instead of text lines.</summary>
    public bool Json { get; init; }

    /// <summary>Print the diagnostics usage.</summary>
    public bool Help { get; init; }

    /// <summary>Query stored occurrences instead of the support summary.</summary>
    public bool Errors { get; init; }

    public string? Since { get; init; }

    public string? Until { get; init; }

    public string? Severity { get; init; }

    public string? Category { get; init; }

    public string? Boundary { get; init; }

    public string? Code { get; init; }

    public string? Operation { get; init; }

    public string? Workflow { get; init; }

    public string? RunId { get; init; }

    public string? StepId { get; init; }

    public int? Attempt { get; init; }

    public string? ProjectId { get; init; }

    public string? ProviderId { get; init; }

    public string? IntegrationId { get; init; }

    public string? Fingerprint { get; init; }

    public string? TraceId { get; init; }

    public int? Limit { get; init; }

    public int? Offset { get; init; }

    /// <summary>
    /// Parses <c>diagnostics [--data &lt;dir&gt;] [--workflows &lt;dir&gt;] [--json]</c>
    /// and the <c>--errors</c> filter set.
    /// </summary>
    public static DiagnosticsOptions Parse(IReadOnlyList<string> args)
    {
        ArgumentNullException.ThrowIfNull(args);

        var options = new DiagnosticsOptions();
        for (var index = 0; index < args.Count; index++)
        {
            var argument = args[index];
            switch (argument)
            {
                case "--data":
                    options = options with { DataDirectory = RequireValue(argument, args, ref index) };
                    break;
                case "--workflows":
                    options = options with
                    {
                        WorkflowsDirectory = RequireValue(argument, args, ref index),
                    };
                    break;
                case "--json":
                    options = options with { Json = true };
                    break;
                case "--errors":
                    options = options with { Errors = true };
                    break;
                case "--since":
                    options = options with { Since = RequireValue(argument, args, ref index) };
                    break;
                case "--until":
                    options = options with { Until = RequireValue(argument, args, ref index) };
                    break;
                case "--severity":
                    options = options with
                    {
                        Severity = RequireChoice(
                            argument,
                            args,
                            ref index,
                            ["error", "warning"]),
                    };
                    break;
                case "--category":
                    options = options with { Category = RequireValue(argument, args, ref index) };
                    break;
                case "--boundary":
                    options = options with { Boundary = RequireValue(argument, args, ref index) };
                    break;
                case "--code":
                    options = options with { Code = RequireValue(argument, args, ref index) };
                    break;
                case "--operation":
                    options = options with { Operation = RequireValue(argument, args, ref index) };
                    break;
                case "--workflow":
                    options = options with { Workflow = RequireValue(argument, args, ref index) };
                    break;
                case "--run":
                    options = options with { RunId = RequireValue(argument, args, ref index) };
                    break;
                case "--step":
                    options = options with { StepId = RequireValue(argument, args, ref index) };
                    break;
                case "--attempt":
                    options = options with
                    {
                        Attempt = RequireInteger(argument, args, ref index),
                    };
                    break;
                case "--project":
                    options = options with { ProjectId = RequireValue(argument, args, ref index) };
                    break;
                case "--provider":
                    options = options with { ProviderId = RequireValue(argument, args, ref index) };
                    break;
                case "--integration":
                    options = options with
                    {
                        IntegrationId = RequireValue(argument, args, ref index),
                    };
                    break;
                case "--fingerprint":
                    options = options with { Fingerprint = RequireValue(argument, args, ref index) };
                    break;
                case "--trace":
                    options = options with { TraceId = RequireValue(argument, args, ref index) };
                    break;
                case "--limit":
                    options = options with { Limit = RequireInteger(argument, args, ref index) };
                    break;
                case "--offset":
                    options = options with { Offset = RequireInteger(argument, args, ref index) };
                    break;
                case "--help" or "-h":
                    options = options with { Help = true };
                    break;
                default:
                    throw new ArgumentException($"Unknown diagnostics option '{argument}'.");
            }
        }

        return options;
    }

    private static string RequireValue(
        string argument,
        IReadOnlyList<string> args,
        ref int index)
    {
        if (index + 1 >= args.Count || string.IsNullOrWhiteSpace(args[index + 1]))
        {
            throw new ArgumentException($"{argument} requires a value.");
        }

        return args[++index];
    }

    private static string RequireChoice(
        string argument,
        IReadOnlyList<string> args,
        ref int index,
        string[] choices)
    {
        var value = RequireValue(argument, args, ref index).ToLowerInvariant();
        if (!choices.Contains(value, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                $"{argument} must be one of: {string.Join(", ", choices)}.");
        }

        return value;
    }

    private static int RequireInteger(
        string argument,
        IReadOnlyList<string> args,
        ref int index)
    {
        var value = RequireValue(argument, args, ref index);
        if (!int.TryParse(
                value,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsed)
            || parsed < 0)
        {
            throw new ArgumentException($"{argument} must be a non-negative integer.");
        }

        return parsed;
    }
}

/// <summary>
/// Collects the facts needed to debug a failed run: versions, paths, package
/// state, the run database and the inference service. It never throws for an
/// absent file or an unreachable service.
/// </summary>
public static class DiagnosticsCommand
{
    private static readonly HttpClient SharedClient = new(new HttpClientHandler
    {
        AllowAutoRedirect = false,
    })
    {
        Timeout = TimeSpan.FromSeconds(2),
    };

    /// <summary>Writes the report and returns a process exit code.</summary>
    public static async Task<int> ExecuteAsync(
        DiagnosticsOptions options,
        Uri inferenceBaseAddress,
        string? bearerToken,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(inferenceBaseAddress);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        if (options.Help)
        {
            await output
                .WriteLineAsync(
                    "diagnostics [--data <dir>] [--workflows <dir>] [--json]\n"
                    + "  Reports versions, paths, package state, recent runs and the\n"
                    + "  inference health check. It exits 0 when the service is down.\n"
                    + "diagnostics --errors [--since <time|duration>] [--until <time>]\n"
                    + "  [--severity error|warning] [--category <cat>] [--boundary <b>]\n"
                    + "  [--workflow <id[@version]>] [--run <id>] [--step <id>]\n"
                    + "  [--provider <id>] [--integration <id>] [--fingerprint <id>]\n"
                    + "  [--code <code>] [--operation <op>] [--trace <id>]\n"
                    + "  [--limit <n>] [--offset <n>] [--json]\n"
                    + "  Reads stored occurrences from runs.db and the runtime.")
                .ConfigureAwait(false);
            return 0;
        }

        if (options.Errors)
        {
            return await WriteErrorsAsync(
                    options,
                    inferenceBaseAddress,
                    bearerToken,
                    output,
                    error,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var report = await CollectAsync(
                options,
                inferenceBaseAddress,
                bearerToken,
                cancellationToken)
            .ConfigureAwait(false);

        if (options.Json)
        {
            await output
                .WriteLineAsync(JsonSerializer.Serialize(report, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                }))
                .ConfigureAwait(false);
            return 0;
        }

        await WriteTextAsync(report, output).ConfigureAwait(false);
        return 0;
    }

    private static async Task<DiagnosticsReport> CollectAsync(
        DiagnosticsOptions options,
        Uri inferenceBaseAddress,
        string? bearerToken,
        CancellationToken cancellationToken)
    {
        var packageCount = 0;
        var diagnosticCount = 0;
        var workflowError = default(string);
        try
        {
            var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
            var discovery = loader.Discover(options.WorkflowsDirectory);
            packageCount = discovery.Packages.Count;
            diagnosticCount = discovery.Diagnostics.Count;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException or ArgumentException)
        {
            workflowError = TerminalText.Sanitize(exception.Message, singleLine: true);
        }

        var (python, pythonVersion) = await FindPythonAsync(cancellationToken)
            .ConfigureAwait(false);
        var (runs, databaseError) = ReadRuns(options.DataDirectory);
        var (inference, inferenceDetail) = await ProbeInferenceAsync(
                inferenceBaseAddress,
                bearerToken,
                cancellationToken)
            .ConfigureAwait(false);
        var health = ReadHealth(options.DataDirectory);

        return new DiagnosticsReport(
            AppVersion(),
            Environment.Version.ToString(),
            System.Runtime.InteropServices.RuntimeInformation.OSDescription,
            System.Runtime.InteropServices.RuntimeInformation.ProcessArchitecture.ToString(),
            python,
            pythonVersion,
            Path.GetFullPath(options.WorkflowsDirectory),
            packageCount,
            diagnosticCount,
            workflowError,
            Path.GetFullPath(options.DataDirectory),
            DatabaseState(options.DataDirectory),
            databaseError,
            runs,
            inferenceBaseAddress.ToString(),
            inference,
            inferenceDetail,
            health);
    }

    private static DiagnosticsHealthSnapshot? ReadHealth(string dataDirectory)
    {
        var database = Path.Combine(dataDirectory, "runs.db");
        if (!File.Exists(database))
        {
            return new DiagnosticsHealth(dataDirectory).Snapshot(null);
        }

        try
        {
            var store = new WorkflowRunStore(database);
            return new DiagnosticsHealth(dataDirectory).Snapshot(store);
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            return new DiagnosticsHealth(dataDirectory).Snapshot(null);
        }
    }

    private static async Task<int> WriteErrorsAsync(
        DiagnosticsOptions options,
        Uri inferenceBaseAddress,
        string? bearerToken,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var now = DateTimeOffset.UtcNow;
        WorkflowRunStore? store = null;
        var database = Path.Combine(options.DataDirectory, "runs.db");
        if (File.Exists(database))
        {
            try
            {
                store = new WorkflowRunStore(database);
            }
            catch (Exception exception) when (
                exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or Microsoft.Data.Sqlite.SqliteException)
            {
                await error
                    .WriteLineAsync("runs.db is unreadable; showing runtime occurrences only.")
                    .ConfigureAwait(false);
            }
        }

        StoryForge.Core.Diagnostics.DiagnosticOccurrenceQuery query;
        try
        {
            query = BuildOccurrenceQuery(options, now);
        }
        catch (ArgumentException exception)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 2;
        }

        using var reader = new DiagnosticsOccurrenceReader(
            store,
            inferenceBaseAddress,
            bearerToken,
            SharedClient);
        var page = await reader
            .QueryAsync(query, cancellationToken)
            .ConfigureAwait(false);
        if (options.Json)
        {
            await output
                .WriteLineAsync(JsonSerializer.Serialize(page, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                }))
                .ConfigureAwait(false);
            return 0;
        }

        if (page.RuntimeUnavailable)
        {
            await output.WriteLineAsync("runtime: unavailable").ConfigureAwait(false);
        }

        if (page.Items.Count == 0)
        {
            await output.WriteLineAsync("errors: none").ConfigureAwait(false);
            return 0;
        }

        await output.WriteLineAsync("errors:").ConfigureAwait(false);
        foreach (var item in page.Items)
        {
            var line = $"  {item.Timestamp:O} {item.Severity} {item.Code} "
                + $"{item.Category} {item.SourceBoundary} {item.Message}";
            if (!string.IsNullOrWhiteSpace(item.RunId))
            {
                line += $" run={item.RunId}";
            }

            if (!string.IsNullOrWhiteSpace(item.StepId))
            {
                line += $" step={item.StepId}";
            }

            if (!string.IsNullOrWhiteSpace(item.TraceId))
            {
                line += $" trace={item.TraceId}";
            }

            await output.WriteLineAsync(line).ConfigureAwait(false);
        }

        return 0;
    }

    private static DiagnosticOccurrenceQuery BuildOccurrenceQuery(
        DiagnosticsOptions options,
        DateTimeOffset now)
    {
        DateTimeOffset? since = options.Since is null
            ? null
            : DiagnosticsOccurrenceReader.ParseTime(options.Since, now, "--since");
        DateTimeOffset? until = options.Until is null
            ? null
            : DiagnosticsOccurrenceReader.ParseTime(options.Until, now, "--until");
        string? workflowId = options.Workflow;
        string? workflowVersion = null;
        if (!string.IsNullOrWhiteSpace(workflowId))
        {
            var at = workflowId.LastIndexOf('@');
            if (at > 0)
            {
                workflowVersion = workflowId[(at + 1)..];
                workflowId = workflowId[..at];
            }
        }

        return DiagnosticsOccurrenceReader.Normalize(
            new DiagnosticOccurrenceQuery
            {
                Since = since,
                Until = until,
                Severity = options.Severity,
                Category = options.Category,
                Boundary = options.Boundary,
                Code = options.Code,
                Operation = options.Operation,
                WorkflowId = workflowId,
                WorkflowVersion = workflowVersion,
                RunId = options.RunId,
                StepId = options.StepId,
                Attempt = options.Attempt,
                ProjectId = options.ProjectId,
                ProviderId = options.ProviderId,
                IntegrationId = options.IntegrationId,
                Fingerprint = options.Fingerprint,
                TraceId = options.TraceId,
                Limit = options.Limit ?? 50,
                Offset = options.Offset ?? 0,
            },
            now);
    }

    private static string AppVersion()
    {
        var assembly = typeof(DiagnosticsCommand).Assembly;
        var informational = assembly
            .GetCustomAttribute<AssemblyInformationalVersionAttribute>()?
            .InformationalVersion;
        if (!string.IsNullOrWhiteSpace(informational))
        {
            return informational;
        }

        return assembly.GetName().Version?.ToString() ?? "unknown";
    }

    private static async Task<(string Executable, string Version)> FindPythonAsync(
        CancellationToken cancellationToken)
    {
        var configured = Environment.GetEnvironmentVariable("STORYFORGE__PYTHON");
        var candidates = string.IsNullOrWhiteSpace(configured)
            ? new[] { "python", "python3" }
            : new[] { configured };

        foreach (var candidate in candidates)
        {
            var result = await TryVersionAsync(candidate, cancellationToken)
                .ConfigureAwait(false);
            if (result is not null)
            {
                return (candidate, result);
            }
        }

        return ("not found", "not found");
    }

    private static async Task<string?> TryVersionAsync(
        string executable,
        CancellationToken cancellationToken)
    {
        try
        {
            using var process = Process.Start(new ProcessStartInfo
            {
                FileName = executable,
                Arguments = "--version",
                UseShellExecute = false,
                RedirectStandardOutput = true,
                RedirectStandardError = true,
                CreateNoWindow = true,
            });
            if (process is null)
            {
                return null;
            }

            var stdout = process.StandardOutput.ReadToEndAsync(cancellationToken);
            var stderr = process.StandardError.ReadToEndAsync(cancellationToken);
            await process
                .WaitForExitAsync(cancellationToken)
                .WaitAsync(TimeSpan.FromSeconds(3), cancellationToken)
                .ConfigureAwait(false);
            var text = (await stdout.ConfigureAwait(false)).Trim();
            if (string.IsNullOrWhiteSpace(text))
            {
                text = (await stderr.ConfigureAwait(false)).Trim();
            }

            return string.IsNullOrWhiteSpace(text) ? "unknown" : text;
        }
        catch (Exception exception) when (
            exception is System.ComponentModel.Win32Exception
            or InvalidOperationException
            or TimeoutException
            or OperationCanceledException)
        {
            return null;
        }
    }

    private static (IReadOnlyList<DiagnosticRun> Runs, string? Error) ReadRuns(
        string dataDirectory)
    {
        var database = Path.Combine(dataDirectory, "runs.db");
        if (!File.Exists(database))
        {
            return ([], null);
        }

        try
        {
            var store = new WorkflowRunStore(database);
            var runs = store.ListRuns(5)
                .Select(run => new DiagnosticRun(
                    run.RunId,
                    run.Status,
                    run.WorkflowId,
                    run.WorkflowVersion,
                    run.Error is null ? null : TerminalText.Sanitize(run.Error, true),
                    run.UpdatedAt))
                .ToArray();
            return (runs, null);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or InvalidOperationException
                or Microsoft.Data.Sqlite.SqliteException)
        {
            return ([], TerminalText.Sanitize(exception.Message, true));
        }
    }

    private static string DatabaseState(string dataDirectory)
    {
        var database = Path.Combine(dataDirectory, "runs.db");
        if (!File.Exists(database))
        {
            return "missing";
        }

        try
        {
            return $"{new FileInfo(database).Length} bytes";
        }
        catch (IOException)
        {
            return "unreadable";
        }
    }

    private static async Task<(string State, string? Detail)> ProbeInferenceAsync(
        Uri baseAddress,
        string? bearerToken,
        CancellationToken cancellationToken)
    {
        var probe = await RuntimeHealthProbe
            .ProbeAsync(baseAddress, bearerToken, SharedClient, cancellationToken)
            .ConfigureAwait(false);
        return (probe.State, probe.Detail);
    }

    private static async Task WriteTextAsync(DiagnosticsReport report, TextWriter output)
    {
        await output.WriteLineAsync($"app: {report.AppVersion}").ConfigureAwait(false);
        await output.WriteLineAsync($"dotnet: {report.DotnetVersion}").ConfigureAwait(false);
        await output.WriteLineAsync($"os: {report.Os}").ConfigureAwait(false);
        await output.WriteLineAsync($"architecture: {report.Architecture}").ConfigureAwait(false);
        await output
            .WriteLineAsync($"python: {report.Python} ({report.PythonVersion})")
            .ConfigureAwait(false);
        var workflowNote = report.WorkflowError is null
            ? $"{report.Packages} packages, {report.WorkflowDiagnostics} diagnostics"
            : $"error: {report.WorkflowError}";
        await output
            .WriteLineAsync($"workflows: {report.WorkflowsDirectory} ({workflowNote})")
            .ConfigureAwait(false);
        await output
            .WriteLineAsync($"data: {report.DataDirectory}")
            .ConfigureAwait(false);
        await output
            .WriteLineAsync($"runs.db: {report.Database}")
            .ConfigureAwait(false);
        await output
            .WriteLineAsync(
                report.InferenceDetail is null
                    ? $"inference: {report.InferenceBaseAddress} {report.Inference}"
                    : $"inference: {report.InferenceBaseAddress} {report.Inference} ({report.InferenceDetail})")
            .ConfigureAwait(false);
        if (report.DiagnosticsHealth is { } health)
        {
            await output
                .WriteLineAsync(
                    $"diagnostics: {health.Status} recent_errors={health.RecentErrorCount} "
                    + $"store_write_failures={health.StoreWriteFailureCount} "
                    + $"log_bytes={health.LogDirectoryBytes} cleanup={health.CleanupStatus}")
                .ConfigureAwait(false);
        }

        if (report.DatabaseError is not null)
        {
            await output
                .WriteLineAsync($"runs: unreadable ({report.DatabaseError})")
                .ConfigureAwait(false);
            return;
        }

        if (report.Runs.Count == 0)
        {
            await output.WriteLineAsync("runs: none").ConfigureAwait(false);
            return;
        }

        await output.WriteLineAsync("runs:").ConfigureAwait(false);
        foreach (var run in report.Runs)
        {
            var line = $"  {run.RunId} {run.Status} {run.Workflow}@{run.Version}";
            if (!string.IsNullOrWhiteSpace(run.Error))
            {
                line += $" error={run.Error}";
            }

            await output.WriteLineAsync(line).ConfigureAwait(false);
        }
    }

    /// <summary>One report; the JSON names are camelCase through the serializer.</summary>
    private sealed record DiagnosticsReport(
        string AppVersion,
        string DotnetVersion,
        string Os,
        string Architecture,
        string Python,
        string PythonVersion,
        string WorkflowsDirectory,
        int Packages,
        int WorkflowDiagnostics,
        string? WorkflowError,
        string DataDirectory,
        string Database,
        string? DatabaseError,
        IReadOnlyList<DiagnosticRun> Runs,
        string InferenceBaseAddress,
        string Inference,
        string? InferenceDetail,
        DiagnosticsHealthSnapshot? DiagnosticsHealth = null);

    private sealed record DiagnosticRun(
        string RunId,
        string Status,
        string Workflow,
        string Version,
        string? Error,
        DateTimeOffset UpdatedAt);
}
