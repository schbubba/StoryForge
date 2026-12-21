using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Extensions.Logging;
using StoryForge.App.Security;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Batches;

/// <summary>
/// Starts, reads and cancels batches of runs. A batch is a group of child runs
/// that share one workflow; the run store stays the only writer of run rows.
/// </summary>
internal sealed class BatchService
{
    private const int MaxItems = 100;

    private readonly BatchStore _store;
    private readonly WorkflowRunApi _runs;
    private readonly WorkflowCatalog _catalog;
    private readonly IProjectStore _projects;
    private readonly bool _autoRun;
    private readonly ILogger? _logger;

    public BatchService(
        BatchStore store,
        WorkflowRunApi runs,
        WorkflowPackageLoader loader,
        IProjectStore projects,
        string workflowsDirectory,
        string dataDirectory,
        bool autoRun = true,
        ILogger? logger = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentNullException.ThrowIfNull(loader);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        _store = store;
        _runs = runs;
        _catalog = new WorkflowCatalog(workflowsDirectory, dataDirectory, loader);
        _projects = projects;
        _autoRun = autoRun;
        _logger = logger;
    }

    /// <summary>Starts every child run and returns the new batch.</summary>
    /// <exception cref="ArgumentException">The request is invalid.</exception>
    /// <exception cref="KeyNotFoundException">The project or workflow is unknown.</exception>
    /// <exception cref="InvalidOperationException">The project is archived.</exception>
    public async Task<BatchDetailDto> CreateAsync(
        BatchCreateRequestDto request,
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
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.ProjectId))
        {
            throw new ArgumentException("A projectId is required.");
        }

        if (string.IsNullOrWhiteSpace(request.WorkflowId)
            || string.IsNullOrWhiteSpace(request.Version))
        {
            throw new ArgumentException("A workflowId and version are required.");
        }

        var items = request.Items ?? [];
        if (items.Count == 0)
        {
            throw new ArgumentException("A batch needs at least one item.");
        }

        if (items.Count > MaxItems)
        {
            throw new ArgumentException($"A batch holds at most {MaxItems} items.");
        }

        var projectId = request.ProjectId.Trim();
        var project = OwnedProject(projectId, ownerUserId)
            ?? throw new KeyNotFoundException($"Project '{projectId}' was not found.");
        if (project.Status != ProjectStatuses.Active)
        {
            throw new InvalidOperationException(
                $"Project '{projectId}' is archived, so it cannot start a batch.");
        }

        var package = _catalog.FindPackage(
            RbacService.EffectiveOrganizationId(project),
            request.WorkflowId,
            request.Version);
        if (package is null)
        {
            throw new KeyNotFoundException(
                $"Workflow '{request.WorkflowId}@{request.Version}' was not found.");
        }

        var connections = await _runs
            .ResolveConnectionsAsync(projectId, package, request.Connections, cancellationToken)
            .ConfigureAwait(false);
        var starts = new List<WorkflowBatchStart>(items.Count);
        for (var index = 0; index < items.Count; index++)
        {
            var itemInputs = ParseInputs(items[index], index);
            var inputs = await _runs
                .ResolveInputsAsync(package, projectId, itemInputs, cancellationToken)
                .ConfigureAwait(false);
            starts.Add(new WorkflowBatchStart(package, inputs));
        }

        if (agentAttribution is not null)
        {
            var resolvedAttribution = agentAttribution();
            executingAgentId = resolvedAttribution.AgentId;
            executingAgentName = resolvedAttribution.AgentName;
            executingAgentInstructionRevision = resolvedAttribution.InstructionRevision;
            executingAgentInstructionSha256 = resolvedAttribution.InstructionsSha256;
        }

        // One transaction creates every queued run, so a failure starts none.
        var runIds = _runs.Runs.StartBatch(
            starts,
            request.Provider,
            request.Model,
            projectId,
            connections: connections,
            initiatedByUserId: initiatedByUserId,
            executingServiceIdentityId: executingServiceIdentityId,
            executingAgentId: executingAgentId,
            executingAgentName: executingAgentName,
            executingAgentInstructionRevision: executingAgentInstructionRevision,
            executingAgentInstructionSha256: executingAgentInstructionSha256);
        var batch = new BatchRecord(
            NewBatchId(),
            projectId,
            package.Id,
            package.Version,
            DateTimeOffset.UtcNow,
            runIds);
        _store.Create(batch);

        if (_autoRun)
        {
            foreach (var runId in runIds)
            {
                RunInBackground(runId);
            }
        }

        return Detail(batch);
    }

    /// <summary>Batches newest first, optionally filtered by project and status.</summary>
    public IReadOnlyList<BatchSummaryDto> List(
        int limit = 50,
        int offset = 0,
        string? projectId = null,
        string? status = null,
        string? ownerUserId = null,
        IReadOnlySet<string>? accessibleProjectIds = null)
    {
        var records = _store
            .List(string.IsNullOrWhiteSpace(projectId) ? null : projectId.Trim());
        if (ownerUserId is not null)
        {
            records = records
                .Where(record => OwnedProject(record.ProjectId, ownerUserId) is not null)
                .ToArray();
        }

        if (accessibleProjectIds is not null)
        {
            records = records
                .Where(record => accessibleProjectIds.Contains(record.ProjectId))
                .ToArray();
        }

        var summaries = records
            .Select(record =>
            {
                var detail = Detail(record);
                return new BatchSummaryDto(
                    record.BatchId,
                    record.ProjectId,
                    record.WorkflowId,
                    record.WorkflowVersion,
                    detail.Status,
                    detail.Runs.Count,
                    record.CreatedAt);
            });
        if (!string.IsNullOrWhiteSpace(status))
        {
            summaries = summaries.Where(summary =>
                string.Equals(summary.Status, status, StringComparison.OrdinalIgnoreCase));
        }

        return summaries
            .Skip(Math.Max(0, offset))
            .Take(Math.Clamp(limit, 1, 200))
            .ToArray();
    }

    /// <summary>One batch with its children, or null.</summary>
    public BatchDetailDto? Get(string batchId, string? ownerUserId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        var batch = _store.Get(batchId);
        if (batch is null || OwnedProject(batch.ProjectId, ownerUserId) is null)
        {
            return null;
        }

        return Detail(batch);
    }

    /// <summary>Cancels every child that still waits. A finished batch is refused.</summary>
    /// <exception cref="KeyNotFoundException">The batch is unknown.</exception>
    /// <exception cref="InvalidOperationException">The batch has finished.</exception>
    public BatchDetailDto Cancel(string batchId, string? ownerUserId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);
        var batch = _store.Get(batchId);
        if (batch is null || OwnedProject(batch.ProjectId, ownerUserId) is null)
        {
            throw new KeyNotFoundException($"Batch '{batchId}' was not found.");
        }
        var detail = Detail(batch);
        if (IsFinished(detail.Status))
        {
            throw new InvalidOperationException(
                $"Batch '{batchId}' has finished with status '{detail.Status}'.");
        }

        foreach (var child in detail.Runs)
        {
            if (child.Status == WorkflowRunStatuses.Queued)
            {
                _runs.Runs.TryCancelQueued(child.RunId);
            }
        }

        return Detail(batch);
    }

    private ProjectRecord? OwnedProject(string? projectId, string? ownerUserId) =>
        ProjectAccess.FindOwned(_projects, projectId, ownerUserId);

    private BatchDetailDto Detail(BatchRecord batch)
    {
        var children = batch.RunIds
            .Select(runId => new BatchChildDto(
                runId,
                _runs.Runs.Store.GetRun(runId)?.Status ?? "missing"))
            .ToArray();
        return new BatchDetailDto(
            batch.BatchId,
            batch.ProjectId,
            batch.WorkflowId,
            batch.WorkflowVersion,
            Status(children),
            batch.CreatedAt,
            children);
    }

    private static string Status(IReadOnlyList<BatchChildDto> children)
    {
        if (children.Count == 0)
        {
            return "empty";
        }

        if (children.Any(child => child.Status is
            WorkflowRunStatuses.Running
            or WorkflowRunStatuses.WaitingForApproval))
        {
            return "running";
        }

        if (children.Any(child => child.Status == WorkflowRunStatuses.Queued))
        {
            return "queued";
        }

        if (children.All(child => child.Status == WorkflowRunStatuses.Succeeded))
        {
            return "succeeded";
        }

        if (children.All(child => child.Status == WorkflowRunStatuses.Cancelled))
        {
            return "cancelled";
        }

        return children.Any(child => child.Status == WorkflowRunStatuses.Failed)
            ? "failed"
            : "partial";
    }

    private static bool IsFinished(string status) =>
        status is "succeeded" or "failed" or "cancelled" or "partial";

    private static IReadOnlyDictionary<string, JsonNode?> ParseInputs(
        BatchItemDto item,
        int index)
    {
        ArgumentNullException.ThrowIfNull(item);
        var inputs = item.Inputs;
        if (inputs is null || inputs.Value.ValueKind == JsonValueKind.Null)
        {
            return new Dictionary<string, JsonNode?>(StringComparer.Ordinal);
        }

        if (inputs.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException($"Item {index} inputs must be a JSON object.");
        }

        return inputs.Value.EnumerateObject().ToDictionary(
            property => property.Name,
            property => JsonNode.Parse(property.Value.GetRawText()),
            StringComparer.Ordinal);
    }

    /// <summary>
    /// Runs one child off the request thread. The run records its own failure,
    /// so an exception here must not become an unobserved task exception.
    /// </summary>
    private void RunInBackground(string runId)
    {
        _ = Task.Run(async () =>
        {
            var previous = HostTraceContext.Current;
            HostTraceContext.Current = Guid.NewGuid().ToString("N");
            try
            {
                await _runs.Runs.ExecuteAsync(runId).ConfigureAwait(false);
            }
            catch (Exception exception)
            {
                // The request has already returned. Record one owned occurrence
                // when execution threw before the run could record its failure,
                // and fall back to the host log if storage is unavailable.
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
        try
        {
            var traceId = HostTraceContext.Current
                ?? Guid.NewGuid().ToString("N");
            var diagnosticEvent = DiagnosticFactory.CreateEvent(
                DiagnosticSeverity.Error,
                DiagnosticCategory.Host,
                DiagnosticSourceBoundary.HostApi,
                "batch.run.execute",
                "Background batch child run execution failed.",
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
            _runs.Runs.Store.InsertDiagnosticOccurrence(
                diagnosticEvent.ToOccurrence(errorFamily: exception.GetType().Name));
        }
        catch (Exception)
        {
            // A diagnostic write failure must not escape the background task.
        }

        try
        {
            _logger?.LogError(
                exception,
                "Background batch child run {RunId} failed.",
                runId);
        }
        catch (Exception)
        {
        }
    }

    private static string NewBatchId()
    {
        var stamp = DateTimeOffset.UtcNow.ToString(
            "yyyyMMdd'T'HHmmss'Z'",
            CultureInfo.InvariantCulture);
        var suffix = RandomNumberGenerator.GetHexString(8, lowercase: true);
        return $"batch-{stamp}-{suffix}";
    }
}
