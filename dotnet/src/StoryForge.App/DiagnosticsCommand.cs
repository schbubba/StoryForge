using System.Diagnostics;
using System.Net.Http.Headers;
using System.Reflection;
using System.Text.Json;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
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

    /// <summary>
    /// Parses <c>diagnostics [--data &lt;dir&gt;] [--workflows &lt;dir&gt;] [--json]</c>.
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
}

/// <summary>
/// Collects the facts needed to debug a failed run: versions, paths, package
/// state, the run database and the inference service. It never throws for an
/// absent file or an unreachable service.
/// </summary>
public static class DiagnosticsCommand
{
    private static readonly HttpClient SharedClient = new()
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
                    + "  inference health check. It exits 0 when the service is down.")
                .ConfigureAwait(false);
            return 0;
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
            inferenceDetail);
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
        try
        {
            using var request = new HttpRequestMessage(
                HttpMethod.Get,
                new Uri(baseAddress, "/health"));
            if (!string.IsNullOrWhiteSpace(bearerToken))
            {
                request.Headers.Authorization = new AuthenticationHeaderValue(
                    "Bearer",
                    bearerToken);
            }

            using var response = await SharedClient
                .SendAsync(request, cancellationToken)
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
            return ("unreachable", TerminalText.Sanitize(exception.Message, true));
        }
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
        string? InferenceDetail);

    private sealed record DiagnosticRun(
        string RunId,
        string Status,
        string Workflow,
        string Version,
        string? Error,
        DateTimeOffset UpdatedAt);
}
