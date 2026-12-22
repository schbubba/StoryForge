using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Connections;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.SystemApi;
using StoryForge.App.Workflows;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.App.Web.Workflows;

/// <summary>One request to start a workflow run through the host run-start path.</summary>
internal sealed record HostRunStartCommand(
    string? ProjectId,
    string? WorkflowId,
    string? Version,
    JsonElement? Inputs = null,
    string? Provider = null,
    string? Model = null,
    IReadOnlyDictionary<string, string>? Connections = null,
    string? RequestKey = null);

/// <summary>The queued or existing run, or the host problem that refused the start.</summary>
internal sealed record HostRunStartOutcome(
    WorkflowRunStartResponseDto? Response,
    bool Reused,
    IResult? Problem)
{
    public static HostRunStartOutcome Refused(IResult problem) => new(null, false, problem);

    public static HostRunStartOutcome Started(WorkflowRunStartResponseDto response) =>
        new(response, response.Reused, null);
}

/// <summary>
/// Host boundary for starting a workflow run. Operations code requests a run
/// through this interface; the host implementation calls the existing run-start
/// path so package resolution, project checks, authorization, snapshots,
/// attribution, idempotency and audit stay in one place.
/// </summary>
internal interface IHostRunStarter
{
    Task<HostRunStartOutcome> StartAsync(
        HttpContext context,
        HostRunStartCommand command,
        CancellationToken cancellationToken = default);
}

/// <summary>Wraps <see cref="WorkflowRunApi"/> and its endpoint rules.</summary>
internal sealed class HostRunStarter : IHostRunStarter
{
    private readonly WorkflowRunApi _runs;
    private readonly string _workflowsDirectory;
    private readonly string _dataDirectory;
    private readonly AuditTrail? _audit;
    private readonly RbacService? _rbac;

    public HostRunStarter(
        WorkflowRunApi runs,
        string workflowsDirectory,
        string dataDirectory,
        AuditTrail? audit = null,
        RbacService? rbac = null)
    {
        ArgumentNullException.ThrowIfNull(runs);
        ArgumentException.ThrowIfNullOrWhiteSpace(workflowsDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        _runs = runs;
        _workflowsDirectory = workflowsDirectory;
        _dataDirectory = dataDirectory;
        _audit = audit;
        _rbac = rbac;
    }

    public async Task<HostRunStartOutcome> StartAsync(
        HttpContext context,
        HostRunStartCommand command,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(command);

        if (AuditEndpointSupport.EnsureAvailable(_audit) is { } unavailable)
        {
            return HostRunStartOutcome.Refused(unavailable);
        }

        if (_rbac is not null
            && !string.IsNullOrWhiteSpace(command.ProjectId)
            && RbacEndpointSupport.RequireProject(
                context,
                _rbac,
                command.ProjectId,
                RbacPermissions.WorkflowExecute) is { } problem)
        {
            return HostRunStartOutcome.Refused(problem);
        }

        if (command.Inputs is { ValueKind: not JsonValueKind.Object and not JsonValueKind.Null })
        {
            return HostRunStartOutcome.Refused(Results.BadRequest(new WorkflowErrorResponseDto(
                "Workflow inputs must be a JSON object.",
                [])));
        }

        try
        {
            var identity = RbacEndpointSupport.Identity(context);
            var attribution = RunAgentAttribution.Empty;
            var initiatedByUserId = RbacEndpointSupport.OwnerIdOf(identity);
            var executingServiceIdentityId = RbacEndpointSupport.ExecutingServiceIdOf(identity);
            var request = new WorkflowRunStartRequestDto(
                command.WorkflowId ?? string.Empty,
                command.Version ?? string.Empty,
                command.Inputs,
                command.Provider,
                command.Model,
                command.ProjectId,
                command.Connections,
                command.RequestKey);
            var (response, error) = await _runs
                .StartAsync(
                    _workflowsDirectory,
                    _dataDirectory,
                    request,
                    cancellationToken,
                    _rbac is null ? ProjectAccess.UserId(context) : null,
                    initiatedByUserId,
                    executingServiceIdentityId,
                    agentAttribution: () => attribution =
                        RbacEndpointSupport.RunAgentAttributionOf(_rbac, identity))
                .ConfigureAwait(false);
            if (response is null)
            {
                return HostRunStartOutcome.Refused(Results.NotFound(
                    new WorkflowErrorResponseDto(error!, [])));
            }

            context.Items[SystemEndpoints.RunCreatedItem] = true;
            AuditEndpointSupport.Record(
                context,
                _audit,
                "run.started",
                "workflows",
                "start",
                "success",
                "info",
                "run",
                response.RunId,
                new
                {
                    projectId = command.ProjectId,
                    workflowId = command.WorkflowId,
                    workflowVersion = command.Version,
                    initiatedByUserId,
                    executingServiceIdentityId,
                    executingAgentId = attribution.AgentId,
                    executingAgentName = attribution.AgentName,
                    executingAgentInstructionRevision = attribution.InstructionRevision,
                    executingAgentInstructionSha256 = attribution.InstructionsSha256,
                    requestKey = response.RequestKey,
                    reused = response.Reused,
                });
            return HostRunStartOutcome.Started(response);
        }
        catch (KeyNotFoundException exception)
        {
            return HostRunStartOutcome.Refused(Results.NotFound(
                new WorkflowErrorResponseDto(exception.Message, [])));
        }
        catch (WorkflowArtifactStagingException exception)
        {
            return HostRunStartOutcome.Refused(Results.Json(
                new WorkflowErrorResponseDto(exception.Message, []),
                statusCode: exception.StatusCode));
        }
        catch (ConnectionException exception)
        {
            return HostRunStartOutcome.Refused(ConnectionEndpoints.Failure(exception));
        }
        catch (Exception exception) when (
            exception is ArgumentException or IOException)
        {
            return HostRunStartOutcome.Refused(Results.BadRequest(
                new WorkflowErrorResponseDto(exception.Message, [])));
        }
        catch (InvalidOperationException exception)
        {
            return HostRunStartOutcome.Refused(Results.Conflict(
                new WorkflowErrorResponseDto(exception.Message, [])));
        }
    }
}
