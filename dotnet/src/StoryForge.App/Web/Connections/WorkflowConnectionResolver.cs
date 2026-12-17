using StoryForge.Conductor.Workflows;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Connections;

/// <summary>
/// The narrow connection, grant, and project lookup used during workflow
/// connection resolution.
/// </summary>
internal interface IWorkflowConnectionLookup
{
    bool ProjectExists(string projectId);

    ConnectionRecord? FindConnection(string connectionId);

    IReadOnlyList<ConnectionGrantRecord> ListActiveGrants(string projectId);

    ConnectionDefaultRecord? FindDefault(string projectId, string serviceKind);
}

/// <summary>Read-only workflow connection lookup backed by app.db.</summary>
internal sealed class ConnectionWorkflowLookup : IWorkflowConnectionLookup
{
    private readonly ConnectionStore _store;
    private readonly IProjectStore _projects;

    public ConnectionWorkflowLookup(ConnectionStore store, IProjectStore projects)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);
        _store = store;
        _projects = projects;
    }

    public bool ProjectExists(string projectId) =>
        _projects.Get(projectId) is not null;

    public ConnectionRecord? FindConnection(string connectionId) =>
        _store.FindConnection(connectionId);

    public IReadOnlyList<ConnectionGrantRecord> ListActiveGrants(string projectId) =>
        _store.ListActiveGrants(projectId);

    public ConnectionDefaultRecord? FindDefault(string projectId, string serviceKind) =>
        _store.FindDefault(projectId, serviceKind);
}

internal delegate Task WorkflowConnectionUseGuard(
    string projectId,
    string connectionId,
    string operation,
    string? expectedServiceKind,
    CancellationToken cancellationToken);

/// <summary>
/// Resolves workflow connections from project defaults or active grants and
/// re-checks the use guard for every selected operation.
/// </summary>
internal sealed class WorkflowConnectionResolver
{
    private readonly IWorkflowConnectionLookup _lookup;
    private readonly WorkflowConnectionUseGuard _requireUse;

    public WorkflowConnectionResolver(
        IWorkflowConnectionLookup lookup,
        WorkflowConnectionUseGuard requireUse)
    {
        ArgumentNullException.ThrowIfNull(lookup);
        ArgumentNullException.ThrowIfNull(requireUse);
        _lookup = lookup;
        _requireUse = requireUse;
    }

    /// <summary>
    /// Resolves every provider or media step's service kind before a run is
    /// queued. An explicit entry must match a declared step service kind; with
    /// no entry the project default is selected when its grant covers the
    /// operation, then the single active grant, and zero grants keep the
    /// installation default path. A selected connection that cannot be used is
    /// refused; it never falls back to another connection or the default.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> ResolveAsync(
        string projectId,
        WorkflowPackage package,
        IReadOnlyDictionary<string, string>? requested,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(package);
        RequireProject(projectId);

        var required = new SortedDictionary<string, SortedSet<string>>(StringComparer.Ordinal);
        foreach (var step in package.Steps)
        {
            if (string.IsNullOrWhiteSpace(step.ServiceKind)
                || string.IsNullOrWhiteSpace(step.Operation))
            {
                continue;
            }

            var serviceKind = step.ServiceKind.Trim();
            if (!required.TryGetValue(serviceKind, out var operations))
            {
                operations = new SortedSet<string>(StringComparer.Ordinal);
                required[serviceKind] = operations;
            }

            operations.Add(step.Operation.Trim());
        }

        var explicitConnections = new Dictionary<string, string>(StringComparer.Ordinal);
        if (requested is not null)
        {
            foreach (var pair in requested)
            {
                var serviceKind = (pair.Key ?? string.Empty).Trim();
                if (serviceKind.Length == 0)
                {
                    throw new ConnectionException(
                        400,
                        "A connections entry must name a service kind.",
                        "workflow_connection_invalid");
                }

                if (!required.ContainsKey(serviceKind))
                {
                    throw new ConnectionException(
                        400,
                        $"The run names a connection for service kind '{serviceKind}', "
                        + "but no provider or media step declares that service kind.",
                        "workflow_connection_not_required");
                }

                var connectionId = (pair.Value ?? string.Empty).Trim();
                if (!ConnectionService.IsValidConnectionId(connectionId))
                {
                    throw new ConnectionException(
                        400,
                        $"The connections entry for service kind '{serviceKind}' has an invalid connection id.",
                        "workflow_connection_invalid");
                }

                if (ConnectionDefaults.IsDefaultConnectionId(connectionId))
                {
                    throw new ConnectionException(
                        400,
                        "Installation default connections stay implicit through provider "
                        + "settings and cannot be selected in 'connections'.",
                        "workflow_connection_default_not_selectable");
                }

                if (!explicitConnections.TryAdd(serviceKind, connectionId))
                {
                    throw new ConnectionException(
                        400,
                        $"The connections object names service kind '{serviceKind}' more than once.",
                        "workflow_connection_invalid");
                }
            }
        }

