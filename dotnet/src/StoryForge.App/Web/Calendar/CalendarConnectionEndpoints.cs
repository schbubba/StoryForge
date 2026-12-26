using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Calendar;
using StoryForge.Calendar.Audit;

namespace StoryForge.App.Web.Calendar;

internal sealed record CalendarConnectionDto(
    string ConnectionId,
    string Provider,
    string OwnerType,
    string OwnerUserId,
    string Status,
    IReadOnlyList<string> GrantedScopes,
    string? AccountLabel,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RevokedAt,
    int Version);

internal sealed record CalendarConnectionListDto(
    IReadOnlyList<CalendarConnectionDto> Connections);

internal sealed record GoogleConnectionStartDto(
    string AuthorizationUrl,
    string State,
    string CodeChallenge,
    string CodeChallengeMethod,
    IReadOnlyList<string> Scopes,
    string ConsentText,
    string ReturnRoute);

internal sealed record GoogleConnectionCallbackDto(
    CalendarConnectionDto Connection,
    string ReturnRoute);

internal sealed record CalendarBindingDto(
    string BindingId,
    string ConnectionId,
    string CalendarId,
    string Direction,
    string Status,
    string ExternalCalendarId,
    DateTimeOffset? LastSuccessAt,
    string? LastErrorCode,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record CalendarBindingListDto(
    IReadOnlyList<CalendarBindingDto> Bindings);

internal sealed record CalendarSyncBindingStatusDto(
    string BindingId,
    string CalendarId,
    string Direction,
    string Status,
    string ExternalCalendarId,
    DateTimeOffset? LastSuccessAt,
    string? LastErrorCode,
    int PendingCount,
    int UnknownCount,
    int FailedCount,
    int ConflictCount,
    int SkippedUnsupportedCount,
    int Version);

internal sealed record CalendarSyncConnectionStatusDto(
    string ConnectionId,
    string Provider,
    string OwnerType,
    string Status,
    IReadOnlyList<CalendarSyncBindingStatusDto> Bindings);

internal sealed record CalendarSyncStatusDto(
    IReadOnlyList<CalendarSyncConnectionStatusDto> Connections);

internal sealed record CalendarSyncConflictDto(
    string ConflictId,
    string ConnectionId,
    string BindingId,
    string EventId,
    IReadOnlyList<string> Fields,
    int LocalVersion,
    string? ExternalEtag,
    string State,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record CalendarSyncConflictListDto(
    IReadOnlyList<CalendarSyncConflictDto> Conflicts);

internal sealed record CalendarSyncConflictResolvedDto(
    string ConflictId,
    string State,
    string Resolution,
    string EventId,
    IReadOnlyList<string> FieldsResolved,
    int Version);

internal sealed record CalendarManualSyncDto(
    bool Queued,
    int Enqueued,
    int Processed,
    IReadOnlyList<CalendarSyncSkippedDto> Skipped,
    CalendarSyncRunResult Result);

/// <summary>
/// Google OAuth connection lifecycle, app-created secondary calendar binding,
/// sync status, manual sync and conflict resolution routes. No token, code or
/// event content appears in any response or audit metadata.
/// </summary>
internal static class CalendarConnectionsEndpoints
{
    private const string ConsentText =
        "StoryForge will create and use a dedicated secondary Google calendar for the selected StoryForge calendar. "
        + "Only selected native single and all-day StoryForge events sync. "
        + "Disconnecting stops future sync but does not delete copies already stored in Google Calendar.";

    public static void Map(
        WebApplication app,
        CalendarConnectionRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(runtime);
        var store = runtime.Store;
        var rbac = runtime.Rbac;
        var policy = runtime.Policy;
        var audit = runtime.Audit;
        var idempotency = new IdempotencyStore();
        var worker = new CalendarSyncWorker(runtime);
        var manualSyncLimiter = new CalendarFeedRateLimiter(60, 1000);

        app.MapPost("/api/calendar/connections/google/start",
            async Task<IResult> (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (!runtime.IsGoogleConfigured)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status503ServiceUnavailable,
                    "calendar.google.not-configured",
                    "Google Calendar not configured",
                    "Google Calendar connection is not configured on this host.");
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: true,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseGoogleConnectionStart(json);
                if (input.OwnerType == CalendarConnectionOwnerType.Organization
                    && !runtime.HasOrganizationPermission(
                        scope,
                        RbacPermissions.CalendarConnectionsManage))
                {
                    return CalendarProblems.Forbidden(
                        context,
                        "calendar.connections.forbidden",
                        "Organization calendar connections require calendar.connections.manage.");
                }

                var state = runtime.OAuthStates.Issue(
                    scope.Principal.Id,
                    scope.OrganizationId,
                    input.OwnerType,
                    input.ReturnRoute,
                    runtime.Options.RedirectUri,
                    DateTimeOffset.UtcNow,
                    runtime.Options.StateLifetime);
                var challenge = CalendarOAuthStateStore.CodeChallenge(state.CodeVerifier);
                var url = BuildAuthorizationUrl(runtime.Options, state.State, challenge);
                return Results.Json(
                    new GoogleConnectionStartDto(
                        url,
                        state.State,
                        challenge,
                        "S256",
                        runtime.Options.RequestedScopes,
                        ConsentText,
                        state.ReturnRoute),
                    CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapGet("/api/calendar/connections/google/callback",
            async Task<IResult> (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (!runtime.IsGoogleConfigured)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status503ServiceUnavailable,
                    "calendar.google.not-configured",
                    "Google Calendar not configured",
                    "Google Calendar connection is not configured on this host.");
            }

            var cancellationToken = context.RequestAborted;
            var errorCode = context.Request.Query["error"].FirstOrDefault();
            var code = context.Request.Query["code"].FirstOrDefault();
            var state = context.Request.Query["state"].FirstOrDefault();
            if (!string.IsNullOrWhiteSpace(errorCode))
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "calendar.oauth.consent-denied",
                    "Consent not granted",
                    "Google authorization was not granted.");
            }

            if (string.IsNullOrWhiteSpace(code)
                || !runtime.OAuthStates.TryConsume(
                    state,
                    scope.Principal.Id,
                    scope.OrganizationId,
                    DateTimeOffset.UtcNow,
                    out var stateEntry)
                || stateEntry is null)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "calendar.oauth.invalid-state",
                    "Invalid OAuth state",
                    "The OAuth state is invalid, expired or already used.");
            }

            if (stateEntry.OwnerType == CalendarConnectionOwnerType.Organization
                && !runtime.HasOrganizationPermission(
                    scope,
                    RbacPermissions.CalendarConnectionsManage))
            {
                return CalendarProblems.Forbidden(
                    context,
                    "calendar.connections.forbidden",
                    "Organization calendar connections require calendar.connections.manage.");
            }

            ProviderToken token;
            try
            {
                token = await runtime.Provider
                    .ExchangeAuthorizationCodeAsync(
                        code,
                        stateEntry.CodeVerifier,
                        stateEntry.RedirectUri,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (ProviderScopeException)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "calendar.oauth.scope-not-approved",
                    "Scope not approved",
                    "The granted Google scope is not the approved calendar.app.created scope.");
            }
            catch (ProviderAuthException)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "calendar.oauth.exchange-failed",
                    "OAuth exchange failed",
                    "The authorization code could not be exchanged.");
            }
            catch (ProviderTransientException)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status502BadGateway,
                    "calendar.google.unavailable",
                    "Google unavailable",
                    "The Google OAuth endpoint could not be reached.");
            }

            try
            {
                CalendarConnectionRuntime.ValidateGrantedScopes(token.Scopes);
            }
            catch (ProviderScopeException)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status400BadRequest,
                    "calendar.oauth.scope-not-approved",
                    "Scope not approved",
                    "The granted Google scope is not the approved calendar.app.created scope.");
            }

            if (audit.Preflight(context) is { } unavailable)
            {
                return unavailable;
            }

            var now = DateTimeOffset.UtcNow;
            var connectionId = CalendarIds.NewConnection();
            string reference;
            try
            {
                var secretJson = JsonSerializer.Serialize(
                    new CalendarOAuthSecret(token.AccessToken, token.RefreshToken, token.ExpiresAt),
                    CalendarEndpointSupport.JsonOptions);
                reference = await runtime.Vault
                    .StoreAsync(
                        scope.OrganizationId,
                        connectionId,
                        secretJson,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (CalendarVaultException)
            {
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status502BadGateway,
                    "calendar.vault.unavailable",
                    "Credential vault unavailable",
                    "The connection credential could not be stored securely.");
            }

            CalendarConnectionRecord connection;
            try
            {
                connection = store.CreateConnection(new CalendarConnectionRecord(
                    connectionId,
                    scope.OrganizationId,
                    stateEntry.UserId,
                    stateEntry.OwnerType,
                    "google",
                    CalendarConnectionStatus.Connected,
                    reference,
                    JsonSerializer.Serialize(
                        token.Scopes,
                        CalendarEndpointSupport.JsonOptions),
                    AccountLabel: null,
                    Version: 1,
                    CreatedAt: now,
                    UpdatedAt: now,
                    RevokedAt: null));
            }
            catch
            {
                await CleanupVaultAsync(runtime, reference, cancellationToken)
                    .ConfigureAwait(false);
                throw;
            }

            audit.RecordMandatory(
                context,
                new CalendarAuditEvent(
                    CalendarAuditEvents.ConnectionConnected,
                    scope.OrganizationId,
                    "connect",
                    "calendar_connection",
                    connection.ConnectionId,
                    new Dictionary<string, object?>
                    {
                        ["connectionId"] = connection.ConnectionId,
                        ["provider"] = connection.Provider,
                        ["ownerType"] = OwnerTypeToken(connection.OwnerType),
                        ["scopeCount"] = token.Scopes.Count,
                    }),
                rollback: () =>
                {
                    try
                    {
                        store.RevokeConnection(
                            connection.OrganizationId,
                            connection.ConnectionId,
                            connection.Version,
                            DateTimeOffset.UtcNow);
                    }
                    catch (Exception)
                    {
                    }

                    try
                    {
                        runtime.Vault.RemoveAsync(reference, CancellationToken.None)
                            .GetAwaiter()
                            .GetResult();
                    }
                    catch (Exception)
                    {
                    }
                });
            return Results.Json(
                new GoogleConnectionCallbackDto(ConnectionDto(connection), stateEntry.ReturnRoute),
                CalendarEndpointSupport.JsonOptions);
        });

        app.MapGet("/api/calendar/connections", (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var connections = store.ListConnections(scope.OrganizationId, limit: 200)
                    .Where(connection => runtime.CanViewConnection(scope, connection))
                    .Select(ConnectionDto)
                    .ToArray();
                return Results.Json(
                    new CalendarConnectionListDto(connections),
                    CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapPatch("/api/calendar/connections/{connectionId}",
            async Task<IResult> (string connectionId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: false,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseConnectionStatus(json);
                var current = store.GetConnection(scope.OrganizationId, connectionId);
                if (current is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                if (!runtime.CanDisableConnection(scope, current))
                {
                    return CalendarProblems.Forbidden(context);
                }

                var currentEtag = ConnectionEtag(current.ConnectionId, current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (current.Status == CalendarConnectionStatus.Revoked)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.connection.revoked",
                        "The connection is revoked.");
                }

                if (current.Status == CalendarConnectionStatus.Disabled)
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        ConnectionDto(current),
                        etag: currentEtag);
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var previousBindings = store.ListBindingsForConnection(
                    scope.OrganizationId,
                    current.ConnectionId);
                store.UpdateConnection(
                    current with { Status = CalendarConnectionStatus.Disabled },
                    current.Version,
                    now);
                store.StopOutboxForConnection(
                    scope.OrganizationId,
                    current.ConnectionId,
                    "connection_disabled",
                    now);
                var updatedBindings = runtime.DisableBindingsForConnection(
                    current with { Version = current.Version + 1 },
                    now,
                    "connection_disabled");
                var updated = store.GetConnection(scope.OrganizationId, current.ConnectionId)!;
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.ConnectionChanged,
                        scope.OrganizationId,
                        "disable",
                        "calendar_connection",
                        updated.ConnectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = updated.ConnectionId,
                            ["changedFields"] = new[] { "status" },
                            ["status"] = "disabled",
                            ["version"] = updated.Version,
                        }),
                    rollback: () =>
                    {
                        store.RestoreConnectionForRollback(current);
                        foreach (var binding in previousBindings)
                        {
                            store.RestoreBindingForRollback(binding);
                        }

                        _ = updatedBindings;
                    });
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    ConnectionDto(updated),
                    etag: ConnectionEtag(updated.ConnectionId, updated.Version));
            });
        });

        app.MapDelete("/api/calendar/connections/{connectionId}",
            async Task<IResult> (string connectionId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            var current = store.GetConnection(scope.OrganizationId, connectionId);
            if (current is null)
            {
                return CalendarProblems.NotFound(context);
            }

            if (!runtime.CanManageConnection(scope, current)
                && !runtime.HasOrganizationPermission(
                    scope,
                    RbacPermissions.CalendarConnectionsManage))
            {
                return CalendarProblems.Forbidden(context);
            }

            var currentEtag = ConnectionEtag(current.ConnectionId, current.Version);
            if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
            {
                return precondition;
            }

            if (current.Status == CalendarConnectionStatus.Revoked)
            {
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    ConnectionDto(current),
                    etag: currentEtag);
            }

            if (audit.Preflight(context) is { } unavailable)
            {
                return unavailable;
            }

            var cancellationToken = context.RequestAborted;
            var remoteRevokeAttempted = false;
            if (!string.IsNullOrWhiteSpace(current.SecretReference))
            {
                try
                {
                    var secret = await runtime
                        .ResolveSecretAsync(current, cancellationToken)
                        .ConfigureAwait(false);
                    var token = !string.IsNullOrWhiteSpace(secret.RefreshToken)
                        ? secret.RefreshToken!
                        : secret.AccessToken;
                    remoteRevokeAttempted = true;
                    try
                    {
                        await runtime.Provider
                            .RevokeTokenAsync(token, cancellationToken)
                            .ConfigureAwait(false);
                    }
                    catch (ProviderTransientException)
                    {
                    }
                }
                catch (CalendarVaultException)
                {
                    return CalendarProblems.Create(
                        context,
                        StatusCodes.Status502BadGateway,
                        "calendar.vault.unavailable",
                        "Credential vault unavailable",
                        "The connection credential could not be resolved for cleanup.");
                }

                try
                {
                    await runtime.Vault
                        .RemoveAsync(current.SecretReference, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (CalendarVaultException)
                {
                    return CalendarProblems.Create(
                        context,
                        StatusCodes.Status502BadGateway,
                        "calendar.vault.unavailable",
                        "Credential vault unavailable",
                        "The connection credential could not be removed.");
                }
            }

            return await CalendarEndpointSupport.ExecuteAsync(context, async () =>
            {
                var now = DateTimeOffset.UtcNow;
                var updated = store.RevokeConnection(
                    scope.OrganizationId,
                    current.ConnectionId,
                    current.Version,
                    now);
                store.StopOutboxForConnection(
                    scope.OrganizationId,
                    current.ConnectionId,
                    "user_requested",
                    now);
                runtime.DisableBindingsForConnection(updated, now, "connection_disabled");
                var reason = string.Equals(
                        current.OwnerUserId,
                        scope.Principal.Id,
                        StringComparison.Ordinal)
                    && current.OwnerType == CalendarConnectionOwnerType.User
                    ? "user_requested"
                    : "admin_requested";
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.ConnectionDisconnected,
                        scope.OrganizationId,
                        "disconnect",
                        "calendar_connection",
                        updated.ConnectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = updated.ConnectionId,
                            ["provider"] = updated.Provider,
                            ["remoteRevokeAttempted"] = remoteRevokeAttempted,
                            ["reasonCode"] = reason,
                        }));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    ConnectionDto(updated),
                    etag: ConnectionEtag(updated.ConnectionId, updated.Version));
            }).ConfigureAwait(false);
        });

        app.MapPost("/api/calendar/connections/{connectionId}/bindings",
            async Task<IResult> (string connectionId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: false,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return await CalendarEndpointSupport.ExecuteAsync(context, async () =>
            {
                var input = CalendarRequestParser.ParseConnectionBind(json);
                var connection = store.GetConnection(scope.OrganizationId, connectionId);
                if (connection is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                if (!runtime.CanManageConnection(scope, connection))
                {
                    return CalendarProblems.Forbidden(context);
                }

                var calendarDecision = policy.AuthorizeCalendar(
                    scope.Principal,
                    input.CalendarId,
                    CalendarAccessLevel.Manage);
                if (!calendarDecision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, calendarDecision);
                }

                var calendar = store.GetCalendar(scope.OrganizationId, input.CalendarId);
                if (calendar is null || calendar.Status != CalendarStatus.Active)
                {
                    return CalendarProblems.NotFound(context);
                }

                if (connection.Status != CalendarConnectionStatus.Connected)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.connection.not-connected",
                        "The connection is not connected.");
                }

                if (store.ListBindingsForConnection(scope.OrganizationId, connectionId)
                    .Any(binding => string.Equals(
                        binding.CalendarId,
                        input.CalendarId,
                        StringComparison.Ordinal)))
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.binding.conflict",
                        "The connection is already bound to this calendar.");
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var cancellationToken = context.RequestAborted;
                CalendarOAuthSecret secret;
                try
                {
                    secret = await runtime
                        .ResolveAccessTokenAsync(connection, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (ProviderAuthException)
                {
                    return await MarkNeedsReauthForEndpointAsync(
                            context,
                            audit,
                            runtime,
                            connection,
                            "scope_revoked")
                        .ConfigureAwait(false);
                }
                catch (CalendarVaultException)
                {
                    return await MarkNeedsReauthForEndpointAsync(
                            context,
                            audit,
                            runtime,
                            connection,
                            "owner_removed")
                        .ConfigureAwait(false);
                }
                catch (ProviderTransientException)
                {
                    return CalendarProblems.Create(
                        context,
                        StatusCodes.Status502BadGateway,
                        "calendar.google.unavailable",
                        "Google unavailable",
                        "The Google Calendar endpoint could not be reached.");
                }

                ProviderCalendar secondary;
                try
                {
                    secondary = await runtime.Provider
                        .CreateSecondaryCalendarAsync(
                            secret.AccessToken,
                            $"StoryForge - {calendar.Name}",
                            cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (ProviderAuthException)
                {
                    return await MarkNeedsReauthForEndpointAsync(
                            context,
                            audit,
                            runtime,
                            connection,
                            "scope_revoked")
                        .ConfigureAwait(false);
                }
                catch (ProviderTransientException)
                {
                    return CalendarProblems.Create(
                        context,
                        StatusCodes.Status502BadGateway,
                        "calendar.google.unavailable",
                        "Google unavailable",
                        "The dedicated Google calendar could not be created.");
                }
                catch (ProviderValidationException)
                {
                    return CalendarProblems.Create(
                        context,
                        StatusCodes.Status502BadGateway,
                        "calendar.google.invalid-response",
                        "Google invalid response",
                        "Google returned an invalid calendar response.");
                }

                var now = DateTimeOffset.UtcNow;
                var direction = runtime.TwoWayEnabled
                    ? CalendarSyncBindingDirection.TwoWay
                    : CalendarSyncBindingDirection.Outbound;
                var binding = store.CreateBinding(new CalendarSyncBindingRecord(
                    CalendarIds.NewSyncBinding(),
                    scope.OrganizationId,
                    connection.ConnectionId,
                    calendar.CalendarId,
                    direction,
                    CalendarSyncBindingStatus.Active,
                    secondary.ExternalCalendarId,
                    SyncToken: null,
                    ChannelMetadataJson: null,
                    LastSuccessAt: null,
                    LastErrorCode: null,
                    Version: 1,
                    CreatedAt: now,
                    UpdatedAt: now));
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.ConnectionChanged,
                        scope.OrganizationId,
                        "bind",
                        "calendar_connection",
                        connection.ConnectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connection.ConnectionId,
                            ["changedFields"] = new[] { "binding" },
                            ["status"] = "connected",
                            ["version"] = connection.Version,
                            ["bindingId"] = binding.BindingId,
                            ["calendarId"] = binding.CalendarId,
                        }),
                    rollback: () =>
                    {
                        try
                        {
                            store.UpdateBinding(
                                binding with
                                {
                                    Status = CalendarSyncBindingStatus.Disabled,
                                    LastErrorCode = "audit_unavailable",
                                },
                                binding.Version,
                                DateTimeOffset.UtcNow);
                        }
                        catch (Exception)
                        {
                        }
                    });
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status201Created,
                    BindingDto(binding),
                    etag: BindingEtag(binding.BindingId, binding.Version));
            }).ConfigureAwait(false);
        });

        app.MapGet("/api/calendar/connections/{connectionId}/bindings",
            (string connectionId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var connection = store.GetConnection(scope.OrganizationId, connectionId);
                if (connection is null || !runtime.CanViewConnection(scope, connection))
                {
                    return CalendarProblems.NotFound(context);
                }

                var bindings = store.ListBindingsForConnection(scope.OrganizationId, connectionId)
                    .Select(BindingDto)
                    .ToArray();
                return Results.Json(
                    new CalendarBindingListDto(bindings),
                    CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapPatch("/api/calendar/sync/bindings/{bindingId}",
            async Task<IResult> (string bindingId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: false,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseBindingStatus(json);
                var current = store.GetBinding(scope.OrganizationId, bindingId);
                if (current is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var connection = store.GetConnection(scope.OrganizationId, current.ConnectionId);
                if (connection is null || !runtime.CanManageConnection(scope, connection))
                {
                    return CalendarProblems.Forbidden(context);
                }

                var calendarDecision = policy.AuthorizeCalendar(
                    scope.Principal,
                    current.CalendarId,
                    CalendarAccessLevel.Manage);
                if (!calendarDecision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, calendarDecision);
                }

                var currentEtag = BindingEtag(current.BindingId, current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (current.Status == CalendarSyncBindingStatus.Disabled
                    && input.Status != "disabled")
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.binding.disabled",
                        "A disabled binding must be re-bound after reconnecting.");
                }

                var target = input.Status switch
                {
                    "active" => CalendarSyncBindingStatus.Active,
                    "paused" => CalendarSyncBindingStatus.Paused,
                    _ => CalendarSyncBindingStatus.Disabled,
                };
                if (current.Status == target)
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        BindingDto(current),
                        etag: currentEtag);
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var updated = store.UpdateBinding(
                    current with
                    {
                        Status = target,
                        LastErrorCode = target == CalendarSyncBindingStatus.Active
                            ? null
                            : current.LastErrorCode,
                    },
                    current.Version,
                    now);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.ConnectionChanged,
                        scope.OrganizationId,
                        "binding",
                        "calendar_connection",
                        connection.ConnectionId,
                        new Dictionary<string, object?>
                        {
                            ["connectionId"] = connection.ConnectionId,
                            ["changedFields"] = new[] { "status" },
                            ["status"] = input.Status,
                            ["version"] = connection.Version,
                            ["bindingId"] = updated.BindingId,
                            ["calendarId"] = updated.CalendarId,
                        }),
                    rollback: () => store.RestoreBindingForRollback(current));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    BindingDto(updated),
                    etag: BindingEtag(updated.BindingId, updated.Version));
            });
        });

        app.MapPost("/api/calendar/connections/{connectionId}/sync",
            async Task<IResult> (string connectionId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            var connection = store.GetConnection(scope.OrganizationId, connectionId);
            if (connection is null || !runtime.CanViewConnection(scope, connection))
            {
                return CalendarProblems.NotFound(context);
            }

            if (!runtime.CanManageConnection(scope, connection))
            {
                return CalendarProblems.Forbidden(context);
            }

            if (connection.Status != CalendarConnectionStatus.Connected)
            {
                return CalendarProblems.Conflict(
                    context,
                    "calendar.connection.not-connected",
                    "The connection is not connected.");
            }

            if (!manualSyncLimiter.TryConsume(
                    "token:sync:" + connection.ConnectionId,
                    DateTimeOffset.UtcNow,
                    out var retryAfter))
            {
                context.Response.Headers.RetryAfter = retryAfter.ToString(
                    System.Globalization.CultureInfo.InvariantCulture);
                return CalendarProblems.Create(
                    context,
                    StatusCodes.Status429TooManyRequests,
                    "calendar.sync.rate-limited",
                    "Sync rate limited",
                    "Manual sync was requested too often. Try again later.");
            }

            return await CalendarEndpointSupport.ExecuteAsync(context, async () =>
            {
                var now = DateTimeOffset.UtcNow;
                var skipped = new List<CalendarSyncSkippedDto>();
                var enqueued = 0;
                foreach (var binding in store.ListBindingsForConnection(
                             scope.OrganizationId,
                             connection.ConnectionId))
                {
                    if (binding.Status != CalendarSyncBindingStatus.Active)
                    {
                        continue;
                    }

                    enqueued += runtime.EnqueueForBinding(binding, now, skipped);
                }

                var result = await worker
                    .RunOnceAsync(
                        scope.OrganizationId,
                        now,
                        connection.ConnectionId,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                return Results.Json(
                    new CalendarManualSyncDto(
                        Queued: true,
                        enqueued,
                        result.Succeeded,
                        skipped,
                        result),
                    CalendarEndpointSupport.JsonOptions);
            }).ConfigureAwait(false);
        });

        app.MapGet("/api/calendar/sync/status", (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var now = DateTimeOffset.UtcNow;
                var outbox = store.ListOutbox(scope.OrganizationId, null, 500);
                var conflicts = store.ListConflicts(
                    scope.OrganizationId,
                    CalendarSyncConflictState.Open,
                    500);
                var statuses = new List<CalendarSyncConnectionStatusDto>();
                foreach (var connection in store.ListConnections(scope.OrganizationId, limit: 200))
                {
                    if (!runtime.CanViewConnection(scope, connection))
                    {
                        continue;
                    }

                    var bindings = new List<CalendarSyncBindingStatusDto>();
                    foreach (var binding in store.ListBindingsForConnection(
                                 scope.OrganizationId,
                                 connection.ConnectionId))
                    {
                        var bindingOutbox = outbox
                            .Where(item => string.Equals(
                                item.BindingId,
                                binding.BindingId,
                                StringComparison.Ordinal))
                            .ToArray();
                        var skippedCount = 0;
                        try
                        {
                            var range = store.QueryEventsForRange(
                                scope.OrganizationId,
                                [binding.CalendarId],
                                now.AddYears(-2),
                                now.AddYears(10),
                                includeCancelled: false,
                                limit: 500);
                            skippedCount = range.Events.Count(item =>
                                !CalendarSyncSnapshot.IsSyncable(item));
                        }
                        catch (CalendarValidationException)
                        {
                        }

                        bindings.Add(new CalendarSyncBindingStatusDto(
                            binding.BindingId,
                            binding.CalendarId,
                            DirectionToken(binding.Direction),
                            BindingStatusToken(binding.Status),
                            binding.ExternalCalendarId,
                            binding.LastSuccessAt,
                            binding.LastErrorCode,
                            bindingOutbox.Count(item =>
                                item.Status == CalendarSyncOutboxStatus.Pending
                                || item.Status == CalendarSyncOutboxStatus.Dispatching),
                            bindingOutbox.Count(item =>
                                item.Status == CalendarSyncOutboxStatus.Unknown),
                            bindingOutbox.Count(item =>
                                item.Status == CalendarSyncOutboxStatus.Failed),
                            conflicts.Count(item => string.Equals(
                                item.BindingId,
                                binding.BindingId,
                                StringComparison.Ordinal)),
                            skippedCount,
                            binding.Version));
                    }

                    statuses.Add(new CalendarSyncConnectionStatusDto(
                        connection.ConnectionId,
                        connection.Provider,
                        OwnerTypeToken(connection.OwnerType),
                        ConnectionStatusToken(connection.Status),
                        bindings));
                }

                return Results.Json(
                    new CalendarSyncStatusDto(statuses),
                    CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapGet("/api/calendar/sync/conflicts", (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var list = new List<CalendarSyncConflictDto>();
                foreach (var conflict in store.ListConflicts(
                             scope.OrganizationId,
                             CalendarSyncConflictState.Open,
                             200))
                {
                    var binding = store.GetBinding(scope.OrganizationId, conflict.BindingId);
                    var connection = store.GetConnection(scope.OrganizationId, conflict.ConnectionId);
                    if (binding is null
                        || connection is null
                        || !runtime.CanViewConnection(scope, connection)
                        || !policy.AuthorizeCalendar(
                            scope.Principal,
                            binding.CalendarId,
                            CalendarAccessLevel.Read).IsAllowed)
                    {
                        continue;
                    }

                    list.Add(ConflictDto(conflict));
                }

                return Results.Json(
                    new CalendarSyncConflictListDto(list),
                    CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapPost("/api/calendar/sync/conflicts/{conflictId}/resolve",
            async Task<IResult> (string conflictId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: false,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return await CalendarEndpointSupport.ExecuteAsync(context, async () =>
            {
                var input = CalendarRequestParser.ParseConflictResolve(json);
                var conflict = store.GetConflict(scope.OrganizationId, conflictId);
                if (conflict is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var binding = store.GetBinding(scope.OrganizationId, conflict.BindingId);
                var connection = store.GetConnection(scope.OrganizationId, conflict.ConnectionId);
                if (binding is null || connection is null
                    || !runtime.CanManageConnection(scope, connection))
                {
                    return CalendarProblems.Forbidden(context);
                }

                var calendarDecision = policy.AuthorizeCalendar(
                    scope.Principal,
                    binding.CalendarId,
                    CalendarAccessLevel.Manage);
                if (!calendarDecision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, calendarDecision);
                }

                var currentEtag = ConflictEtag(conflict.ConflictId, conflict.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (conflict.State != CalendarSyncConflictState.Open)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.conflict.already-resolved",
                        "The conflict is already resolved.");
                }

                if (input.Resolution == "external" && !runtime.TwoWayEnabled)
                {
                    return CalendarProblems.Forbidden(
                        context,
                        "calendar.sync.two-way-disabled",
                        "Two-way Google sync is not enabled on this host.");
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var fields = ParseConflictFields(conflict.FieldsJson);
                var safeFields = fields.Count == 0 ? ["status"] : fields;
                CalendarSyncConflictRecord resolved;
                if (input.Resolution == "local")
                {
                    var calendarEvent = store.GetEvent(
                        scope.OrganizationId,
                        conflict.EventId,
                        includeCancelled: true);
                    if (calendarEvent is null)
                    {
                        return CalendarProblems.NotFound(context);
                    }

                    var mapping = store.GetMappingForEvent(
                        scope.OrganizationId,
                        binding.BindingId,
                        conflict.EventId);
                    if (mapping is not null
                        && (conflict.ExternalEtag is not null
                            || conflict.ExternalHash is not null))
                    {
                        store.UpdateMapping(
                            mapping with
                            {
                                ExternalEtag = conflict.ExternalEtag ?? mapping.ExternalEtag,
                                LastSyncedHash = conflict.ExternalHash ?? mapping.LastSyncedHash,
                                UpdatedAt = now,
                            },
                            mapping.UpdatedAt);
                    }

                    runtime.EnqueueEventForBinding(
                        binding,
                        calendarEvent,
                        now,
                        $"resolve{conflict.Version}");
                    resolved = store.ResolveConflict(
                        scope.OrganizationId,
                        conflict.ConflictId,
                        CalendarSyncConflictState.ResolvedLocal,
                        conflict.Version,
                        now);
                }
                else
                {
                    try
                    {
                        await worker.ApplyExternalResolutionAsync(
                                conflict,
                                now,
                                context.RequestAborted)
                            .ConfigureAwait(false);
                    }
                    catch (ProviderAuthException)
                    {
                        return await MarkNeedsReauthForEndpointAsync(
                                context,
                                audit,
                                runtime,
                                connection,
                                "scope_revoked")
                            .ConfigureAwait(false);
                    }
                    catch (ProviderTransientException)
                    {
                        return CalendarProblems.Create(
                            context,
                            StatusCodes.Status502BadGateway,
                            "calendar.google.unavailable",
                            "Google unavailable",
                            "The external event could not be read for conflict resolution.");
                    }
                    catch (CalendarRequestException exception)
                    {
                        return CalendarProblems.FromException(context, exception);
                    }

                    resolved = store.ResolveConflict(
                        scope.OrganizationId,
                        conflict.ConflictId,
                        CalendarSyncConflictState.ResolvedExternal,
                        conflict.Version,
                        now);
                }

                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.SyncConflictResolved,
                        scope.OrganizationId,
                        "resolve",
                        "calendar_sync_conflict",
                        resolved.ConflictId,
                        new Dictionary<string, object?>
                        {
                            ["conflictId"] = resolved.ConflictId,
                            ["eventId"] = resolved.EventId,
                            ["resolution"] = input.Resolution,
                            ["fieldsResolved"] = safeFields.ToArray(),
                        }));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    new CalendarSyncConflictResolvedDto(
                        resolved.ConflictId,
                        resolved.State == CalendarSyncConflictState.ResolvedLocal
                            ? "resolved_local"
                            : "resolved_external",
                        input.Resolution,
                        resolved.EventId,
                        safeFields,
                        resolved.Version),
                    etag: ConflictEtag(resolved.ConflictId, resolved.Version));
            }).ConfigureAwait(false);
        });
    }

    private static string BuildAuthorizationUrl(
        CalendarGoogleOptions options,
        string state,
        string challenge)
    {
        var query = string.Join("&", new[]
        {
            "client_id=" + Uri.EscapeDataString(options.ClientId),
            "redirect_uri=" + Uri.EscapeDataString(options.RedirectUri),
            "response_type=code",
            "scope=" + Uri.EscapeDataString(CalendarGoogleOptions.NarrowScope),
            "state=" + Uri.EscapeDataString(state),
            "code_challenge=" + Uri.EscapeDataString(challenge),
            "code_challenge_method=S256",
            "access_type=offline",
            "prompt=consent",
            "include_granted_scopes=false",
        });
        return options.AuthorizationEndpoint + "?" + query;
    }

    private static async Task<IResult> MarkNeedsReauthForEndpointAsync(
        HttpContext context,
        CalendarAuditRecorder audit,
        CalendarConnectionRuntime runtime,
        CalendarConnectionRecord connection,
        string reason)
    {
        var now = DateTimeOffset.UtcNow;
        var updated = runtime.Store.UpdateConnection(
            connection with { Status = CalendarConnectionStatus.NeedsReauth },
            connection.Version,
            now);
        runtime.Store.StopOutboxForConnection(
            connection.OrganizationId,
            connection.ConnectionId,
            reason,
            now);
        runtime.DisableBindingsForConnection(updated, now, reason);
        audit.RecordMandatory(
            context,
            new CalendarAuditEvent(
                CalendarAuditEvents.ConnectionChanged,
                connection.OrganizationId,
                "reauth",
                "calendar_connection",
                updated.ConnectionId,
                new Dictionary<string, object?>
                {
                    ["connectionId"] = updated.ConnectionId,
                    ["changedFields"] = new[] { "status" },
                    ["status"] = "needs_reauth",
                    ["version"] = updated.Version,
                }));
        await Task.CompletedTask.ConfigureAwait(false);
        return CalendarProblems.Create(
            context,
            StatusCodes.Status409Conflict,
            "calendar.connection.needs-reauth",
            "Re-authorization required",
            "The Google connection needs fresh consent before it can continue.");
    }

    private static async Task CleanupVaultAsync(
        CalendarConnectionRuntime runtime,
        string reference,
        CancellationToken cancellationToken)
    {
        try
        {
            await runtime.Vault.RemoveAsync(reference, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (CalendarVaultException)
        {
        }
    }

    private static CalendarConnectionDto ConnectionDto(CalendarConnectionRecord record) =>
        new(
            record.ConnectionId,
            record.Provider,
            OwnerTypeToken(record.OwnerType),
            record.OwnerUserId,
            ConnectionStatusToken(record.Status),
            ParseScopes(record.GrantedScopesJson),
            record.AccountLabel,
            record.CreatedAt,
            record.UpdatedAt,
            record.RevokedAt,
            record.Version);

    private static CalendarBindingDto BindingDto(CalendarSyncBindingRecord record) =>
        new(
            record.BindingId,
            record.ConnectionId,
            record.CalendarId,
            DirectionToken(record.Direction),
            BindingStatusToken(record.Status),
            record.ExternalCalendarId,
            record.LastSuccessAt,
            record.LastErrorCode,
            record.Version,
            record.CreatedAt,
            record.UpdatedAt);

    private static CalendarSyncConflictDto ConflictDto(CalendarSyncConflictRecord record) =>
        new(
            record.ConflictId,
            record.ConnectionId,
            record.BindingId,
            record.EventId,
            ParseConflictFields(record.FieldsJson),
            record.LocalVersion,
            record.ExternalEtag,
            record.State == CalendarSyncConflictState.Open ? "open" : "resolved",
            record.Version,
            record.CreatedAt,
            record.UpdatedAt);

    private static IReadOnlyList<string> ParseScopes(string json)
    {
        try
        {
            return (JsonSerializer.Deserialize<string[]>(json) ?? [])
                .Where(scope => !string.IsNullOrWhiteSpace(scope))
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IReadOnlyList<string> ParseConflictFields(string json)
    {
        try
        {
            return (JsonSerializer.Deserialize<string[]>(json) ?? [])
                .Where(CalendarSyncSnapshot.SyncFields.Contains)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static string OwnerTypeToken(CalendarConnectionOwnerType ownerType) =>
        ownerType == CalendarConnectionOwnerType.Organization ? "organization" : "user";

    private static string ConnectionStatusToken(CalendarConnectionStatus status) =>
        status switch
        {
            CalendarConnectionStatus.Connected => "connected",
            CalendarConnectionStatus.NeedsReauth => "needs_reauth",
            CalendarConnectionStatus.Disabled => "disabled",
            _ => "revoked",
        };

    private static string DirectionToken(CalendarSyncBindingDirection direction) =>
        direction == CalendarSyncBindingDirection.TwoWay ? "two-way" : "outbound";

    private static string BindingStatusToken(CalendarSyncBindingStatus status) =>
        status switch
        {
            CalendarSyncBindingStatus.Active => "active",
            CalendarSyncBindingStatus.Paused => "paused",
            _ => "disabled",
        };

    private static string ConnectionEtag(string connectionId, int version) =>
        $"\"{connectionId}-v{version}\"";

    private static string BindingEtag(string bindingId, int version) =>
        $"\"{bindingId}-v{version}\"";

    private static string ConflictEtag(string conflictId, int version) =>
        $"\"{conflictId}-v{version}\"";
}
