using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class AutomationOutboxRepository
{
    public OutboxRunRequestCreateResult? CreateWorkItemRunRequest(
        string organizationId,
        string workItemId,
        OutboxRunRequestInput input,
        OperationsActor actor,
        DateTimeOffset now,
        bool deferDispatch = false)
    {
        ArgumentNullException.ThrowIfNull(input);
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        var projectId = RequireRunToken(input.ProjectId, "projectId");
        var workflowId = RequireRunToken(input.WorkflowId, "workflowId");
        var workflowVersion = RequireRunToken(input.WorkflowVersion, "workflowVersion");
        var inputsJson = NormalizeRunJson(input.InputsJson, "inputs", allowNull: false)!;
        var connectionsJson = NormalizeRunJson(input.ConnectionsJson, "connections", allowNull: true);
        var provider = OperationsDefinitionValidator.OptionalSafeToken(input.Provider, "provider");
        var model = OperationsDefinitionValidator.OptionalSafeToken(input.Model, "model");
        var actorType = NormalizeActorType(input.ActorType);
        var actorId = OptionalIdentifier(input.ActorId, "actorId");
        var actorName = RequireRunText(input.ActorName, "actorName", 200);
        var actorUserId = OptionalIdentifier(input.ActorUserId, "actorUserId");
        var actorServiceIdentityId = OptionalIdentifier(
            input.ActorServiceIdentityId, "actorServiceIdentityId");
        var actorAgentId = OptionalIdentifier(input.ActorAgentId, "actorAgentId");
        var scopes = (input.ActorScopes ?? [])
            .Select(scope => RequireRunToken(scope, "actorScopes"))
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var actorScopesJson = JsonSerializer.Serialize(scopes, OperationsJson.Options);
        var requestedKey = string.IsNullOrWhiteSpace(input.RequestKey)
            ? null : RequireRunRequestKey(input.RequestKey);
        var outboxId = OperationsIds.NewOutboxRequest();
        var requestKey = requestedKey ?? $"outbox:{outboxId}";

        using var context = CreateOrgContext(organizationId);
        using var transaction = context.Database.BeginTransaction();
        var workItem = context.WorkItems.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.WorkItemId == workItemId);
        if (workItem is null)
        {
            return null;
        }

        var existing = context.OperationsOutboxes.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RequestKey == requestKey);
        if (existing is not null)
        {
            if (!string.Equals(existing.SourceType, "work_item", StringComparison.Ordinal)
                || !string.Equals(existing.SourceId, workItemId, StringComparison.Ordinal)
                || !string.Equals(existing.ProjectId, projectId, StringComparison.Ordinal)
                || !string.Equals(existing.WorkflowId, workflowId, StringComparison.Ordinal)
                || !string.Equals(existing.WorkflowVersion, workflowVersion, StringComparison.Ordinal))
            {
                throw new OperationsConflictException(
                    "requestKey was already used for a different run request.");
            }

            return new OutboxRunRequestCreateResult(existing.ToRecord(), false, null, null);
        }

        context.OperationsOutboxes.Add(new OperationsOutboxEntity
        {
            OrganizationId = organizationId,
            OutboxId = outboxId,
            SourceType = "work_item",
            SourceId = workItemId,
            OperationId = workItem.OperationId,
            WorkItemId = workItemId,
            ProjectId = projectId,
            WorkflowId = workflowId,
            WorkflowVersion = workflowVersion,
            InputsJson = inputsJson,
            Provider = provider,
            Model = model,
            ConnectionsJson = connectionsJson,
            RequestKey = requestKey,
            ActorType = actorType,
            ActorId = actorId,
            ActorName = actorName,
            ActorUserId = actorUserId,
            ActorServiceIdentityId = actorServiceIdentityId,
            ActorAgentId = actorAgentId,
            ActorScopesJson = actorScopesJson,
            Status = OperationsOutboxStatuses.Pending,
            Attempts = 0,
            LeaseOwner = null,
            LeaseExpiresAt = null,
            NextAttemptAt = Timestamp(deferDispatch ? now.AddYears(100) : now),
            LastError = null,
            RunId = null,
            CreatedAt = Timestamp(now),
            UpdatedAt = Timestamp(now),
            DispatchedAt = null,
        });
        var metadata = new Dictionary<string, object?>
        {
            ["outboxId"] = outboxId,
            ["requestKey"] = requestKey,
            ["projectId"] = projectId,
            ["workflowId"] = workflowId,
            ["workflowVersion"] = workflowVersion,
            ["status"] = OperationsOutboxStatuses.Pending,
        };
        if (workItem.OperationId is not null)
        {
            metadata["operationId"] = workItem.OperationId;
        }

        var eventId = InsertWorkItemEvent(
            context, organizationId, workItemId, workItem.OperationId,
            "work_item.run_requested", actor, "work_item.run_requested", metadata, now);
        var timelineId = InsertTimeline(
            context, organizationId, workItem.OperationId, "work_item", workItemId,
            "work_item.run_requested", actor, "work_item.run_requested", metadata, now);
        context.SaveChanges();
        var created = context.OperationsOutboxes.AsNoTracking().Single(item =>
            item.OrganizationId == organizationId && item.OutboxId == outboxId).ToRecord();
        transaction.Commit();
        return new OutboxRunRequestCreateResult(created, true, eventId, timelineId);
    }

    public void DeleteCreatedOutboxRequest(
        string organizationId,
        string outboxId,
        string? workItemEventId,
        string? timelineId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        using var context = CreateOrgContext(organizationId);
        var row = context.OperationsOutboxes.SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (row is not null)
        {
            context.OperationsOutboxes.Remove(row);
        }

        if (!string.IsNullOrWhiteSpace(workItemEventId))
        {
            var item = context.WorkItemEvents.SingleOrDefault(eventRow =>
                eventRow.OrganizationId == organizationId && eventRow.EventId == workItemEventId);
            if (item is not null)
            {
                context.WorkItemEvents.Remove(item);
            }
        }

        if (!string.IsNullOrWhiteSpace(timelineId))
        {
            DeleteTimeline(context, organizationId, timelineId);
        }

        context.SaveChanges();
    }

    public OutboxRunRequestRecord? ActivateOutboxRequest(
        string organizationId,
        string outboxId,
        DateTimeOffset now)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(outboxId, "outboxId");
        using var context = CreateOrgContext(organizationId);
        var row = context.OperationsOutboxes.SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (row is not null && row.Status == OperationsOutboxStatuses.Pending)
        {
            row.NextAttemptAt = Timestamp(now);
            row.UpdatedAt = Timestamp(now);
            context.SaveChanges();
        }

        return row?.ToRecord();
    }

    public IReadOnlyList<OutboxRunRequestRecord> ListWorkItemRunRequests(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        using var context = CreateOrgContext(organizationId);
        return context.OperationsOutboxes
            .AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId
                && item.SourceType == "work_item"
                && item.SourceId == workItemId)
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.OutboxId)
            .ToList()
            .Select(item => item.ToRecord())
            .ToArray();
    }

    public IReadOnlyList<OutboxRunRequestRecord> ListOperationOutboxRequests(
        string organizationId,
        string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        using var context = CreateOrgContext(organizationId);
        return context.OperationsOutboxes
            .AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId && item.OperationId == operationId)
            .OrderByDescending(item => item.CreatedAt)
            .ThenByDescending(item => item.OutboxId)
            .ToList()
            .Select(item => item.ToRecord())
            .ToArray();
    }

    public IReadOnlyList<OutboxRunRequestRecord> ListFailedOutboxRequests(
        string organizationId,
        int limit = 50)
    {
        RequireOrganization(organizationId);
        var bounded = Math.Clamp(limit, 1, 200);
        using var context = CreateOrgContext(organizationId);
        return context.OperationsOutboxes
            .AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId
                && item.Status == OperationsOutboxStatuses.Failed
                && item.OperationId != null)
            .OrderByDescending(item => item.UpdatedAt)
            .ThenByDescending(item => item.OutboxId)
            .Take(bounded)
            .ToList()
            .Select(item => item.ToRecord())
            .ToArray();
    }

    public IReadOnlyList<OutboxRunRequestRecord> ClaimDueOutboxRequests(
        string leaseOwner,
        DateTimeOffset leaseExpiresAt,
        DateTimeOffset now,
        int limit = 20)
    {
        RequireIdentifier(leaseOwner, "leaseOwner");
        var bounded = Math.Clamp(limit, 1, 100);
        var nowText = Timestamp(now);
        using var context = CreateTrustedContext();
        using var transaction = context.Database.BeginTransaction();
        var candidates = context.OperationsOutboxes
            .Where(item =>
                (item.Status == OperationsOutboxStatuses.Pending
                    && (item.NextAttemptAt == null || string.Compare(item.NextAttemptAt, nowText) <= 0))
                || (item.Status == OperationsOutboxStatuses.Dispatching
                    && (item.LeaseExpiresAt == null || string.Compare(item.LeaseExpiresAt, nowText) <= 0)))
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.OutboxId)
            .Take(bounded)
            .ToList();
        var claimed = new List<OutboxRunRequestRecord>();
        foreach (var candidate in candidates)
        {
            candidate.Status = OperationsOutboxStatuses.Dispatching;
            candidate.LeaseOwner = leaseOwner;
            candidate.LeaseExpiresAt = Timestamp(leaseExpiresAt);
            candidate.Attempts++;
            candidate.UpdatedAt = nowText;
            claimed.Add(candidate.ToRecord());
        }

        context.SaveChanges();
        transaction.Commit();
        return claimed;
    }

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
        using var context = CreateOrgContext(organizationId);
        using var transaction = context.Database.BeginTransaction();
        var current = context.OperationsOutboxes.SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (current is null
            || current.Status != OperationsOutboxStatuses.Dispatching
            || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return null;
        }

        current.Status = OperationsOutboxStatuses.Dispatched;
        current.RunId = runId;
        current.LeaseOwner = null;
        current.LeaseExpiresAt = null;
        current.LastError = null;
        current.DispatchedAt = Timestamp(now);
        current.UpdatedAt = Timestamp(now);
        var correlation = (current.RequestKey, current.OutboxId);
        var actor = new OperationsActor(current.ActorType, current.ActorId);
        var links = new List<OperationLinkRecord>();
        if (!string.IsNullOrWhiteSpace(current.WorkItemId))
        {
            var workItemId = current.WorkItemId!;
            var operationId = current.OperationId ?? context.WorkItems.AsNoTracking()
                .SingleOrDefault(item =>
                    item.OrganizationId == organizationId && item.WorkItemId == workItemId)?.OperationId;
            var link = EnsureRunLink(
                context, organizationId, "work_item", workItemId, operationId,
                "assigned_run", runId, current.ActorUserId ?? current.ActorId, now);
            if (link is not null)
            {
                links.Add(link);
                BackfillRunTimeline(context, organizationId, link, correlation, now);
                var metadata = DispatchMetadata(current, workItemId);
                InsertWorkItemEvent(
                    context, organizationId, workItemId, operationId,
                    "work_item.run_dispatched", actor, "work_item.run_dispatched", metadata, now);
                InsertTimeline(
                    context, organizationId, operationId, "work_item", workItemId,
                    "work_item.run_dispatched", actor, "work_item.run_dispatched", metadata, now);
            }
        }

        if (!string.IsNullOrWhiteSpace(current.OperationId))
        {
            var operationId = current.OperationId!;
            var link = EnsureRunLink(
                context, organizationId, "operation", operationId, operationId,
                "assigned_run", runId, current.ActorUserId ?? current.ActorId, now);
            if (link is not null)
            {
                links.Add(link);
                BackfillRunTimeline(context, organizationId, link, correlation, now);
                var metadata = DispatchMetadata(current, current.WorkItemId);
                InsertTimeline(
                    context, organizationId, operationId, "link", link.LinkId,
                    "operation.run.dispatched", actor, "operation.run.dispatched", metadata, now,
                    businessSubjectType: "operation", businessSubjectId: operationId);
            }
        }

        context.SaveChanges();
        transaction.Commit();
        return new OutboxDispatchCompletion(current.ToRecord(), links);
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
        using var context = CreateOrgContext(organizationId);
        using var transaction = context.Database.BeginTransaction();
        var current = context.OperationsOutboxes.SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.OutboxId == outboxId);
        if (current is null
            || current.Status != OperationsOutboxStatuses.Dispatching
            || !string.Equals(current.LeaseOwner, leaseOwner, StringComparison.Ordinal))
        {
            return null;
        }

        var final = !retryable || current.Attempts >= Math.Max(1, maxAttempts);
        var next = final ? now : nextAttemptAt ?? now;
        current.Status = final ? OperationsOutboxStatuses.Failed : OperationsOutboxStatuses.Pending;
        current.LastError = error;
        current.LeaseOwner = null;
        current.LeaseExpiresAt = null;
        current.NextAttemptAt = Timestamp(next);
        current.UpdatedAt = Timestamp(now);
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
            context, organizationId, "outbox.dispatch.failed",
            current.SourceType, current.SourceId, BusinessEventSources.System,
            current.RequestKey, $"outbox:{outboxId}:failed:{current.Attempts}",
            JsonSerializer.Serialize(failurePayload, OperationsJson.Options), now);
        context.SaveChanges();
        transaction.Commit();
        return new OutboxDispatchFailure(current.ToRecord(), final);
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
        var cleanWaiting = OperationsDefinitionValidator.OptionalSafeToken(waitingStepId, "waitingStepId");
        var cleanProject = OptionalIdentifier(projectId, "projectId");
        using var context = CreateOrgContext(organizationId);
        using var transaction = context.Database.BeginTransaction();
        var existing = context.OperationRunInboxes.AsNoTracking().Any(item =>
            item.OrganizationId == organizationId
            && item.RunId == runId
            && item.RunSequence == runSequence);
        if (existing)
        {
            if (BusinessEventTypes.IsValid(eventType))
            {
                CountBusinessEventDuplicateIfExists(
                    context, organizationId, $"run:{runId}:{runSequence}", eventType, now);
            }

            context.SaveChanges();
            transaction.Commit();
            return new RunObservationResult(false, ReadRunState(context, organizationId, runId));
        }

        context.OperationRunInboxes.Add(new OperationRunInboxEntity
        {
            OrganizationId = organizationId,
            RunId = runId,
            RunSequence = runSequence,
            InboxId = OperationsIds.NewRunInbox(),
            ProjectId = cleanProject,
            EventType = eventType,
            Status = cleanStatus,
            WaitingStepId = cleanWaiting,
            OccurredAt = Timestamp(occurredAt),
            ObservedAt = Timestamp(now),
        });
        var links = AddRunObservationAudit(
            context, organizationId, runId, runSequence, cleanProject,
            eventType, cleanStatus, cleanWaiting, now);
        context.SaveChanges();
        transaction.Commit();
        return new RunObservationResult(true, ReadRunState(context, organizationId, runId));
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
        var cleanWaiting = OperationsDefinitionValidator.OptionalSafeToken(waitingStepId, "waitingStepId");
        var cleanProject = OptionalIdentifier(projectId, "projectId");
        using var context = CreateOrgContext(organizationId);
        using var transaction = context.Database.BeginTransaction();
        var current = ReadRunState(context, organizationId, runId);
        if (current is not null
            && string.Equals(current.Status, cleanStatus, StringComparison.Ordinal)
            && string.Equals(current.WaitingStepId, cleanWaiting, StringComparison.Ordinal)
            && current.LastSequence >= lastSequence)
        {
            return false;
        }

        AddRunObservationAudit(
            context, organizationId, runId, lastSequence, cleanProject,
            "run.reconciled", cleanStatus, cleanWaiting, observedAt);
        context.SaveChanges();
        transaction.Commit();
        return true;
    }

    public ObservedRunStateRecord? GetObservedRunState(string organizationId, string runId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(runId, "runId");
        using var context = CreateOrgContext(organizationId);
        return ReadRunState(context, organizationId, runId);
    }

    public IReadOnlyList<LinkedRunStateRecord> ListOperationLinkedRuns(
        string organizationId,
        string operationId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(operationId, "operationId");
        using var context = CreateOrgContext(organizationId);
        var links = context.OperationLinks.AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId
                && item.OperationId == operationId
                && item.TargetType == "run")
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.LinkId)
            .ToList();
        return ReadLinkedRuns(context, links);
    }

    public IReadOnlyList<LinkedRunStateRecord> ListWorkItemLinkedRuns(
        string organizationId,
        string workItemId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(workItemId, "workItemId");
        using var context = CreateOrgContext(organizationId);
        var links = context.OperationLinks.AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId
                && item.SourceType == "work_item"
                && item.SourceId == workItemId
                && item.TargetType == "run")
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.LinkId)
            .ToList();
        return ReadLinkedRuns(context, links);
    }

    public IReadOnlyList<RunLinkReconciliationRecord> ListRunLinksForReconciliation()
    {
        using var context = CreateTrustedContext();
        var links = context.OperationLinks.AsNoTracking()
            .Where(item => item.TargetType == "run")
            .ToList();
        var states = context.OperationRunStates.AsNoTracking().ToList();
        return links
            .GroupBy(item => (item.OrganizationId, item.TargetId))
            .OrderBy(group => group.Key.OrganizationId)
            .ThenBy(group => group.Key.TargetId)
            .Select(group => new RunLinkReconciliationRecord(
                group.Key.OrganizationId,
                group.Key.TargetId,
                states.Where(state =>
                        state.OrganizationId == group.Key.OrganizationId
                        && state.RunId == group.Key.TargetId)
                    .Select(state => state.LastSequence)
                    .DefaultIfEmpty(0)
                    .Max()))
            .ToArray();
    }

    public RunLinkReconciliationRecord? GetRunLinkForReconciliation(
        string organizationId,
        string runId)
    {
        RequireOrganization(organizationId);
        RequireIdentifier(runId, "runId");
        using var context = CreateOrgContext(organizationId);
        var exists = context.OperationLinks.AsNoTracking().Any(item =>
            item.OrganizationId == organizationId
            && item.TargetType == "run"
            && item.TargetId == runId);
        if (!exists)
        {
            return null;
        }

        var state = context.OperationRunStates.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RunId == runId);
        return new RunLinkReconciliationRecord(organizationId, runId, state?.LastSequence ?? 0);
    }

}

