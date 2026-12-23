using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Web;

namespace StoryForge.App.Security;

internal static partial class AuthEndpoints
{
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
