using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Connections;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.Workflows;
using StoryForge.App.Workflows;

namespace StoryForge.App.Web.Batches;

/// <summary>Batch routes. A batch starts child runs and cancels waiting ones.</summary>
internal static class BatchEndpoints
{
    public static void Map(
        WebApplication app,
        BatchService batches,
        RbacService? rbac = null,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(batches);

        app.MapPost(
                "/api/batches",
                async (
                    BatchCreateRequestDto request,
                    HttpContext context,
                    CancellationToken cancellationToken) =>
                {
                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    if (rbac is not null
                        && !string.IsNullOrWhiteSpace(request.ProjectId)
                        && RbacEndpointSupport.RequireProject(
                            context,
                            rbac,
                            request.ProjectId,
                            RbacPermissions.WorkflowExecute) is { } problem)
                    {
                        return problem;
                    }

                    try
                    {
                        var identity = RbacEndpointSupport.Identity(context);
                        var attribution = RunAgentAttribution.Empty;
                        var initiatedByUserId = RbacEndpointSupport.OwnerIdOf(identity);
                        var executingServiceIdentityId =
                            RbacEndpointSupport.ExecutingServiceIdOf(identity);
                        var created = await batches
                            .CreateAsync(
                                request,
                                cancellationToken,
                                rbac is null ? ProjectAccess.UserId(context) : null,
                                initiatedByUserId,
                                executingServiceIdentityId,
                                agentAttribution: () => attribution =
                                    RbacEndpointSupport.RunAgentAttributionOf(rbac, identity))
                            .ConfigureAwait(false);
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "batch.created",
                            "workflows",
                            "create",
                            "success",
                            "info",
                            "batch",
                            created.BatchId,
                            new
                            {
                                batchId = created.BatchId,
                                projectId = created.ProjectId,
                                workflowId = created.WorkflowId,
                                workflowVersion = created.WorkflowVersion,
                                runCount = created.Runs.Count,
                                initiatedByUserId,
                                executingServiceIdentityId,
                                executingAgentId = attribution.AgentId,
                                executingAgentName = attribution.AgentName,
                                executingAgentInstructionRevision = attribution.InstructionRevision,
                                executingAgentInstructionSha256 = attribution.InstructionsSha256,
                            });
                        foreach (var child in created.Runs)
                        {
                            AuditEndpointSupport.Record(
                                context,
                                audit,
                                "run.started",
                                "workflows",
                                "start",
                                "success",
                                "info",
                                "run",
                                child.RunId,
                                new
                                {
                                    projectId = created.ProjectId,
                                    workflowId = created.WorkflowId,
                                    workflowVersion = created.WorkflowVersion,
                                    batchId = created.BatchId,
                                    initiatedByUserId,
                                    executingServiceIdentityId,
                                    executingAgentId = attribution.AgentId,
                                    executingAgentName = attribution.AgentName,
                                    executingAgentInstructionRevision = attribution.InstructionRevision,
                                    executingAgentInstructionSha256 = attribution.InstructionsSha256,
                                });
                        }

                        return Results.Created($"/api/batches/{created.BatchId}", created);
                    }
                    catch (KeyNotFoundException exception)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
                    }
                    catch (WorkflowArtifactStagingException exception)
                    {
                        return Results.Json(
                            new WorkflowErrorResponseDto(exception.Message, []),
                            statusCode: exception.StatusCode);
                    }
                    catch (ConnectionException exception)
                    {
                        return ConnectionEndpoints.Failure(exception);
                    }
                    catch (ArgumentException exception)
                    {
                        return Results.BadRequest(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
                    }
                    catch (InvalidOperationException exception)
                    {
                        return Results.Conflict(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
                    }
                })
            .WithMetadata(new RequiredScope("run", AgentExecution: true));

        app.MapGet(
            "/api/batches",
            (int? limit, int? offset, string? projectId, string? status, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var accessible = rbac is not null && principal is not null
                    ? rbac.AccessibleProjectIds(principal, RbacPermissions.ProjectRead)
                    : null;
                return Results.Ok(batches.List(
                    limit ?? 50,
                    offset ?? 0,
                    projectId,
                    status,
                    accessible is null ? ProjectAccess.UserId(context) : null,
                    accessible));
            });

        app.MapGet(
            "/api/batches/{batchId}",
            (string batchId, HttpContext context) =>
                batches.Get(batchId, rbac is null ? ProjectAccess.UserId(context) : null) is { } detail
                    ? Results.Ok(detail)
                    : Results.NotFound(new WorkflowErrorResponseDto(
                        $"Batch '{batchId}' was not found.",
                        [])));

        app.MapPost(
                "/api/batches/{batchId}/cancel",
                (string batchId, HttpContext context) =>
                {
                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    try
                    {
                        var detail = batches.Cancel(
                            batchId,
                            rbac is null ? ProjectAccess.UserId(context) : null);
                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "batch.canceled",
                            "workflows",
                            "cancel",
                            "success",
                            "info",
                            "batch",
                            detail.BatchId,
                            new
                            {
                                batchId = detail.BatchId,
                                projectId = detail.ProjectId,
                                workflowId = detail.WorkflowId,
                                workflowVersion = detail.WorkflowVersion,
                                status = detail.Status,
                                runCount = detail.Runs.Count,
                            });
                        return Results.Ok(detail);
                    }
                    catch (KeyNotFoundException exception)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
                    }
                    catch (InvalidOperationException exception)
                    {
                        return Results.Conflict(new WorkflowErrorResponseDto(
                            exception.Message,
                            []));
                    }
                })
            .WithMetadata(new RequiredScope("run", AgentExecution: true));
    }
}
