using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Connections;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.SystemApi;
using StoryForge.App.Workflows;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.App.Web.Workflows;

/// <summary>JSON and SSE endpoints for durable runs and approvals.</summary>
internal static class WorkflowRunEndpoints
{
    private static readonly JsonSerializerOptions EventJsonOptions = new(JsonSerializerDefaults.Web);

    public static void Map(
        WebApplication app,
        WorkflowRunApi runs,
        string workflowsDirectory,
        AuditTrail? audit = null,
        RbacService? rbac = null,
        string? dataDirectory = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(runs);
        var dataRoot = string.IsNullOrWhiteSpace(dataDirectory)
            ? throw new ArgumentException("A data directory is required.", nameof(dataDirectory))
            : dataDirectory;

        app.MapGet(
            "/api/runs",
            (
                int? limit,
                int? offset,
                string? projectId,
                string? status,
                string? workflowId,
                string? workflowVersion,
                HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var accessible = rbac is not null && principal is not null
                    ? rbac.AccessibleProjectIds(principal, RbacPermissions.ProjectRead)
                    : null;
                return Results.Ok(runs.List(
                    limit ?? 50,
                    offset ?? 0,
                    projectId,
                    status,
                    workflowId,
                    workflowVersion,
                    accessible is null ? ProjectAccess.UserId(context) : null,
                    accessible));
            });

        app.MapGet(
            "/api/projects/{projectId}/runs",
            (
                string projectId,
                int? limit,
                int? offset,
                string? status,
                HttpContext context) =>
            {
                var projectRuns = runs.ProjectRuns(
                    projectId,
                    limit ?? 50,
                    offset ?? 0,
                    status,
                    rbac is null ? ProjectAccess.UserId(context) : null);
                return projectRuns is null
                    ? Results.NotFound(new WorkflowErrorResponseDto(
                        $"Project '{projectId}' was not found.",
                        []))
                    : Results.Ok(projectRuns);
            });

        app.MapPost(
            "/api/runs",
            async (
                WorkflowRunStartRequestDto request,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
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

                if (request.Inputs is { ValueKind: not JsonValueKind.Object and not JsonValueKind.Null })
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        "Workflow inputs must be a JSON object.",
                        []));
                }

