using System.Globalization;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapWorkItemDetails(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/work-items/{workItemId}/events",
            (string workItemId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsRead,
                        out var scope, out var error))
                {
                    return error!;
                }

                return OperationsEndpointSupport.Execute(context, () =>
                {
                    if (store.GetWorkItem(scope.OrganizationId, workItemId) is null)
                    {
                        return OperationsProblems.NotFound(context, "work_item", workItemId);
                    }

                    var items = store.ListWorkItemEvents(scope.OrganizationId, workItemId)
                        .Select(OperationsWorkDtoMapper.Event)
                        .ToArray();
                    return OperationsEndpointSupport.Json(new { items });
                });
            });

        group.MapGet("/work-items/{workItemId}/dependencies",
            (string workItemId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsRead,
                        out var scope, out var error))
                {
                    return error!;
                }

                return OperationsEndpointSupport.Execute(context, () =>
                {
                    if (store.GetWorkItem(scope.OrganizationId, workItemId) is null)
                    {
                        return OperationsProblems.NotFound(context, "work_item", workItemId);
                    }

                    var items = store.ListWorkItemDependencies(scope.OrganizationId, workItemId)
                        .Select(OperationsWorkDtoMapper.Dependency)
                        .ToArray();
                    return OperationsEndpointSupport.Json(new { items });
                });
            });

        group.MapPost("/work-items/{workItemId}/dependencies",
            async (string workItemId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWorkWrite,
                    out var scope, out var error))
            {
                return error!;
            }

            if (OperationsEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
            if (OperationsEndpointSupport.TryReplay(context, store, scope, key, bodyBytes) is { } replay)
            {
                return replay;
            }

            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: false, out var body, out var parseError))
            {
                return parseError!;
            }

            return ExecuteWorkItem(context, store, scope, workItemId, () =>
            {
                var current = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                if (CheckWorkItemIfMatch(context, store, scope, current, out var headerVersion) is { } precondition)
                {
                    return precondition;
                }

                var dependencyId = OperationsEndpointSupport.OptionalString(body, "dependsOnWorkItemId");
                if (dependencyId is not null
                    && store.GetWorkItem(scope.OrganizationId, dependencyId) is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", dependencyId);
                }

                var result = store.AddWorkItemDependency(
                    scope.OrganizationId,
                    workItemId,
                    dependencyId,
                    null,
                    OperationsEndpointSupport.OptionalInt(body, "expectedVersion") ?? headerVersion,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var dto = ToWorkItemDto(store, scope, result.Current);
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    dto.WorkItemId,
                    dto.Version);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    OperationsEndpointSupport.Serialize(dto),
                    resourceId: dto.WorkItemId);
                return OperationsEndpointSupport.Json(dto);
            });
        });

        group.MapDelete("/work-items/{workItemId}/dependencies/{dependsOnWorkItemId}",
            (string workItemId, string dependsOnWorkItemId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsWorkWrite,
                        out var scope, out var error))
                {
                    return error!;
                }

                return ExecuteWorkItem(context, store, scope, workItemId, () =>
                {
                    var current = store.GetWorkItem(scope.OrganizationId, workItemId);
                    if (current is null)
                    {
                        return OperationsProblems.NotFound(context, "work_item", workItemId);
                    }

                    if (CheckWorkItemIfMatch(context, store, scope, current, out var headerVersion) is { } precondition)
                    {
                        return precondition;
                    }

                    var result = store.RemoveWorkItemDependency(
                        scope.OrganizationId,
                        workItemId,
                        dependsOnWorkItemId,
                        null,
                        headerVersion,
                        OperationsEndpointSupport.Actor(context),
                        DateTimeOffset.UtcNow);
                    if (result is null)
                    {
                        return OperationsProblems.NotFound(context, "work_item", workItemId);
                    }

                    return Results.NoContent();
                });
            });

        group.MapGet("/work-items/{workItemId}/decisions",
            (string workItemId, HttpContext context) =>
                ListDecisions(context, workItemId, store, rbac));
        group.MapGet("/work-items/{workItemId}/decision",
            (string workItemId, HttpContext context) =>
                ListDecisions(context, workItemId, store, rbac));

        group.MapPost("/work-items/{workItemId}/decision",
            async (string workItemId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsDecisionReview,
                    out var scope, out var error))
            {
                return error!;
            }

            var actor = OperationsEndpointSupport.Actor(context);
            if (!string.Equals(actor.Type, "human", StringComparison.Ordinal)
                || string.IsNullOrWhiteSpace(actor.Id))
            {
                return OperationsProblems.Forbidden(context);
            }

            if (OperationsEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
            if (OperationsEndpointSupport.TryReplay(context, store, scope, key, bodyBytes) is { } replay)
            {
                return replay;
            }

            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: false, out var body, out var parseError))
            {
                return parseError!;
            }

            return ExecuteWorkItem(context, store, scope, workItemId, () =>
            {
                var current = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                if (CheckWorkItemIfMatch(context, store, scope, current, out var headerVersion) is { } precondition)
                {
                    return precondition;
                }

                var hasOutcome = body.TryGetProperty("outcome", out var outcomeElement)
                    && outcomeElement.ValueKind != JsonValueKind.Null;
                var outcome = OperationsEndpointSupport.OptionalString(body, "outcome");
                var prompt = OperationsEndpointSupport.OptionalString(body, "prompt");
                var note = OperationsEndpointSupport.OptionalString(body, "note");
                var decisionId = OperationsEndpointSupport.OptionalString(body, "decisionId");
                var dueAt = OperationsRequestValues.OptionalBodyTimestamp(body, "dueAt");
                var expectedVersion = OperationsEndpointSupport.OptionalInt(
                    body,
                    "expectedVersion") ?? headerVersion;
                if (hasOutcome && audit.Preflight() is not null)
                {
                    return OperationsProblems.ServiceUnavailable(context);
                }

                WorkItemDecisionResult? result;
                if (!hasOutcome)
                {
                    result = store.CreateWorkItemDecision(
                        scope.OrganizationId,
                        workItemId,
                        prompt,
                        dueAt,
                        null,
                        null,
                        null,
                        expectedVersion,
                        actor,
                        DateTimeOffset.UtcNow);
                    if (result is null)
                    {
                        return OperationsProblems.NotFound(context, "work_item", workItemId);
                    }

                    var createdResponse = new WorkItemDecisionResponseDto(
                        OperationsWorkDtoMapper.Decision(result.Decision),
                        ToWorkItemDto(store, scope, result.CurrentWorkItem));
                    context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                        createdResponse.WorkItem.WorkItemId,
                        createdResponse.WorkItem.Version);
                    OperationsEndpointSupport.SaveIdempotency(
                        store, scope, context, key, bodyBytes,
                        StatusCodes.Status201Created,
                        OperationsEndpointSupport.Serialize(createdResponse),
                        resourceId: createdResponse.Decision.DecisionId);
                    return OperationsEndpointSupport.Json(
                        createdResponse,
                        StatusCodes.Status201Created);
                }

                var openDecisions = store.ListWorkItemDecisions(
                    scope.OrganizationId,
                    workItemId,
                    DecisionStatuses.Open);
                if (openDecisions.Count > 0 || decisionId is not null)
                {
                    result = store.RecordWorkItemDecision(
                        scope.OrganizationId,
                        workItemId,
                        decisionId ?? openDecisions[0].DecisionId,
                        outcome,
                        note,
                        null,
                        expectedVersion,
                        actor,
                        DateTimeOffset.UtcNow);
                }
                else
                {
                    result = store.CreateWorkItemDecision(
                        scope.OrganizationId,
                        workItemId,
                        prompt,
                        dueAt,
                        outcome,
                        note,
                        null,
                        expectedVersion,
                        actor,
                        DateTimeOffset.UtcNow);
                }

                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var metadata = new Dictionary<string, object?>
                {
                    ["decisionId"] = result.Decision.DecisionId,
                    ["workItemId"] = workItemId,
                    ["outcome"] = result.Decision.Outcome!,
                    ["deciderUserId"] = actor.Id!,
                };
                if (result.Decision.OperationId is not null)
                {
                    metadata["operationId"] = result.Decision.OperationId;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.DecisionRecorded,
                        scope.OrganizationId,
                        "record",
                        "decision",
                        result.Decision.DecisionId,
                        metadata),
                    rollback: result.PreviousDecision is not null
                        ? () => store.RestoreRecordedDecision(
                            result.PreviousDecision,
                            result.PreviousWorkItem,
                            result.TimelineId,
                            result.EventId)
                        : () => store.RollbackCreatedRecordedDecision(
                            scope.OrganizationId,
                            result.Decision.DecisionId,
                            result.PreviousWorkItem,
                            result.TimelineId,
                            result.EventId));
                var response = new WorkItemDecisionResponseDto(
                    OperationsWorkDtoMapper.Decision(result.Decision),
                    ToWorkItemDto(store, scope, result.CurrentWorkItem));
                var status = result.PreviousDecision is null
                    ? StatusCodes.Status201Created
                    : StatusCodes.Status200OK;
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    response.WorkItem.WorkItemId,
                    response.WorkItem.Version);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    status,
                    OperationsEndpointSupport.Serialize(response),
                    resourceId: response.Decision.DecisionId);
                return OperationsEndpointSupport.Json(response, status);
            });
        });
    }
}
