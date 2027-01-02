using System.Text.Json;
using Microsoft.EntityFrameworkCore;

namespace CronusFlow.Operations.Data;

internal sealed partial class AutomationOutboxRepository
{
    private static ObservedRunStateRecord? ReadRunState(
        OperationsDbContext context,
        string organizationId,
        string runId)
    {
        var state = context.OperationRunStates.AsNoTracking().SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RunId == runId);
        return state is null
            ? null
            : new ObservedRunStateRecord(
                state.OrganizationId,
                state.RunId,
                state.ProjectId,
                state.Status,
                state.WaitingStepId,
                state.LastSequence,
                ParseTimestamp(state.ObservedAt));
    }

    private IReadOnlyList<LinkedRunStateRecord> ReadLinkedRuns(
        OperationsDbContext context,
        IReadOnlyList<OperationLinkEntity> links)
    {
        if (links.Count == 0)
        {
            return [];
        }

        var states = context.OperationRunStates.AsNoTracking()
            .Where(item => item.OrganizationId == links[0].OrganizationId)
            .ToList()
            .ToDictionary(item => item.RunId, StringComparer.Ordinal);
        var seen = new HashSet<string>(StringComparer.Ordinal);
        var records = new List<LinkedRunStateRecord>();
        foreach (var link in links)
        {
            if (!seen.Add(link.TargetId))
            {
                continue;
            }

            states.TryGetValue(link.TargetId, out var state);
            records.Add(new LinkedRunStateRecord(
                link.LinkId,
                link.OperationId,
                link.SourceType,
                link.SourceId,
                link.TargetId,
                link.Relation,
                state?.ProjectId,
                state?.Status,
                state?.WaitingStepId,
                state?.LastSequence ?? 0,
                state is null ? null : ParseTimestamp(state.ObservedAt)));
        }

        return records;
    }

    private static OperationLinkRecord? EnsureRunLink(
        OperationsDbContext context,
        string organizationId,
        string sourceType,
        string sourceId,
        string? owningOperationId,
        string relation,
        string runId,
        string? createdByUserId,
        DateTimeOffset now)
    {
        var exists = context.OperationLinks.AsNoTracking().Any(item =>
            item.OrganizationId == organizationId
            && item.SourceType == sourceType
            && item.SourceId == sourceId
            && item.TargetType == "run"
            && item.TargetId == runId
            && item.Relation == relation);
        if (exists)
        {
            return null;
        }

        var linkId = OperationsIds.NewLink();
        context.OperationLinks.Add(new OperationLinkEntity
        {
            OrganizationId = organizationId,
            LinkId = linkId,
            OperationId = owningOperationId,
            SourceType = sourceType,
            SourceId = sourceId,
            TargetType = "run",
            TargetId = runId,
            TargetVersion = null,
            Relation = relation,
            CreatedByUserId = createdByUserId,
            CreatedAt = Timestamp(now),
        });
        return new OperationLinkRecord(
            organizationId,
            linkId,
            owningOperationId,
            sourceType,
            sourceId,
            "run",
            runId,
            relation,
            createdByUserId,
            now,
            null);
    }

    private static void BackfillRunTimeline(
        OperationsDbContext context,
        string organizationId,
        OperationLinkRecord link,
        (string? RequestKey, string? OutboxId) correlation,
        DateTimeOffset now)
    {
        var observations = context.OperationRunInboxes.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.RunId == link.TargetId)
            .OrderBy(item => item.RunSequence)
            .ToList();
        if (observations.Count == 0)
        {
            return;
        }

        var actor = new OperationsActor("service", "run-observer");
        foreach (var observation in observations)
        {
            var metadata = new Dictionary<string, object?>
            {
                ["linkId"] = link.LinkId,
                ["sourceType"] = link.SourceType,
                ["sourceId"] = link.SourceId,
                ["targetType"] = "run",
                ["targetId"] = link.TargetId,
                ["relation"] = link.Relation,
                ["eventType"] = observation.EventType,
                ["runSequence"] = observation.RunSequence,
            };
            AddRunCorrelation(metadata, correlation);
            if (observation.Status is not null)
            {
                metadata["status"] = observation.Status;
            }

            if (observation.WaitingStepId is not null)
            {
                metadata["waitingStepId"] = observation.WaitingStepId;
            }

            InsertTimeline(
                context, organizationId, link.OperationId, link.SourceType, link.SourceId,
                observation.EventType, actor, observation.EventType, metadata,
                now, writeBusinessEvent: false);
            if (BusinessEventTypes.IsValid(observation.EventType))
            {
                InsertBusinessEvent(
                    context, organizationId, observation.EventType, "run", link.TargetId,
                    BusinessEventSources.Run, correlation.RequestKey,
                    $"run:{link.TargetId}:{observation.RunSequence}",
                    JsonSerializer.Serialize(
                        BuildRunEventPayload(
                            observation.EventType, observation.RunSequence,
                            observation.Status, observation.WaitingStepId, correlation),
                        OperationsJson.Options),
                    now, countDuplicates: false);
            }
        }
    }

    private IReadOnlyList<OperationLinkRecord> AddRunObservationAudit(
        OperationsDbContext context,
        string organizationId,
        string runId,
        long sequence,
        string? projectId,
        string eventType,
        string? status,
        string? waitingStepId,
        DateTimeOffset now)
    {
        var current = context.OperationRunStates.SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.RunId == runId);
        if (current is null)
        {
            current = new OperationRunStateEntity
            {
                OrganizationId = organizationId,
                RunId = runId,
                ProjectId = projectId,
                Status = status,
                WaitingStepId = waitingStepId,
                LastSequence = sequence,
                ObservedAt = Timestamp(now),
            };
            context.OperationRunStates.Add(current);
        }
        else
        {
            if (projectId is not null)
            {
                current.ProjectId ??= projectId;
            }

            if (status is not null && sequence >= current.LastSequence)
            {
                current.Status = status;
                current.WaitingStepId = waitingStepId;
            }

            if (sequence >= current.LastSequence)
            {
                current.LastSequence = sequence;
                current.ObservedAt = Timestamp(now);
            }
        }

        var links = context.OperationLinks.AsNoTracking()
            .Where(item =>
                item.OrganizationId == organizationId
                && item.TargetType == "run"
                && item.TargetId == runId)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.LinkId)
            .ToList();
        var correlation = ReadRunCorrelation(context, organizationId, runId);
        var actor = new OperationsActor("service", "run-observer");
        var payload = BuildRunEventPayload(eventType, sequence, status, waitingStepId, correlation);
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
                ["runSequence"] = sequence,
            };
            AddRunCorrelation(metadata, correlation);
            if (status is not null)
            {
                metadata["status"] = status;
            }

            if (waitingStepId is not null)
            {
                metadata["waitingStepId"] = waitingStepId;
            }

            InsertTimeline(
                context, organizationId, link.OperationId, link.SourceType, link.SourceId,
                eventType, actor, eventType, metadata, now, writeBusinessEvent: false);
        }

        if (links.Count > 0 && BusinessEventTypes.IsValid(eventType)
            && !eventType.StartsWith("run.", StringComparison.Ordinal)
            || (eventType == "run.reconciled" && links.Count > 0))
        {
            // no-op branch kept for compatibility below
        }

        if (links.Count > 0 && BusinessEventTypes.IsValid(eventType))
        {
            var key = eventType == "run.reconciled"
                ? $"run:{runId}:reconcile:{sequence}"
                : $"run:{runId}:{sequence}";
            InsertBusinessEvent(
                context, organizationId, eventType, "run", runId,
                BusinessEventSources.Run, correlation.RequestKey, key,
                JsonSerializer.Serialize(payload, OperationsJson.Options), now);
        }

        return links.Select(link => new OperationLinkRecord(
            link.OrganizationId,
            link.LinkId,
            link.OperationId,
            link.SourceType,
            link.SourceId,
            link.TargetType,
            link.TargetId,
            link.Relation,
            link.CreatedByUserId,
            ParseTimestamp(link.CreatedAt),
            link.TargetVersion)).ToArray();
    }

    private static (string? RequestKey, string? OutboxId) ReadRunCorrelation(
        OperationsDbContext context,
        string organizationId,
        string runId)
    {
        var outbox = context.OperationsOutboxes.AsNoTracking()
            .Where(item => item.OrganizationId == organizationId && item.RunId == runId)
            .OrderBy(item => item.CreatedAt)
            .ThenBy(item => item.OutboxId)
            .FirstOrDefault();
        return outbox is null ? (null, null) : (outbox.RequestKey, outbox.OutboxId);
    }

    private static Dictionary<string, object?> BuildRunEventPayload(
        string eventType,
        long runSequence,
        string? status,
        string? waitingStepId,
        (string? RequestKey, string? OutboxId) correlation)
    {
        var payload = new Dictionary<string, object?>
        {
            ["eventType"] = eventType,
            ["runSequence"] = runSequence,
        };
        if (status is not null)
        {
            payload["status"] = status;
        }

        if (waitingStepId is not null)
        {
            payload["waitingStepId"] = waitingStepId;
        }

        AddRunCorrelation(payload, correlation);
        return payload;
    }

    private static void AddRunCorrelation(
        Dictionary<string, object?> metadata,
        (string? RequestKey, string? OutboxId) correlation)
    {
        if (correlation.RequestKey is not null)
        {
            metadata["correlationId"] = correlation.RequestKey;
        }

        if (correlation.OutboxId is not null)
        {
            metadata["outboxId"] = correlation.OutboxId;
        }
    }

    private static Dictionary<string, object?> DispatchMetadata(
        OperationsOutboxEntity request,
        string? workItemId)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["outboxId"] = request.OutboxId,
            ["runId"] = request.RunId,
            ["requestKey"] = request.RequestKey,
            ["workflowId"] = request.WorkflowId,
            ["workflowVersion"] = request.WorkflowVersion,
            ["targetType"] = "run",
            ["targetId"] = request.RunId,
            ["relation"] = "assigned_run",
        };
        if (request.OperationId is not null)
        {
            metadata["operationId"] = request.OperationId;
        }

        if (workItemId is not null)
        {
            metadata["workItemId"] = workItemId;
        }

        return metadata;
    }

    private static void DeleteTimeline(
        OperationsDbContext context,
        string organizationId,
        string timelineId)
    {
        var row = context.OperationTimelines.SingleOrDefault(item =>
            item.OrganizationId == organizationId && item.TimelineId == timelineId);
        if (row is null)
        {
            return;
        }

        context.OperationTimelines.Remove(row);
        if (BusinessEventTypes.IsValid(row.EventType))
        {
            var key = $"cmd:{timelineId}:0:{row.EventType}";
            var businessEvent = context.BusinessEvents.SingleOrDefault(item =>
                item.OrganizationId == organizationId && item.EventKey == key);
            if (businessEvent is not null)
            {
                context.BusinessEvents.Remove(businessEvent);
            }
        }
    }
}
