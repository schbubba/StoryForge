using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal sealed record OutboxRunRequestDto(
    string OutboxId,
    string OrganizationId,
    string SourceType,
    string SourceId,
    string? OperationId,
    string? WorkItemId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    string RequestKey,
    string Status,
    int Attempts,
    DateTimeOffset NextAttemptAt,
    string? LastError,
    string? RunId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? DispatchedAt,
    bool Reused);

internal sealed record LinkedRunStateDto(
    string LinkId,
    string? OperationId,
    string SourceType,
    string SourceId,
    string RunId,
    string Relation,
    string? ProjectId,
    string? Status,
    string? WaitingStepId,
    long LastSequence,
    DateTimeOffset? ObservedAt,
    bool Observed);

internal sealed record LinkedRunsResponseDto(
    IReadOnlyList<LinkedRunStateDto> Items,
    IReadOnlyList<OutboxRunRequestDto> Requests,
    DateTimeOffset AsOf);

internal static partial class OperationsEndpoints
{
    private static void MapWorkItemRuns(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        OperationsOutboxDispatcher? dispatcher)
    {
        group.MapPost("/work-items/{workItemId}/runs", async (string workItemId, HttpContext context) =>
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

            if (audit.Preflight() is { } unavailable)
            {
                return OperationsProblems.ServiceUnavailable(context);
            }

            try
            {
                var workItem = store.GetWorkItem(scope.OrganizationId, workItemId);
                if (workItem is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var workflowId = OperationsEndpointSupport.OptionalString(body, "workflowId");
                var version = OperationsEndpointSupport.OptionalString(body, "version");
                if (string.IsNullOrWhiteSpace(workflowId) || string.IsNullOrWhiteSpace(version))
                {
                    throw new OperationsValidationException(
                        "workflowId and version are required.");
                }

                var projectId = OperationsEndpointSupport.OptionalString(body, "projectId");
                if (string.IsNullOrWhiteSpace(projectId))
                {
                    projectId = store.ListWorkItemLinks(scope.OrganizationId, workItemId)
                        .Where(link => link.TargetType == "project"
                            && link.Relation == "project_context")
                        .Select(link => link.TargetId)
                        .LastOrDefault();
                }

                if (string.IsNullOrWhiteSpace(projectId) && workItem.OperationId is not null)
                {
                    projectId = store.ListOperationLinks(
                            scope.OrganizationId,
                            workItem.OperationId)
                        .Where(link => link.TargetType == "project"
                            && link.Relation == "project_context")
                        .Select(link => link.TargetId)
                        .LastOrDefault();
                }

                if (string.IsNullOrWhiteSpace(projectId))
                {
                    throw new OperationsValidationException(
                        "A projectId or project context link is required.");
                }

                if (RbacEndpointSupport.RequireProject(
                        context,
                        rbac,
                        projectId.Trim(),
                        RbacPermissions.WorkflowExecute) is { } projectProblem)
                {
                    return projectProblem;
                }

                var inputsJson = "{}";
                if (body.TryGetProperty("inputs", out var inputsValue)
                    && inputsValue.ValueKind != JsonValueKind.Null)
                {
                    if (inputsValue.ValueKind != JsonValueKind.Object)
                    {
                        throw new OperationsValidationException(
                            "inputs must be a JSON object.");
                    }

                    inputsJson = inputsValue.GetRawText();
                }

                string? connectionsJson = null;
                if (body.TryGetProperty("connections", out var connectionsValue)
                    && connectionsValue.ValueKind != JsonValueKind.Null)
                {
                    if (connectionsValue.ValueKind != JsonValueKind.Object)
                    {
                        throw new OperationsValidationException(
                            "connections must be a JSON object.");
                    }

                    try
                    {
                        _ = JsonSerializer.Deserialize<Dictionary<string, string>>(
                            connectionsValue.GetRawText(),
                            new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    }
                    catch (JsonException)
                    {
                        throw new OperationsValidationException(
                            "connections must be a JSON object with string values.");
                    }

                    connectionsJson = connectionsValue.GetRawText();
                }

                var identity = RbacEndpointSupport.Identity(context);
                if (identity is null)
                {
                    return OperationsProblems.Unauthorized(context);
                }

                var actor = OperationsEndpointSupport.Actor(context);
                var input = new OutboxRunRequestInput(
                    projectId.Trim(),
                    workflowId.Trim(),
                    version.Trim(),
                    inputsJson,
                    OperationsEndpointSupport.OptionalString(body, "provider"),
                    OperationsEndpointSupport.OptionalString(body, "model"),
                    connectionsJson,
                    OperationsEndpointSupport.OptionalString(body, "requestKey"),
                    actor.Type,
                    actor.Id,
                    identity.Actor,
                    RbacEndpointSupport.OwnerIdOf(identity),
                    RbacEndpointSupport.ExecutingServiceIdOf(identity),
                    identity.AgentId,
                    identity.Scopes);
                var result = store.CreateWorkItemRunRequest(
                    scope.OrganizationId,
                    workItemId,
                    input,
                    actor,
                    DateTimeOffset.UtcNow,
                    deferDispatch: true);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var request = result.Request;
                if (result.Created)
                {
                    var metadata = new Dictionary<string, object?>
                    {
                        ["outboxId"] = request.OutboxId,
                        ["sourceType"] = request.SourceType,
                        ["sourceId"] = request.SourceId,
                        ["projectId"] = request.ProjectId,
                        ["workflowId"] = request.WorkflowId,
                        ["workflowVersion"] = request.WorkflowVersion,
                        ["requestKey"] = request.RequestKey,
                        ["workItemId"] = workItemId,
                    };
                    if (request.OperationId is not null)
                    {
                        metadata["operationId"] = request.OperationId;
                    }

                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.OperationRunRequested,
                            scope.OrganizationId,
                            "request_run",
                            "outbox_run",
                            request.OutboxId,
                            metadata),
                        rollback: () => store.DeleteCreatedOutboxRequest(
                            scope.OrganizationId,
                            request.OutboxId,
                            result.WorkItemEventId,
                            result.TimelineId));
                    request = store.ActivateOutboxRequest(
                            scope.OrganizationId,
                            request.OutboxId,
                            DateTimeOffset.UtcNow)
                        ?? request;
                }

                var dto = MapOutbox(
                    request,
                    reused: !result.Created);
                var bodyJson = OperationsEndpointSupport.Serialize(dto);
                OperationsEndpointSupport.SaveIdempotency(
                    store,
                    scope,
                    context,
                    key,
                    bodyBytes,
                    StatusCodes.Status202Accepted,
                    bodyJson,
                    location: $"{RoutePrefix}/work-items/{workItemId}/runs",
                    resourceId: request.OutboxId);
                if (result.Created)
                {
                    dispatcher?.Notify();
                }

                return OperationsEndpointSupport.Json(dto, StatusCodes.Status202Accepted);
            }
            catch (OperationsValidationException exception)
            {
                return OperationsProblems.Validation(context, exception.Message);
            }
            catch (OperationsConflictException exception)
            {
                return OperationsProblems.Conflict(
                    context,
                    "operations.conflict",
                    exception.Message);
            }
            catch (ArgumentException exception)
            {
                return OperationsProblems.Validation(context, exception.Message);
            }
        });

