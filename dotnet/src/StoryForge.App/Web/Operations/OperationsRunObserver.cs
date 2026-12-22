using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal sealed record RunReconciliationResult(
    int RunsScanned,
    int EventsEnqueued,
    int StatesSynced);

/// <summary>
/// Host run lifecycle observer. It forwards committed transitions to the
/// operations inbox and spools events when operations storage is unavailable.
/// It also reconciles linked runs on host start.
/// </summary>
internal sealed class OperationsRunObserver : IWorkflowRunLifecycleObserver
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private readonly OperationsStore _store;
    private readonly string _spoolPath;
    private readonly object _spoolGate = new();

    public OperationsRunObserver(OperationsStore store, string dataDirectory)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _store = store;
        Directory.CreateDirectory(dataDirectory);
        _spoolPath = Path.Combine(dataDirectory, "operations-run-events.ndjson");
    }

    public string SpoolPath => _spoolPath;

    public void RunTransitionCommitted(WorkflowRunLifecycleNotification notification)
    {
        ArgumentNullException.ThrowIfNull(notification);
        if (string.IsNullOrWhiteSpace(notification.OrganizationId))
        {
            return;
        }

        var (status, waitingStepId) = DeriveState(
            notification.EventType,
            notification.PayloadJson,
            notification.Status);
        try
        {
            _store.RecordRunObserved(
                notification.OrganizationId,
                notification.RunId,
                notification.Sequence,
                notification.ProjectId,
                notification.EventType,
                status,
                waitingStepId,
                notification.OccurredAt,
                DateTimeOffset.UtcNow);
        }
        catch (Exception)
        {
            AppendSpool(notification, status, waitingStepId);
        }
    }

    /// <summary>Reads spooled events back into operations storage on host start.</summary>
    public int ReplaySpool()
    {
        lock (_spoolGate)
        {
            if (!File.Exists(_spoolPath))
            {
                return 0;
            }

            var replayed = 0;
            var remaining = new List<string>();
            var lines = File.ReadAllLines(_spoolPath);
            foreach (var line in lines)
            {
                if (string.IsNullOrWhiteSpace(line))
                {
                    continue;
                }

                SpoolEvent? item;
                try
                {
                    item = JsonSerializer.Deserialize<SpoolEvent>(line, Json);
                }
                catch (JsonException)
                {
                    AppendInvalid(line);
                    continue;
                }

                if (item is null || string.IsNullOrWhiteSpace(item.OrganizationId))
                {
                    AppendInvalid(line);
                    continue;
                }

                try
                {
                    _store.RecordRunObserved(
                        item.OrganizationId,
                        item.RunId,
                        item.Sequence,
                        item.ProjectId,
                        item.EventType,
                        item.Status,
                        item.WaitingStepId,
                        item.OccurredAt,
                        DateTimeOffset.UtcNow);
                    replayed++;
                }
                catch (Exception)
                {
                    remaining.Add(line);
                }
            }

            if (remaining.Count == 0)
            {
                File.Delete(_spoolPath);
            }
            else
            {
                File.WriteAllLines(_spoolPath, remaining);
                HostPermissions.RestrictFile(_spoolPath);
            }

            return replayed;
        }
    }

    /// <summary>
    /// Compares each persisted run link with its run store state and enqueues
    /// any missing observed events, then syncs a stale or absent run state.
    /// </summary>
    public RunReconciliationResult ReconcileLinkedRuns(WorkflowRunStore runStore)
    {
        ArgumentNullException.ThrowIfNull(runStore);
        var scanned = 0;
        var enqueued = 0;
        var synced = 0;
        foreach (var link in _store.ListRunLinksForReconciliation())
        {
            ReconcileLink(runStore, link, ref scanned, ref enqueued, ref synced);
        }

        return new RunReconciliationResult(scanned, enqueued, synced);
    }

    /// <summary>
    /// Reconciles one run after a dispatch link is recorded, so events observed
    /// before the link or missed while the host was down reach the inbox and
    /// linked timeline.
    /// </summary>
    public RunReconciliationResult ReconcileLinkedRun(
        WorkflowRunStore runStore,
        string organizationId,
        string runId)
    {
        ArgumentNullException.ThrowIfNull(runStore);
        if (_store.GetRunLinkForReconciliation(organizationId, runId) is not { } link)
        {
            return new RunReconciliationResult(0, 0, 0);
        }

        var scanned = 0;
        var enqueued = 0;
        var synced = 0;
        ReconcileLink(runStore, link, ref scanned, ref enqueued, ref synced);
        return new RunReconciliationResult(scanned, enqueued, synced);
    }

    private void ReconcileLink(
        WorkflowRunStore runStore,
        RunLinkReconciliationRecord link,
        ref int scanned,
        ref int enqueued,
        ref int synced)
    {
        var run = runStore.GetRun(link.RunId);
        if (run is null)
        {
            return;
        }

        scanned++;
        var lastSequence = link.LastSequence;
        foreach (var runEvent in runStore.GetEvents(link.RunId, link.LastSequence))
        {
            var (status, waitingStepId) = DeriveState(
                runEvent.Type,
                runEvent.PayloadJson,
                null);
            var observation = _store.RecordRunObserved(
                link.OrganizationId,
                link.RunId,
                runEvent.Sequence,
                run.ProjectId,
                runEvent.Type,
                status,
                waitingStepId,
                runEvent.CreatedAt,
                DateTimeOffset.UtcNow);
            if (observation.Created)
            {
                enqueued++;
            }

            lastSequence = Math.Max(lastSequence, runEvent.Sequence);
        }

        var state = _store.GetObservedRunState(link.OrganizationId, link.RunId);
        var waiting = run.Status == WorkflowRunStatuses.WaitingForApproval
            ? runStore.GetPendingStepId(link.RunId)
            : null;
        if (state is null
            || !string.Equals(state.Status, run.Status, StringComparison.Ordinal)
            || !string.Equals(state.WaitingStepId, waiting, StringComparison.Ordinal)
            || state.LastSequence < lastSequence)
        {
            if (_store.SyncObservedRunState(
                    link.OrganizationId,
                    link.RunId,
                    run.ProjectId,
                    run.Status,
                    waiting,
                    lastSequence,
                    DateTimeOffset.UtcNow))
            {
                synced++;
            }
        }
    }

    internal static (string? Status, string? WaitingStepId) DeriveState(
        string eventType,
        string payloadJson,
        string? explicitStatus)
    {
        var status = string.IsNullOrWhiteSpace(explicitStatus)
            ? StatusFromEvent(eventType)
            : explicitStatus.Trim();
        if (status is null)
        {
            return (null, null);
        }

        string? waitingStepId = null;
        if (string.Equals(
                status,
                WorkflowRunStatuses.WaitingForApproval,
                StringComparison.Ordinal))
        {
            waitingStepId = ReadStringProperty(payloadJson, "stepId");
        }

        return (status, waitingStepId);
    }

    private static string? StatusFromEvent(string eventType) =>
        eventType switch
        {
            "run.queued" => WorkflowRunStatuses.Queued,
            "run.started" => WorkflowRunStatuses.Running,
            "run.waiting_for_approval" => WorkflowRunStatuses.WaitingForApproval,
            "run.succeeded" => WorkflowRunStatuses.Succeeded,
            "run.failed" => WorkflowRunStatuses.Failed,
            "run.cancelled" => WorkflowRunStatuses.Cancelled,
            "run.resumed" => WorkflowRunStatuses.Running,
            "run.changes_requested" => WorkflowRunStatuses.Running,
            "run.retry_requested" => WorkflowRunStatuses.Running,
            "run.resume_requested" => WorkflowRunStatuses.Running,
            _ => null,
        };

    private static string? ReadStringProperty(string payloadJson, string name)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payloadJson);
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty(name, out var value)
                && value.ValueKind == JsonValueKind.String)
            {
                var text = value.GetString();
                return string.IsNullOrWhiteSpace(text) ? null : text;
            }
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private void AppendSpool(
        WorkflowRunLifecycleNotification notification,
        string? status,
        string? waitingStepId)
    {
        var item = new SpoolEvent(
            notification.OrganizationId!,
            notification.RunId,
            notification.Sequence,
            notification.ProjectId,
            notification.EventType,
            status,
            waitingStepId,
            notification.OccurredAt);
        var line = JsonSerializer.Serialize(item, Json);
        lock (_spoolGate)
        {
            try
            {
                File.AppendAllText(_spoolPath, line + Environment.NewLine);
                HostPermissions.RestrictFile(_spoolPath);
            }
            catch (Exception)
            {
                // The run transition stays committed even when the spool fails.
            }
        }
    }

    private void AppendInvalid(string line)
    {
        try
        {
            var invalidPath = _spoolPath + ".invalid";
            File.AppendAllText(invalidPath, line + Environment.NewLine);
            HostPermissions.RestrictFile(invalidPath);
        }
        catch (Exception)
        {
        }
    }

    private sealed record SpoolEvent(
        string OrganizationId,
        string RunId,
        long Sequence,
        string? ProjectId,
        string EventType,
        string? Status,
        string? WaitingStepId,
        DateTimeOffset OccurredAt);
}
