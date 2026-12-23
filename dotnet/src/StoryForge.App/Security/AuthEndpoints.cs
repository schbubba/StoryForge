using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Web;

namespace StoryForge.App.Security;

internal sealed record SetupRequest(string Token, string Name, string Password);

internal sealed record LoginRequest(string Name, string Password);

internal sealed record PairingRequest(string[]? Scopes, string? DeviceName);

internal sealed record TokenRequest(string Name, string[]? Scopes, int? ExpiresInDays);

internal sealed record PasswordRequest(string? CurrentPassword, string? NewPassword);

/// <summary>Auth, devices, tokens and the pairing page.</summary>
internal static class AuthEndpoints
{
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
            var isInboundCallback = context.Request.Method.Equals(
                    "POST", StringComparison.OrdinalIgnoreCase)
                && path.StartsWith(
                    "/api/operations/integrations/inbound/",
                    StringComparison.OrdinalIgnoreCase);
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
        RbacService? rbac = null)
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
                    && !string.Equals(identity.UserId, StoryForge.Core.Users.UserIds.LocalOwner, StringComparison.Ordinal);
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
            (HttpContext context) =>
            {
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

    private static IResult LockedPairing(HttpContext context, SecurityService security)
    {
        var remote = Remote(context) ?? "unknown";
        security.Events.Write(
            "pairing",
            "failure",
            "device",
            "device",
            remote,
            "Too many failed pairing attempts.");
        return Results.Content(
            PairPage("Too many failed attempts. Try again shortly."),
            "text/html",
            statusCode: StatusCodes.Status429TooManyRequests);
    }

    private static bool CanGrantAuditScopes(HttpContext context, string[]? scopes)
    {
        if (scopes is null
            || !scopes.Any(SecurityService.IsAuditScope))
        {
            return true;
        }

        return (context.Items["storivara.identity"] as AuthIdentity)
            ?.Has("audit-admin") == true;
    }

    private static IResult? AuditUnavailable(SecurityService security)
    {
        try
        {
            security.Audit?.RequireAvailable();
            return null;
        }
        catch (AuditUnavailableException)
        {
            return Results.Json(
                new
                {
                    error = "The audit store is not available; the security-sensitive operation was refused.",
                },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }
    }

    private static void RecordDenied(
        SecurityService security,
        HttpContext context,
        AuthIdentity? identity,
        string eventType,
        string category,
        string reason)
    {
        if (security.Audit is null)
        {
            return;
        }

        var actor = identity is null
            ? new AuditActorRef("anonymous", null, "anonymous")
            : new AuditActorRef(
                string.Equals(
                    identity.PrincipalType,
                    RbacPrincipal.ServiceType,
                    StringComparison.Ordinal)
                    ? "service"
                    : "human",
                null,
                AuditQueryParser.Bound(identity.Actor, 128) ?? "anonymous");
        var path = AuditQueryParser.Bound(context.Request.Path.Value, 200) ?? "/";
        var method = AuditQueryParser.Bound(context.Request.Method, 16) ?? "GET";
        security.Audit.RecordBestEffort(new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            eventType,
            category,
            DateTimeOffset.UtcNow,
            "denied",
            "warning",
            actor,
            null,
            new AuditTargetRef("api_route", path),
            "access",
            reason,
            JsonSerializer.SerializeToElement(
                new { method, path },
                AuditContract.Json),
            new AuditSourceRef(
                AuditService.HostProducer,
                null,
                null,
                null,
                AuditQueryParser.Bound(context.TraceIdentifier, 128),
                null,
                AuditQueryParser.Bound(
                    context.Connection.RemoteIpAddress?.ToString(),
                    128))));
    }

    private static void RecordWithRollback(Action record, Action rollback)
    {
        try
        {
            record();
        }
        catch
        {
            rollback();
            throw;
        }
    }

    private static string? Actor(HttpContext context) =>
        (context.Items["storivara.identity"] as AuthIdentity)?.Actor;

    private static string? Remote(HttpContext context) =>
        context.Connection.RemoteIpAddress?.ToString();

    private static void SetSession(HttpContext context, SecurityService security, SessionGrant grant)
    {
        var secure = security.Mode == SecurityMode.Network;
        context.Response.Cookies.Append(
            SecurityService.SessionCookie,
            grant.Token,
            new CookieOptions
            {
                HttpOnly = true,
                Secure = secure,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                Expires = grant.ExpiresAt,
            });
        context.Response.Cookies.Append(
            SecurityService.CsrfCookie,
            grant.CsrfToken,
            new CookieOptions
            {
                HttpOnly = false,
                Secure = secure,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                Expires = grant.ExpiresAt,
            });
    }

    private static void ClearSession(HttpContext context, SecurityService security)
    {
        var secure = security.Mode == SecurityMode.Network;
        foreach (var name in new[] { SecurityService.SessionCookie, SecurityService.CsrfCookie })
        {
            context.Response.Cookies.Delete(
                name,
                new CookieOptions
                {
                    HttpOnly = name == SecurityService.SessionCookie,
                    Secure = secure,
                    SameSite = SameSiteMode.Strict,
                    Path = "/",
                });
        }
    }

    private static bool FingerprintMatches(SecurityService security, string? fingerprint) =>
        string.IsNullOrWhiteSpace(fingerprint)
        || security.Fingerprint is null
        || string.Equals(
            fingerprint.Trim(),
            security.Fingerprint,
            StringComparison.OrdinalIgnoreCase);

    private static string ScopeAccess(IReadOnlyList<string> scopes) =>
        string.Join(
            " ",
            scopes.Select(scope => scope switch
            {
                "read" => "Read projects, runs and artifacts.",
                "run" => "Start and cancel runs.",
                "approve" => "Approve, reject or request changes at a review gate.",
                "admin" => "Manage this host, its devices and its settings.",
                "audit-read" => "Read the security audit trail and check its integrity.",
                "audit-export" => "Export the security audit trail.",
                "audit-admin" => "Run audit retention and purge.",
                _ => string.Empty,
            }).Where(text => text.Length > 0));

    private static string PairPage(
        string? error,
        string? code = null,
        IReadOnlyList<string>? scopes = null,
        string? deviceName = null,
        string? fingerprint = null,
        SecurityMode? mode = null)
    {
        var message = error is null
            ? "<p>Confirm this device to finish pairing. The one-time code was created on the host.</p>"
            : $"<p class=\"error\">{WebUtility.HtmlEncode(error)}</p>";
        var details = new StringBuilder();
        if (scopes is { Count: > 0 })
        {
            details.Append("<h2>Access for this device</h2><dl class=\"facts\">");
            details.Append("<dt>Scopes</dt><dd>")
                .Append(WebUtility.HtmlEncode(string.Join(", ", scopes)))
                .Append("</dd>");
            details.Append("<dt>What they allow</dt><dd>")
                .Append(WebUtility.HtmlEncode(ScopeAccess(scopes)))
                .Append("</dd></dl>");
        }
        if (mode == SecurityMode.Network && !string.IsNullOrWhiteSpace(fingerprint))
        {
            details.Append("<h2>Host identity</h2><dl class=\"facts\">");
            details.Append("<dt>Certificate fingerprint</dt><dd class=\"mono\">")
                .Append(WebUtility.HtmlEncode(fingerprint))
                .Append("</dd></dl>");
            details.Append(
                "<p class=\"muted\">Compare this fingerprint with the value shown in Settings on the host.</p>");
        }
        var form = code is null
            ? string.Empty
            : $"""
                <form method="post" action="/pair">
                  <input type="hidden" name="code" value="{WebUtility.HtmlEncode(code)}" />
                  <input type="hidden" name="fingerprint" value="{WebUtility.HtmlEncode(fingerprint ?? string.Empty)}" />
                  <label>Device name <input name="deviceName" required maxlength="80" value="{WebUtility.HtmlEncode(deviceName ?? "tablet")}" /></label>
                  <button type="submit">Pair this device</button>
                </form>
                """;
        var recovery = error is null
            ? string.Empty
            : "<p>Ask the host owner to open Settings and create a new pairing code, then open the new link. <a href=\"/\">Return to the host sign-in page</a>.</p>";
        return new StringBuilder()
            .Append("<!doctype html><html><head><meta charset=\"utf-8\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
            .Append("<title>StoryForge pairing</title>")
            .Append("<style>body{font-family:system-ui;margin:2rem auto;max-width:32rem;padding:0 1rem}")
            .Append("input{display:block;width:100%;padding:.5rem;margin:.4rem 0 1rem}")
            .Append("button{padding:.6rem 1rem}.error{color:#a33a32}")
            .Append(".muted{color:#666}.facts{display:grid;grid-template-columns:max-content 1fr;gap:.3rem .8rem}")
            .Append(".facts dt{font-weight:600}.facts dd{margin:0;overflow-wrap:anywhere}.mono{font-family:ui-monospace,monospace;font-size:.85rem}</style></head><body>")
            .Append("<h1>Pair a device</h1>")
            .Append(message)
            .Append(details)
            .Append(form)
            .Append(recovery)
            .Append("</body></html>")
            .ToString();
    }
}
