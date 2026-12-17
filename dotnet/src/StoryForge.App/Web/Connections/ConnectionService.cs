using System.Text.Json;
using System.Text.Json.Nodes;
using System.Text.RegularExpressions;
using InferencePlatform.Generated.Models;
using StoryForge.App.Web.Settings;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Projects;
using StoryForge.Core.Users;

namespace StoryForge.App.Web.Connections;

/// <summary>
/// Connection metadata and project grant rules. Secrets stay in the runtime
/// vault: this service forwards only write-only credential changes and never
/// reads, stores, logs or returns a secret value.
/// </summary>
public sealed class ConnectionService
{
    public const string LocalOwnerUserId = UserIds.LocalOwner;
    private static readonly string[] InferenceOperations = ["chat", "list_models", "health"];
    private static readonly string[] MediaOperations = ["generate"];
    private static readonly Regex ConnectionIdPattern = new(
        "^[a-z0-9][a-z0-9-]*$",
        RegexOptions.CultureInvariant);
    private static readonly Regex ServiceKindPattern = new(
        "^(inference|media):([a-z0-9][a-z0-9-]*)$",
        RegexOptions.CultureInvariant);
    private static readonly Regex PublicConfigKeyPattern = new(
        "^[A-Za-z][A-Za-z0-9_-]{0,63}$",
        RegexOptions.CultureInvariant);
    private static readonly JsonSerializerOptions VerificationJsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly ConnectionStore _store;
    private readonly ProviderSettingsTransport _transport;
    private readonly IProjectStore _projects;
    private readonly ConnectionDefaults _defaults;

