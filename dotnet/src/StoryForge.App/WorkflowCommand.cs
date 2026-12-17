using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.Json.Serialization;
using StoryForge.App.Web.Connections;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;
using StoryForge.Core.Workflows;

namespace StoryForge.App;

/// <summary>Lists, validates, runs, batches, approves and cancels workflow packages.</summary>
public sealed class WorkflowCommand
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly WorkflowRunService? _runs;
    private readonly WorkflowPackageLoader _loader;
    private readonly IProjectStore? _projects;
    private readonly ConnectionService? _connections;

    public WorkflowCommand(
        WorkflowRunService? runs = null,
        WorkflowPackageLoader? loader = null,
        IProjectStore? projects = null,
        ConnectionService? connections = null)
    {
        _runs = runs;
        _loader = loader ?? new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        _projects = projects;
        _connections = connections;
    }

    public async Task<int> ExecuteAsync(
        WorkflowCommandArguments arguments,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(arguments);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        cancellationToken.ThrowIfCancellationRequested();
        if (arguments.Action == WorkflowAction.Types)
        {
            await output.WriteLineAsync("Step types:").ConfigureAwait(false);
            foreach (var type in WorkflowStepTypeCatalog.Platform.Definitions)
            {
                await output.WriteLineAsync($"  {type.Id}@{type.Version}  {type.Purpose}")
                    .ConfigureAwait(false);
            }

            await output.WriteLineAsync().ConfigureAwait(false);
            await output.WriteLineAsync("Capabilities:").ConfigureAwait(false);
            foreach (var capability in WorkflowCapabilityCatalog.Platform.Definitions)
            {
                await output.WriteLineAsync(
                        $"  {capability.Id}@{capability.Version}  {capability.Description}")
                    .ConfigureAwait(false);
            }

            return 0;
        }

        if (arguments.Action == WorkflowAction.Run)
        {
            return await RunAsync(arguments, output, error, cancellationToken)
                .ConfigureAwait(false);
        }

        if (arguments.Action == WorkflowAction.Batch)
        {
            return await BatchAsync(arguments, output, error, cancellationToken)
                .ConfigureAwait(false);
        }

        if (arguments.Action == WorkflowAction.Artifacts)
        {
            return await ArtifactsAsync(arguments, output, error).ConfigureAwait(false);
        }

        if (arguments.Action is WorkflowAction.Runs or WorkflowAction.Approve or WorkflowAction.Cancel)
        {
            return await ManageAsync(arguments, output, error, cancellationToken)
                .ConfigureAwait(false);
        }

        var discovery = _loader.Discover(arguments.Directory);

        foreach (var package in discovery.Packages)
        {
            await output.WriteLineAsync(
                    $"{package.Id} {package.Version} {package.RootDirectory}")
                .ConfigureAwait(false);
        }

        foreach (var diagnostic in discovery.Diagnostics)
        {
            var location = diagnostic.File is null ? string.Empty : $" [{diagnostic.File}]";
            await error.WriteLineAsync(
                    $"{diagnostic.Code}: {diagnostic.Message}{location}")
                .ConfigureAwait(false);
        }

        if (arguments.Action == WorkflowAction.List)
        {
            if (discovery.Packages.Count == 0 && discovery.Diagnostics.Count == 0)
            {
                await output.WriteLineAsync(
                        $"No workflow packages found in '{arguments.Directory}'.")
                    .ConfigureAwait(false);
            }

            return 0;
        }

        if (discovery.Packages.Count == 0 && discovery.Diagnostics.Count == 0)
        {
            await error.WriteLineAsync(
                    $"No workflow packages found in '{arguments.Directory}'.")
                .ConfigureAwait(false);
            return 3;
        }

        return discovery.Diagnostics.Count == 0 ? 0 : 3;
    }

    private async Task<int> RunAsync(
        WorkflowCommandArguments arguments,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (_runs is null)
        {
            await error.WriteLineAsync("Workflow run needs a run service.").ConfigureAwait(false);
            return 3;
        }

        var package = await FindPackageAsync(
                arguments.Directory,
                arguments.PackageId,
                arguments.PackageVersion,
                error)
            .ConfigureAwait(false);
        if (package is null)
        {
            return 3;
        }

        var projectError = CheckProject(arguments.ProjectId, error);
        if (projectError is not null)
        {
            return projectError.Value;
        }

        var (inputs, inputError) = await ReadInputsAsync(arguments.InputsPath!, cancellationToken)
            .ConfigureAwait(false);
        if (inputs is null)
        {
            await error.WriteLineAsync(inputError!).ConfigureAwait(false);
            return 3;
        }

        IReadOnlyDictionary<string, string>? connections = null;
        if (_connections is not null)
        {
            try
            {
                connections = await _connections.ResolveWorkflowConnectionsAsync(
                        arguments.ProjectId!,
                        package,
                        null,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ConnectionException exception)
            {
                await error.WriteLineAsync(
                        $"Run start failed: {exception.Code}: {exception.Message}")
                    .ConfigureAwait(false);
                return 3;
            }
        }

        var runId = _runs.Start(
            package,
            inputs,
            arguments.Provider,
            arguments.Model,
            arguments.ProjectId,
            connections);
        _runs.Store.SetOutPath(runId, OutPathOf(arguments.OutPath));
        await output.WriteLineAsync($"run={runId}").ConfigureAwait(false);

        try
        {
            await _runs.ExecuteAsync(runId, cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            await error.WriteLineAsync("The run was cancelled.").ConfigureAwait(false);
            return 130;
        }

        return await ReportAsync(runId, arguments, output, error, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<int> ArtifactsAsync(
        WorkflowCommandArguments arguments,
        TextWriter output,
        TextWriter error)
    {
        if (_runs is null)
        {
            await error.WriteLineAsync("Workflow artifacts needs a run service.").ConfigureAwait(false);
            return 3;
        }

        var run = _runs.Store.GetRun(arguments.RunId!);
        if (run is null)
        {
            await error.WriteLineAsync($"Run '{arguments.RunId}' was not found.")
                .ConfigureAwait(false);
            return 3;
        }

        var artifacts = _runs.Store.ListArtifacts(run.RunId);
        if (artifacts.Count == 0)
        {
            await output.WriteLineAsync($"run={run.RunId} artifacts=none").ConfigureAwait(false);
            return 0;
        }

        foreach (var artifact in artifacts)
        {
            await output.WriteLineAsync(
                    $"{artifact.StepId} attempt={artifact.Attempt} "
                    + $"artifact={artifact.ArtifactId} media={artifact.MediaType} "
                    + $"bytes={artifact.ByteLength} path={artifact.RelativePath} "
                    + $"source={artifact.Source}")
                .ConfigureAwait(false);
        }

        return 0;
    }

    private async Task<int> BatchAsync(
        WorkflowCommandArguments arguments,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (_runs is null)
        {
            await error.WriteLineAsync("Workflow batch needs a run service.").ConfigureAwait(false);
            return 3;
        }

        var projectError = CheckProject(arguments.ProjectId, error);
        if (projectError is not null)
        {
            return projectError.Value;
        }

        var (inputObject, inputError) = await ReadInputsAsync(
                arguments.InputsPath!,
                cancellationToken)
            .ConfigureAwait(false);
        if (inputObject is null)
        {
            await error.WriteLineAsync(inputError!).ConfigureAwait(false);
            return 3;
        }

        if (!inputObject.TryGetValue("runs", out var runsNode)
            || runsNode is not JsonArray runs
            || runs.Count == 0)
        {
            await error.WriteLineAsync(
                    "Batch inputs need a non-empty 'runs' array of { id, version, inputs } objects.")
                .ConfigureAwait(false);
            return 3;
        }

        var batchRuns = new List<(WorkflowPackage Package, Dictionary<string, JsonNode?> Inputs)>();
        for (var index = 0; index < runs.Count; index++)
        {
            if (runs[index] is not JsonObject runObject
                || runObject["id"] is not JsonValue idValue
                || !idValue.TryGetValue<string>(out var packageId)
                || string.IsNullOrWhiteSpace(packageId)
                || runObject["version"] is not JsonValue versionValue
                || !versionValue.TryGetValue<string>(out var packageVersion)
                || string.IsNullOrWhiteSpace(packageVersion)
                || runObject["inputs"] is not JsonObject inputsObject)
            {
                await error.WriteLineAsync(
                        $"Batch run {index + 1} needs a non-empty 'id', a non-empty 'version' and an 'inputs' object.")
                    .ConfigureAwait(false);
                return 3;
            }

            var package = await FindPackageAsync(
                    arguments.Directory,
                    packageId,
                    packageVersion,
                    error)
                .ConfigureAwait(false);
            if (package is null)
            {
                await error.WriteLineAsync(
                        $"Batch run {index + 1} could not load its package.")
                    .ConfigureAwait(false);
                return 3;
            }

            var inputs = inputsObject.ToDictionary(
                pair => pair.Key,
                pair => pair.Value,
                StringComparer.Ordinal);
            var session = new WorkflowRunSession(package, inputs);
            if (session.Diagnostics.Count > 0)
            {
                foreach (var diagnostic in session.Diagnostics)
                {
                    await error.WriteLineAsync(
                            $"Batch run {index + 1}: {diagnostic}")
                        .ConfigureAwait(false);
                }

                return 3;
            }

            batchRuns.Add((package, inputs));
        }

        string? OutPathFor(string runId) => string.IsNullOrWhiteSpace(arguments.OutPath)
            ? null
            : Path.Combine(arguments.OutPath, runId);

        Dictionary<string, string>? batchConnections = null;
        if (_connections is not null)
        {
            batchConnections = new Dictionary<string, string>(StringComparer.Ordinal);
            foreach (var batchRun in batchRuns)
            {
                IReadOnlyDictionary<string, string> resolved;
                try
                {
                    resolved = await _connections.ResolveWorkflowConnectionsAsync(
                            arguments.ProjectId!,
                            batchRun.Package,
                            null,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (ConnectionException exception)
                {
                    await error.WriteLineAsync(
                            $"Batch start failed: {exception.Code}: {exception.Message}")
                        .ConfigureAwait(false);
                    return 3;
                }

                foreach (var pair in resolved)
                {
                    if (batchConnections.TryGetValue(pair.Key, out var existing)
                        && !string.Equals(existing, pair.Value, StringComparison.Ordinal))
                    {
                        await error.WriteLineAsync(
                                $"Batch start failed: service kind '{pair.Key}' resolves "
                                + "to conflicting connections.")
                            .ConfigureAwait(false);
                        return 3;
                    }

                    batchConnections[pair.Key] = pair.Value;
                }
            }
        }

        IReadOnlyList<string> runIds;
        try
        {
            runIds = _runs.StartBatch(
                batchRuns
                    .Select(batchRun => new WorkflowBatchStart(
                        batchRun.Package,
                        batchRun.Inputs))
                    .ToList(),
                arguments.Provider,
                arguments.Model,
                arguments.ProjectId,
                arguments.OutPath,
                batchConnections);
        }
        catch (Exception exception) when (exception is not OperationCanceledException)
        {
            await error.WriteLineAsync($"Batch start failed: {exception.Message}")
                .ConfigureAwait(false);
            await WriteBatchReportAsync(
                    arguments,
                    [],
                    output,
                    batchRuns.Count,
                    exception.Message)
                .ConfigureAwait(false);
            return 4;
        }

        foreach (var runId in runIds)
        {
            await output.WriteLineAsync($"run={runId}").ConfigureAwait(false);
        }

        var results = new List<BatchRunResult>();
        for (var index = 0; index < runIds.Count; index++)
        {
            var runId = runIds[index];
            BatchRunResult result;
            try
            {
                await _runs.ExecuteAsync(runId, cancellationToken).ConfigureAwait(false);
                result = Result(index, runId);
                results.Add(result);
                var reportArguments = OutPathFor(runId) is { } runOutPath
                    ? arguments with { OutPath = runOutPath }
                    : arguments;
                await ReportAsync(
                        runId,
                        reportArguments,
                        output,
                        error,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                for (var remaining = results.Count; remaining < runIds.Count; remaining++)
                {
                    var remainingRunId = runIds[remaining];
                    _runs.TryCancelQueued(remainingRunId);
                    results.Add(Result(remaining, remainingRunId));
                }

                await WriteBatchReportAsync(
                        arguments,
                        results,
                        output,
                        batchRuns.Count)
                    .ConfigureAwait(false);
                return 130;
            }

            await output.WriteLineAsync(
                    $"index={index + 1} run={runId} "
                    + $"workflow={result.WorkflowId}@{result.WorkflowVersion} "
                    + $"status={result.Status}")
                .ConfigureAwait(false);
        }

        await WriteBatchReportAsync(arguments, results, output, batchRuns.Count)
            .ConfigureAwait(false);
        return FailedCount(results) == 0 ? 0 : 4;
    }

    private BatchRunResult Result(int index, string runId)
    {
        var run = _runs!.Store.GetRun(runId);
        return new BatchRunResult(
            index + 1,
            runId,
            run?.WorkflowId ?? string.Empty,
            run?.WorkflowVersion ?? string.Empty,
            run?.Status ?? WorkflowRunStatuses.Failed,
            run?.Error,
            _runs.Store.HasStarted(runId));
    }

    private static int StartedCount(IReadOnlyList<BatchRunResult> runs) =>
        runs.Count(run => run.Started);

    private static int FailedCount(IReadOnlyList<BatchRunResult> runs) =>
        runs.Count(run => run.Status is WorkflowRunStatuses.Failed
            or WorkflowRunStatuses.Cancelled);

    private async Task WriteBatchReportAsync(
        WorkflowCommandArguments arguments,
        IReadOnlyList<BatchRunResult> runs,
        TextWriter output,
        int total,
        string? error = null)
    {
        var started = StartedCount(runs);
        var failed = FailedCount(runs);
        var directory = string.IsNullOrWhiteSpace(arguments.OutPath)
            ? arguments.DataDirectory
            : arguments.OutPath;
        Directory.CreateDirectory(directory);
        var path = Path.Combine(directory, "batch.json");
        await File.WriteAllTextAsync(
                path,
                JsonSerializer.Serialize(new
                {
                    total,
                    started,
                    failed,
                    error,
                    runs,
                }, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                }))
            .ConfigureAwait(false);
        await output.WriteLineAsync($"batch={path}").ConfigureAwait(false);
    }

    private sealed record BatchRunResult(
        int Index,
        string RunId,
        string WorkflowId,
        string WorkflowVersion,
        string Status,
        string? Error,
        [property: JsonIgnore] bool Started);

    private async Task<int> ManageAsync(
        WorkflowCommandArguments arguments,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        if (_runs is null)
        {
            await error.WriteLineAsync("This workflow action needs a run service.")
                .ConfigureAwait(false);
            return 3;
        }

        try
        {
            if (arguments.Action == WorkflowAction.Runs)
            {
                foreach (var run in _runs.Store.ListRuns(arguments.Limit))
                {
                    await output.WriteLineAsync(
                            $"{run.RunId} {run.Status} {run.WorkflowId}@{run.WorkflowVersion} "
                            + $"{run.UpdatedAt:u}")
                        .ConfigureAwait(false);
                }

                return 0;
            }

            if (arguments.Action == WorkflowAction.Cancel)
            {
                if (!_runs.Cancel(arguments.RunId!))
                {
                    await error.WriteLineAsync(
                            $"Run '{arguments.RunId}' was not found or has finished.")
                        .ConfigureAwait(false);
                    return 3;
                }

                var cancelledRun = _runs.Store.GetRun(arguments.RunId!);
                if (cancelledRun is not null)
                {
                    await WriteSnapshotAsync(
                            cancelledRun,
                            _runs.Store.GetSteps(cancelledRun.RunId),
                            cancelledRun.OutPath,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                await output.WriteLineAsync(
                        $"run={arguments.RunId} status={WorkflowRunStatuses.Cancelled}")
                    .ConfigureAwait(false);
                return 0;
            }

            var decided = _runs.Decide(
                arguments.RunId!,
                arguments.StepId!,
                arguments.Decision!,
                arguments.Actor,
                arguments.Note);
            await output.WriteLineAsync(
                    $"run={decided.RunId} step={arguments.StepId} decision={arguments.Decision}")
                .ConfigureAwait(false);
            if (decided.Status == WorkflowRunStatuses.Running)
            {
                try
                {
                    await _runs.ExecuteAsync(decided.RunId, cancellationToken).ConfigureAwait(false);
                }
                catch (OperationCanceledException)
                {
                    return 130;
                }
            }

            return await ReportAsync(decided.RunId, arguments, output, error, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is KeyNotFoundException or InvalidOperationException or ArgumentException)
        {
            await error.WriteLineAsync(exception.Message).ConfigureAwait(false);
            return 3;
        }
    }

    private async Task<int> ReportAsync(
        string runId,
        WorkflowCommandArguments arguments,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var run = _runs!.Store.GetRun(runId)
            ?? throw new KeyNotFoundException($"Run '{runId}' was not found.");
        var steps = _runs.Store.GetSteps(runId);
        var stepOutPath = OutPathOf(arguments.OutPath);

        foreach (var step in steps)
        {
            await output.WriteLineAsync($"step={step.StepId} status={step.Status}")
                .ConfigureAwait(false);
            foreach (var diagnostic in ReadDiagnostics(step.DiagnosticsJson))
            {
                await error.WriteLineAsync($"  {diagnostic}").ConfigureAwait(false);
            }

            if (!string.IsNullOrWhiteSpace(stepOutPath)
                && !string.IsNullOrWhiteSpace(step.OutputsJson))
            {
                var outputs = JsonSerializer.Deserialize<Dictionary<string, JsonNode?>>(
                    step.OutputsJson,
                    Json);
                foreach (var item in outputs ?? [])
                {
                    await WriteOutputAsync(stepOutPath, step.StepId, item.Key, item.Value, output)
                        .ConfigureAwait(false);
                }
            }
        }

        await WriteSnapshotAsync(
                run,
                steps,
                stepOutPath ?? run.OutPath,
                cancellationToken)
            .ConfigureAwait(false);

        if (run.Status == WorkflowRunStatuses.WaitingForApproval)
        {
            var pendingStep = _runs.Store.GetPendingStepId(runId) ?? "<stepId>";
            await output.WriteLineAsync(
                    $"run={run.RunId} status={run.Status} step={pendingStep}")
                .ConfigureAwait(false);
            var loaded = _loader.Load(run.ResolvedPackagePath);
            var pending = loaded.Package?.Steps.FirstOrDefault(step =>
                string.Equals(step.Id, pendingStep, StringComparison.Ordinal));
            if (pending?.Configuration.TryGetValue("prompt", out var prompt) == true
                && !string.IsNullOrWhiteSpace(prompt))
            {
                await output.WriteLineAsync(prompt).ConfigureAwait(false);
            }

            if (pending is not null)
            {
                var inputs = pending.Inputs.Select(input => input.Name).ToArray();
                if (inputs.Length > 0)
                {
                    await output.WriteLineAsync($"Covers: {string.Join(", ", inputs)}.")
                        .ConfigureAwait(false);
                }
            }

            await output.WriteLineAsync(
                    $"Approve with: workflow approve {run.RunId} {pendingStep} "
                    + $"--decision approved --data {arguments.DataDirectory}")
                .ConfigureAwait(false);
            return 0;
        }

        if (run.Status is WorkflowRunStatuses.Failed or WorkflowRunStatuses.Cancelled)
        {
            if (!string.IsNullOrWhiteSpace(run.Error))
            {
                await error.WriteLineAsync(run.Error).ConfigureAwait(false);
            }

            await output.WriteLineAsync($"run={run.RunId} status={run.Status}")
                .ConfigureAwait(false);
            if (run.Status == WorkflowRunStatuses.Cancelled)
            {
                return 130;
            }

            var invalidInput = run.Error?.StartsWith("Workflow input", StringComparison.Ordinal)
                == true;
            return invalidInput ? 3 : 4;
        }

        await output.WriteLineAsync($"run={run.RunId} status={run.Status}").ConfigureAwait(false);
        return 0;
    }

    private async Task<WorkflowPackage?> FindPackageAsync(
        string directory,
        string? packageId,
        string? packageVersion,
        TextWriter error)
    {
        var discovery = _loader.Discover(directory);
        var package = discovery.Packages.SingleOrDefault(candidate =>
            candidate.Id == packageId
            && candidate.Version == packageVersion);
        if (package is not null)
        {
            return package;
        }

        await error.WriteLineAsync(
                $"Workflow '{packageId}@{packageVersion}' was not found.")
            .ConfigureAwait(false);
        foreach (var diagnostic in discovery.Diagnostics)
        {
            await error.WriteLineAsync($"{diagnostic.Code}: {diagnostic.Message}")
                .ConfigureAwait(false);
        }

        return null;
    }

    /// <summary>The folder to write run files to, or null when none was asked for.</summary>
    private static string? OutPathOf(string? path) =>
        string.IsNullOrWhiteSpace(path) ? null : Path.GetFullPath(path);

    /// <summary>
    /// Writes the run snapshot to one folder. A later command that resumes the
    /// run writes it again, so it always shows the current status.
    /// </summary>
    private static async Task WriteSnapshotAsync(
        WorkflowRunRecord run,
        IReadOnlyList<WorkflowRunStepRecord> steps,
        string? outPath,
        CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(outPath))
        {
            return;
        }

        Directory.CreateDirectory(outPath);
        await File.WriteAllTextAsync(
                Path.Combine(outPath, "run.json"),
                JsonSerializer.Serialize(new
                {
                    run.RunId,
                    workflow = new { run.WorkflowId, run.WorkflowVersion },
                    run.Status,
                    run.Error,
                    steps = steps.Select(step => new
                    {
                        step.StepId,
                        step.Attempt,
                        step.Status,
                        step.Provider,
                        step.Model,
                        step.RequestId,
                        diagnostics = ReadDiagnostics(step.DiagnosticsJson),
                    }),
                }, new JsonSerializerOptions
                {
                    WriteIndented = true,
                    PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
                }),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task<(Dictionary<string, JsonNode?>? Inputs, string? Error)> ReadInputsAsync(
        string path,
        CancellationToken cancellationToken)
    {
        JsonNode? parsed;
        try
        {
            parsed = JsonNode.Parse(await File.ReadAllTextAsync(path, cancellationToken)
                .ConfigureAwait(false));
        }
        catch (Exception exception) when (exception is IOException or UnauthorizedAccessException
            or JsonException)
        {
            return (null, $"Cannot read workflow inputs: {exception.Message}");
        }

        if (parsed is not JsonObject inputObject)
        {
            return (null, "Workflow inputs must be a JSON object.");
        }

        return (inputObject.ToDictionary(
            pair => pair.Key,
            pair => pair.Value,
            StringComparer.Ordinal), null);
    }

    private static IReadOnlyList<string> ReadDiagnostics(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(json, Json) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private int? CheckProject(string? projectId, TextWriter error)
    {
        if (_projects is null)
        {
            error.WriteLine("Project lookup is not available.");
            return 3;
        }

        var project = _projects.Get(projectId!);
        if (project is null)
        {
            error.WriteLine($"Project '{projectId}' was not found.");
            return 3;
        }

        if (project.Status != ProjectStatuses.Active)
        {
            error.WriteLine($"Project '{projectId}' is archived.");
            return 3;
        }

        return null;
    }

    private static async Task WriteOutputAsync(
        string? directory,
        string stepId,
        string outputName,
        JsonNode? value,
        TextWriter output)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            return;
        }

        Directory.CreateDirectory(directory);
        var text = value is JsonValue json && json.TryGetValue<string>(out var content);
        var extension = text ? ".txt" : ".json";
        var path = Path.Combine(directory, $"{stepId}.{outputName}{extension}");
        await File.WriteAllTextAsync(
                path,
                text && value is JsonValue stringValue
                    ? stringValue.GetValue<string>()
                    : value?.ToJsonString() ?? "null")
            .ConfigureAwait(false);
        await output.WriteLineAsync($"  output={stepId}.{outputName} file={path}")
            .ConfigureAwait(false);
    }
}
