using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal sealed record OperationRunStartDto(
    string RunId,
    string Status,
    string? RequestKey,
    bool Reused,
    OperationLinkRecord Link);

/// <summary>
/// Reference-only link routes for work items and operations, and the
/// host run-start bridge used when an operation requests a workflow run.
/// </summary>
internal static partial class OperationsEndpoints
{
    private static void MapLinks(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        OperationsReferenceResolver resolver)
    {
        group.MapGet("/work-items/{workItemId}/links", (string workItemId, HttpContext context) =>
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

                return OperationsEndpointSupport.Json(new
                {
                    items = store.ListWorkItemLinks(scope.OrganizationId, workItemId),
                });
            });
        });

        group.MapPost("/work-items/{workItemId}/links", async (string workItemId, HttpContext context) =>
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

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (store.GetWorkItem(scope.OrganizationId, workItemId) is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var relation = OperationsEndpointSupport.OptionalString(body, "relation")
                    ?? string.Empty;
                var targetType = OperationsEndpointSupport.OptionalString(body, "targetType")
                    ?? string.Empty;
                var targetId = OperationsEndpointSupport.OptionalString(body, "targetId")
                    ?? string.Empty;
                var normalized = OperationsStore.NormalizeOperationLinkInput(
                    relation,
                    targetType,
                    targetId);
                var targetVersion = OperationsStore.NormalizeLinkTargetVersion(
                    normalized.TargetType,
                    OperationsEndpointSupport.OptionalInt(body, "targetVersion"));
                if (!resolver.TargetExists(
                        scope,
                        normalized.TargetType,
                        normalized.TargetId,
                        targetVersion))
                {
                    return OperationsProblems.NotFound(
                        context,
                        normalized.TargetType,
                        normalized.TargetId);
                }

                var actor = OperationsEndpointSupport.Actor(context);
                var result = store.CreateWorkItemLink(
                    scope.OrganizationId,
                    workItemId,
                    normalized.Relation,
                    normalized.TargetType,
                    normalized.TargetId,
                    actor.Id,
                    actor,
                    DateTimeOffset.UtcNow,
                    targetVersion);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var link = result.Link;
                var metadata = new Dictionary<string, object?>
                {
                    ["linkId"] = link.LinkId,
                    ["sourceType"] = link.SourceType,
                    ["sourceId"] = link.SourceId,
                    ["targetType"] = link.TargetType,
                    ["targetId"] = link.TargetId,
                    ["relation"] = link.Relation,
                };
                if (link.TargetVersion is not null)
                {
                    metadata["targetVersion"] = link.TargetVersion;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.OperationLinkCreated,
                        scope.OrganizationId,
                        "link",
                        "operation_link",
                        link.LinkId,
                        metadata),
                    rollback: () => store.DeleteCreatedOperationLink(
                        scope.OrganizationId,
                        link.LinkId,
                        result.TimelineId));
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(link),
                    resourceId: link.LinkId);
                return OperationsEndpointSupport.Json(link, StatusCodes.Status201Created);
            });
        });

        group.MapDelete(
            "/work-items/{workItemId}/links/{linkId}",
            async (string workItemId, string linkId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWorkWrite,
                    out var scope, out var error))
            {
                return error!;
            }

            var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: true, out var body, out var parseError))
            {
                return parseError!;
            }

            if (audit.Preflight() is { } unavailable)
            {
                return OperationsProblems.ServiceUnavailable(context);
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (store.GetWorkItem(scope.OrganizationId, workItemId) is null)
                {
                    return OperationsProblems.NotFound(context, "work_item", workItemId);
                }

                var reasonCode = OperationsEndpointSupport.OptionalString(body, "reasonCode");
                var actor = OperationsEndpointSupport.Actor(context);
                var result = store.RemoveWorkItemLink(
                    scope.OrganizationId,
                    workItemId,
                    linkId,
                    reasonCode,
                    actor,
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return Results.NoContent();
                }

                var previous = result.Previous;
                var metadata = new Dictionary<string, object?>
                {
                    ["linkId"] = previous.LinkId,
                    ["sourceType"] = previous.SourceType,
                    ["sourceId"] = previous.SourceId,
                    ["targetType"] = previous.TargetType,
                    ["targetId"] = previous.TargetId,
                    ["relation"] = previous.Relation,
                };
                if (previous.TargetVersion is not null)
                {
                    metadata["targetVersion"] = previous.TargetVersion;
                }

                if (!string.IsNullOrWhiteSpace(reasonCode))
                {
                    metadata["reasonCode"] = reasonCode.Trim();
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.OperationLinkRemoved,
                        scope.OrganizationId,
                        "unlink",
                        "operation_link",
                        previous.LinkId,
                        metadata),
                    rollback: () => store.RestoreOperationLink(previous, result.TimelineId));
                return Results.NoContent();
            });
        });
    }

    private static OperationLinkRecord? FindRunLink(
        OperationsStore store,
        string organizationId,
        string operationId,
        string runId) =>
        store.ListOperationLinks(organizationId, operationId).FirstOrDefault(item =>
            item.SourceType == "operation"
            && item.SourceId == operationId
            && item.TargetType == "run"
            && item.TargetId == runId
            && item.Relation == "assigned_run");

    private static void MapRunStart(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        IHostRunStarter hostRunStarter)
    {
        group.MapPost("/{operationId}/runs", async (string operationId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWrite,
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
                var operation = store.GetOperation(scope.OrganizationId, operationId);
                if (operation is null)
                {
                    return OperationsProblems.NotFound(context, "operation", operationId);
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
                    projectId = store.ListOperationLinks(scope.OrganizationId, operationId)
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

                JsonElement? inputs = null;
                if (body.TryGetProperty("inputs", out var inputsValue)
                    && inputsValue.ValueKind != JsonValueKind.Null)
                {
                    if (inputsValue.ValueKind != JsonValueKind.Object)
                    {
                        throw new OperationsValidationException(
                            "inputs must be a JSON object.");
                    }

                    inputs = inputsValue.Clone();
                }

                IReadOnlyDictionary<string, string>? connections = null;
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
                        connections = JsonSerializer.Deserialize<Dictionary<string, string>>(
                            connectionsValue.GetRawText(),
                            new JsonSerializerOptions(JsonSerializerDefaults.Web));
                    }
                    catch (JsonException)
                    {
                        throw new OperationsValidationException(
                            "connections must be a JSON object with string values.");
                    }
                }

                var outcome = await hostRunStarter.StartAsync(
                    context,
                    new HostRunStartCommand(
                        projectId.Trim(),
                        workflowId.Trim(),
                        version.Trim(),
                        inputs,
                        OperationsEndpointSupport.OptionalString(body, "provider"),
                        OperationsEndpointSupport.OptionalString(body, "model"),
                        connections,
                        OperationsEndpointSupport.OptionalString(body, "requestKey")),
                    context.RequestAborted);
                if (outcome.Problem is not null)
                {
                    return outcome.Problem;
                }

                var response = outcome.Response!;
                var link = FindRunLink(store, scope.OrganizationId, operationId, response.RunId);
                var createdLink = false;
                if (link is null)
                {
                    var actor = OperationsEndpointSupport.Actor(context);
                    OperationLinkMutationResult? created = null;
                    try
                    {
                        created = store.CreateOperationLink(
                            scope.OrganizationId,
                            operationId,
                            "assigned_run",
                            "run",
                            response.RunId,
                            actor.Id,
                            actor,
                            DateTimeOffset.UtcNow);
                    }
                    catch (OperationsConflictException)
                    {
                        // A concurrent request linked the same run first.
                    }

                    if (created is null)
                    {
                        link = FindRunLink(store, scope.OrganizationId, operationId, response.RunId);
                        if (link is null)
                        {
                            return OperationsProblems.NotFound(context, "operation", operationId);
                        }
                    }
                    else
                    {
                        link = created.Link;
                        createdLink = true;
                        var createdTimelineId = created.TimelineId;
                        audit.RecordMandatory(
                            context,
                            new OperationsAuditEvent(
                                OperationsAuditEvents.OperationLinkCreated,
                                scope.OrganizationId,
                                "link",
                                "operation_link",
                                link.LinkId,
                                new Dictionary<string, object?>
                                {
                                    ["linkId"] = link.LinkId,
                                    ["sourceType"] = link.SourceType,
                                    ["sourceId"] = link.SourceId,
                                    ["targetType"] = link.TargetType,
                                    ["targetId"] = link.TargetId,
                                    ["relation"] = link.Relation,
                                }),
                            rollback: () => store.DeleteCreatedOperationLink(
                                scope.OrganizationId,
                                link.LinkId,
                                createdTimelineId));
                    }
                }

                var result = new OperationRunStartDto(
                    response.RunId,
                    response.Status,
                    response.RequestKey,
                    response.Reused || !createdLink,
                    link);
                var bodyJson = OperationsEndpointSupport.Serialize(result);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status202Accepted,
                    bodyJson,
                    location: $"/api/runs/{response.RunId}",
                    resourceId: response.RunId);
                return OperationsEndpointSupport.Json(result, StatusCodes.Status202Accepted);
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
    }
}