                try
                {
                    var identity = RbacEndpointSupport.Identity(context);
                    var attribution = RunAgentAttribution.Empty;
                    var initiatedByUserId = RbacEndpointSupport.OwnerIdOf(identity);
                    var executingServiceIdentityId = RbacEndpointSupport.ExecutingServiceIdOf(identity);
                    var (response, error) = await runs
                        .StartAsync(
                            workflowsDirectory,
                            dataRoot,
                            request,
                            cancellationToken,
                            rbac is null ? ProjectAccess.UserId(context) : null,
                            initiatedByUserId,
                            executingServiceIdentityId,
                            agentAttribution: () => attribution =
                                RbacEndpointSupport.RunAgentAttributionOf(rbac, identity))
                        .ConfigureAwait(false);
                    if (response is null)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(error!, []));
                    }

                    context.Items[SystemEndpoints.RunCreatedItem] = true;
                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "run.started",
                        "workflows",
                        "start",
                        "success",
                        "info",
                        "run",
                        response.RunId,
                        new
                        {
                            projectId = request.ProjectId,
                            workflowId = request.WorkflowId,
                            workflowVersion = request.Version,
                            initiatedByUserId,
                            executingServiceIdentityId,
                            executingAgentId = attribution.AgentId,
                            executingAgentName = attribution.AgentName,
                            executingAgentInstructionRevision = attribution.InstructionRevision,
                            executingAgentInstructionSha256 = attribution.InstructionsSha256,
                        });
                    return Results.Accepted($"/api/runs/{response.RunId}", response);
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
                catch (Exception exception) when (
                    exception is ArgumentException or IOException)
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
            "/api/runs/{runId}",
            (string runId) =>
            {
                var run = runs.Get(runId);
                return run is null
                    ? Results.NotFound(new WorkflowErrorResponseDto(
                        $"Run '{runId}' was not found.",
                        []))
                    : Results.Ok(run);
            });

        app.MapGet(
            "/api/runs/{runId}/artifacts",
            (string runId) =>
            {
                var artifacts = runs.Artifacts(runId);
                return artifacts is null
                    ? Results.NotFound(new WorkflowErrorResponseDto(
                        $"Run '{runId}' was not found.",
                        []))
                    : Results.Ok(artifacts);
            });

        app.MapGet(
            "/api/runs/{runId}/steps",
            (string runId) =>
                runs.Steps(runId) is { } steps
                    ? Results.Ok(steps)
                    : Results.NotFound(new WorkflowErrorResponseDto(
                        $"Run '{runId}' was not found.",
                        [])));

        app.MapPost(
            "/api/runs/{runId}/retry",
            (string runId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var result = runs.RetryRun(runId);
                    RecordRun(context, audit, "run.retried", "retry", runId);
                    return Results.Ok(result);
                }
                catch (KeyNotFoundException exception)
                {
                    return Results.NotFound(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(Refused(runs, runId, exception));
                }
            })
            .WithMetadata(new RequiredScope("run", AgentExecution: true));

        app.MapPost(
            "/api/runs/{runId}/steps/{stepId}/retry",
            (string runId, string stepId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var result = runs.RetryStep(runId, stepId);
                    RecordRun(
                        context,
                        audit,
                        "run.step.retried",
                        "retry",
                        runId,
                        new { stepId });
                    return Results.Ok(result);
                }
                catch (KeyNotFoundException exception)
                {
                    return Results.NotFound(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(Refused(runs, runId, exception));
                }
            })
            .WithMetadata(new RequiredScope("run", AgentExecution: true));

        app.MapPost(
            "/api/runs/{runId}/resume",
            (string runId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var result = runs.Resume(runId);
                    RecordRun(context, audit, "run.resumed", "resume", runId);
                    return Results.Accepted($"/api/runs/{runId}", result);
                }
                catch (KeyNotFoundException exception)
                {
                    return Results.NotFound(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(Refused(runs, runId, exception));
                }
            })
            .WithMetadata(new RequiredScope("run", AgentExecution: true));

        app.MapPost(
            "/api/runs/{runId}/cancel",
            (string runId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!runs.Cancel(runId))
                {
                    return Results.NotFound(new WorkflowErrorResponseDto(
                        $"Run '{runId}' was not found or has finished.",
                        []));
                }

                RecordRun(context, audit, "run.cancelled", "cancel", runId);
                return Results.Ok(runs.Get(runId));
            })
            .WithMetadata(new RequiredScope("run", AgentExecution: true));

        app.MapPost(
            "/api/runs/{runId}/steps/{stepId}/decision",
            (
                string runId,
                string stepId,
                WorkflowDecisionRequestDto request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var result = runs.Decide(
                        runId,
                        stepId,
                        request,
                        context.Items["storivara.actor"] as string);
                    RecordRun(
                        context,
                        audit,
                        "run.decision.recorded",
                        "decide",
                        runId,
                        new { stepId, decision = request.Decision });
                    return Results.Ok(result);
                }
                catch (KeyNotFoundException exception)
                {
                    return Results.NotFound(new WorkflowErrorResponseDto(exception.Message, []));
                }
                catch (Exception exception) when (
                    exception is InvalidOperationException or ArgumentException)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(exception.Message, []));
                }
            })
            .WithMetadata(new RequiredScope("approve"));

        app.MapGet(
            "/api/runs/{runId}/events",
            async (string runId, HttpContext context, long? after, CancellationToken cancellationToken) =>
            {
                if (runs.Get(runId) is null)
                {
                    context.Response.StatusCode = StatusCodes.Status404NotFound;
                    await context.Response.WriteAsJsonAsync(
                            new WorkflowErrorResponseDto(
                                $"Run '{runId}' was not found.",
                                []),
                            cancellationToken)
                        .ConfigureAwait(false);
                    return;
                }

                long? lastEventId = null;
                var header = context.Request.Headers["Last-Event-ID"].ToString();
                if (!string.IsNullOrWhiteSpace(header)
                    && long.TryParse(
                        header,
                        NumberStyles.Integer,
                        CultureInfo.InvariantCulture,
                        out var parsedId)
                    && parsedId >= 0)
                {
                    lastEventId = parsedId;
                }

                var cursor = Math.Max(0, after ?? lastEventId ?? 0);
                if (runs.Events(runId, cursor).Count == 0
                    && runs.Get(runId) is { } initial
                    && WorkflowRunStatuses.IsTerminal(initial.Status))
                {
                    // A 204 tells EventSource there is no more stream to reopen.
                    context.Response.StatusCode = StatusCodes.Status204NoContent;
                    return;
                }

                context.Response.ContentType = "text/event-stream";
                context.Response.Headers.CacheControl = "no-cache";
                var idle = 0;
                while (!cancellationToken.IsCancellationRequested)
                {
                    var events = runs.Events(runId, cursor);
                    if (events.Count == 0)
                    {
                        if (runs.Get(runId) is { } currentRun
                            && WorkflowRunStatuses.IsTerminal(currentRun.Status))
                        {
                            break;
                        }

                        // An idle stream still sends a keep-alive comment so
                        // an EventSource reconnect becomes live before the next event.
                        if (idle == 0 || idle % 15 == 0)
                        {
                            await context.Response.WriteAsync(": keep-alive\n\n", cancellationToken)
                                .ConfigureAwait(false);
                            await context.Response.Body.FlushAsync(cancellationToken)
                                .ConfigureAwait(false);
                        }

                        idle++;
                        if (idle > 600)
                        {
                            break;
                        }

                        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken)
                            .ConfigureAwait(false);
                        continue;
                    }

                    idle = 0;
                    foreach (var item in events)
                    {
                        cursor = item.Sequence;
                        var dto = new WorkflowRunEventDto(
                            item.Sequence,
                            item.Type,
                            item.Payload,
                            item.CreatedAt);
                        var frame = new StringBuilder()
                            .Append("id: ").Append(item.Sequence).Append('\n')
                            .Append("data: ")
                            .Append(JsonSerializer.Serialize(dto, EventJsonOptions))
                            .Append("\n\n")
                            .ToString();
                        await context.Response.WriteAsync(frame, cancellationToken)
                            .ConfigureAwait(false);
                    }

                    await context.Response.Body.FlushAsync(cancellationToken)
                        .ConfigureAwait(false);
                    if (runs.Get(runId) is { } current
                        && WorkflowRunStatuses.IsTerminal(current.Status))
                    {
                        break;
                    }
                }
            });
    }

    private static void RecordRun(
        HttpContext context,
        AuditTrail? audit,
        string eventType,
        string action,
        string runId,
        object? metadata = null) =>
        AuditEndpointSupport.Record(
            context,
            audit,
            eventType,
            "workflows",
            action,
            "success",
            "info",
            "run",
            runId,
            metadata);

    private static WorkflowRetryRefusedDto Refused(
        WorkflowRunApi runs,
        string runId,
        InvalidOperationException exception) =>
        new(exception.Message, runs.Get(runId)?.Status ?? "missing");
}