        var resolved = new Dictionary<string, string>(StringComparer.Ordinal);
        foreach (var (serviceKind, operations) in required)
        {
            string? selected;
            if (explicitConnections.TryGetValue(serviceKind, out var requestedId))
            {
                selected = requestedId;
            }
            else
            {
                var serviceGrants = _lookup.ListActiveGrants(projectId)
                    .Where(grant => string.Equals(
                        grant.ServiceKind,
                        serviceKind,
                        StringComparison.Ordinal))
                    .ToArray();
                var defaultConnection = _lookup.FindDefault(projectId, serviceKind);
                var defaultGrant = defaultConnection is null
                    ? null
                    : serviceGrants.FirstOrDefault(grant => string.Equals(
                        grant.ConnectionId,
                        defaultConnection.ConnectionId,
                        StringComparison.Ordinal));
                var defaultRecord = defaultConnection is null
                    ? null
                    : _lookup.FindConnection(defaultConnection.ConnectionId);
                if (defaultGrant is not null
                    && defaultRecord is { Status: "active" }
                    && string.Equals(
                        defaultRecord.ServiceKind,
                        serviceKind,
                        StringComparison.Ordinal)
                    && operations.All(operation =>
                        defaultGrant.Operations.Contains(operation, StringComparer.Ordinal)))
                {
                    selected = defaultGrant.ConnectionId;
                }
                else
                {
                    var userGrants = serviceGrants
                        .Where(grant => _lookup.FindConnection(grant.ConnectionId)
                            is { OwnerUserId: not null })
                        .ToArray();
                    if (userGrants.Length == 0)
                    {
                        // No active user grant: bind the installation default id.
                        selected = ConnectionDefaults.DefaultConnectionId(serviceKind);
                        foreach (var operation in operations)
                        {
                            try
                            {
                                await RequireWorkflowConnectionAsync(
                                        projectId,
                                        selected,
                                        serviceKind,
                                        operation,
                                        cancellationToken)
                                    .ConfigureAwait(false);
                            }
                            catch (ConnectionException exception) when (
                                ConnectionDefaults.IsUnboundDefault(exception, selected))
                            {
                                // A non-keyed default has no connection row; the
                                // provider settings path still handles it.
                            }
                        }

                        resolved[serviceKind] = selected;
                        continue;
                    }

                    var granted = userGrants
                        .Where(grant => operations.All(operation =>
                            grant.Operations.Contains(operation, StringComparer.Ordinal)))
                        .Select(grant => grant.ConnectionId)
                        .Distinct(StringComparer.Ordinal)
                        .ToArray();
                    if (granted.Length == 0)
                    {
                        throw new ConnectionException(
                            403,
                            $"Project '{projectId}' has an active grant for service kind "
                            + $"'{serviceKind}', but none allows operations "
                            + $"{string.Join(", ", operations)}.",
                            "connection_grant_operation_denied");
                    }

                    if (granted.Length > 1)
                    {
                        throw new ConnectionException(
                            409,
                            $"Project '{projectId}' has more than one active grant for service kind "
                            + $"'{serviceKind}' and operations {string.Join(", ", operations)}. "
                            + "Name one connection in 'connections'.",
                            "workflow_connection_ambiguous");
                    }

                    selected = granted[0];
                }
            }

            foreach (var operation in operations)
            {
                await RequireWorkflowConnectionAsync(
                        projectId,
                        selected,
                        serviceKind,
                        operation,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            resolved[serviceKind] = selected;
        }

        return resolved;
    }

    private async Task RequireWorkflowConnectionAsync(
        string projectId,
        string connectionId,
        string serviceKind,
        string operation,
        CancellationToken cancellationToken)
    {
        try
        {
            await _requireUse(
                    projectId,
                    connectionId,
                    operation,
                    serviceKind,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ConnectionException exception)
        {
            var code = exception.Code ?? "workflow_connection_refused";
            throw new ConnectionException(
                exception.StatusCode,
                $"Cannot use service kind '{serviceKind}' operation '{operation}' "
                + $"with connection '{connectionId}' for project '{projectId}': "
                + exception.Message,
                code);
        }
    }

    private void RequireProject(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId) || !_lookup.ProjectExists(projectId))
        {
            throw new ConnectionException(404, $"Project '{projectId}' was not found.");
        }
    }
}
