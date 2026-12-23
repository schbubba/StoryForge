using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Operations;

public sealed partial class OperationsStore
{
    public OutboxDispatchCompletion? CompleteOutboxDispatch(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string runId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        RequireIdentifier(runId, "runId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOutboxRow(connection, transaction, organizationId, outboxId);
            if (current is null
                || !string.Equals(
                    current.Status,
                    OperationsOutboxStatuses.Dispatching,
                    StringComparison.Ordinal)
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE operations_outbox
                    SET status = 'dispatched',
                        run_id = $run,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        last_error = NULL,
                        dispatched_at = $now,
                        updated_at = $now
                    WHERE organization_id = $organization AND outbox_id = $outbox;
                    """;
                Add(update, "$run", runId);
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                update.ExecuteNonQuery();
            }

            var actor = new OperationsActor(current.ActorType, current.ActorId);
            var links = new List<OperationLinkRecord>();
            if (!string.IsNullOrWhiteSpace(current.WorkItemId))
            {
                var workItemId = current.WorkItemId!;
                var operationId = current.OperationId ?? ReadWorkItemOperationId(
                    connection,
                    transaction,
                    organizationId,
                    workItemId);
                var link = EnsureRunLink(
                    connection,
                    transaction,
                    organizationId,
                    "work_item",
                    workItemId,
                    operationId,
                    "assigned_run",
                    runId,
                    current.ActorUserId ?? current.ActorId,
                    now);
                if (link is not null)
                {
                    links.Add(link);
                    BackfillRunTimelineForLink(
                        connection,
                        transaction,
                        organizationId,
                        link,
                        now);
                    var metadata = DispatchMetadata(current, workItemId: workItemId);
                    InsertWorkItemEvent(
                        connection,
                        transaction,
                        organizationId,
                        workItemId,
                        operationId,
                        "work_item.run_dispatched",
                        actor,
                        "work_item.run_dispatched",
                        metadata,
                        now);
                    InsertWorkItemTimeline(
                        connection,
                        transaction,
                        organizationId,
                        workItemId,
                        operationId,
                        "work_item.run_dispatched",
                        actor,
                        metadata,
                        now);
                }
            }

            if (!string.IsNullOrWhiteSpace(current.OperationId))
            {
                var operationId = current.OperationId!;
                var link = EnsureRunLink(
                    connection,
                    transaction,
                    organizationId,
                    "operation",
                    operationId,
                    operationId,
                    "assigned_run",
                    runId,
                    current.ActorUserId ?? current.ActorId,
                    now);
                if (link is not null)
                {
                    links.Add(link);
                    BackfillRunTimelineForLink(
                        connection,
                        transaction,
                        organizationId,
                        link,
                        now);
                    var metadata = DispatchMetadata(current, workItemId: current.WorkItemId);
                    InsertTimeline(
                        connection,
                        transaction,
                        organizationId,
                        operationId,
                        "link",
                        link.LinkId,
                        "operation.run.dispatched",
                        actor,
                        "operation.run.dispatched",
                        metadata,
                        now,
                        businessSubjectType: "operation",
                        businessSubjectId: operationId);
                }
            }

            var updated = current with
            {
                Status = OperationsOutboxStatuses.Dispatched,
                RunId = runId,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                LastError = null,
                DispatchedAt = now,
                UpdatedAt = now,
            };
            transaction.Commit();
            return new OutboxDispatchCompletion(updated, links);
        }
    }

    public OutboxDispatchFailure? FailOutboxDispatch(
        string organizationId,
        string outboxId,
        string leaseOwner,
        string lastError,
        bool retryable,
        int maxAttempts,
        DateTimeOffset? nextAttemptAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        RequireIdentifier(leaseOwner, "leaseOwner");
        var error = RequireRunText(lastError, "lastError", 500);
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadOutboxRow(connection, transaction, organizationId, outboxId);
            if (current is null
                || !string.Equals(
                    current.Status,
                    OperationsOutboxStatuses.Dispatching,
                    StringComparison.Ordinal)
                || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
            {
                return null;
            }

            var final = !retryable || current.Attempts >= Math.Max(1, maxAttempts);
            var next = final ? now : nextAttemptAt ?? now;
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE operations_outbox
                    SET status = $status,
                        last_error = $error,
                        lease_owner = NULL,
                        lease_expires_at = NULL,
                        next_attempt_at = $next,
                        updated_at = $now
                    WHERE organization_id = $organization AND outbox_id = $outbox;
                    """;
                Add(update, "$status",
                    final ? OperationsOutboxStatuses.Failed : OperationsOutboxStatuses.Pending);
                Add(update, "$error", error);
                Add(update, "$next", Timestamp(next));
                Add(update, "$now", Timestamp(now));
                Add(update, "$organization", organizationId);
                Add(update, "$outbox", outboxId);
                update.ExecuteNonQuery();
            }

            var failurePayload = new Dictionary<string, object?>
            {
                ["outboxId"] = current.OutboxId,
                ["sourceType"] = current.SourceType,
                ["sourceId"] = current.SourceId,
                ["requestKey"] = current.RequestKey,
                ["projectId"] = current.ProjectId,
                ["workflowId"] = current.WorkflowId,
                ["workflowVersion"] = current.WorkflowVersion,
                ["attempts"] = current.Attempts,
                ["final"] = final,
                ["reasonCode"] = retryable ? "retryable_failure" : "dispatch_failed",
            };
            if (current.OperationId is not null)
            {
                failurePayload["operationId"] = current.OperationId;
            }

            if (current.WorkItemId is not null)
            {
                failurePayload["workItemId"] = current.WorkItemId;
            }

            InsertBusinessEvent(
                connection,
                transaction,
                organizationId,
                "outbox.dispatch.failed",
                current.SourceType,
                current.SourceId,
                BusinessEventSources.System,
                current.RequestKey,
                $"outbox:{outboxId}:failed:{current.Attempts}",
                JsonSerializer.Serialize(failurePayload, OperationsJson.Options),
                now);

            var updated = current with
            {
                Status = final ? OperationsOutboxStatuses.Failed : OperationsOutboxStatuses.Pending,
                LastError = error,
                LeaseOwner = null,
                LeaseExpiresAt = null,
                NextAttemptAt = next,
                UpdatedAt = now,
            };
            transaction.Commit();
            return new OutboxDispatchFailure(updated, final);
        }
    }