    internal ConnectionService(
        ConnectionStore store,
        ProviderSettingsTransport transport,
        IProjectStore projects)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(transport);
        ArgumentNullException.ThrowIfNull(projects);
        _store = store;
        _transport = transport;
        _projects = projects;
        _defaults = new ConnectionDefaults(store, transport);
    }

    public async Task<ConnectionListDto> ListAsync(
        CancellationToken cancellationToken = default)
    {
        var catalog = await _defaults.SyncAsync(cancellationToken)
            .ConfigureAwait(false);
        var items = new List<ConnectionDto>();
        foreach (var record in _store.ListConnections())
        {
            var secretSet = record.OwnerUserId is null
                ? catalog.SecretSet.TryGetValue(record.ConnectionId, out var available)
                    && available
                : (await ReadRuntimeCredentialAsync(record.ConnectionId, cancellationToken)
                    .ConfigureAwait(false)).ApiKeySet == true;
            items.Add(ToDto(record, secretSet));
        }

        return new ConnectionListDto(items);
    }

    public async Task<ConnectionDto> CreateAsync(
        ConnectionCreateRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var (serviceKind, _) = ParseServiceKind(request.ServiceKind);
        var catalog = await _defaults.SyncAsync(cancellationToken).ConfigureAwait(false);
        if (!catalog.IsKnownServiceKind(serviceKind))
        {
            throw new ConnectionException(
                400,
                $"serviceKind '{serviceKind}' is not a keyed runtime integration.");
        }

        var label = ValidateLabel(request.Label, "label", 120);
        var accountLabel = ValidateOptionalText(request.AccountLabel, "accountLabel", 200);
        var publicConfig = NormalizePublicConfig(
            request.PublicConfig,
            serviceKind,
            catalog.PublicConfigFor(serviceKind));
        var now = DateTimeOffset.UtcNow;
        var connectionId = "conn-" + Guid.NewGuid().ToString("N");
        var record = new ConnectionRecord(
            connectionId,
            LocalOwnerUserId,
            serviceKind,
            label,
            accountLabel,
            serviceKind.StartsWith("inference:", StringComparison.Ordinal) ? "bearer" : "none",
            publicConfig,
            "connection-" + connectionId,
            "active",
            now,
            now,
            null);
        _store.CreateUserConnection(record);
        return ToDto(record, false);
    }

    public async Task<ConnectionDto> UpdateAsync(
        string connectionId,
        ConnectionUpdateRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (request.Label is null
            && request.AccountLabel is null
            && request.Status is null
            && request.PublicConfig is null)
        {
            throw new ConnectionException(
                400,
                "The body must set 'label', 'accountLabel', 'status' or 'publicConfig'.");
        }

        var current = await RequireUserConnectionAsync(connectionId, cancellationToken)
            .ConfigureAwait(false);
        var label = request.Label is null
            ? current.Label
            : ValidateLabel(request.Label, "label", 120);
        var accountLabel = request.AccountLabel is null
            ? current.AccountLabel
            : ValidateOptionalText(request.AccountLabel, "accountLabel", 200);
        var status = request.Status is null
            ? current.Status
            : ValidateStatus(request.Status);
        string publicConfig;
        if (request.PublicConfig is null)
        {
            publicConfig = current.PublicConfigJson;
        }
        else
        {
            var catalog = await _defaults.SyncAsync(cancellationToken).ConfigureAwait(false);
            publicConfig = NormalizePublicConfig(
                request.PublicConfig,
                current.ServiceKind,
                catalog.PublicConfigFor(current.ServiceKind));
        }
        var updated = _store.UpdateUserConnection(
                connectionId,
                label,
                accountLabel,
                status,
                publicConfig,
                DateTimeOffset.UtcNow,
                revokeGrants: status == "disabled")
            ?? throw NotFound(connectionId);
        var secretSet = await TryReadSecretSetAsync(connectionId, cancellationToken)
            .ConfigureAwait(false);
        return ToDto(updated, secretSet);
    }

    public async Task DisableAsync(
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        _ = await RequireUserConnectionAsync(connectionId, cancellationToken)
            .ConfigureAwait(false);
        if (!_store.DisableUserConnection(connectionId, DateTimeOffset.UtcNow))
        {
            throw NotFound(connectionId);
        }
    }

    public async Task<ConnectionDto> VerifyAsync(
        string connectionId,
        CancellationToken cancellationToken = default)
    {
        var current = await RequireUserConnectionAsync(connectionId, cancellationToken)
            .ConfigureAwait(false);
        ConnectionVerificationResponse response;
        try
        {
            response = await _transport
                .VerifyConnectionAsync(
                    connectionId,
                    current.ServiceKind,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderSettingsException exception)
        {
            throw RuntimeVerificationFailure(exception);
        }

        if (!string.Equals(response.ServiceKind, current.ServiceKind, StringComparison.Ordinal)
            || response.Passed is not bool passed
            || response.StatusCode is not int statusCode
            || statusCode is < 100 or > 599
            || response.LatencyMs is not double latency
            || !double.IsFinite(latency)
            || latency < 0
            || response.CheckedAt is not DateTimeOffset checkedAt
            || response.Detail is not { Length: > 0 and <= 500 } detail
            || detail.Any(char.IsControl))
        {
            throw ConnectionException.BadPayload();
        }

        var summary = new ConnectionVerificationSummaryDto(
            passed,
            statusCode,
            latency,
            checkedAt,
            detail);
        var summaryJson = JsonSerializer.Serialize(summary, VerificationJsonOptions);
        var updated = _store.RecordVerification(
                connectionId,
                passed,
                checkedAt,
                summaryJson,
                DateTimeOffset.UtcNow)
            ?? throw NotFound(connectionId);
        var secretSet = await TryReadSecretSetAsync(connectionId, cancellationToken)
            .ConfigureAwait(false);
        return ToDto(updated, secretSet);
    }

    public async Task<ConnectionCredentialStatusDto> UpdateCredentialAsync(
        string connectionId,
        string? apiKey,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        if (apiKey is not null && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ConnectionException(400, "apiKey must not be blank.");
        }

        _ = await RequireUserConnectionAsync(connectionId, cancellationToken)
            .ConfigureAwait(false);
        IntegrationCredentialStatusResponse response;
        try
        {
            response = await _transport
                .UpdateConnectionCredentialAsync(connectionId, apiKey, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (ProviderSettingsException exception)
        {
            throw RuntimeCredentialFailure(exception);
        }

        if (response.ApiKeySet is not bool apiKeySet
            || response.RestartRequired is not bool restartRequired
            || response.ApiKeySource is not { } source
            || ConnectionSourceText(source) is not { } sourceText)
        {
            throw ConnectionException.BadPayload();
        }

        return new ConnectionCredentialStatusDto(
            connectionId,
            apiKeySet,
            sourceText,
            restartRequired,
            string.IsNullOrWhiteSpace(response.Warning) ? null : response.Warning);
    }

    public ProjectConnectionGrantListDto ListGrants(string projectId)
    {
        RequireProject(projectId);
        var connections = _store.ListConnections()
            .ToDictionary(connection => connection.ConnectionId, StringComparer.Ordinal);
        var defaults = _store.ListDefaults(projectId)
            .ToDictionary(defaultConnection => defaultConnection.ServiceKind, StringComparer.Ordinal);
        var grants = _store.ListActiveGrants(projectId)
            .Where(grant => connections.ContainsKey(grant.ConnectionId))
            .Select(grant => ToGrantDto(
                grant,
                connections[grant.ConnectionId],
                defaults.TryGetValue(grant.ServiceKind, out var defaultConnection)
                && string.Equals(
                    defaultConnection.ConnectionId,
                    grant.ConnectionId,
                    StringComparison.Ordinal)))
            .ToArray();
        return new ProjectConnectionGrantListDto(grants);
    }

    public async Task<ProjectConnectionGrantDto> PutGrantAsync(
        string projectId,
        string connectionId,
        ConnectionGrantRequestDto request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireProject(projectId);
        var (connection, _) = await RequireConnectionAsync(connectionId, cancellationToken)
            .ConfigureAwait(false);
        EnsureOwnedOrDefault(connection);
        if (connection.Status != "active")
        {
            throw new ConnectionException(
                400,
                $"Connection '{connection.ConnectionId}' is disabled.");
        }

        var operations = ValidateGrantOperations(connection.ServiceKind, request.Operations);
        var grant = _store.UpsertGrant(
            projectId,
            connection.ConnectionId,
            connection.ServiceKind,
            operations,
            LocalOwnerUserId,
            DateTimeOffset.UtcNow,
            request.Default);
        var isDefault = string.Equals(
            _store.FindDefault(projectId, connection.ServiceKind)?.ConnectionId,
            connection.ConnectionId,
            StringComparison.Ordinal);
        return ToGrantDto(grant, connection, isDefault);
    }

    public void RevokeGrant(string projectId, string connectionId)
    {
        RequireProject(projectId);
        if (!_store.RevokeGrant(projectId, connectionId, DateTimeOffset.UtcNow))
        {
            throw new ConnectionException(
                404,
                $"Active grant for connection '{connectionId}' was not found in this project.");
        }
    }

    /// <summary>
    /// The host-side guard for using a connection in a project. It checks an
    /// active grant, the requested operation and the runtime secret status; it
    /// returns only non-secret metadata and throws before any provider call.
    /// </summary>
    public async Task<ConnectionDto> RequireUseAsync(
        string projectId,
        string connectionId,
        string operation,
        string? expectedServiceKind = null,
        CancellationToken cancellationToken = default)
    {
        RequireProject(projectId);
        var (connection, catalog) = await RequireConnectionAsync(
                connectionId,
                cancellationToken)
            .ConfigureAwait(false);
        EnsureOwnedOrDefault(connection);
        if (!string.IsNullOrWhiteSpace(expectedServiceKind)
            && !string.Equals(
                connection.ServiceKind,
                expectedServiceKind.Trim(),
                StringComparison.Ordinal))
        {
            throw new ConnectionException(
                400,
                $"Connection '{connection.ConnectionId}' has service kind "
                + $"'{connection.ServiceKind}', not '{expectedServiceKind.Trim()}'.",
                "workflow_connection_service_mismatch");
        }

        if (connection.Status != "active")
        {
            throw new ConnectionException(
                409,
                $"Connection '{connection.ConnectionId}' is disabled.",
                "connection_disabled");
        }

        var operationName = (operation ?? string.Empty).Trim();
        var allowed = AllowedOperations(connection.ServiceKind);
        if (!allowed.Contains(operationName, StringComparer.Ordinal))
        {
            throw new ConnectionException(
                403,
                $"Operation '{operationName}' is not allowed for service kind '{connection.ServiceKind}'.",
                "connection_operation_not_allowed");
        }

        if (connection.OwnerUserId is not null)
        {
            var grant = _store.FindActiveGrant(projectId, connection.ConnectionId);
            if (grant is null)
            {
                throw new ConnectionException(
                    403,
                    $"Project '{projectId}' has no active grant for connection '{connection.ConnectionId}'.",
                    "connection_grant_missing");
            }

            if (!grant.Operations.Contains(operationName, StringComparer.Ordinal))
            {
                throw new ConnectionException(
                    403,
                    $"The grant does not allow operation '{operationName}' on connection '{connection.ConnectionId}'.",
                    "connection_grant_operation_denied");
            }
        }

        bool secretSet;
        if (connection.OwnerUserId is null)
        {
            catalog ??= await _defaults.SyncAsync(cancellationToken).ConfigureAwait(false);
            secretSet = catalog.SecretSet.TryGetValue(connection.ConnectionId, out var available)
                && available;
        }
        else
        {
            var response = await ReadRuntimeCredentialAsync(
                    connection.ConnectionId,
                    cancellationToken)
                .ConfigureAwait(false);
            if (response.ApiKeySet != true
                && !string.IsNullOrWhiteSpace(response.Warning))
            {
                throw new ConnectionException(
                    503,
                    "The connection credential vault is unavailable.",
                    "connection_vault_unavailable");
            }

            secretSet = response.ApiKeySet == true;
        }

        if (!secretSet)
        {
            throw new ConnectionException(
                409,
                $"Connection '{connection.ConnectionId}' has no available credential.",
                "connection_secret_missing");
        }

        return ToDto(connection, true);
    }

    /// <summary>
    /// Resolves every provider or media step's service kind before a run is
    /// queued. An explicit entry must match a declared step service kind; with
    /// no entry the project default is selected when its grant covers the
    /// operation, then the single active grant, and zero grants keep the
    /// installation default path. A selected connection that cannot be used is
    /// refused; it never falls back to another connection or the default.
    /// </summary>
    public async Task<IReadOnlyDictionary<string, string>> ResolveWorkflowConnectionsAsync(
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
                if (connectionId.Length == 0
                    || !ConnectionIdPattern.IsMatch(connectionId))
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
                var serviceGrants = _store.ListActiveGrants(projectId)
                    .Where(grant => string.Equals(
                        grant.ServiceKind,
                        serviceKind,
                        StringComparison.Ordinal))
                    .ToArray();
                var defaultConnection = _store.FindDefault(projectId, serviceKind);
                var defaultGrant = defaultConnection is null
                    ? null
                    : serviceGrants.FirstOrDefault(grant => string.Equals(
                        grant.ConnectionId,
                        defaultConnection.ConnectionId,
                        StringComparison.Ordinal));
                var defaultRecord = defaultConnection is null
                    ? null
                    : _store.FindConnection(defaultConnection.ConnectionId);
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
                        .Where(grant => _store.FindConnection(grant.ConnectionId)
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
            await RequireUseAsync(
                    projectId,
                    connectionId,
                    operation,
                    expectedServiceKind: serviceKind,
                    cancellationToken: cancellationToken)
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

    private async Task<IntegrationCredentialStatusResponse> ReadRuntimeCredentialAsync(
        string connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            var response = await _transport
                .ReadConnectionCredentialAsync(connectionId, cancellationToken)
                .ConfigureAwait(false);
            if (response.ApiKeySet is null)
            {
                throw ConnectionException.BadPayload();
            }

            return response;
        }
        catch (ProviderSettingsException exception)
        {
            throw RuntimeCredentialFailure(exception);
        }
    }

    private async Task<bool> TryReadSecretSetAsync(
        string connectionId,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await ReadRuntimeCredentialAsync(connectionId, cancellationToken)
                .ConfigureAwait(false)).ApiKeySet == true;
        }
        catch (ConnectionException)
        {
            return false;
        }
    }

    private async Task<ConnectionRecord> RequireUserConnectionAsync(
        string connectionId,
        CancellationToken cancellationToken)
    {
        var (record, _) = await RequireConnectionAsync(connectionId, cancellationToken)
            .ConfigureAwait(false);
        if (record.OwnerUserId is null)
        {
            throw new ConnectionException(
                409,
                "Installation default connections are managed through provider settings.");
        }

        EnsureOwnedOrDefault(record);
        return record;
    }

    private async Task<(ConnectionRecord Connection, ConnectionCatalogSnapshot? Catalog)>
        RequireConnectionAsync(
            string connectionId,
            CancellationToken cancellationToken)
    {
        if (string.IsNullOrWhiteSpace(connectionId)
            || !ConnectionIdPattern.IsMatch(connectionId))
        {
            throw new ConnectionException(400, "The connection id is invalid.");
        }

        ConnectionCatalogSnapshot? catalog = null;
        if (ConnectionDefaults.IsDefaultConnectionId(connectionId))
        {
            catalog = await _defaults.SyncAsync(cancellationToken).ConfigureAwait(false);
        }

        var record = _store.FindConnection(connectionId) ?? throw NotFound(connectionId);
        return (record, catalog);
    }

    private static ConnectionException RuntimeCredentialFailure(
        ProviderSettingsException exception) =>
        exception.StatusCode == 500
            ? new ConnectionException(
                503,
                "The connection credential vault is unavailable.",
                "connection_vault_unavailable")
            : new ConnectionException(exception.StatusCode, exception.Message);

    private static ConnectionException RuntimeVerificationFailure(
        ProviderSettingsException exception) =>
        exception.StatusCode switch
        {
            404 => new ConnectionException(409, exception.Message),
            500 => new ConnectionException(
                503,
                "The connection credential vault is unavailable."),
            _ => new ConnectionException(exception.StatusCode, exception.Message),
        };

    private void RequireProject(string projectId)
    {
        if (string.IsNullOrWhiteSpace(projectId) || _projects.Get(projectId) is null)
        {
            throw new ConnectionException(404, $"Project '{projectId}' was not found.");
        }
    }

    private static void EnsureOwnedOrDefault(ConnectionRecord record)
    {
        if (record.OwnerUserId is not null
            && !string.Equals(record.OwnerUserId, LocalOwnerUserId, StringComparison.Ordinal))
        {
            throw new ConnectionException(
                404,
                $"Connection '{record.ConnectionId}' was not found.");
        }
    }

    private static ConnectionException NotFound(string connectionId) =>
        new(404, $"Connection '{connectionId}' was not found.");

    private static ConnectionDto ToDto(ConnectionRecord record, bool secretSet) =>
        new(
            record.ConnectionId,
            record.OwnerUserId,
            record.ServiceKind,
            record.Label,
            record.AccountLabel,
            record.Status,
            secretSet,
            record.VerifiedAt,
            record.CreatedAt,
            record.UpdatedAt,
            ParseVerification(record.VerificationJson));

    private static ConnectionVerificationSummaryDto? ParseVerification(string? json)
    {
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<ConnectionVerificationSummaryDto>(
                json,
                VerificationJsonOptions);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static ProjectConnectionGrantDto ToGrantDto(
        ConnectionGrantRecord grant,
        ConnectionRecord connection,
        bool isDefault) =>
        new(
            grant.GrantId,
            grant.ProjectId,
            grant.ConnectionId,
            grant.ServiceKind,
            connection.Label,
            connection.Status,
            grant.Operations,
            isDefault,
            grant.GrantedByUserId,
            grant.CreatedAt);

    private static (string ServiceKind, string[] Operations) ParseServiceKind(string? serviceKind)
    {
        var value = (serviceKind ?? string.Empty).Trim();
        var match = ServiceKindPattern.Match(value);
        if (!match.Success || match.Groups[2].Value.Length > 80)
        {
            throw new ConnectionException(
                400,
                "serviceKind must name 'inference:<id>' or 'media:<id>'.");
        }

        return (value, match.Groups[1].Value == "inference"
            ? InferenceOperations
            : MediaOperations);
    }

    private static string[] AllowedOperations(string serviceKind) =>
        serviceKind.StartsWith("inference:", StringComparison.Ordinal)
            ? InferenceOperations
            : MediaOperations;

    private static string[] ValidateGrantOperations(
        string serviceKind,
        IReadOnlyList<string>? operations)
    {
        if (operations is null || operations.Count == 0)
        {
            throw new ConnectionException(400, "operations must contain at least one operation.");
        }

        var allowed = AllowedOperations(serviceKind);
        var chosen = new List<string>();
        foreach (var raw in operations)
        {
            var operation = (raw ?? string.Empty).Trim();
            if (!allowed.Contains(operation, StringComparer.Ordinal))
            {
                throw new ConnectionException(
                    400,
                    $"Operation '{operation}' is not allowed for service kind '{serviceKind}'.");
            }

            if (!chosen.Contains(operation, StringComparer.Ordinal))
            {
                chosen.Add(operation);
            }
        }

        return chosen.ToArray();
    }

    private static string ValidateLabel(string? value, string field, int maxLength)
    {
        var label = (value ?? string.Empty).Trim();
        if (label.Length == 0 || label.Length > maxLength || label.Any(char.IsControl))
        {
            throw new ConnectionException(
                400,
                $"{field} must be 1 to {maxLength} characters without control characters.");
        }

        return label;
    }

    private static string? ValidateOptionalText(string? value, string field, int maxLength)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (text.Length > maxLength || text.Any(char.IsControl))
        {
            throw new ConnectionException(
                400,
                $"{field} must be at most {maxLength} characters without control characters.");
        }

        return text;
    }

    private static string ValidateStatus(string value)
    {
        var status = value.Trim();
        if (status is not ("active" or "disabled"))
        {
            throw new ConnectionException(400, "status must be 'active' or 'disabled'.");
        }

        return status;
    }

    private static string NormalizePublicConfig(
        JsonElement? config,
        string serviceKind,
        IReadOnlyList<PublicConfigFieldSpec> declaredFields)
    {
        if (config is null || config.Value.ValueKind == JsonValueKind.Null)
        {
            return "{}";
        }

        if (config.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ConnectionException(400, "publicConfig must be a JSON object.");
        }

        var declared = new Dictionary<string, PublicConfigFieldSpec>(StringComparer.Ordinal);
        foreach (var field in declaredFields)
        {
            declared[field.Name] = field;
        }

        var keys = new HashSet<string>(StringComparer.Ordinal);
        var normalized = new JsonObject();
        foreach (var property in config.Value.EnumerateObject())
        {
            var key = property.Name;
            if (!keys.Add(key))
            {
                throw new ConnectionException(400, "publicConfig contains a duplicate field.");
            }

            if (!PublicConfigKeyPattern.IsMatch(key))
            {
                throw new ConnectionException(400, "publicConfig has an invalid field name.");
            }

            if (IsSensitiveKey(key) || IsEndpointKey(key))
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' is not allowed; secrets and endpoints are refused.");
            }

            if (property.Value.ValueKind is not (
                    JsonValueKind.String
                    or JsonValueKind.Number
                    or JsonValueKind.True
                    or JsonValueKind.False
                    or JsonValueKind.Null))
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' must be a scalar value.");
            }

            if (property.Value.ValueKind == JsonValueKind.Null)
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' must be a non-null scalar value.");
            }

            if (!declared.TryGetValue(key, out var spec))
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' is not allowed for service kind '{serviceKind}'.");
            }

            ValidatePublicConfigValue(key, property.Value, spec);

            if (property.Value.ValueKind == JsonValueKind.String
                && (property.Value.GetString()!.Length > 500
                    || property.Value.GetString()!.Any(char.IsControl)))
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' is too long or contains control characters.");
            }

            normalized[key] = JsonNode.Parse(property.Value.GetRawText());
        }

        return normalized.ToJsonString();
    }

    private static void ValidatePublicConfigValue(
        string key,
        JsonElement value,
        PublicConfigFieldSpec spec)
    {
        if (spec.Type is not null)
        {
            var matches = spec.Type switch
            {
                "string" => value.ValueKind == JsonValueKind.String,
                "integer" => value.ValueKind == JsonValueKind.Number
                    && value.TryGetInt64(out _)
                    && !value.GetRawText().Contains('.')
                    && !value.GetRawText().Contains('e')
                    && !value.GetRawText().Contains('E'),
                "number" => value.ValueKind == JsonValueKind.Number,
                "boolean" => value.ValueKind is JsonValueKind.True or JsonValueKind.False,
                _ => false,
            };
            if (!matches)
            {
                throw new ConnectionException(
                    400,
                    $"publicConfig field '{key}' must be of type '{spec.Type}'.");
            }
        }

        if (spec.Allowed.Count > 0
            && (value.ValueKind != JsonValueKind.String
                || !spec.Allowed.Contains(value.GetString()!, StringComparer.Ordinal)))
        {
            throw new ConnectionException(
                400,
                $"publicConfig field '{key}' is not one of the allowed values.");
        }
    }

    private static bool IsSensitiveKey(string key)
    {
        var normalized = NormalizeKey(key);
        return normalized.Contains("secret", StringComparison.Ordinal)
            || normalized.Contains("token", StringComparison.Ordinal)
            || normalized.Contains("password", StringComparison.Ordinal)
            || normalized.Contains("passphrase", StringComparison.Ordinal)
            || normalized.Contains("apikey", StringComparison.Ordinal)
            || normalized.Contains("credential", StringComparison.Ordinal)
            || normalized.Contains("authorization", StringComparison.Ordinal)
            || normalized.Contains("privatekey", StringComparison.Ordinal)
            || normalized == "key";
    }

    private static bool IsEndpointKey(string key)
    {
        var normalized = NormalizeKey(key);
        return normalized.Contains("endpoint", StringComparison.Ordinal)
            || normalized is "baseurl" or "url" or "host" or "origin" or "path" or "uri";
    }

    private static string NormalizeKey(string key) =>
        key.Replace("_", string.Empty, StringComparison.Ordinal)
            .Replace("-", string.Empty, StringComparison.Ordinal)
            .ToLowerInvariant();

    private static string? ConnectionSourceText(
        IntegrationCredentialStatusResponse_api_key_source source) => source switch
    {
        IntegrationCredentialStatusResponse_api_key_source.Managed => "managed",
        IntegrationCredentialStatusResponse_api_key_source.Unset => "unset",
        _ => null,
    };
}