        group.MapGet("/work-items/{workItemId}/runs", (string workItemId, HttpContext context) =>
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

                return OperationsEndpointSupport.Json(new LinkedRunsResponseDto(
                    store.ListWorkItemLinkedRuns(scope.OrganizationId, workItemId)
                        .Select(MapLinkedRun)
                        .ToArray(),
                    store.ListWorkItemRunRequests(scope.OrganizationId, workItemId)
                        .Select(request => MapOutbox(request, reused: false))
                        .ToArray(),
                    DateTimeOffset.UtcNow));
            });
        });
    }

    private static void MapOperationRuns(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac)
    {
        group.MapGet("/{operationId}/runs", (string operationId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (store.GetOperation(scope.OrganizationId, operationId) is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
                }

                return OperationsEndpointSupport.Json(new LinkedRunsResponseDto(
                    store.ListOperationLinkedRuns(scope.OrganizationId, operationId)
                        .Select(MapLinkedRun)
                        .ToArray(),
                    store.ListOperationOutboxRequests(scope.OrganizationId, operationId)
                        .Select(request => MapOutbox(request, reused: false))
                        .ToArray(),
                    DateTimeOffset.UtcNow));
            });
        });
    }

    private static OutboxRunRequestDto MapOutbox(
        OutboxRunRequestRecord record,
        bool reused) =>
        new(
            record.OutboxId,
            record.OrganizationId,
            record.SourceType,
            record.SourceId,
            record.OperationId,
            record.WorkItemId,
            record.ProjectId,
            record.WorkflowId,
            record.WorkflowVersion,
            record.RequestKey,
            record.Status,
            record.Attempts,
            record.NextAttemptAt,
            record.LastError,
            record.RunId,
            record.CreatedAt,
            record.UpdatedAt,
            record.DispatchedAt,
            reused);

    private static LinkedRunStateDto MapLinkedRun(LinkedRunStateRecord record) =>
        new(
            record.LinkId,
            record.OperationId,
            record.SourceType,
            record.SourceId,
            record.RunId,
            record.Relation,
            record.ProjectId,
            record.Status,
            record.WaitingStepId,
            record.LastSequence,
            record.ObservedAt,
            record.ObservedAt is not null);
}