internal static class AutomationOutboxEntityExtensions
{
    public static OutboxRunRequestRecord ToRecord(this OperationsOutboxEntity entity) =>
        new(
            entity.OrganizationId,
            entity.OutboxId,
            entity.SourceType,
            entity.SourceId,
            entity.OperationId,
            entity.WorkItemId,
            entity.ProjectId,
            entity.WorkflowId,
            entity.WorkflowVersion,
            entity.InputsJson,
            entity.Provider,
            entity.Model,
            entity.ConnectionsJson,
            entity.RequestKey,
            entity.ActorType,
            entity.ActorId,
            entity.ActorName,
            entity.ActorUserId,
            entity.ActorServiceIdentityId,
            entity.ActorAgentId,
            entity.ActorScopesJson,
            entity.Status,
            entity.Attempts,
            entity.LeaseOwner,
            entity.LeaseExpiresAt is null
                ? null
                : DateTimeOffset.Parse(entity.LeaseExpiresAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind),
            DateTimeOffset.Parse(entity.NextAttemptAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind),
            entity.LastError,
            entity.RunId,
            DateTimeOffset.Parse(entity.CreatedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind),
            DateTimeOffset.Parse(entity.UpdatedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind),
            entity.DispatchedAt is null
                ? null
                : DateTimeOffset.Parse(entity.DispatchedAt, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.RoundtripKind));
}
