using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.App.Security;
using StoryForge.App.Web.Connections;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.Settings;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Projects;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Workflows;

/// <summary>Starts, reads, cancels and approves durable runs.</summary>
public sealed class WorkflowRunApi
{
    private readonly WorkflowRunService _runs;
    private readonly WorkflowPackageLoader _loader;
    private readonly IProjectStore _projects;
    private readonly bool _autoRun;
    private readonly WorkflowUploadInputResolver? _uploadResolver;
    private readonly ConnectionService? _connections;
    private readonly ILogger? _logger;

    public WorkflowRunApi(
        WorkflowRunService runs,
        WorkflowPackageLoader loader,
        IProjectStore projects,
        bool autoRun = true,
        WorkflowUploadInputResolver? uploadResolver = null,
        ConnectionService? connections = null,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(projects);

        _runs = runs;
        _loader = loader;
        _projects = projects;
        _autoRun = autoRun;
        _uploadResolver = uploadResolver;
        _connections = connections;
        _logger = logger;
    }

    /// <summary>The service the endpoints call directly in tests.</summary>
    public WorkflowRunService Runs => _runs;

    /// <summary>Resolves upload references in inputs before a run is queued.</summary>
    public async Task<IReadOnlyDictionary<string, JsonNode?>> ResolveInputsAsync(
        WorkflowPackage package,
        string projectId,
        IReadOnlyDictionary<string, JsonNode?> inputs,
        CancellationToken cancellationToken = default)
    {
        if (_uploadResolver is null)
        {
            if (inputs.Values.Any(value =>
                value is JsonObject reference
                && reference.ContainsKey(
                    WorkflowUploadInputResolver.UploadReferenceProperty)))
            {
                throw new InvalidOperationException(
                    "This host cannot resolve upload references for run inputs.");
            }

            return inputs;
        }

        return await _uploadResolver
            .ResolveAsync(package, projectId, inputs, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Resolves every provider or media step's connection for one run before
    /// any run row, snapshot or upload side effect exists.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> ResolveConnectionsAsync(
        string projectId,
        WorkflowPackage package,
        IReadOnlyDictionary<string, string>? requested,
        CancellationToken cancellationToken = default)
    {
        if (_connections is null)
        {
            if (requested is { Count: > 0 })
            {
                throw new ConnectionException(
                    400,
                    "This host cannot resolve workflow connections.",
                    "workflow_connection_unsupported");
            }

            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        return await _connections.ResolveWorkflowConnectionsAsync(
                projectId,
                package,
                requested,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Queues one run for a package.</summary>
    public async Task<(WorkflowRunStartResponseDto? Response, string? Error)> StartAsync(
        string workflowsDirectory,
        string dataDirectory,
        WorkflowRunStartRequestDto request,
        CancellationToken cancellationToken = default,
        string? ownerUserId = null,
        string? initiatedByUserId = null,
        string? executingServiceIdentityId = null,
        string? executingAgentId = null,
        string? executingAgentName = null,
        int? executingAgentInstructionRevision = null,
        string? executingAgentInstructionSha256 = null,
        Func<RunAgentAttribution>? agentAttribution = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentNullException.ThrowIfNull(request);

        var project = RequireProject(request.ProjectId, ownerUserId);
        var requestKey = NormalizeRequestKey(request.RequestKey);
        if (requestKey is not null && FindReusableRun(project, requestKey) is { } existing)
        {
            return (ReusedResponse(existing, requestKey), null);
        }

        RequireActiveProject(project, "start a run");
        var catalog = new WorkflowCatalog(workflowsDirectory, dataDirectory, _loader);
        var package = catalog.FindPackage(
            RbacService.EffectiveOrganizationId(project),
            request.WorkflowId,
            request.Version);
        if (package is null)
        {
            return (null, $"Workflow '{request.WorkflowId}@{request.Version}' was not found.");
        }

        return await StartProjectPackageAsync(
                package,
                project,
                request,
                requestKey,
                cancellationToken,
                initiatedByUserId,
                executingServiceIdentityId,
                executingAgentId,
                executingAgentName,
                executingAgentInstructionRevision,
                executingAgentInstructionSha256,
                agentAttribution)
            .ConfigureAwait(false);
    }

    /// <summary>Queues one run for an already loaded package.</summary>
    public async Task<(WorkflowRunStartResponseDto? Response, string? Error)> StartPackageAsync(
        WorkflowPackage package,
        WorkflowRunStartRequestDto request,
        CancellationToken cancellationToken = default,
        string? ownerUserId = null,
        string? initiatedByUserId = null,
        string? executingServiceIdentityId = null,
        string? executingAgentId = null,
        string? executingAgentName = null,
        int? executingAgentInstructionRevision = null,
        string? executingAgentInstructionSha256 = null,
        Func<RunAgentAttribution>? agentAttribution = null)
    {
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(request);

        var project = RequireProject(request.ProjectId, ownerUserId);
        var requestKey = NormalizeRequestKey(request.RequestKey);
        if (requestKey is not null && FindReusableRun(project, requestKey) is { } existing)
        {
            return (ReusedResponse(existing, requestKey), null);
        }

        RequireActiveProject(project, "start a run");
        return await StartProjectPackageAsync(
                package,
                project,
                request,
                requestKey,
                cancellationToken,
                initiatedByUserId,
                executingServiceIdentityId,
                executingAgentId,
                executingAgentName,
                executingAgentInstructionRevision,
                executingAgentInstructionSha256,
                agentAttribution)
            .ConfigureAwait(false);
    }

    private ProjectRecord RequireProject(string? projectId, string? ownerUserId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            throw new ArgumentException(
                "A projectId is required to start a run.",
                nameof(projectId));
        }

        var trimmed = projectId.Trim();
        return OwnedProject(trimmed, ownerUserId)
            ?? throw new KeyNotFoundException($"Project '{trimmed}' was not found.");
    }

    private static void RequireActiveProject(ProjectRecord project, string action)
    {
        if (project.Status != ProjectStatuses.Active)
        {
            throw new InvalidOperationException(
                $"Project '{project.ProjectId}' is archived, so it cannot {action}.");
        }
    }

    private WorkflowRunRecord? FindReusableRun(ProjectRecord project, string requestKey)
    {
        var existing = _runs.Store.FindRunByRequestKey(
            RbacService.EffectiveOrganizationId(project),
            requestKey);
        if (existing is null)
        {
            return null;
        }

        if (!string.Equals(existing.ProjectId, project.ProjectId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"requestKey '{requestKey}' is already used by a run for another project.");
        }

        return existing;
    }

    private static WorkflowRunStartResponseDto ReusedResponse(
        WorkflowRunRecord existing,
        string requestKey) =>
        new(existing.RunId, existing.Status, requestKey, Reused: true);

    private async Task<(WorkflowRunStartResponseDto? Response, string? Error)> StartProjectPackageAsync(
        WorkflowPackage package,
        ProjectRecord project,
        WorkflowRunStartRequestDto request,
        string? requestKey,
        CancellationToken cancellationToken,
        string? initiatedByUserId,
        string? executingServiceIdentityId,
        string? executingAgentId,
        string? executingAgentName,
        int? executingAgentInstructionRevision,
        string? executingAgentInstructionSha256,
        Func<RunAgentAttribution>? agentAttribution)
    {
        Dictionary<string, JsonNode?> inputs;
        if (request.Inputs is null || request.Inputs.Value.ValueKind == JsonValueKind.Null)
        {
            inputs = new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        }
        else if (request.Inputs.Value.ValueKind != JsonValueKind.Object)
        {
            return (null, "Workflow inputs must be a JSON object.");
        }
        else
        {
            inputs = request.Inputs.Value.EnumerateObject().ToDictionary(
                property => property.Name,
                property => JsonNode.Parse(property.Value.GetRawText()),
                StringComparer.Ordinal);
        }

        var projectId = project.ProjectId;
        var organizationId = RbacService.EffectiveOrganizationId(project);

        // A run value wins over a project hint. The run keeps what it used;
        // the project settings do not change.
        var settings = ProjectSettings.Parse(project.SettingsJson);
        var provider = string.IsNullOrWhiteSpace(request.Provider)
            ? settings.DefaultProvider
            : request.Provider;
        var model = string.IsNullOrWhiteSpace(request.Model)
            ? settings.DefaultModel
            : request.Model;
        var connections = await ResolveConnectionsAsync(
                projectId,
                package,
                request.Connections,
                cancellationToken)
            .ConfigureAwait(false);
        var resolvedInputs = await ResolveInputsAsync(
                package,
                projectId,
                inputs,
                cancellationToken)
            .ConfigureAwait(false);
        if (agentAttribution is not null)
        {
            var resolvedAttribution = agentAttribution();
            executingAgentId = resolvedAttribution.AgentId;
            executingAgentName = resolvedAttribution.AgentName;
            executingAgentInstructionRevision = resolvedAttribution.InstructionRevision;
            executingAgentInstructionSha256 = resolvedAttribution.InstructionsSha256;
        }

        var started = _runs.StartWithResult(
            package,
            resolvedInputs,
            provider,
            model,
            projectId,
            connections,
            initiatedByUserId,
            executingServiceIdentityId,
            executingAgentId,
            executingAgentName,
            executingAgentInstructionRevision,
            executingAgentInstructionSha256,
            organizationId,
            requestKey);
        if (_autoRun && started.Created)
        {
            RunInBackground(started.RunId);
        }

        var status = started.Created
            ? WorkflowRunStatuses.Queued
            : _runs.Store.GetRun(started.RunId)?.Status ?? WorkflowRunStatuses.Queued;
        if (!started.Created && requestKey is not null)
        {
            // Re-check project ownership when a concurrent start won the key.
            _ = FindReusableRun(project, requestKey);
        }

        return (new WorkflowRunStartResponseDto(
            started.RunId,
            status,
            requestKey,
            Reused: !started.Created), null);
    }

    private static string? NormalizeRequestKey(string? requestKey)
    {
        if (string.IsNullOrWhiteSpace(requestKey))
        {
            return null;
        }

        var trimmed = requestKey.Trim();
        if (trimmed.Length > 128
            || trimmed.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new ArgumentException(
                "requestKey must be a bounded safe identifier.",
                nameof(requestKey));
        }

        return trimmed;
    }

    /// <summary>Runs newest first, optionally filtered by project, status or workflow.</summary>
    public IReadOnlyList<WorkflowRunSummaryDto> List(
        int limit = 50,
        int offset = 0,
        string? projectId = null,
        string? status = null,
        string? workflowId = null,
        string? workflowVersion = null,
        string? ownerUserId = null,
        IReadOnlySet<string>? accessibleProjectIds = null)
    {
        var runs = _runs.Store.ListRuns(
            limit,
            offset,
            projectId,
            status,
            workflowId,
            workflowVersion);
        if (ownerUserId is not null)
        {
            runs = runs
                .Where(run => OwnedProject(run.ProjectId, ownerUserId) is not null)
                .ToArray();
        }

        if (accessibleProjectIds is not null)
        {
            runs = runs
                .Where(run => run.ProjectId is not null
                    && accessibleProjectIds.Contains(run.ProjectId))
                .ToArray();
        }

        return runs.Select(Summary).ToArray();
    }

    /// <summary>Runs of one project, or null when the project is unknown.</summary>
    public IReadOnlyList<WorkflowRunSummaryDto>? ProjectRuns(
        string projectId,
        int limit = 50,
        int offset = 0,
        string? status = null,
        string? ownerUserId = null,
        IReadOnlySet<string>? accessibleProjectIds = null)
    {
        if (OwnedProject(projectId, ownerUserId) is null)
        {
            return null;
        }

        return List(
            limit,
            offset,
            projectId,
            status,
            ownerUserId: ownerUserId,
            accessibleProjectIds: accessibleProjectIds);
    }

    private ProjectRecord? OwnedProject(string? projectId, string? ownerUserId) =>
        ProjectAccess.FindOwned(_projects, projectId, ownerUserId);

    /// <summary>One run with its steps and approvals.</summary>
    public WorkflowRunDetailDto? Get(string runId)
    {
        var run = _runs.Store.GetRun(runId);
        return run is null ? null : Detail(run);
    }

    /// <summary>Every step attempt of one run, or null when the run is absent.</summary>
    public WorkflowRunStepsDto? Steps(string runId)
    {
        if (_runs.Store.GetRun(runId) is null)
        {
            return null;
        }

        var events = StepDiagnostics(runId);
        return new(
            runId,
            _runs.Store.GetStepAttempts(runId)
                .Select(step => new WorkflowRunAttemptDto(
                    step.StepId,
                    step.Attempt,
                    step.Status,
                    OutputNames(step.OutputsJson),
                    Diagnostics(step.DiagnosticsJson),
                    step.Provider,
                    step.Model,
                    step.RequestId,
                    step.StartedAt,
                    step.FinishedAt,
                    step.ServiceKind,
                    step.ConnectionId,
                    step.Operation,
                    EventsFor(events, step.StepId, step.Attempt)))
                .ToArray());
    }

    /// <summary>Retries a failed run before its first step.</summary>
    public WorkflowRunDetailDto RetryRun(string runId)
    {
        _runs.RetryRun(runId);
        RunInBackground(runId);
        return Detail(_runs.Store.GetRun(runId)!);
    }

    /// <summary>Retries one failed step.</summary>
    public WorkflowRunDetailDto RetryStep(string runId, string stepId)
    {
        _runs.RetryStep(runId, stepId);
        RunInBackground(runId);
        return Detail(_runs.Store.GetRun(runId)!);
    }

    /// <summary>Resumes an interrupted run from its last completed step.</summary>
    public WorkflowRunDetailDto Resume(string runId)
    {
        _runs.Resume(runId);
        RunInBackground(runId);
        return Detail(_runs.Store.GetRun(runId)!);
    }

    /// <summary>Cancels one run.</summary>
    public bool Cancel(string runId) => _runs.Cancel(runId);

    /// <summary>Records one decision and resumes an approved run.</summary>
    public WorkflowRunDetailDto Decide(
        string runId,
        string stepId,
        WorkflowDecisionRequestDto request,
        string? actor = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var run = _runs.Decide(
            runId,
            stepId,
            request.Decision,
            actor ?? (string.IsNullOrWhiteSpace(request.Actor) ? "local" : request.Actor),
            request.Note);
        if (run.Status == WorkflowRunStatuses.Running)
        {
            RunInBackground(runId);
        }

        return Detail(_runs.Store.GetRun(runId)!);
    }

    /// <summary>Step-result artifacts of one run, or null when the run is absent.</summary>
    public IReadOnlyList<WorkflowRunArtifactDto>? Artifacts(string runId)
    {
        var run = _runs.Store.GetRun(runId);
        if (run is null)
        {
            return null;
        }

        // A declared output names the artifact family of its own slot: the
        // JSON result for a structured output, or the binary slot for a media
        // output. A binary output that was not ingested (for example a JSON
        // manifest model) stays on the JSON result as its fallback.
        var artifacts = _runs.Store.ListArtifacts(runId);
        var loaded = _loader.Load(run.ResolvedPackagePath);
        var outputNames = artifacts.ToDictionary(
            artifact => artifact,
            _ => new List<string>());
        if (loaded.IsValid && loaded.Package is not null)
        {
            var modelsByPath = loaded.Package.Models.ToDictionary(
                model => model.SourcePath,
                model => model.Kind,
                StringComparer.Ordinal);
            var groups = artifacts.GroupBy(artifact =>
                (artifact.StepId, artifact.Attempt));
            foreach (var group in groups)
            {
                var stepArtifacts = group.ToArray();
                foreach (var output in loaded.Package.Outputs.Where(output =>
                    string.Equals(
                        output.SourceStep,
                        group.Key.StepId,
                        StringComparison.Ordinal)))
                {
                    var isBinary = modelsByPath.TryGetValue(
                            output.ModelPath,
                            out var kind)
                        && kind == WorkflowDataKind.Binary;
                    var sourceOutput = output.SourceOutput;
                    var binaryArtifacts = isBinary && sourceOutput.Length > 0
                        ? stepArtifacts.Where(artifact =>
                            string.Equals(
                                artifact.Slot,
                                sourceOutput,
                                StringComparison.Ordinal)
                            || artifact.Slot.StartsWith(
                                sourceOutput + ":",
                                StringComparison.Ordinal)).ToArray()
                        : [];
                    if (binaryArtifacts.Length > 0)
                    {
                        foreach (var binary in binaryArtifacts)
                        {
                            outputNames[binary].Add(output.Name);
                        }

                        continue;
                    }

                    var jsonArtifact = stepArtifacts.FirstOrDefault(artifact =>
                        artifact.Slot.Length == 0);
                    if (jsonArtifact is not null)
                    {
                        outputNames[jsonArtifact].Add(output.Name);
                    }
                }
            }
        }

        return artifacts
            .Select(artifact => new WorkflowRunArtifactDto(
                artifact.StepId,
                artifact.Attempt,
                artifact.ArtifactId,
                artifact.MediaType,
                artifact.ByteLength,
                artifact.Source,
                artifact.CreatedAt,
                outputNames[artifact].ToArray()))
            .ToArray();
    }

    /// <summary>Events after one sequence.</summary>
    public IReadOnlyList<WorkflowRunEventDto> Events(string runId, long afterSequence = 0) =>
        _runs.Store.GetEvents(runId, afterSequence)
            .Select(item => new WorkflowRunEventDto(
                item.Sequence,
                item.Type,
                item.PayloadJson,
                item.CreatedAt))
            .ToArray();

    /// <summary>
    /// Runs one run off the request thread. The run records its own failure, so
    /// an exception here must not become an unobserved task exception.
    /// </summary>
    private void RunInBackground(string runId)
    {
        _ = Task.Run(async () =>
        {
            var previous = HostTraceContext.Current;
            HostTraceContext.Current = Guid.NewGuid().ToString("N");
            try
            {
                await _runs.ExecuteAsync(runId).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // The store usually holds the run failure. If execution threw
                // before it could record one, this is the single owned occurrence.
                RecordBackgroundFailure(runId, exception);
            }
            finally
            {
                HostTraceContext.Current = previous;
            }
        });
    }

    private void RecordBackgroundFailure(string runId, Exception exception)
    {
        var traceId = HostTraceContext.Current ?? Guid.NewGuid().ToString("N");
        try
        {
            var diagnosticEvent = DiagnosticFactory.CreateEvent(
                DiagnosticSeverity.Error,
                DiagnosticCategory.Host,
                DiagnosticSourceBoundary.HostApi,
                "run.execute",
                "Background run execution failed.",
                code: "host.background-failure",
                errorFamily: exception.GetType().Name,
                traceId: traceId,
                runId: runId,
                details: new Dictionary<string, object?>
                {
                    ["error_family"] = exception.GetType().Name,
                },
                exceptionType: exception.GetType().Name,
                exceptionStack: exception.ToString());
            _runs.Store.InsertDiagnosticOccurrence(
                diagnosticEvent.ToOccurrence(
                    errorFamily: exception.GetType().Name));
        }
        catch (Exception)
        {
            // A diagnostic write failure must not escape the background task.
        }

        try
        {
            _logger?.LogError(
                exception,
                "Background run {RunId} failed.",
                runId);
        }
        catch (Exception)
        {
        }
    }

    private IReadOnlyDictionary<
        (string StepId, int Attempt),
        IReadOnlyList<DiagnosticOccurrenceDto>> StepDiagnostics(string runId)
    {
        try
        {
            var items = new List<ErrorOccurrence>();
            var offset = 0;
            const int limit = 100;
            while (offset < 500)
            {
                var page = _runs.Store.QueryDiagnosticOccurrences(
                    new DiagnosticOccurrenceQuery
                    {
                        RunId = runId,
                        Limit = limit,
                        Offset = offset,
                    });
                var pageItems = page.Items ?? [];
                items.AddRange(pageItems);
                if (pageItems.Count < limit || items.Count >= page.Total)
                {
                    break;
                }

                offset += pageItems.Count;
            }

            return items
                .Where(item => !string.IsNullOrWhiteSpace(item.StepId))
                .GroupBy(item => (item.StepId!, item.Attempt ?? 0))
                .ToDictionary(
                    group => group.Key,
                    group => (IReadOnlyList<DiagnosticOccurrenceDto>)group
                        .OrderBy(item => item.Timestamp)
                        .Select(DiagnosticsOccurrenceReader.ToDto)
                        .ToArray());
        }
        catch (Exception exception) when (
            exception is IOException
            or UnauthorizedAccessException
            or InvalidOperationException
            or Microsoft.Data.Sqlite.SqliteException)
        {
            return new Dictionary<(string, int), IReadOnlyList<DiagnosticOccurrenceDto>>();
        }
    }

    private static IReadOnlyList<DiagnosticOccurrenceDto>? EventsFor(
        IReadOnlyDictionary<
            (string StepId, int Attempt),
            IReadOnlyList<DiagnosticOccurrenceDto>> events,
        string stepId,
        int attempt) =>
        events.TryGetValue((stepId, attempt), out var found) && found.Count > 0
            ? found
            : null;

    private static WorkflowRunSummaryDto Summary(WorkflowRunRecord run) => new(
        run.RunId,
        run.WorkflowId,
        run.WorkflowVersion,
        run.Status,
        run.Error,
        run.CreatedAt,
        run.UpdatedAt,
        run.ProjectId,
        run.InitiatedByUserId,
        run.ExecutingServiceIdentityId,
        run.ExecutingAgentId,
        run.ExecutingAgentName,
        run.ExecutingAgentInstructionRevision,
        run.ExecutingAgentInstructionSha256,
        run.RequestKey);

    private WorkflowRunDetailDto Detail(WorkflowRunRecord run)
    {
        var diagnosticEvents = StepDiagnostics(run.RunId);
        var steps = _runs.Store.GetSteps(run.RunId)
            .Select(step => new WorkflowRunStepDto(
                step.StepId,
                step.Attempt,
                step.Status,
                OutputNames(step.OutputsJson),
                Diagnostics(step.DiagnosticsJson),
                step.Provider,
                step.Model,
                step.RequestId,
                step.ServiceKind,
                step.ConnectionId,
                step.Operation,
                EventsFor(diagnosticEvents, step.StepId, step.Attempt)))
            .ToArray();
        var approvals = _runs.Store.GetApprovals(run.RunId)
            .Select(approval => new WorkflowApprovalDto(
                approval.StepId,
                approval.Decision,
                approval.Actor,
                approval.Note,
                approval.DecidedAt,
                approval.Round))
            .ToArray();
        var pendingStepId = run.Status == WorkflowRunStatuses.WaitingForApproval
            ? _runs.Store.GetPendingStepId(run.RunId)
            : null;
        string? pendingPrompt = null;
        IReadOnlyList<string>? pendingInputs = null;
        if (pendingStepId is not null)
        {
            var loaded = _loader.Load(run.ResolvedPackagePath);
            var pending = loaded.Package?.Steps.FirstOrDefault(step =>
                string.Equals(step.Id, pendingStepId, StringComparison.Ordinal));
            if (pending is not null)
            {
                pending.Configuration.TryGetValue("prompt", out pendingPrompt);
                pendingInputs = pending.Inputs.Select(input => input.Name).ToArray();
            }
        }

        return new(
            run.RunId,
            run.WorkflowId,
            run.WorkflowVersion,
            run.Status,
            run.Error,
            run.CreatedAt,
            run.UpdatedAt,
            steps,
            approvals,
            pendingStepId,
            pendingPrompt,
            pendingInputs,
            run.ProjectId,
            run.PackageHash,
            run.Provider,
            run.Model,
            Connections(run.ConnectionsJson),
            run.InitiatedByUserId,
            run.ExecutingServiceIdentityId,
            run.ExecutingAgentId,
            run.ExecutingAgentName,
            run.ExecutingAgentInstructionRevision,
            run.ExecutingAgentInstructionSha256,
            run.RequestKey);
    }

    private static IReadOnlyDictionary<string, string>? Connections(string? connectionsJson)
    {
        if (string.IsNullOrWhiteSpace(connectionsJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(connectionsJson);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                "Stored run connection bindings are invalid.",
                exception);
        }
    }

    private static IReadOnlyList<string> OutputNames(string? outputsJson)
    {
        if (string.IsNullOrWhiteSpace(outputsJson))
        {
            return [];
        }

        try
        {
            return JsonNode.Parse(outputsJson) is JsonObject outputs
                ? outputs.Select(pair => pair.Key).ToArray()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IReadOnlyList<string> Diagnostics(string? diagnosticsJson)
    {
        if (string.IsNullOrWhiteSpace(diagnosticsJson))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(diagnosticsJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