    public RunObservationResult RecordRunObserved(
        string organizationId,
        string runId,
        long runSequence,
        string? projectId,
        string eventType,
        string? status,
        string? waitingStepId,
        DateTimeOffset occurredAt,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(runId, "runId");
        if (runSequence <= 0)
        {
            throw new OperationsValidationException("runSequence must be positive.");
        }

        RequireState(eventType, "eventType");
        var cleanStatus = OperationsDefinitionValidator.OptionalSafeToken(status, "status");
        var cleanWaiting = OperationsDefinitionValidator.OptionalSafeToken(
            waitingStepId,
            "waitingStepId");
        var cleanProject = OptionalIdentifier(projectId, "projectId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            int inserted;
            using (var inbox = connection.CreateCommand())
            {
                inbox.Transaction = transaction;
                inbox.CommandText = """
                    INSERT OR IGNORE INTO operation_run_inbox (
                        organization_id, run_id, run_sequence, inbox_id,
                        project_id, event_type, status, waiting_step_id,
                        occurred_at, observed_at)
                    VALUES (
                        $organization, $run, $sequence, $inbox,
                        $project, $eventType, $status, $waiting,
                        $occurred, $observed);
                    """;
                Add(inbox, "$organization", organizationId);
                Add(inbox, "$run", runId);
                Add(inbox, "$sequence", runSequence);
                Add(inbox, "$inbox", OperationsIds.NewRunInbox());
                Add(inbox, "$project", cleanProject);
                Add(inbox, "$eventType", eventType);
                Add(inbox, "$status", cleanStatus);
                Add(inbox, "$waiting", cleanWaiting);
                Add(inbox, "$occurred", Timestamp(occurredAt));
                Add(inbox, "$observed", Timestamp(now));
                inserted = inbox.ExecuteNonQuery();
            }

            if (inserted == 0)
            {
                if (BusinessEventTypes.IsValid(eventType))
                {
                    CountBusinessEventDuplicateIfExists(
                        connection,
                        transaction,
                        organizationId,
                        $"run:{runId}:{runSequence}",
                        eventType,
                        now);
                }

                var existing = ReadRunState(connection, transaction, organizationId, runId);
                transaction.Commit();
                return new RunObservationResult(false, existing);
            }

            UpsertRunState(
                connection,
                transaction,
                organizationId,
                runId,
                cleanProject,
                cleanStatus,
                cleanWaiting,
                runSequence,
                now);
            var links = ReadRunLinks(connection, transaction, organizationId, runId);
            var correlation = ReadRunCorrelation(connection, transaction, organizationId, runId);
            var actor = new OperationsActor("service", "run-observer");
            var businessPayload = BuildRunEventPayload(
                eventType, runSequence, cleanStatus, cleanWaiting, correlation);
            foreach (var link in links)
            {
                var metadata = new Dictionary<string, object?>
                {
                    ["linkId"] = link.LinkId,
                    ["sourceType"] = link.SourceType,
                    ["sourceId"] = link.SourceId,
                    ["targetType"] = "run",
                    ["targetId"] = runId,
                    ["relation"] = link.Relation,
                    ["eventType"] = eventType,
                    ["runSequence"] = runSequence,
                };
                AddRunCorrelation(metadata, correlation);
                if (cleanStatus is not null)
                {
                    metadata["status"] = cleanStatus;
                }

                if (cleanWaiting is not null)
                {
                    metadata["waitingStepId"] = cleanWaiting;
                }

                InsertTimeline(
                    connection,
                    transaction,
                    organizationId,
                    link.OperationId,
                    link.SourceType,
                    link.SourceId,
                    eventType,
                    actor,
                    eventType,
                    metadata,
                    now,
                    writeBusinessEvent: false);
            }

            if (links.Count > 0 && BusinessEventTypes.IsValid(eventType))
            {
                InsertBusinessEvent(
                    connection,
                    transaction,
                    organizationId,
                    eventType,
                    "run",
                    runId,
                    BusinessEventSources.Run,
                    correlation.RequestKey,
                    $"run:{runId}:{runSequence}",
                    JsonSerializer.Serialize(businessPayload, OperationsJson.Options),
                    now);
            }

            var state = ReadRunState(connection, transaction, organizationId, runId);
            transaction.Commit();
            return new RunObservationResult(true, state);
        }
    }

