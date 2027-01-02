using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using CronusFlow.App.Audit;
using CronusFlow.App.Web;

namespace CronusFlow.App.Security;

internal sealed record SetupRequest(string Token, string Name, string Password);

internal sealed record LoginRequest(string Name, string Password);

internal sealed record PairingRequest(string[]? Scopes, string? DeviceName);

internal sealed record TokenRequest(string Name, string[]? Scopes, int? ExpiresInDays);

internal sealed record PasswordRequest(string? CurrentPassword, string? NewPassword);

/// <summary>Auth, devices, tokens and the pairing page.</summary>
internal static partial class AuthEndpoints
{
    internal static bool IsWebhookInboundCallback(string method, string path)
    {
        if (!method.Equals("POST", StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        const string prefix = "/api/webhooks/inbound/";
        if (!path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        var rest = path[prefix.Length..];
        return rest.Length is > 0 and <= 128 && !rest.Contains('/');
    }

    private static readonly string[] PublicPaths =
    [
        "/api/auth/login",
        "/api/auth/setup",
        "/api/health",
        "/api/health/ready/summary",
        "/api/info",
        "/pair",
        "/openapi.app.json",
    ];

    /// <summary>Gates every /api route and applies the general API rate limit.</summary>
    public static void UseNetworkGate(
        WebApplication app,
        SecurityService security,
        HostApiRateLimiter? rateLimiter = null)
    {
        app.Use(async (context, next) =>
        {
            if (HostedIdentityHost.TryGetVerifiedIdentity(context) is { } hostedIdentity)
            {
                var hostedPath = context.Request.Path.Value ?? "/";
                if (hostedPath.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
                    && rateLimiter is not null
                    && !await rateLimiter.TryAdmitAsync(context, hostedIdentity))
                {
                    return;
                }

                await next(context).ConfigureAwait(false);
                return;
            }

            if (HostedIdentityHost.IsBypassed(context))
            {
                if (rateLimiter is not null
                    && !await rateLimiter.TryAdmitAsync(context, null))
                {
                    return;
                }

                await next(context).ConfigureAwait(false);
                return;
            }

            if (security.Mode != SecurityMode.Network)
            {
                var local = security.LocalIdentity();
                context.Items["storivara.identity"] = local;
                if (rateLimiter is not null
                    && !await rateLimiter.TryAdmitAsync(context, local))
                {
                    return;
                }

                await next(context).ConfigureAwait(false);
                return;
            }

            var path = context.Request.Path.Value ?? "/";
            // Routing is case-insensitive, so the gate must be too.
            var isApi = path.StartsWith("/api", StringComparison.OrdinalIgnoreCase);
            var isOperationsInboundCallback = context.Request.Method.Equals(
                    "POST", StringComparison.OrdinalIgnoreCase)
                && path.StartsWith(
                    "/api/operations/integrations/inbound/",
                    StringComparison.OrdinalIgnoreCase);
            var isWebhookInboundCallback =
                IsWebhookInboundCallback(context.Request.Method, path);
            var isInboundCallback = isOperationsInboundCallback || isWebhookInboundCallback;
            if (!isApi || isInboundCallback)
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            if (PublicPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                if (rateLimiter is not null
                    && !await rateLimiter.TryAdmitAsync(context, null))
                {
                    return;
                }

                await next(context).ConfigureAwait(false);
                return;
            }

            var identity = security.Authenticate(context);
            if (identity is null)
            {
                if (rateLimiter is not null
                    && !await rateLimiter.TryAdmitAsync(context, null))
                {
                    return;
                }

                RecordDenied(
                    security,
                    context,
                    null,
                    "auth.request.denied",
                    "authentication",
                    "A credential is required.");
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Authentication required." })
                    .ConfigureAwait(false);
                return;
            }

            if (rateLimiter is not null
                && !await rateLimiter.TryAdmitAsync(context, identity))
            {
                return;
            }

            if (SecurityService.IsUnsafe(context.Request.Method)
                && !security.ValidateCsrf(identity, context))
            {
                RecordDenied(
                    security,
                    context,
                    identity,
                    "authorization.request.denied",
                    "authorization",
                    "A valid CSRF token is required.");
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "A valid CSRF token is required." })
                    .ConfigureAwait(false);
                return;
            }

            if (!SecurityService.Allows(
                    identity,
                    context.Request.Method,
                    path,
                    context.GetEndpoint()))
            {
                RecordDenied(
                    security,
                    context,
                    identity,
                    "authorization.request.denied",
                    "authorization",
                    "The credential lacks this scope.");
                context.Response.StatusCode = StatusCodes.Status403Forbidden;
                await context.Response.WriteAsJsonAsync(new { error = "The credential lacks this scope." })
                    .ConfigureAwait(false);
                return;
            }

            context.Items["storivara.actor"] = identity.Actor;
            context.Items["storivara.identity"] = identity;
            await next(context).ConfigureAwait(false);
        });
    }

    public static void Map(
        WebApplication app,
        SecurityService security,
        RbacService? rbac = null,
        Func<HttpContext, CancellationToken, Task<IResult>>? hostedMe = null)
    {
        var pairingLimiter = new LoginLimiter(security.DataDirectory, "pairing");
        app.MapPost(
            "/api/auth/setup",
            (SetupRequest request, HttpContext context) =>
            {
                if (AuditUnavailable(security) is { } unavailable)
                {
                    return unavailable;
                }

                var remote = context.Connection.RemoteIpAddress;
                var loopback = remote is not null && System.Net.IPAddress.IsLoopback(remote);
                var name = (request.Name ?? string.Empty).Trim();
                var previousToken = security.SetupToken;
                var previousExpiry = security.SetupTokenExpiresAt;
                var error = security.TrySetup(
                    request.Token ?? string.Empty,
                    request.Name ?? string.Empty,
                    request.Password ?? string.Empty,
                    loopback);
                if (error is not null)
                {
                    security.Events.Write(
                        "setup",
                        "failure",
                        name,
                        remoteAddress: remote?.ToString(),
                        detail: error);
                    return Results.BadRequest(new { error });
                }

                RecordWithRollback(
                    () => security.Events.Write(
                        "setup",
                        "success",
                        name,
                        remoteAddress: remote?.ToString()),
                    () =>
                    {
                        security.Store.RollbackOwnerSetup();
                        security.RestoreSetupToken(previousToken, previousExpiry);
                    });
                return Results.Ok(new { actor = name });
            });

        app.MapPost(
            "/api/auth/login",
            (LoginRequest request, HttpContext context) =>
            {
                if (AuditUnavailable(security) is { } unavailable)
                {
                    return unavailable;
                }

                if (string.IsNullOrWhiteSpace(request.Name)
                    || string.IsNullOrEmpty(request.Password))
                {
                    return Results.BadRequest(
                        new { error = "The name and password are required." });
                }

                var remote = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                var actor = (request.Name ?? string.Empty).Trim();
                var (grant, error) = security.Login(
                    request.Name ?? string.Empty,
                    request.Password ?? string.Empty,
                    remote);
                if (grant is null)
                {
                    security.Events.Write(
                        "login",
                        "failure",
                        actor,
                        remoteAddress: remote,
                        detail: error);
                    return Results.Json(new { error }, statusCode: StatusCodes.Status401Unauthorized);
                }

                RecordWithRollback(
                    () => security.Events.Write(
                        "login",
                        "success",
                        actor,
                        remoteAddress: remote),
                    () => security.Store.RevokeSession(PasswordHash.Hash(grant.Token)));
                SetSession(context, security, grant);
                return Results.Ok(new
                {
                    actor = (request.Name ?? string.Empty).Trim(),
                    expiresAt = grant.ExpiresAt,
                });
            });

        app.MapPost(
            "/api/auth/logout",
            (HttpContext context) =>
            {
                var identity = context.Items["storivara.identity"] as AuthIdentity;
                if (identity?.SessionId is not null)
                {
                    security.Store.RevokeSession(identity.SessionId);
                }

                security.Events.Write(
                    "logout",
                    "success",
                    identity?.Actor,
                    remoteAddress: context.Connection.RemoteIpAddress?.ToString());
                ClearSession(context, security);
                return Results.NoContent();
            });

        app.MapPost(
            "/api/auth/password",
            (PasswordRequest request, HttpContext context) =>
            {
                if (AuditUnavailable(security) is { } unavailable)
                {
                    return unavailable;
                }

                var identity = context.Items["storivara.identity"] as AuthIdentity;
                var next = request.NewPassword ?? string.Empty;
                if (next.Length < 12)
                {
                    return Results.BadRequest(
                        new { error = "The new password must be at least 12 characters." });
                }

                var owner = security.Store.GetOwner();
                var isAdditionalUser = identity is not null
                    && !string.Equals(identity.UserId, CronusFlow.Core.Users.UserIds.LocalOwner, StringComparison.Ordinal);
                var userLogin = isAdditionalUser
                    ? security.Store.FindUserLoginByUserId(identity!.UserId)
                    : null;
                var activeSessions = security.Store.SnapshotActiveSessions();
                if (!security.ChangePassword(
                        request.CurrentPassword ?? string.Empty,
                        next,
                        identity?.SessionId,
                        identity?.UserId,
                        identity?.PrincipalType))
                {
                    security.Events.Write(
                        "password_change",
                        "failure",
                        identity?.Actor,
                        remoteAddress: Remote(context));
                    return Results.Json(
                        new { error = "The current password is wrong." },
                        statusCode: StatusCodes.Status401Unauthorized);
                }

                RecordWithRollback(
                    () => security.Events.Write(
                        "password_change",
                        "success",
                        identity?.Actor,
                        remoteAddress: Remote(context)),
                    () =>
                    {
                        if (isAdditionalUser && userLogin is not null)
                        {
                            security.Store.RestoreUserCredentials(
                                userLogin.UserId,
                                userLogin.Salt,
                                userLogin.Hash,
                                activeSessions);
                        }
                        else if (owner is not null)
                        {
                            security.Store.RestoreOwnerCredentials(
                                owner.Salt,
                                owner.Hash,
                                activeSessions);
                        }
                    });
                return Results.NoContent();
            });

        app.MapGet(
            "/api/auth/me",
            async (HttpContext context, CancellationToken cancellationToken) =>
            {
                if (hostedMe is not null && HostedIdentityHost.IsBypassed(context))
                {
                    return await hostedMe(context, cancellationToken).ConfigureAwait(false);
                }

                var identity = context.Items["storivara.identity"] as AuthIdentity;
                if (identity is null)
                {
                    return Results.Json(
                        new { error = "Authentication required." },
                        statusCode: StatusCodes.Status401Unauthorized);
                }

                var principal = RbacPrincipal.From(identity);
                var permissions = rbac is null
                    ? null
                    : rbac.EffectivePermissions(principal)
                        .OrderBy(permission => permission, StringComparer.Ordinal)
                        .ToArray();
                var activeOrganizationId = rbac?.EffectiveActiveOrganizationId(principal);
                var organizations = rbac is null
                    ? null
                    : rbac.ListOrganizations(principal)
                        .Select(organization => new
                        {
                            organizationId = organization.OrganizationId,
                            name = organization.Name,
                            description = organization.Description,
                            ownerUserId = organization.OwnerUserId,
                            status = organization.Status,
                            parentOrganizationId = organization.ParentOrganizationId,
                            isActive = string.Equals(
                                organization.OrganizationId,
                                activeOrganizationId,
                                StringComparison.Ordinal),
                            roles = rbac.OrganizationRoles(
                                principal,
                                organization.OrganizationId),
                        })
                        .ToArray();
                return Results.Ok(new
                {
                    mode = security.Mode.ToString(),
                    actor = identity.Actor,
                    scopes = identity.Scopes,
                    kind = identity.Kind,
                    userId = identity.UserId,
                    displayName = identity.DisplayName,
                    principalType = identity.PrincipalType,
                    serviceIdentityId = identity.ServiceIdentityId,
                    agentId = identity.AgentId,
                    delegatedByUserId = identity.DelegatedByUserId,
                    activeOrganizationId,
                    permissions,
                    organizations,
                    accountMemberships = (object?)null,
                    hostedIdentity = (object?)null,
                });
            });

        app.MapGet(
            "/api/auth/devices",
            () => Results.Ok(
                security.Store.ListDevices().Select(session => new
                {
                    id = session.IdHash,
                    actor = session.Actor,
                    scopes = session.Scopes,
                    createdAt = session.CreatedAt,
                    expiresAt = session.ExpiresAt,
                    revokedAt = session.RevokedAt,
                    organizationId = session.OrganizationId,
                })));

        app.MapDelete(
            "/api/auth/devices/{id}",
            (string id, HttpContext context) =>
            {
                if (AuditUnavailable(security) is { } unavailable)
                {
                    return unavailable;
                }

                var revoked = security.Store.RevokeSession(id);
                if (revoked)
                {
                    RecordWithRollback(
                        () => security.Events.Write(
                            "device_revoke",
                            "success",
                            Actor(context),
                            remoteAddress: Remote(context),
                            detail: id),
                        () => security.Store.RestoreSession(id));
                }
                else
                {
                    security.Events.Write(
                        "device_revoke",
                        "failure",
                        Actor(context),
                        remoteAddress: Remote(context),
                        detail: id);
                }
                return revoked
                    ? Results.NoContent()
                    : Results.NotFound(new { error = "The device was not found." });
            });

        app.MapGet(
            "/api/auth/tokens",
            () => Results.Ok(
                security.Store.ListTokens().Select(token => new
                {
                    tokenId = token.TokenId,
                    name = token.Name,
                    prefix = token.Prefix,
                    scopes = token.Scopes,
                    createdAt = token.CreatedAt,
                    expiresAt = token.ExpiresAt,
                    lastUsedAt = token.LastUsedAt,
                    revokedAt = token.RevokedAt,
                    organizationId = token.OrganizationId,
                })));

        app.MapPost(
            "/api/auth/tokens",
            (TokenRequest request, HttpContext context) =>
            {
                if (AuditUnavailable(security) is { } unavailable)
                {
                    return unavailable;
                }

                if (request.ExpiresInDays is <= 0 or > 3650)
                {
                    return Results.BadRequest(
                        new { error = "expiresInDays must be between 1 and 3650." });
                }

                if (!CanGrantAuditScopes(context, request.Scopes))
                {
                    var refusal = "Only an audit-admin credential can grant audit scopes.";
                    security.Events.Write(
                        "token_create",
                        "failure",
                        Actor(context),
                        remoteAddress: Remote(context),
                        detail: refusal);
                    return Results.Json(
                        new { error = refusal },
                        statusCode: StatusCodes.Status403Forbidden);
                }

                try
                {
                    var lifetime = request.ExpiresInDays is null
                        ? (TimeSpan?)null
                        : TimeSpan.FromDays(request.ExpiresInDays.Value);
                    var identity = context.Items["storivara.identity"] as AuthIdentity;
                    var activeOrganizationId = identity is null || rbac is null
                        ? null
                        : rbac.EffectiveActiveOrganizationId(RbacPrincipal.From(identity));
                    var created = security.CreateToken(
                        request.Name,
                        request.Scopes ?? [],
                        lifetime,
                        identity?.UserId,
                        CanGrantAuditScopes(context, request.Scopes),
                        activeOrganizationId);
                    RecordWithRollback(
                        () => security.Events.Write(
                            "token_create",
                            "success",
                            Actor(context),
                            remoteAddress: Remote(context),
                            detail: created.Name),
                        () => security.Store.DeleteToken(created.TokenId));
                    return Results.Ok(created);
                }
                catch (ArgumentException exception)
                {
                    security.Events.Write(
                        "token_create",
                        "failure",
                        Actor(context),
                        remoteAddress: Remote(context),
                        detail: exception.Message);
                    return Results.BadRequest(new { error = exception.Message });
                }
            });

        app.MapDelete(
            "/api/auth/tokens/{id}",
            (string id, HttpContext context) =>
            {
                if (AuditUnavailable(security) is { } unavailable)
                {
                    return unavailable;
                }

                var revoked = security.Store.RevokeToken(id);
                if (revoked)
                {
                    RecordWithRollback(
                        () => security.Events.Write(
                            "token_revoke",
                            "success",
                            Actor(context),
                            remoteAddress: Remote(context),
                            detail: id),
                        () => security.Store.RestoreToken(id));
                }
                else
                {
                    security.Events.Write(
                        "token_revoke",
                        "failure",
                        Actor(context),
                        remoteAddress: Remote(context),
                        detail: id);
                }
                return revoked
                    ? Results.NoContent()
                    : Results.NotFound(new { error = "The token was not found." });
            });

        app.MapPost(
            "/api/auth/pairing-codes",
            (PairingRequest request, HttpContext context) =>
            {
                if (AuditUnavailable(security) is { } unavailable)
                {
                    return unavailable;
                }

                var host = context.Request.Host.Value;
                if (string.IsNullOrWhiteSpace(host))
                {
                    return Results.BadRequest(new { error = "The request has no host." });
                }

                if (!CanGrantAuditScopes(context, request.Scopes))
                {
                    var refusal = "Only an audit-admin credential can grant audit scopes.";
                    security.Events.Write(
                        "pairing_code",
                        "failure",
                        Actor(context),
                        request.DeviceName ?? "device",
                        Remote(context),
                        refusal);
                    return Results.Json(
                        new { error = refusal },
                        statusCode: StatusCodes.Status403Forbidden);
                }

                try
                {
                    var identity = context.Items["storivara.identity"] as AuthIdentity;
                    var activeOrganizationId = identity is null || rbac is null
                        ? null
                        : rbac.EffectiveActiveOrganizationId(RbacPrincipal.From(identity));
                    var grant = security.CreatePairingCode(
                        request.Scopes ?? [],
                        request.DeviceName ?? "device",
                        host,
                        security.Fingerprint,
                        identity?.UserId,
                        CanGrantAuditScopes(context, request.Scopes),
                        activeOrganizationId);
                    RecordWithRollback(
                        () => security.Events.Write(
                            "pairing_code",
                            "success",
                            Actor(context),
                            request.DeviceName ?? "device",
                            Remote(context)),
                        () => security.Store.DeletePairingCode(
                            PasswordHash.Hash(grant.Code)));
                    return Results.Ok(grant);
                }
                catch (ArgumentException exception)
                {
                    security.Events.Write(
                        "pairing_code",
                        "failure",
                        Actor(context),
                        request.DeviceName ?? "device",
                        Remote(context),
                        exception.Message);
                    return Results.BadRequest(new { error = exception.Message });
                }
            });

        app.MapGet(
            "/pair",
            (string? code, string? fingerprint, HttpContext context) =>
            {
                var remote = Remote(context) ?? "unknown";
                if (pairingLimiter.IsLocked(remote))
                {
                    return LockedPairing(context, security);
                }

                var record = string.IsNullOrWhiteSpace(code)
                    ? null
                    : security.InspectPairingCode(code);
                if (record is null)
                {
                    pairingLimiter.Fail(remote);
                    security.Events.Write(
                        "pairing",
                        "failure",
                        "device",
                        "device",
                        remote,
                        "The pairing code is invalid or expired.");
                    return Results.Content(PairPage("The pairing code is invalid or expired."), "text/html");
                }

                if (!FingerprintMatches(security, fingerprint))
                {
                    pairingLimiter.Fail(remote);
                    security.Events.Write(
                        "pairing",
                        "failure",
                        "device",
                        "device",
                        remote,
                        "The host certificate does not match the pairing link.");
                    return Results.Content(
                        PairPage("The host certificate does not match the pairing link. Ask the owner for a new code."),
                        "text/html",
                        statusCode: StatusCodes.Status400BadRequest);
                }

                return Results.Content(
                    PairPage(
                        null,
                        code,
                        record.Scopes,
                        record.DeviceName,
                        security.Fingerprint,
                        security.Mode),
                    "text/html");
            });

        app.MapPost(
            "/pair",
            async (HttpContext context) =>
            {
                if (AuditUnavailable(security) is { } unavailable)
                {
                    return unavailable;
                }

                var remote = Remote(context) ?? "unknown";
                if (pairingLimiter.IsLocked(remote))
                {
                    return LockedPairing(context, security);
                }

                var form = await context.Request.ReadFormAsync().ConfigureAwait(false);
                var code = form["code"].ToString();
                var device = form["deviceName"].ToString();
                if (!FingerprintMatches(security, form["fingerprint"].ToString()))
                {
                    pairingLimiter.Fail(remote);
                    security.Events.Write(
                        "pairing",
                        "failure",
                        device,
                        device,
                        context.Connection.RemoteIpAddress?.ToString(),
                        "The host certificate does not match the pairing link.");
                    return Results.Content(
                        PairPage("The host certificate does not match the pairing link. Ask the owner for a new code."),
                        "text/html",
                        statusCode: StatusCodes.Status400BadRequest);
                }

                var (grant, error) = security.ConfirmPairing(code, device);
                if (grant is null)
                {
                    pairingLimiter.Fail(remote);
                    security.Events.Write(
                        "pairing",
                        "failure",
                        device,
                        device,
                        context.Connection.RemoteIpAddress?.ToString(),
                        error);
                    return Results.Content(PairPage(error), "text/html");
                }

                pairingLimiter.Succeed(remote);
                RecordWithRollback(
                    () => security.Events.Write(
                        "pairing",
                        "success",
                        device,
                        device,
                        context.Connection.RemoteIpAddress?.ToString()),
                    () =>
                    {
                        security.Store.RevokeSession(
                            PasswordHash.Hash(grant.Token));
                        security.Store.RestorePairingCode(
                            PasswordHash.Hash(code.Trim()));
                    });
                SetSession(context, security, grant);
                return Results.Redirect("/");
            });
    }
}
