using StoryForge.App.Workflows;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.App.Web.Connections;

/// <summary>
/// Re-checks the project grant and runtime secret status before each dispatch,
/// then signs one short-lived capability for the step attempt.
/// </summary>
internal sealed class WorkflowStepConnectionAuthorizer : IWorkflowStepConnectionAuthorizer
{
    private readonly ConnectionService _connections;
    private readonly CapabilityTokenIssuer _issuer;

    public WorkflowStepConnectionAuthorizer(
        ConnectionService connections,
        CapabilityTokenIssuer issuer)
    {
        ArgumentNullException.ThrowIfNull(connections);
        ArgumentNullException.ThrowIfNull(issuer);
        _connections = connections;
        _issuer = issuer;
    }

    public async Task<WorkflowStepAuthorizationResult> AuthorizeAsync(
        WorkflowStepAuthorizationRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);

        try
        {
            await _connections.RequireUseAsync(
                    request.ProjectId,
                    request.ConnectionId,
                    request.Operation,
                    expectedServiceKind: request.ServiceKind,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ConnectionException exception) when (
            ConnectionDefaults.IsUnboundDefault(exception, request.ConnectionId))
        {
            // A non-keyed installation default has no connection row; the
            // provider settings path still handles it.
        }
        catch (ConnectionException exception)
        {
            var code = exception.Code ?? "workflow_connection_refused";
            throw new WorkflowConnectionException(
                code,
                $"Project '{request.ProjectId}' cannot use service kind "
                + $"'{request.ServiceKind}' operation '{request.Operation}' with "
                + $"connection '{request.ConnectionId}': {exception.Message}");
        }

        var token = _issuer.Issue(
            request.RunId,
            request.StepId,
            request.Attempt,
            request.ProjectId,
            request.ConnectionId,
            request.Operation,
            request.StepTimeout);
        return new WorkflowStepAuthorizationResult(
            request.ServiceKind,
            request.Operation,
            request.ConnectionId,
            token);
    }
}