    public bool SyncObservedRunState(
        string organizationId,
        string runId,
        string? projectId,
        string? status,
        string? waitingStepId,
        long lastSequence,
        DateTimeOffset observedAt)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(runId, "runId");
        if (lastSequence < 0)
        {
            throw new OperationsValidationException("lastSequence must not be negative.");
        }

        var cleanStatus = OperationsDefinitionValidator.OptionalSafeToken(status, "status");
        var cleanWaiting = OperationsDefinitionValidator.OptionalSafeToken(
            waitingStepId,
            "waitingStepId");
        var cleanProject = OptionalIdentifier(projectId, "projectId");
        lock (_gate)
        {
            using var connection = Open();
            using var transaction = connection.BeginTransaction(deferred: false);
            var current = ReadRunState(connection, transaction, organizationId, runId);
            if (current is not null
                && string.Equals(current.Status, cleanStatus, StringComparison.Ordinal)
                && string.Equals(current.WaitingStepId, cleanWaiting, StringComparison.Ordinal)
                && current.LastSequence >= lastSequence)
            {
                transaction.Commit();
                return false;
            }

            UpsertRunState(
                connection,
                transaction,
                organizationId,
                runId,
                cleanProject,
                cleanStatus,
                cleanWaiting,
                lastSequence,
                observedAt);
            var links = ReadRunLinks(connection, transaction, organizationId, runId);
            var correlation = ReadRunCorrelation(connection, transaction, organizationId, runId);
            var actor = new OperationsActor("service", "run-observer");
            var businessPayload = BuildRunEventPayload(
                "run.reconciled", lastSequence, cleanStatus, cleanWaiting, correlation);
            foreach (var link in links)
            {
                var metadata = new Dictionary<string, object?>
                {
                    ["linkId"] = link.LinkId,
                    ["sourceType"] = link.SourceType,
                    ["sourceId"] = link.SourceId,
                    ["targetType"] = "run",
                    ["targetId"] = runId,
                    ["relation"] = link.Relation,
                    ["eventType"] = "run.reconciled",
                    ["runSequence"] = lastSequence,
                };
                AddRunCorrelation(metadata, correlation);
                if (cleanStatus is not null)
                {
                    metadata["status"] = cleanStatus;
                }

                if (cleanWaiting is not null)
                {
                    metadata["waitingStepId"] = cleanWaiting;
                }

                InsertTimeline(
                    connection,
                    transaction,
                    organizationId,
                    link.OperationId,
                    link.SourceType,
                    link.SourceId,
                    "run.reconciled",
                    actor,
                    "run.reconciled",
                    metadata,
                    observedAt,
                    writeBusinessEvent: false);
            }

            if (links.Count > 0)
            {
                InsertBusinessEvent(
                    connection,
                    transaction,
                    organizationId,
                    "run.reconciled",
                    "run",
                    runId,
                    BusinessEventSources.Run,
                    correlation.RequestKey,
                    $"run:{runId}:reconcile:{lastSequence}",
                    JsonSerializer.Serialize(businessPayload, OperationsJson.Options),
                    observedAt);
            }

            transaction.Commit();
            return true;
        }
    }

    public ObservedRunStateRecord? GetObservedRunState(
        string organizationId,
        string runId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(runId, "runId");
        lock (_gate)
        {
            using var connection = Open();
            return ReadRunState(connection, null, organizationId, runId);
        }
    }
}
