using System.Text.Json;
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
    private static readonly JsonSerializerOptions VerificationJsonOptions =
        new(JsonSerializerDefaults.Web);

    private readonly ConnectionStore _store;
    private readonly ProviderSettingsTransport _transport;
    private readonly IProjectStore _projects;
    private readonly ConnectionDefaults _defaults;
    private readonly WorkflowConnectionResolver _workflowConnections;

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
        _workflowConnections = new WorkflowConnectionResolver(
            new ConnectionWorkflowLookup(store, projects),
            (projectId, connectionId, operation, expectedServiceKind, cancellationToken) =>
                RequireUseAsync(
                    projectId,
                    connectionId,
                    operation,
                    expectedServiceKind,
                    cancellationToken));
    }

    public async Task<ConnectionListDto> ListAsync(
        CancellationToken cancellationToken = default,
        string? ownerUserId = null)
    {
        var catalog = await _defaults.SyncAsync(cancellationToken)
            .ConfigureAwait(false);
        var owner = string.IsNullOrWhiteSpace(ownerUserId)
            ? LocalOwnerUserId
            : ownerUserId.Trim();
        var items = new List<ConnectionDto>();
        foreach (var record in _store.ListConnections().Where(record =>
            record.OwnerUserId is null
            || string.Equals(record.OwnerUserId, owner, StringComparison.Ordinal)))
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
        CancellationToken cancellationToken = default,
        string? ownerUserId = null)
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
        var publicConfig = ConnectionPublicConfig.Normalize(
            request.PublicConfig,
            serviceKind,
            catalog.PublicConfigFor(serviceKind));
        var now = DateTimeOffset.UtcNow;
        var connectionId = "conn-" + Guid.NewGuid().ToString("N");
        var record = new ConnectionRecord(
            connectionId,
            string.IsNullOrWhiteSpace(ownerUserId) ? LocalOwnerUserId : ownerUserId.Trim(),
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
        CancellationToken cancellationToken = default,
        string? ownerUserId = null)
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

        var current = await RequireUserConnectionAsync(
                connectionId,
                cancellationToken,
                ownerUserId)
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
            publicConfig = ConnectionPublicConfig.Normalize(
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
        CancellationToken cancellationToken = default,
        string? ownerUserId = null)
    {
        _ = await RequireUserConnectionAsync(connectionId, cancellationToken, ownerUserId)
            .ConfigureAwait(false);
        if (!_store.DisableUserConnection(connectionId, DateTimeOffset.UtcNow))
        {
            throw NotFound(connectionId);
        }
    }

    public async Task<ConnectionDto> VerifyAsync(
        string connectionId,
        CancellationToken cancellationToken = default,
        string? ownerUserId = null)
    {
        var current = await RequireUserConnectionAsync(connectionId, cancellationToken, ownerUserId)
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
        CancellationToken cancellationToken = default,
        string? ownerUserId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        if (apiKey is not null && string.IsNullOrWhiteSpace(apiKey))
        {
            throw new ConnectionException(400, "apiKey must not be blank.");
        }

        _ = await RequireUserConnectionAsync(connectionId, cancellationToken, ownerUserId)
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

    public ProjectConnectionGrantListDto ListGrants(
        string projectId,
        string? ownerUserId = null)
    {
        RequireProject(projectId);
        var owner = string.IsNullOrWhiteSpace(ownerUserId)
            ? LocalOwnerUserId
            : ownerUserId.Trim();
        var connections = _store.ListConnections()
            .Where(connection =>
                connection.OwnerUserId is null
                || string.Equals(connection.OwnerUserId, owner, StringComparison.Ordinal))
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
        CancellationToken cancellationToken = default,
        string? ownerUserId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        RequireProject(projectId);
        var (connection, _) = await RequireConnectionAsync(connectionId, cancellationToken)
            .ConfigureAwait(false);
        EnsureOwnedOrDefault(connection, ownerUserId);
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
            string.IsNullOrWhiteSpace(ownerUserId) ? LocalOwnerUserId : ownerUserId.Trim(),
            DateTimeOffset.UtcNow,
            request.Default);
        var isDefault = string.Equals(
            _store.FindDefault(projectId, connection.ServiceKind)?.ConnectionId,
            connection.ConnectionId,
            StringComparison.Ordinal);
        return ToGrantDto(grant, connection, isDefault);
    }

    public void RevokeGrant(
        string projectId,
        string connectionId,
        string? ownerUserId = null)
    {
        RequireProject(projectId);
        if (_store.FindConnection(connectionId) is { } connection)
        {
            EnsureOwnedOrDefault(connection, ownerUserId);
        }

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
    public Task<IReadOnlyDictionary<string, string>> ResolveWorkflowConnectionsAsync(
        string projectId,
        WorkflowPackage package,
        IReadOnlyDictionary<string, string>? requested,
        CancellationToken cancellationToken = default) =>
        _workflowConnections.ResolveAsync(projectId, package, requested, cancellationToken);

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
        CancellationToken cancellationToken,
        string? ownerUserId)
    {
        var (record, _) = await RequireConnectionAsync(connectionId, cancellationToken)
            .ConfigureAwait(false);
        if (record.OwnerUserId is null)
        {
            throw new ConnectionException(
                409,
                "Installation default connections are managed through provider settings.");
        }

        EnsureOwnedOrDefault(record, ownerUserId);
        return record;
    }

    private async Task<(ConnectionRecord Connection, ConnectionCatalogSnapshot? Catalog)>
        RequireConnectionAsync(
            string connectionId,
            CancellationToken cancellationToken)
    {
        if (!IsValidConnectionId(connectionId))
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

    internal static bool IsValidConnectionId(string connectionId) =>
        !string.IsNullOrWhiteSpace(connectionId) && ConnectionIdPattern.IsMatch(connectionId);

    private static void EnsureOwnedOrDefault(
        ConnectionRecord record,
        string? ownerUserId = null)
    {
        var owner = string.IsNullOrWhiteSpace(ownerUserId)
            ? LocalOwnerUserId
            : ownerUserId.Trim();
        if (record.OwnerUserId is not null
            && !string.Equals(record.OwnerUserId, owner, StringComparison.Ordinal))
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

    private static string? ConnectionSourceText(
        IntegrationCredentialStatusResponse_api_key_source source) => source switch
    {
        IntegrationCredentialStatusResponse_api_key_source.Managed => "managed",
        IntegrationCredentialStatusResponse_api_key_source.Unset => "unset",
        _ => null,
    };
}
