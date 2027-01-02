using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CronusFlow.Conductor.Projects;
using CronusFlow.Core.Diagnostics;
using CronusFlow.Core.Workflows;

namespace CronusFlow.Conductor.Workflows.Runs;

/// <summary>One package and inputs to start in a batch.</summary>
public sealed record WorkflowBatchStart(
    WorkflowPackage Package,
    IReadOnlyDictionary<string, JsonNode?> Inputs);

/// <summary>The queued run, or the existing run for a repeated request key.</summary>
public sealed record WorkflowRunStartResult(string RunId, bool Created);

/// <summary>
/// Runs packages step by step and records every transition. One run executes
/// at a time; a run that waits for approval releases the gate.
/// </summary>
public sealed class WorkflowRunService
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private static readonly TimeSpan DefaultLeaseDuration = TimeSpan.FromMinutes(5);
    private static readonly TimeSpan DefaultLeaseHeartbeat = TimeSpan.FromMinutes(1);

    private readonly WorkflowRunStore _store;
    private readonly WorkflowPackageLoader _loader;
    private readonly IWorkflowStepRuntime _runtime;
    private readonly BinaryArtifactIngestor _binaryArtifacts;
    private readonly IWorkflowStepConnectionAuthorizer? _connectionAuthorizer;
    private readonly IHostWorkflowStepRegistry? _hostSteps;
    private readonly Func<string?, string?, string?>? _approvalTimeZoneResolver;
    private readonly TimeSpan _stepTimeout;
    private readonly TimeSpan _leaseDuration;
    private readonly TimeSpan _leaseHeartbeat;
    private readonly SemaphoreSlim _gate = new(1, 1);
    private readonly ConcurrentDictionary<string, byte> _active =
        new(StringComparer.Ordinal);
    private readonly string _ownerId = Guid.NewGuid().ToString("N");

    public WorkflowRunService(
        WorkflowRunStore store,
        WorkflowPackageLoader loader,
        IWorkflowStepRuntime runtime,
        TimeSpan? leaseDuration = null,
        TimeSpan? leaseHeartbeat = null,
        IWorkflowArtifactReader? artifactReader = null,
        IWorkflowStepConnectionAuthorizer? connectionAuthorizer = null,
        TimeSpan? stepTimeout = null,
        Func<string?, string?, string?>? approvalTimeZoneResolver = null,
        IHostWorkflowStepRegistry? hostSteps = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(runtime);

        _leaseDuration = leaseDuration ?? DefaultLeaseDuration;
        _leaseHeartbeat = leaseHeartbeat ?? DefaultLeaseHeartbeat;
        _stepTimeout = stepTimeout ?? TimeSpan.FromMinutes(20);
        if (_leaseDuration <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseDuration));
        }

        if (_leaseHeartbeat <= TimeSpan.Zero || _leaseHeartbeat >= _leaseDuration)
        {
            throw new ArgumentOutOfRangeException(nameof(leaseHeartbeat));
        }

        if (_stepTimeout <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(stepTimeout));
        }

        _store = store;
        _loader = loader;
        _runtime = runtime;
        _connectionAuthorizer = connectionAuthorizer;
        _hostSteps = hostSteps;
        _approvalTimeZoneResolver = approvalTimeZoneResolver;
        _binaryArtifacts = new BinaryArtifactIngestor(
            store,
            artifactReader ?? runtime as IWorkflowArtifactReader);
    }

    /// <summary>The durable store this service writes.</summary>
    public WorkflowRunStore Store => _store;

    /// <summary>Creates a queued run and returns its id.</summary>
    public string Start(
        WorkflowPackage package,
        IReadOnlyDictionary<string, JsonNode?> inputs,
        string? provider = null,
        string? model = null,
        string? projectId = null,
        IReadOnlyDictionary<string, string>? connections = null,
        string? initiatedByUserId = null,
        string? executingServiceIdentityId = null,
        string? executingAgentId = null,
        string? executingAgentName = null,
        int? executingAgentInstructionRevision = null,
        string? executingAgentInstructionSha256 = null,
        string? organizationId = null,
        string? requestKey = null) =>
        StartWithResult(
            package,
            inputs,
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
            requestKey).RunId;

    /// <summary>
    /// Creates a queued run, or returns the existing run when the organization
    /// and request key are already known.
    /// </summary>
    public WorkflowRunStartResult StartWithResult(
        WorkflowPackage package,
        IReadOnlyDictionary<string, JsonNode?> inputs,
        string? provider = null,
        string? model = null,
        string? projectId = null,
        IReadOnlyDictionary<string, string>? connections = null,
        string? initiatedByUserId = null,
        string? executingServiceIdentityId = null,
        string? executingAgentId = null,
        string? executingAgentName = null,
        int? executingAgentInstructionRevision = null,
        string? executingAgentInstructionSha256 = null,
        string? organizationId = null,
        string? requestKey = null) =>
        StartBatchCore(
            [new WorkflowBatchStart(package, inputs)],
            provider,
            model,
            projectId,
            outRoot: null,
            connections: connections,
            initiatedByUserId: initiatedByUserId,
            executingServiceIdentityId: executingServiceIdentityId,
            executingAgentId: executingAgentId,
            executingAgentName: executingAgentName,
            executingAgentInstructionRevision: executingAgentInstructionRevision,
            executingAgentInstructionSha256: executingAgentInstructionSha256,
            organizationId: organizationId,
            requestKey: requestKey)[0];

    /// <summary>Creates every queued run in one transaction, or none.</summary>
    public IReadOnlyList<string> StartBatch(
        IReadOnlyList<WorkflowBatchStart> runs,
        string? provider = null,
        string? model = null,
        string? projectId = null,
        string? outRoot = null,
        IReadOnlyDictionary<string, string>? connections = null,
        string? initiatedByUserId = null,
        string? executingServiceIdentityId = null,
        string? executingAgentId = null,
        string? executingAgentName = null,
        int? executingAgentInstructionRevision = null,
        string? executingAgentInstructionSha256 = null) =>
        StartBatchCore(
            runs,
            provider,
            model,
            projectId,
            outRoot,
            connections,
            initiatedByUserId,
            executingServiceIdentityId,
            executingAgentId,
            executingAgentName,
            executingAgentInstructionRevision,
            executingAgentInstructionSha256,
            organizationId: null,
            requestKey: null)
        .Select(result => result.RunId)
        .ToArray();

    private IReadOnlyList<WorkflowRunStartResult> StartBatchCore(
        IReadOnlyList<WorkflowBatchStart> runs,
        string? provider,
        string? model,
        string? projectId,
        string? outRoot,
        IReadOnlyDictionary<string, string>? connections,
        string? initiatedByUserId,
        string? executingServiceIdentityId,
        string? executingAgentId,
        string? executingAgentName,
        int? executingAgentInstructionRevision,
        string? executingAgentInstructionSha256,
        string? organizationId,
        string? requestKey)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        if (runs.Count == 0)
        {
            return [];
        }

        if (requestKey is not null && runs.Count != 1)
        {
            throw new ArgumentException(
                "A request key applies to one run.",
                nameof(requestKey));
        }

        var seeds = new List<WorkflowRunSeed>(runs.Count);
        var connectionsJson = connections is null || connections.Count == 0
            ? null
            : JsonSerializer.Serialize(connections, Json);
        foreach (var run in runs)
        {
            ArgumentNullException.ThrowIfNull(run);
            ArgumentNullException.ThrowIfNull(run.Package);
            ArgumentNullException.ThrowIfNull(run.Inputs);
            string packageHash;
            try
            {
                packageHash = PackageContentHash.Compute(run.Package.RootDirectory);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    $"Package '{run.Package.Id}@{run.Package.Version}' content could not be hashed: "
                    + exception.Message,
                    exception);
            }

            string snapshot;
            try
            {
                snapshot = ProjectStorage.EnsurePackageSnapshot(
                    _store.DatabasePath,
                    projectId,
                    run.Package.RootDirectory,
                    packageHash);
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException)
            {
                throw new IOException(
                    $"Package '{run.Package.Id}@{run.Package.Version}' snapshot could not be written: "
                    + exception.Message,
                    exception);
            }

            var runId = NewRunId();
            seeds.Add(new WorkflowRunSeed(
                runId,
                run.Package,
                JsonSerializer.Serialize(run.Inputs, Json),
                provider,
                model,
                projectId,
                packageHash,
                snapshot,
                string.IsNullOrWhiteSpace(outRoot)
                    ? null
                    : Path.GetFullPath(Path.Combine(outRoot, runId)),
                connectionsJson,
                initiatedByUserId,
                executingServiceIdentityId,
                executingAgentId,
                executingAgentName,
                executingAgentInstructionRevision,
                executingAgentInstructionSha256,
                string.IsNullOrWhiteSpace(organizationId) ? null : organizationId.Trim(),
                requestKey));
        }

        return _store.CreateRuns(seeds)
            .Select(result => new WorkflowRunStartResult(result.RunId, result.Created))
            .ToArray();
    }

    private static string NewRunId() =>
        $"run_{DateTimeOffset.UtcNow:yyyyMMddTHHmmssZ}_{Guid.NewGuid():N}"[..35];

    private DateTimeOffset LeaseExpiry() =>
        DateTimeOffset.UtcNow.Add(_leaseDuration);

    private async Task RenewLeaseAsync(
        string runId,
        string traceId,
        CancellationToken cancellationToken)
    {
        using var timer = new PeriodicTimer(_leaseHeartbeat);
        try
        {
            while (await timer.WaitForNextTickAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    if (!_store.RenewLease(runId, _ownerId, LeaseExpiry()))
                    {
                        // Another host took the run, so renewal is pointless.
                        return;
                    }
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    // A transient store error must not stop later renewals; the
                    // lease can still be live when the next tick runs. Record one
                    // owned warning so the condition is not silent.
                    TryRecordBackgroundOccurrence(
                        "host.lease-renewal-failed",
                        DiagnosticSeverity.Warning,
                        DiagnosticCategory.Host,
                        "run.lease.renew",
                        $"Lease renewal failed for run '{runId}': {exception.Message}",
                        traceId,
                        runId,
                        exception,
                        retryable: true);
                }
            }
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
        }
    }

    /// <summary>Executes one run until it pauses, fails or succeeds.</summary>
    public async Task ExecuteAsync(string runId, CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        var traceId = Guid.NewGuid().ToString("N");
        await _gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        _active[runId] = 0;
        var writeManifest = false;
        var leased = false;
        CancellationTokenSource? heartbeatStop = null;
        Task? heartbeat = null;
        try
        {
            // A call on a paused or finished run changes no artifact, so it
            // needs no manifest refresh.
            var start = _store.GetRun(runId);
            writeManifest = start?.Status is
                WorkflowRunStatuses.Queued or WorkflowRunStatuses.Running;
            leased = writeManifest
                && _store.TryAcquireLease(runId, _ownerId, LeaseExpiry());
            if (leased)
            {
                heartbeatStop = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
                heartbeat = RenewLeaseAsync(runId, traceId, heartbeatStop.Token);
                await ExecuteCoreAsync(runId, traceId, cancellationToken).ConfigureAwait(false);
            }
        }
        finally
        {
            _active.TryRemove(runId, out _);
            heartbeatStop?.Cancel();
            // One manifest write per run execution, and only while this host
            // still owns the run. Writing after each step re-read the whole
            // project and let two runs race on the same file.
            try
            {
                try
                {
                    if (leased
                        && writeManifest
                        && _store.RenewLease(runId, _ownerId, LeaseExpiry()))
                    {
                        WriteManifest(runId);
                    }
                }
                finally
                {
                    if (leased)
                    {
                        _store.ReleaseLease(runId, _ownerId);
                    }
                }
            }
            finally
            {
                try
                {
                    if (heartbeat is not null)
                    {
                        try
                        {
                            await heartbeat.ConfigureAwait(false);
                        }
                        catch (OperationCanceledException)
                        {
                        }
                        catch (Exception exception)
                        {
                            // A failed heartbeat must not replace the run result.
                            TryRecordBackgroundOccurrence(
                                "host.background-failure",
                                DiagnosticSeverity.Warning,
                                DiagnosticCategory.Host,
                                "run.execute",
                                $"Background run task failed for run '{runId}': {exception.Message}",
                                traceId,
                                runId,
                                exception,
                                retryable: true);
                        }
                    }
                }
                finally
                {
                    heartbeatStop?.Dispose();
                    _gate.Release();
                }
            }
        }
    }

    /// <summary>Records a decision and moves the run on.</summary>
    public WorkflowRunRecord Decide(
        string runId,
        string stepId,
        string decision,
        string actor,
        string? note)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(stepId);
        ArgumentException.ThrowIfNullOrWhiteSpace(actor);

        if (decision is not ("approved" or "rejected" or "changes_requested"))
        {
            throw new ArgumentException(
                "decision must be 'approved', 'rejected' or 'changes_requested'.",
                nameof(decision));
        }

        var run = _store.GetRun(runId)
            ?? throw new KeyNotFoundException($"Run '{runId}' was not found.");
        if (run.Status != WorkflowRunStatuses.WaitingForApproval)
        {
            throw new InvalidOperationException(
                $"Run '{runId}' is {run.Status}, so it has no approval to record.");
        }

        var pending = PendingApprovalStep(run);
        if (pending is null || !string.Equals(pending.Id, stepId, StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Run '{runId}' is not waiting for step '{stepId}'.");
        }

        var noteRequired = pending.Configuration.TryGetValue("noteRequired", out var required)
            && bool.TryParse(required, out var mustNote)
            && mustNote;
        if (decision == "rejected" && noteRequired && string.IsNullOrWhiteSpace(note))
        {
            throw new ArgumentException("A rejection needs a note.", nameof(note));
        }

        if (decision == "changes_requested" && string.IsNullOrWhiteSpace(note))
        {
            throw new ArgumentException("A change request needs a note.", nameof(note));
        }

        string? reviseStepId = null;
        var resetSteps = Array.Empty<string>();
        if (decision == "changes_requested")
        {
            if (!AllowsChanges(pending))
            {
                throw new InvalidOperationException(
                    $"Step '{stepId}' does not accept change requests.");
            }

            if (!pending.Configuration.TryGetValue("reviseStep", out var reviseStep)
                || string.IsNullOrWhiteSpace(reviseStep))
            {
                throw new InvalidOperationException(
                    $"Step '{stepId}' has no 'reviseStep', so it cannot accept a change request.");
            }

            reviseStepId = reviseStep.Trim();
            resetSteps = ResetSteps(run, stepId, reviseStepId);
        }

        var round = _store.NextApprovalRound(runId, stepId);
        if (!_store.DecideApproval(
                runId,
                stepId,
                round,
                decision,
                actor,
                note,
                resetSteps,
                reviseStepId))
        {
            throw new InvalidOperationException(
                $"Step '{stepId}' of run '{runId}' already has a decision for round {round}.");
        }

        return _store.GetRun(runId)!;
    }

    /// <summary>Re-opens a failed run that stopped before its first step.</summary>
    public WorkflowRunRecord RetryRun(string runId)
    {
        var run = _store.GetRun(runId)
            ?? throw new KeyNotFoundException($"Run '{runId}' was not found.");
        if (run.Status != WorkflowRunStatuses.Failed)
        {
            throw new InvalidOperationException(
                $"Run '{runId}' is {run.Status}, so it cannot retry.");
        }

        if (_store.GetStepAttempts(runId).Count > 0)
        {
            throw new InvalidOperationException(
                $"Run '{runId}' already ran a step. Retry that step instead.");
        }

        _store.Transition(
            runId,
            WorkflowRunStatuses.Running,
            null,
            "run.retry_requested",
            new { scope = "run" });
        return _store.GetRun(runId)!;
    }

    /// <summary>Re-opens one failed step attempt and continues the run.</summary>
    public WorkflowRunRecord RetryStep(string runId, string stepId)
    {
        var run = _store.GetRun(runId)
            ?? throw new KeyNotFoundException($"Run '{runId}' was not found.");
        if (run.Status != WorkflowRunStatuses.Failed)
        {
            throw new InvalidOperationException(
                $"Run '{runId}' is {run.Status}, so it cannot retry a step.");
        }

        var step = _store.GetStep(runId, stepId)
            ?? throw new KeyNotFoundException(
                $"Step '{stepId}' of run '{runId}' was not found.");
        if (step.Status != WorkflowRunStatuses.Failed)
        {
            throw new InvalidOperationException(
                $"Step '{stepId}' of run '{runId}' is {step.Status}, so it cannot retry.");
        }

        _store.Transition(
            runId,
            WorkflowRunStatuses.Running,
            null,
            "run.retry_requested",
            new { scope = "step", stepId });
        return _store.GetRun(runId)!;
    }

    /// <summary>
    /// Marks an interrupted run for execution again. A run that another host
    /// owns, waits for approval or has finished cannot resume.
    /// </summary>
    /// <exception cref="KeyNotFoundException">The run is unknown.</exception>
    /// <exception cref="InvalidOperationException">The run cannot resume.</exception>
    public WorkflowRunRecord Resume(string runId)
    {
        var run = _store.GetRun(runId)
            ?? throw new KeyNotFoundException($"Run '{runId}' was not found.");
        if (run.Status == WorkflowRunStatuses.WaitingForApproval)
        {
            throw new InvalidOperationException(
                $"Run '{runId}' is waiting for approval, so it cannot resume.");
        }

        if (WorkflowRunStatuses.IsTerminal(run.Status))
        {
            throw new InvalidOperationException(
                $"Run '{runId}' is {run.Status}, so it cannot resume.");
        }

        // This host already runs it, so a resume would only no-op.
        if (_active.ContainsKey(runId))
        {
            throw new InvalidOperationException(
                $"Run '{runId}' is running on this host, so it cannot resume.");
        }

        // A live lease belongs to a host that is still working on the run.
        if (!_store.TryAcquireLease(runId, _ownerId, LeaseExpiry()))
        {
            throw new InvalidOperationException(
                $"Run '{runId}' is running on another host, so it cannot resume.");
        }

        _store.Transition(
            runId,
            WorkflowRunStatuses.Running,
            null,
            "run.resume_requested",
            new { });
        return _store.GetRun(runId)!;
    }

    /// <summary>Cancels a queued, running or waiting run.</summary>
    public bool Cancel(string runId)
    {
        var run = _store.GetRun(runId);
        if (run is null || WorkflowRunStatuses.IsTerminal(run.Status))
        {
            return false;
        }

        _store.Transition(runId, WorkflowRunStatuses.Cancelled, "cancelled", "run.cancelled", new { });
        return true;
    }

    /// <summary>Cancels a run only while it is still queued.</summary>
    public bool TryCancelQueued(string runId) => _store.TryCancelQueued(runId);

    /// <summary>Runs every queued or interrupted run. Waiting runs stay paused.</summary>
    public async Task ResumeAsync(CancellationToken cancellationToken = default)
    {
        foreach (var run in _store.ListResumableRuns())
        {
            await ExecuteAsync(run.RunId, cancellationToken).ConfigureAwait(false);
        }
    }

    /// <summary>
    /// Resumes now, then repeats. A lease left by a crashed host expires, and
    /// the next pass picks the run up. The token stops later passes; it does
    /// not cancel a run that is already executing. Store errors do not stop
    /// the sweep.
    /// </summary>
    public async Task ResumeLoopAsync(
        TimeSpan interval,
        CancellationToken cancellationToken = default)
    {
        if (interval <= TimeSpan.Zero)
        {
            throw new ArgumentOutOfRangeException(nameof(interval));
        }

        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                // A shutdown stops new passes, not an in-flight run.
                await ResumeAsync(CancellationToken.None).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
            catch (Exception exception)
            {
                // A store error must not stop later passes. Record one owned
                // warning so the loop failure is observable.
                TryRecordBackgroundOccurrence(
                    "host.resume-loop-failed",
                    DiagnosticSeverity.Warning,
                    DiagnosticCategory.Host,
                    "run.resume.loop",
                    $"Run resume loop failed: {exception.Message}",
                    traceId: Guid.NewGuid().ToString("N"),
                    runId: null,
                    exception,
                    retryable: true);
            }

            try
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                return;
            }
        }
    }

    private async Task ExecuteCoreAsync(
        string runId,
        string traceId,
        CancellationToken cancellationToken)
    {
        var run = _store.GetRun(runId)
            ?? throw new KeyNotFoundException($"Run '{runId}' was not found.");
        if (WorkflowRunStatuses.IsTerminal(run.Status))
        {
            return;
        }

        if (run.Status == WorkflowRunStatuses.WaitingForApproval)
        {
            return;
        }

        if (!_store.TryStart(runId, run.Status))
        {
            return;
        }

        var loaded = _loader.Load(run.ResolvedPackagePath);
        if (!loaded.IsValid || loaded.Package is null)
        {
            Fail(runId, loaded.Diagnostics.Select(diagnostic => diagnostic.Message).ToArray());
            return;
        }

        var package = loaded.Package;
        var inputs = JsonSerializer.Deserialize<Dictionary<string, JsonNode?>>(run.InputsJson, Json)
            ?? [];
        var session = new WorkflowRunSession(package, inputs, _loader.StepTypes);
        if (session.Diagnostics.Count > 0)
        {
            Fail(runId, session.Diagnostics, invalidInput: true);
            return;
        }

        IReadOnlyDictionary<string, string> runConnections;
        try
        {
            runConnections = ReadConnections(run.ConnectionsJson);
        }
        catch (JsonException exception)
        {
            const string message = "Run connection bindings are invalid.";
            var occurrence = CreateOccurrence(
                DiagnosticSeverity.Error,
                DiagnosticCategory.Workflow,
                DiagnosticSourceBoundary.HostConductor,
                "run.execute",
                message,
                "workflow.step-failed",
                traceId,
                run,
                step: null,
                attempt: null,
                exceptionType: exception.GetType().Name,
                exceptionStack: exception.StackTrace,
                retryable: false);
            Fail(runId, [message], occurrences: [occurrence]);
            return;
        }

        var skipped = new HashSet<string>(StringComparer.Ordinal);
        var runtimeCompatibilityChecked = false;
        try
        {
            for (var stepIndex = 0; stepIndex < session.Steps.Count; stepIndex++)
            {
                var step = session.Steps[stepIndex];
                cancellationToken.ThrowIfCancellationRequested();

            if (!_store.RenewLease(runId, _ownerId, LeaseExpiry()))
            {
                return;
            }

            // A cancel can arrive while an earlier step runs. Re-read the run at
            // every step boundary so a cancelled run never reports success.
            var current = _store.GetRun(runId);
            if (current is null || WorkflowRunStatuses.IsTerminal(current.Status))
            {
                return;
            }

            var completed = _store.GetStep(runId, step.Id);
            if (completed is not null && completed.Status == WorkflowRunStatuses.Skipped)
            {
                skipped.Add(step.Id);
                continue;
            }

            if (completed is not null && completed.Status == WorkflowRunStatuses.Succeeded)
            {
                var restored = ReadOutputs(completed.OutputsJson);
                var restoredDiagnostics = session.Accept(
                    step,
                    new WorkflowStepResponse(
                        WorkflowRunStatuses.Succeeded,
                        restored,
                        []));
                if (restoredDiagnostics.Count > 0)
                {
                    Fail(runId, restoredDiagnostics);
                    return;
                }

                await EnsureStepArtifactAsync(
                        runId,
                        step.Id,
                        completed.Attempt,
                        restored,
                        cancellationToken)
                    .ConfigureAwait(false);
                continue;
            }

            var skippedDependency = step.Dependencies()
                .FirstOrDefault(dependency => skipped.Contains(dependency));
            if (skippedDependency is not null)
            {
                Skip(
                    runId,
                    step,
                    $"Step '{skippedDependency}' was skipped, so this step was skipped.");
                skipped.Add(step.Id);
                continue;
            }

            if (step.When is not null)
            {
                if (!WorkflowWhenCondition.TryParse(step.When, out var condition, out var parseError))
                {
                    Fail(runId, [$"Step '{step.Id}' condition '{step.When}' {parseError}"]);
                    return;
                }

                if (!session.TryGetOutput(
                        condition!.SourceStep,
                        condition.SourceOutput,
                        out var sourceValue))
                {
                    Fail(
                        runId,
                        [$"Step '{step.Id}' condition reads missing output "
                            + $"'{condition.SourceStep}.{condition.SourceOutput}'."]);
                    return;
                }

                if (!condition.TryEvaluate(sourceValue, out var matches, out var conditionError))
                {
                    Fail(
                        runId,
                        [$"Step '{step.Id}' condition '{step.When}' cannot run: {conditionError}"]);
                    return;
                }

                if (!matches)
                {
                    Skip(runId, step, $"Condition '{step.When}' was false.");
                    skipped.Add(step.Id);
                    continue;
                }
            }

            if (step.TypeId == "human.approval" && step.TypeVersion == "1.0.0")
            {
                var approval = _store.GetApproval(runId, step.Id);
                if (approval is null || approval.Decision == "changes_requested")
                {
                    var dueInSeconds = ParseApprovalDueSeconds(step);
                    var dueTimeZone = step.Configuration.TryGetValue(
                            "dueTimeZone",
                            out var configuredTimeZone)
                        && !string.IsNullOrWhiteSpace(configuredTimeZone)
                            ? configuredTimeZone.Trim()
                            : null;
                    _store.OpenApprovalGate(
                        runId,
                        step.Id,
                        dueInSeconds,
                        dueTimeZone,
                        dueInSeconds is null
                            ? null
                            : ResolveApprovalTimeZone(run));
                    return;
                }

                if (approval.Decision == "rejected")
                {
                    _store.Transition(
                        runId,
                        WorkflowRunStatuses.Cancelled,
                        "approval.rejected",
                        "run.cancelled",
                        new { stepId = step.Id, reason = "approval.rejected" });
                    return;
                }

                var attempt = _store.NextAttempt(runId, step.Id);
                _store.StartStep(runId, step.Id, attempt);
                var decision = new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    [step.Outputs.FirstOrDefault()?.Name ?? "decision"] = new JsonObject
                    {
                        ["decision"] = approval.Decision,
                        ["actor"] = approval.Actor,
                        ["note"] = approval.Note,
                        ["decidedAt"] = approval.DecidedAt.ToString("O"),
                    },
                };
                var decisionDiagnostics = session.Accept(
                    step,
                    new WorkflowStepResponse(WorkflowRunStatuses.Succeeded, decision, []));
                if (decisionDiagnostics.Count > 0)
                {
                    _store.FinishStep(
                        runId,
                        step.Id,
                        attempt,
                        WorkflowRunStatuses.Failed,
                        decision,
                        decisionDiagnostics,
                        null,
                        null,
                        null);
                    Fail(runId, decisionDiagnostics);
                    return;
                }

                var approvalArtifact = WriteStepArtifactFile(runId, step.Id, attempt, decision);
                _store.FinishStepWithArtifact(
                    runId,
                    step.Id,
                    attempt,
                    WorkflowRunStatuses.Succeeded,
                    decision,
                    decisionDiagnostics,
                    null,
                    null,
                    null,
                    approvalArtifact);
                continue;
            }

            var pendingFeedback = _store.GetFeedback(runId, step.Id);
            var nextAttempt = _store.NextAttempt(runId, step.Id);
            var previewRequest = session.CreateRequest(
                step,
                runId,
                run.Provider,
                run.Model,
                pendingFeedback,
                projectId: run.ProjectId,
                traceId: traceId);
            var required = _loader.StepTypes.TryGet(step.TypeId, step.TypeVersion, out var type)
                ? type.Inputs
                    .Where(port => port.Required)
                    .Select(port => port.Name)
                    .ToHashSet(StringComparer.Ordinal)
                : [];
            var missing = previewRequest.Inputs
                .Where(pair => pair.Value is null && required.Contains(pair.Key))
                .Select(pair => pair.Key)
                .ToArray();
            if (missing.Length > 0)
            {
                Fail(
                    runId,
                    missing.Select(name =>
                        $"Step '{step.Id}' input '{name}' has no value.").ToArray(),
                    invalidInput: true);
                return;
            }

            string? selectedConnectionId = null;
            string? capabilityToken = null;
            if (!string.IsNullOrWhiteSpace(step.ServiceKind)
                || !string.IsNullOrWhiteSpace(step.Operation))
            {
                if (string.IsNullOrWhiteSpace(step.ServiceKind)
                    || string.IsNullOrWhiteSpace(step.Operation)
                    || !runConnections.TryGetValue(
                        step.ServiceKind ?? string.Empty,
                        out var boundConnection))
                {
                    var refusal = $"workflow_connection_binding_missing: Step '{step.Id}' declares service kind '{step.ServiceKind}' operation '{step.Operation}' but no resolved connection binding is available.";
                    RecordRefusedAttempt(
                        runId,
                        step,
                        nextAttempt,
                        null,
                        refusal,
                        CreateStepOccurrence(
                            run,
                            step,
                            nextAttempt,
                            traceId,
                            "workflow.connection-binding-missing",
                            refusal,
                            retryable: false));
                    Fail(runId, [refusal]);
                    return;
                }

                selectedConnectionId = boundConnection;
                if (_connectionAuthorizer is null)
                {
                    var refusal = $"workflow_connection_authorizer_missing: Step '{step.Id}' needs a connection authorizer for service kind '{step.ServiceKind}' operation '{step.Operation}'.";
                    RecordRefusedAttempt(
                        runId,
                        step,
                        nextAttempt,
                        selectedConnectionId,
                        refusal,
                        CreateStepOccurrence(
                            run,
                            step,
                            nextAttempt,
                            traceId,
                            "workflow.connection-authorizer-missing",
                            refusal,
                            retryable: false));
                    Fail(runId, [refusal]);
                    return;
                }

                WorkflowStepAuthorizationResult authorization;
                try
                {
                    authorization = await _connectionAuthorizer.AuthorizeAsync(
                            new WorkflowStepAuthorizationRequest(
                                runId,
                                step.Id,
                                nextAttempt,
                                run.ProjectId ?? string.Empty,
                                step.ServiceKind!,
                                step.Operation!,
                                selectedConnectionId,
                                _stepTimeout),
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _store.StartStep(
                        runId,
                        step.Id,
                        nextAttempt,
                        step.ServiceKind,
                        selectedConnectionId,
                        step.Operation);
                    _store.FinishStep(
                        runId,
                        step.Id,
                        nextAttempt,
                        WorkflowRunStatuses.Cancelled,
                        null,
                        ["The run was cancelled."],
                        null,
                        null,
                        null);
                    _store.Transition(
                        runId,
                        WorkflowRunStatuses.Cancelled,
                        "cancelled",
                        "run.cancelled",
                        new { stepId = step.Id });
                    throw;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    var refusal = $"Step '{step.Id}' was refused before dispatch: {exception.Message}";
                    RecordRefusedAttempt(
                        runId,
                        step,
                        nextAttempt,
                        selectedConnectionId,
                        refusal,
                        CreateStepOccurrence(
                            run,
                            step,
                            nextAttempt,
                            traceId,
                            "workflow.connection-authorization-failed",
                            refusal,
                            connectionId: selectedConnectionId,
                            exceptionType: exception.GetType().Name,
                            exceptionStack: exception.StackTrace,
                            retryable: false));
                    Fail(runId, [refusal]);
                    return;
                }

                if (!string.Equals(
                        authorization.ConnectionId,
                        selectedConnectionId,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        authorization.ServiceKind,
                        step.ServiceKind,
                        StringComparison.Ordinal)
                    || !string.Equals(
                        authorization.Operation,
                        step.Operation,
                        StringComparison.Ordinal)
                    || string.IsNullOrWhiteSpace(authorization.CapabilityToken))
                {
                    var refusal = $"workflow_connection_authorization_mismatch: Step '{step.Id}' authorization did not match the resolved connection.";
                    RecordRefusedAttempt(
                        runId,
                        step,
                        nextAttempt,
                        selectedConnectionId,
                        refusal,
                        CreateStepOccurrence(
                            run,
                            step,
                            nextAttempt,
                            traceId,
                            "workflow.connection-authorization-mismatch",
                            refusal,
                            connectionId: selectedConnectionId,
                            retryable: false));
                    Fail(runId, [refusal]);
                    return;
                }

                capabilityToken = authorization.CapabilityToken;
            }

            var request = session.CreateRequest(
                step,
                runId,
                run.Provider,
                run.Model,
                pendingFeedback,
                selectedConnectionId,
                capabilityToken,
                nextAttempt,
                run.ProjectId,
                traceId);
            IHostWorkflowStepHandler? hostHandler = null;
            if (_hostSteps is not null
                && _hostSteps.TryGet(step.TypeId, step.TypeVersion, out var resolvedHandler))
            {
                hostHandler = resolvedHandler;
            }

            if (hostHandler is null
                && !WorkflowModelEvaluator.IsModelValidationStep(step)
                && !runtimeCompatibilityChecked
                && _runtime is IWorkflowRuntimeCompatibility compatibilityProbe)
            {
                runtimeCompatibilityChecked = true;
                var compatibility = await compatibilityProbe
                    .CheckCompatibilityAsync(cancellationToken)
                    .ConfigureAwait(false);
                if (!compatibility.Compatible)
                {
                    var message = "The workflow runtime cannot accept workflow steps: "
                        + (compatibility.Detail ?? "compatibility check failed.");
                    var occurrence = CreateStepOccurrence(
                        run,
                        step,
                        nextAttempt,
                        traceId,
                        "host.runtime-incompatible",
                        message,
                        retryable: false);
                    Fail(runId, [message], occurrences: [occurrence]);
                    return;
                }
            }

            _store.StartStep(
                runId,
                step.Id,
                nextAttempt,
                step.ServiceKind,
                selectedConnectionId,
                step.Operation);
            WorkflowStepResponse response;
            IReadOnlyList<ErrorOccurrence> responseOccurrences;
            if (hostHandler is not null)
            {
                try
                {
                    var result = await hostHandler.ExecuteAsync(
                            new HostWorkflowStepContext(
                                runId,
                                package.Id,
                                package.Version,
                                step.Id,
                                nextAttempt,
                                run.OrganizationId,
                                run.ProjectId,
                                run.InitiatedByUserId,
                                run.ExecutingServiceIdentityId,
                                run.ExecutingAgentId,
                                DateTimeOffset.UtcNow,
                                traceId),
                            request.Configuration,
                            request.Inputs,
                            cancellationToken)
                        .ConfigureAwait(false);
                    var outputs = result.Outputs
                        ?? new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
                    if (result.Succeeded)
                    {
                        response = new WorkflowStepResponse(
                            WorkflowRunStatuses.Succeeded,
                            outputs,
                            result.Diagnostics ?? []);
                        responseOccurrences = [];
                    }
                    else
                    {
                        var failure = result.Diagnostics.Count == 0
                            ? [$"Step '{step.Id}' failed."]
                            : result.Diagnostics;
                        response = new WorkflowStepResponse(
                            WorkflowRunStatuses.Failed,
                            outputs,
                            failure);
                        responseOccurrences = [
                            CreateStepOccurrence(
                                run,
                                step,
                                nextAttempt,
                                traceId,
                                SafeHostErrorCode(result.ErrorCode),
                                failure[0],
                                retryable: false),
                        ];
                    }
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _store.FinishStep(
                        runId,
                        step.Id,
                        nextAttempt,
                        WorkflowRunStatuses.Cancelled,
                        null,
                        ["The run was cancelled."],
                        null,
                        null,
                        null);
                    _store.Transition(
                        runId,
                        WorkflowRunStatuses.Cancelled,
                        "cancelled",
                        "run.cancelled",
                        new { stepId = step.Id });
                    throw;
                }
                catch (Exception)
                {
                    const string message = "The host-owned workflow step failed.";
                    response = new WorkflowStepResponse(
                        WorkflowRunStatuses.Failed,
                        new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                        [message]);
                    responseOccurrences = [
                        CreateStepOccurrence(
                            run,
                            step,
                            nextAttempt,
                            traceId,
                            "host.step-failed",
                            message,
                            retryable: false),
                    ];
                }
            }
            else if (WorkflowModelEvaluator.IsModelValidationStep(step))
            {
                response = WorkflowModelEvaluator.Evaluate(package, step, request);
                // Model validation failures are expected business outcomes.
                responseOccurrences = ConvertStepResponseOccurrences(
                    run,
                    step,
                    nextAttempt,
                    traceId,
                    response,
                    createWrapper: false);
            }
            else
            {
                try
                {
                    response = await _runtime.ExecuteAsync(request, cancellationToken)
                        .ConfigureAwait(false);
                    responseOccurrences = ConvertStepResponseOccurrences(
                        run,
                        step,
                        nextAttempt,
                        traceId,
                        response);
                }
                catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
                {
                    _store.FinishStep(
                        runId,
                        step.Id,
                        nextAttempt,
                        WorkflowRunStatuses.Cancelled,
                        null,
                        ["The run was cancelled."],
                        null,
                        null,
                        null);
                    _store.Transition(
                        runId,
                        WorkflowRunStatuses.Cancelled,
                        "cancelled",
                        "run.cancelled",
                        new { stepId = step.Id });
                    throw;
                }
                catch (Exception exception) when (exception is not OperationCanceledException)
                {
                    response = new WorkflowStepResponse(
                        WorkflowRunStatuses.Failed,
                        new Dictionary<string, JsonNode?>(StringComparer.Ordinal),
                        [exception.Message]);
                    responseOccurrences = [
                        CreateRuntimeFailureOccurrence(
                            run,
                            step,
                            nextAttempt,
                            traceId,
                            exception)];
                }
            }

            if (!_store.RenewLease(runId, _ownerId, LeaseExpiry()))
            {
                // Another host owns the run now, so this result is not recorded.
                _store.FinishStep(
                    runId,
                    step.Id,
                    nextAttempt,
                    WorkflowRunStatuses.Cancelled,
                    null,
                    ["The host lost its lease."],
                    null,
                    null,
                    null);
                return;
            }

            if (response.Succeeded
                && response.Evaluation is null
                && string.Equals(step.TypeId, "evaluate", StringComparison.Ordinal)
                && string.Equals(step.TypeVersion, "1.0.0", StringComparison.Ordinal))
            {
                var failure = new[] { $"Step '{step.Id}' returned no evaluation result." };
                var occurrences = new List<ErrorOccurrence>(responseOccurrences)
                {
                    CreateStepOccurrence(
                        run,
                        step,
                        nextAttempt,
                        traceId,
                        "workflow.step-failed",
                        failure[0],
                        retryable: false),
                };
                _store.FinishStep(
                    runId,
                    step.Id,
                    nextAttempt,
                    WorkflowRunStatuses.Failed,
                    response.Outputs,
                    failure,
                    response.Provider,
                    response.Model,
                    response.RequestId,
                    occurrences: occurrences);
                Fail(runId, failure);
                return;
            }

            if (response.Succeeded && response.Evaluation is not null)
            {
                if (HandleEvaluationResponse(
                    runId,
                    session,
                    step,
                    nextAttempt,
                    response,
                    responseOccurrences,
                    skipped,
                    ref stepIndex))
                {
                    return;
                }

                continue;
            }

            if (!response.Succeeded)
            {
                var failure = response.Diagnostics.Count == 0
                    ? [$"Step '{step.Id}' failed."]
                    : response.Diagnostics;
                _store.FinishStep(
                    runId,
                    step.Id,
                    nextAttempt,
                    WorkflowRunStatuses.Failed,
                    response.Outputs,
                    failure,
                    response.Provider,
                    response.Model,
                    response.RequestId,
                    occurrences: responseOccurrences);
                Fail(runId, failure);
                return;
            }

            var diagnostics = session.Accept(step, response);
            if (diagnostics.Count > 0)
            {
                _store.FinishStep(
                    runId,
                    step.Id,
                    nextAttempt,
                    WorkflowRunStatuses.Failed,
                    response.Outputs,
                    diagnostics,
                    response.Provider,
                    response.Model,
                    response.RequestId,
                    occurrences: responseOccurrences);
                Fail(runId, diagnostics);
                return;
            }

            if (step.Outputs.Count == 0)
            {
                _store.FinishStep(
                    runId,
                    step.Id,
                    nextAttempt,
                    WorkflowRunStatuses.Succeeded,
                    response.Outputs,
                    response.Diagnostics,
                    response.Provider,
                    response.Model,
                    response.RequestId,
                    occurrences: responseOccurrences);
                continue;
            }

            // The artifact files must exist before the step is marked succeeded,
            // and the artifact rows land in the same transaction as that mark.
            var stepDiagnostics = response.Diagnostics.ToList();
            var artifact = WriteStepArtifactFile(runId, step.Id, nextAttempt, response.Outputs);
            var binaryArtifacts = await _binaryArtifacts.PrepareAsync(
                    runId,
                    step.Id,
                    nextAttempt,
                    response.Outputs,
                    stepDiagnostics,
                    skipRecorded: false,
                    cancellationToken)
                .ConfigureAwait(false);
            _store.FinishStepWithArtifact(
                runId,
                step.Id,
                nextAttempt,
                WorkflowRunStatuses.Succeeded,
                response.Outputs,
                // A successful step may carry notes, such as an SVG rewrite.
                stepDiagnostics,
                response.Provider,
                response.Model,
                response.RequestId,
                artifact,
                additionalArtifacts: binaryArtifacts,
                occurrences: responseOccurrences);
        }

            if (!_store.RenewLease(runId, _ownerId, LeaseExpiry()))
            {
                return;
            }

            var last = _store.GetRun(runId);
            if (last is null || WorkflowRunStatuses.IsTerminal(last.Status))
            {
                return;
            }

            _store.Transition(runId, WorkflowRunStatuses.Succeeded, null, "run.succeeded", new { });
        }
        catch (OperationCanceledException)
        {
            // The token can fire between steps. Record the cancellation so the
            // store never disagrees with the exit code.
            var cancelled = _store.GetRun(runId);
            if (cancelled is not null && !WorkflowRunStatuses.IsTerminal(cancelled.Status))
            {
                _store.Transition(
                    runId,
                    WorkflowRunStatuses.Cancelled,
                    "cancelled",
                    "run.cancelled",
                    new { });
            }

            throw;
        }
    }

    /// <summary>
    /// Records a successful evaluation or routes a failed one to its retry
    /// target. Returns true when the run must stop, and false when the loop
    /// continues from the current or rewound step index.
    /// </summary>
    private bool HandleEvaluationResponse(
        string runId,
        WorkflowRunSession session,
        WorkflowStepDefinition step,
        int nextAttempt,
        WorkflowStepResponse response,
        IReadOnlyList<ErrorOccurrence> responseOccurrences,
        HashSet<string> skipped,
        ref int stepIndex)
    {
        var evaluation = response.Evaluation!;
        if (evaluation.Passed)
        {
            var evaluationDiagnostics = session.Accept(step, response);
            if (evaluationDiagnostics.Count > 0)
            {
                _store.FinishStep(
                    runId,
                    step.Id,
                    nextAttempt,
                    WorkflowRunStatuses.Failed,
                    response.Outputs,
                    evaluationDiagnostics,
                    response.Provider,
                    response.Model,
                    response.RequestId,
                    evaluation,
                    occurrences: responseOccurrences);
                Fail(runId, evaluationDiagnostics);
                return true;
            }

            if (step.Outputs.Count == 0)
            {
                _store.FinishStep(
                    runId,
                    step.Id,
                    nextAttempt,
                    WorkflowRunStatuses.Succeeded,
                    response.Outputs,
                    evaluationDiagnostics,
                    response.Provider,
                    response.Model,
                    response.RequestId,
                    evaluation,
                    occurrences: responseOccurrences);
            }
            else
            {
                var evaluationArtifact = WriteStepArtifactFile(
                    runId,
                    step.Id,
                    nextAttempt,
                    response.Outputs);
                _store.FinishStepWithArtifact(
                    runId,
                    step.Id,
                    nextAttempt,
                    WorkflowRunStatuses.Succeeded,
                    response.Outputs,
                    evaluationDiagnostics,
                    response.Provider,
                    response.Model,
                    response.RequestId,
                    evaluationArtifact,
                    evaluation,
                    occurrences: responseOccurrences);
            }

            skipped.Remove(step.Id);
            return false;
        }

        var failedConditions = evaluation.Conditions
            .Where(condition => !condition.Passed)
            .ToArray();
        var failureMessages = failedConditions.Length == 0
            ? new[] { evaluation.Summary }
            : failedConditions
                .Select(condition =>
                    $"Condition '{condition.Id}' failed: {condition.Explanation}")
                .ToArray();
        var retryStep = step.Configuration.TryGetValue("retryStep", out var rawRetry)
            && !string.IsNullOrWhiteSpace(rawRetry)
                ? rawRetry.Trim()
                : null;
        var maxRetries = step.Configuration.TryGetValue("maxRetries", out var rawMax)
            && int.TryParse(
                rawMax,
                System.Globalization.NumberStyles.Integer,
                System.Globalization.CultureInfo.InvariantCulture,
                out var parsedMax)
                ? parsedMax
                : 0;
        var retriesUsed = _store.GetEvaluationRetryCount(runId, step.Id);
        var targetIndex = retryStep is null
            ? -1
            : FindStepIndex(session, retryStep);
        var resetSteps = retryStep is null || targetIndex < 0
            ? Array.Empty<string>()
            : ResetStepsForEvaluation(session, retryStep);
        var retrying = retryStep is not null
            && targetIndex >= 0
            && maxRetries > 0
            && retriesUsed < maxRetries
            && resetSteps.Length > 0;
        // Evaluation failures are business outcomes. Keep only recoverable
        // warning occurrences that the runtime reported for underlying calls.
        var warningOccurrences = responseOccurrences
            .Where(occurrence => occurrence.Severity == DiagnosticSeverity.Warning)
            .ToArray();
        if (retrying)
        {
            var feedback = new WorkflowEvaluationFeedback(
                step.Id,
                nextAttempt,
                evaluation.Passed,
                evaluation.Summary,
                evaluation.Conditions);
            _store.FinishFailedEvaluation(
                runId,
                step.Id,
                nextAttempt,
                response.Outputs,
                failureMessages,
                response.Provider,
                response.Model,
                response.RequestId,
                evaluation,
                retryStep,
                retriesUsed,
                maxRetries,
                resetSteps,
                retrying: true,
                feedback,
                runError: null,
                occurrences: warningOccurrences);
            foreach (var resetStep in resetSteps)
            {
                skipped.Remove(resetStep);
            }

            stepIndex = targetIndex - 1;
            return false;
        }

        var terminalDiagnostics = new List<string>
        {
            $"Step '{step.Id}' evaluation failed after {nextAttempt} attempt(s) "
                + $"(maxRetries {maxRetries}): {evaluation.Summary}",
        };
        terminalDiagnostics.AddRange(failureMessages);
        _store.FinishFailedEvaluation(
            runId,
            step.Id,
            nextAttempt,
            response.Outputs,
            terminalDiagnostics,
            response.Provider,
            response.Model,
            response.RequestId,
            evaluation,
            retryStep,
            retriesUsed,
            maxRetries,
            Array.Empty<string>(),
            retrying: false,
            feedback: null,
            runError: terminalDiagnostics[0],
            occurrences: warningOccurrences);
        return true;
    }

    /// <summary>Repairs a succeeded step whose artifacts were never recorded.</summary>
    private async Task EnsureStepArtifactAsync(
        string runId,
        string stepId,
        int attempt,
        IReadOnlyDictionary<string, JsonNode?> outputs,
        CancellationToken cancellationToken)
    {
        if (outputs.Count == 0)
        {
            return;
        }

        var recorded = _store.HasArtifact(runId, stepId, attempt, string.Empty);
        var artifact = WriteStepArtifactFile(runId, stepId, attempt, outputs);
        if (!recorded)
        {
            _store.AddArtifact(artifact);
        }

        var diagnostics = new List<string>();
        var binaries = await _binaryArtifacts.PrepareAsync(
                runId,
                stepId,
                attempt,
                outputs,
                diagnostics,
                skipRecorded: true,
                cancellationToken)
            .ConfigureAwait(false);
        foreach (var binary in binaries)
        {
            if (!_store.HasArtifact(runId, stepId, attempt, binary.Slot))
            {
                _store.AddArtifact(binary);
            }
        }
    }

    private WorkflowArtifactRecord WriteStepArtifactFile(
        string runId,
        string stepId,
        int attempt,
        IReadOnlyDictionary<string, JsonNode?> outputs)
    {
        var json = JsonSerializer.Serialize(outputs, Json);
        var bytes = Encoding.UTF8.GetBytes(json);
        var artifactId = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var run = _store.GetRun(runId);
        var relativePath = _store.WriteArtifactContent(
            run?.OrganizationId,
            run?.ProjectId,
            artifactId,
            ".json",
            bytes,
            "application/json");

        return new WorkflowArtifactRecord(
            runId,
            stepId,
            attempt,
            artifactId,
            "application/json",
            relativePath,
            bytes.LongLength,
            $"step:{stepId}#{attempt}",
            DateTimeOffset.UtcNow);
    }

    /// <summary>Writes the project artifact manifest once, after the run stops.</summary>
    private void WriteManifest(string runId)
    {
        var projectId = _store.GetRun(runId)?.ProjectId;
        if (projectId is not null)
        {
            ProjectStorage.WriteManifest(_store.DatabasePath, projectId);
        }
    }

    private WorkflowStepDefinition? PendingApprovalStep(WorkflowRunRecord run)
    {
        var session = SessionOf(run);
        if (session is null)
        {
            return null;
        }

        foreach (var step in session.Steps.Where(IsApprovalStep))
        {
            if (_store.GetStep(run.RunId, step.Id)?.Status == WorkflowRunStatuses.Skipped)
            {
                continue;
            }

            var approval = _store.GetApproval(run.RunId, step.Id);
            if (approval is null || approval.Decision == "changes_requested")
            {
                return step;
            }
        }

        return null;
    }

    private static int FindStepIndex(WorkflowRunSession session, string stepId)
    {
        for (var candidateIndex = 0;
            candidateIndex < session.Steps.Count;
            candidateIndex++)
        {
            if (string.Equals(
                session.Steps[candidateIndex].Id,
                stepId,
                StringComparison.Ordinal))
            {
                return candidateIndex;
            }
        }

        return -1;
    }

    /// <summary>
    /// The steps an evaluation retry must run again: the configured retry step
    /// and every step that depends on it, in dependency order.
    /// </summary>
    private static string[] ResetStepsForEvaluation(WorkflowRunSession session, string retryStepId)
    {
        var reset = new HashSet<string>(StringComparer.Ordinal) { retryStepId };
        var ordered = new List<string>();
        foreach (var step in session.Steps)
        {
            if (reset.Contains(step.Id))
            {
                ordered.Add(step.Id);
            }
            else if (step.Dependencies().Any(reset.Contains))
            {
                reset.Add(step.Id);
                ordered.Add(step.Id);
            }
        }

        return [.. ordered];
    }

    /// <summary>
    /// The steps a change request must run again: the named revision step and
    /// every step that depends on it, in dependency order.
    /// </summary>
    private string[] ResetSteps(WorkflowRunRecord run, string approvalStepId, string reviseStepId)
    {
        var session = SessionOf(run)
            ?? throw new InvalidOperationException(
                $"Package '{run.ResolvedPackagePath}' no longer loads, so the change request cannot resume a step.");
        if (!session.Steps.Any(step => string.Equals(step.Id, reviseStepId, StringComparison.Ordinal)))
        {
            throw new InvalidOperationException(
                $"Package '{run.WorkflowId}' has no step '{reviseStepId}'.");
        }

        if (!DependsOn(session, approvalStepId, reviseStepId))
        {
            throw new InvalidOperationException(
                $"Step '{approvalStepId}' does not depend on '{reviseStepId}', "
                + "so a change request has nothing to resume.");
        }

        var reset = new HashSet<string>(StringComparer.Ordinal) { reviseStepId };
        var ordered = new List<string>();
        foreach (var step in session.Steps)
        {
            if (reset.Contains(step.Id))
            {
                ordered.Add(step.Id);
            }
            else if (step.Dependencies().Any(reset.Contains))
            {
                reset.Add(step.Id);
                ordered.Add(step.Id);
            }
        }

        return [.. ordered];
    }

    private static int? ParseApprovalDueSeconds(WorkflowStepDefinition step)
    {
        if (!step.Configuration.TryGetValue("dueInSeconds", out var raw)
            || string.IsNullOrWhiteSpace(raw))
        {
            return null;
        }

        if (!int.TryParse(
                raw.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var seconds)
            || seconds is < WorkflowRunStore.MinimumApprovalDueSeconds
                or > WorkflowRunStore.MaximumApprovalDueSeconds)
        {
            throw new InvalidOperationException(
                $"Step '{step.Id}' has an invalid 'dueInSeconds' configuration.");
        }

        return seconds;
    }

    private string? ResolveApprovalTimeZone(WorkflowRunRecord run)
    {
        try
        {
            return _approvalTimeZoneResolver?.Invoke(
                run.OrganizationId,
                run.ProjectId);
        }
        catch (Exception)
        {
            // A missing host time-zone lookup falls back to UTC at gate open.
            return null;
        }
    }

    /// <summary>True when one step depends on another, directly or through other steps.</summary>
    private static bool DependsOn(
        WorkflowRunSession session,
        string stepId,
        string ancestorId)
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var pending = new Queue<string>();
        pending.Enqueue(stepId);
        while (pending.Count > 0)
        {
            var id = pending.Dequeue();
            var current = session.Steps.FirstOrDefault(step =>
                string.Equals(step.Id, id, StringComparison.Ordinal));
            if (current is null)
            {
                continue;
            }

            foreach (var dependency in current.Dependencies())
            {
                if (string.Equals(dependency, ancestorId, StringComparison.Ordinal))
                {
                    return true;
                }

                if (seen.Add(dependency))
                {
                    pending.Enqueue(dependency);
                }
            }
        }

        return false;
    }

    private WorkflowRunSession? SessionOf(WorkflowRunRecord run)
    {
        var loaded = _loader.Load(run.ResolvedPackagePath);
        if (!loaded.IsValid || loaded.Package is null)
        {
            return null;
        }

        var inputs = JsonSerializer.Deserialize<Dictionary<string, JsonNode?>>(run.InputsJson, Json)
            ?? [];
        return new WorkflowRunSession(loaded.Package, inputs, _loader.StepTypes);
    }

    private static bool IsApprovalStep(WorkflowStepDefinition step) =>
        step.TypeId == "human.approval" && step.TypeVersion == "1.0.0";

    private static bool AllowsChanges(WorkflowStepDefinition step) =>
        !step.Configuration.TryGetValue("allowChanges", out var value)
        || !bool.TryParse(value, out var allowed)
        || allowed;

    private void Skip(string runId, WorkflowStepDefinition step, string reason)
    {
        var attempt = _store.NextAttempt(runId, step.Id);
        _store.SkipStep(runId, step.Id, attempt, reason);
    }

    private void Fail(
        string runId,
        IReadOnlyList<string> diagnostics,
        bool invalidInput = false,
        IReadOnlyList<ErrorOccurrence>? occurrences = null)
    {
        _store.Transition(
            runId,
            WorkflowRunStatuses.Failed,
            diagnostics.Count == 0 ? "failed" : diagnostics[0],
            "run.failed",
            new { diagnostics, invalidInput },
            occurrences);
    }

    private void RecordRefusedAttempt(
        string runId,
        WorkflowStepDefinition step,
        int attempt,
        string? connectionId,
        string diagnostic,
        ErrorOccurrence? occurrence = null)
    {
        _store.StartStep(
            runId,
            step.Id,
            attempt,
            step.ServiceKind,
            connectionId,
            step.Operation);
        _store.FinishStep(
            runId,
            step.Id,
            attempt,
            WorkflowRunStatuses.Failed,
            null,
            [diagnostic],
            null,
            null,
            null,
            evaluation: null,
            occurrences: occurrence is null ? null : [occurrence]);
    }

    private static IReadOnlyList<ErrorOccurrence> ConvertStepResponseOccurrences(
        WorkflowRunRecord run,
        WorkflowStepDefinition step,
        int attempt,
        string traceId,
        WorkflowStepResponse response,
        bool createWrapper = true)
    {
        var occurrences = new List<ErrorOccurrence>();
        foreach (var diagnosticEvent in response.DiagnosticEvents ?? [])
        {
            if (diagnosticEvent is null
                || diagnosticEvent.Severity == DiagnosticSeverity.Debug)
            {
                continue;
            }

            try
            {
                occurrences.Add(diagnosticEvent.ToOccurrence());
            }
            catch (Exception)
            {
                // A malformed runtime event must not break the step result. If
                // no valid runtime occurrence remains on failure, the host
                // wrapper below owns the failure instead.
            }
        }

        if (createWrapper && !response.Succeeded && occurrences.Count == 0)
        {
            var message = response.Diagnostics.Count == 0
                ? $"Step '{step.Id}' failed."
                : response.Diagnostics[0];
            occurrences.Add(CreateStepOccurrence(
                run,
                step,
                attempt,
                traceId,
                "workflow.step-failed",
                message,
                retryable: false));
        }

        return occurrences;
    }

    private static ErrorOccurrence CreateRuntimeFailureOccurrence(
        WorkflowRunRecord run,
        WorkflowStepDefinition step,
        int attempt,
        string traceId,
        Exception exception)
    {
        var code = exception switch
        {
            TimeoutException or TaskCanceledException => "host.runtime-timeout",
            JsonException or InvalidDataException => "host.runtime-invalid-response",
            _ => "host.runtime-unreachable",
        };
        return CreateOccurrence(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Inference,
            DiagnosticSourceBoundary.HostConductor,
            "workflow.step.execute",
            exception.Message,
            code,
            traceId,
            run,
            step,
            attempt,
            exceptionType: exception.GetType().Name,
            exceptionStack: exception.StackTrace,
            retryable: false);
    }

    private static ErrorOccurrence CreateStepOccurrence(
        WorkflowRunRecord run,
        WorkflowStepDefinition step,
        int attempt,
        string traceId,
        string code,
        string message,
        string? connectionId = null,
        string? exceptionType = null,
        string? exceptionStack = null,
        bool? retryable = null) =>
        CreateOccurrence(
            DiagnosticSeverity.Error,
            DiagnosticCategory.Workflow,
            DiagnosticSourceBoundary.HostConductor,
            "workflow.step.execute",
            message,
            code,
            traceId,
            run,
            step,
            attempt,
            connectionId,
            exceptionType,
            exceptionStack,
            retryable);

    private static ErrorOccurrence CreateOccurrence(
        DiagnosticSeverity severity,
        DiagnosticCategory category,
        DiagnosticSourceBoundary boundary,
        string operation,
        string message,
        string code,
        string? traceId,
        WorkflowRunRecord? run,
        WorkflowStepDefinition? step,
        int? attempt,
        string? connectionId = null,
        string? exceptionType = null,
        string? exceptionStack = null,
        bool? retryable = null)
    {
        try
        {
            return DiagnosticFactory.CreateEvent(
                severity,
                category,
                boundary,
                operation,
                message,
                code: code,
                traceId: CleanIdentifier(traceId),
                runId: CleanIdentifier(run?.RunId),
                stepId: CleanIdentifier(step?.Id),
                attempt: attempt,
                projectId: CleanIdentifier(run?.ProjectId),
                workflowId: CleanIdentifier(run?.WorkflowId),
                workflowVersion: CleanIdentifier(run?.WorkflowVersion),
                providerId: CleanIdentifier(run?.Provider),
                connectionId: CleanIdentifier(connectionId),
                retryable: retryable,
                exceptionType: severity == DiagnosticSeverity.Warning ? null : exceptionType,
                exceptionStack: severity == DiagnosticSeverity.Warning ? null : exceptionStack)
                .ToOccurrence();
        }
        catch (Exception)
        {
            try
            {
                return DiagnosticFactory.CreateEvent(
                    severity,
                    category,
                    boundary,
                    operation,
                    message,
                    code: code,
                    traceId: CleanIdentifier(traceId),
                    retryable: retryable).ToOccurrence();
            }
            catch (Exception)
            {
                return DiagnosticFactory.CreateEvent(
                    DiagnosticSeverity.Warning,
                    DiagnosticCategory.Host,
                    DiagnosticSourceBoundary.HostConductor,
                    "diagnostics.record",
                    "A diagnostic occurrence could not be created with full context.",
                    code: "host.background-failure").ToOccurrence();
            }
        }
    }

    private void TryRecordBackgroundOccurrence(
        string code,
        DiagnosticSeverity severity,
        DiagnosticCategory category,
        string operation,
        string message,
        string? traceId,
        string? runId,
        Exception exception,
        bool? retryable = null)
    {
        try
        {
            var diagnosticEvent = DiagnosticFactory.CreateEvent(
                severity,
                category,
                DiagnosticSourceBoundary.HostConductor,
                operation,
                message,
                code: code,
                traceId: CleanIdentifier(traceId),
                runId: CleanIdentifier(runId),
                retryable: retryable,
                exceptionType: severity == DiagnosticSeverity.Warning
                    ? null
                    : exception.GetType().Name,
                exceptionStack: severity == DiagnosticSeverity.Warning
                    ? null
                    : exception.StackTrace);
            _store.InsertDiagnosticOccurrence(diagnosticEvent.ToOccurrence());
        }
        catch (Exception)
        {
            // A diagnostic write must never break a background operation.
        }
    }

    private static string SafeHostErrorCode(string? code)
    {
        if (string.IsNullOrWhiteSpace(code)
            || code.Length > 64
            || !code.All(character =>
                char.IsLetterOrDigit(character)
                || character is '.' or '-' or '_'))
        {
            return "host.step-failed";
        }

        return code;
    }

    private static string? CleanIdentifier(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var trimmed = value.Trim();
        return trimmed.Length <= DiagnosticContract.MaxIdentifierLength
            ? trimmed
            : trimmed[..DiagnosticContract.MaxIdentifierLength];
    }

    private static IReadOnlyDictionary<string, string> ReadConnections(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, string>(StringComparer.Ordinal);
        }

        var connections = JsonSerializer.Deserialize<Dictionary<string, string>>(json, Json);
        if (connections is null
            || connections.Any(pair =>
                string.IsNullOrWhiteSpace(pair.Key)
                || string.IsNullOrWhiteSpace(pair.Value)))
        {
            throw new JsonException("Run connection bindings are invalid.");
        }

        return new Dictionary<string, string>(connections, StringComparer.Ordinal);
    }

    private static IReadOnlyDictionary<string, JsonNode?> ReadOutputs(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        }

        return JsonSerializer.Deserialize<Dictionary<string, JsonNode?>>(json, Json)
            ?? new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
    }
}
