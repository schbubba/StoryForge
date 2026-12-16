using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;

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

    /// <summary>Gates every /api route in Network mode.</summary>
    public static void UseNetworkGate(WebApplication app, SecurityService security)
    {
        app.Use(async (context, next) =>
        {
            if (security.Mode != SecurityMode.Network)
            {
                context.Items["storivara.identity"] = security.LocalIdentity();
                await next(context).ConfigureAwait(false);
                return;
            }

            var path = context.Request.Path.Value ?? "/";
            // Routing is case-insensitive, so the gate must be too.
            var isApi = path.StartsWith("/api", StringComparison.OrdinalIgnoreCase);
            if (!isApi || PublicPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            var identity = security.Authenticate(context);
            if (identity is null)
            {
                context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                await context.Response.WriteAsJsonAsync(new { error = "Authentication required." })
                    .ConfigureAwait(false);
                return;
            }

            if (SecurityService.IsUnsafe(context.Request.Method)
                && !security.ValidateCsrf(identity, context))
            {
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

    public static void Map(WebApplication app, SecurityService security)
    {
        var pairingLimiter = new LoginLimiter();
        app.MapPost(
            "/api/auth/setup",
            (SetupRequest request, HttpContext context) =>
            {
                var remote = context.Connection.RemoteIpAddress;
                var loopback = remote is not null && System.Net.IPAddress.IsLoopback(remote);
                var name = (request.Name ?? string.Empty).Trim();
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

                security.Events.Write(
                    "setup",
                    "success",
                    name,
                    remoteAddress: remote?.ToString());
                return Results.Ok(new { actor = name });
            });

        app.MapPost(
            "/api/auth/login",
            (LoginRequest request, HttpContext context) =>
            {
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

                security.Events.Write("login", "success", actor, remoteAddress: remote);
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
                var identity = context.Items["storivara.identity"] as AuthIdentity;
                var next = request.NewPassword ?? string.Empty;
                if (next.Length < 12)
                {
                    return Results.BadRequest(
                        new { error = "The new password must be at least 12 characters." });
                }

                if (!security.ChangePassword(
                        request.CurrentPassword ?? string.Empty,
                        next,
                        identity?.SessionId))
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

                security.Events.Write(
                    "password_change",
                    "success",
                    identity?.Actor,
                    remoteAddress: Remote(context));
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

                return Results.Ok(new
                {
                    mode = security.Mode.ToString(),
                    actor = identity.Actor,
                    scopes = identity.Scopes,
                    kind = identity.Kind,
                    userId = identity.UserId,
                    displayName = identity.DisplayName,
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
                })));

        app.MapDelete(
            "/api/auth/devices/{id}",
            (string id) => security.Store.RevokeSession(id)
                ? Results.NoContent()
                : Results.NotFound(new { error = "The device was not found." }));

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
                })));

        app.MapPost(
            "/api/auth/tokens",
            (TokenRequest request, HttpContext context) =>
            {
                if (request.ExpiresInDays is <= 0 or > 3650)
                {
                    return Results.BadRequest(
                        new { error = "expiresInDays must be between 1 and 3650." });
                }

                try
                {
                    var lifetime = request.ExpiresInDays is null
                        ? (TimeSpan?)null
                        : TimeSpan.FromDays(request.ExpiresInDays.Value);
                    var created = security.CreateToken(
                        request.Name,
                        request.Scopes ?? [],
                        lifetime,
                        (context.Items["storivara.identity"] as AuthIdentity)?.UserId);
                    security.Events.Write(
                        "token_create",
                        "success",
                        Actor(context),
                        remoteAddress: Remote(context),
                        detail: created.Name);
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
                var revoked = security.Store.RevokeToken(id);
                security.Events.Write(
                    "token_revoke",
                    revoked ? "success" : "failure",
                    Actor(context),
                    remoteAddress: Remote(context),
                    detail: id);
                return revoked
                    ? Results.NoContent()
                    : Results.NotFound(new { error = "The token was not found." });
            });

        app.MapPost(
            "/api/auth/pairing-codes",
            (PairingRequest request, HttpContext context) =>
            {
                var host = context.Request.Host.Value;
                if (string.IsNullOrWhiteSpace(host))
                {
                    return Results.BadRequest(new { error = "The request has no host." });
                }

                try
                {
                    var grant = security.CreatePairingCode(
                        request.Scopes ?? [],
                        request.DeviceName ?? "device",
                        host,
                        security.Fingerprint,
                        (context.Items["storivara.identity"] as AuthIdentity)?.UserId);
                    security.Events.Write(
                        "pairing_code",
                        "success",
                        Actor(context),
                        request.DeviceName ?? "device",
                        Remote(context));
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
                security.Events.Write(
                    "pairing",
                    "success",
                    device,
                    device,
                    context.Connection.RemoteIpAddress?.ToString());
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
