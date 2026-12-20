using System.Net;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;

namespace StoryForge.App.Security;

/// <summary>
/// OAuth 2.1 authorization, token and revocation endpoints, plus RFC 9728 and
/// RFC 8414 discovery metadata for the host MCP resource.
/// </summary>
internal static class OAuthEndpoints
{
    public static void Map(
        WebApplication app,
        SecurityService security,
        OAuthService oauth)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(oauth);

        app.MapGet(
            OAuthService.ProtocolResourceMetadataPath,
            (HttpContext context) => ProtectedResourceMetadata(oauth, context));
        app.MapGet(
            OAuthService.ProtocolResourceMetadataPath + "/mcp",
            (HttpContext context) => ProtectedResourceMetadata(oauth, context));
        app.MapGet(
            "/.well-known/oauth-authorization-server",
            (HttpContext context) => AuthorizationServerMetadata(oauth, context));

        app.MapGet(
            "/oauth/authorize",
            (HttpContext context) =>
            {
                var query = context.Request.Query;
                var validation = oauth.ValidateAuthorization(
                    Value(query["response_type"]),
                    Value(query["client_id"]),
                    Value(query["redirect_uri"]),
                    Value(query["code_challenge"]),
                    Value(query["code_challenge_method"]),
                    Value(query["scope"]),
                    Value(query["resource"]),
                    query["state"].ToString() is { Length: > 0 } state ? state : null,
                    context);
                if (validation.Request is null)
                {
                    return AuthorizationError(validation);
                }

                var identity = security.Authenticate(context);
                if (identity?.SessionId is null
                    || !string.Equals(
                        identity.PrincipalType,
                        RbacPrincipal.HumanType,
                        StringComparison.Ordinal))
                {
                    return Html(LoginPage(validation.Request, null), 200);
                }

                var organizationId = oauth.ActiveOrganizationForConsent(identity, out var error);
                if (organizationId is null)
                {
                    return RedirectError(
                        validation.Request,
                        "access_denied",
                        error ?? "No active organization.");
                }

                if (!OAuthService.SessionAllowsScopes(identity, validation.Request.Scopes))
                {
                    if (RecordOAuthFailureOr503(
                            oauth,
                            context,
                            identity,
                            "oauth.authorization.denied",
                            "authorize",
                            validation.Request.Client.ClientId,
                            "session_scope_denied") is { } auditUnavailable)
                    {
                        return auditUnavailable;
                    }

                    return RedirectError(
                        validation.Request,
                        "access_denied",
                        "The signed-in session does not have the requested scopes.");
                }

                return Html(
                    ConsentPage(
                        oauth,
                        validation.Request,
                        identity,
                        organizationId,
                        context.Request.Cookies[SecurityService.CsrfCookie]),
                    200);
            });

        app.MapPost(
            "/oauth/login",
            async (HttpContext context) =>
            {
                if (EnsureAudit(oauth) is { } unavailable)
                {
                    return unavailable;
                }

                var form = await ReadFormAsync(context);
                if (form is null)
                {
                    return Results.BadRequest(new { error = "A form body is required." });
                }

                var validation = oauth.ValidateAuthorization(
                    Value(form["response_type"]),
                    Value(form["client_id"]),
                    Value(form["redirect_uri"]),
                    Value(form["code_challenge"]),
                    Value(form["code_challenge_method"]),
                    Value(form["scope"]),
                    Value(form["resource"]),
                    form["state"].ToString() is { Length: > 0 } state ? state : null,
                    context);
                if (validation.Request is null)
                {
                    return AuthorizationError(validation);
                }

                var name = form["name"].ToString().Trim();
                var password = form["password"].ToString();
                var remote = context.Connection.RemoteIpAddress?.ToString() ?? "unknown";
                var (grant, error) = security.Login(name, password, remote);
                if (grant is null)
                {
                    security.Events.Write(
                        "login",
                        "failure",
                        name,
                        remoteAddress: remote,
                        detail: error);
                    if (RecordOAuthFailureOr503(
                            oauth,
                            context,
                            null,
                            "oauth.login.failed",
                            "login",
                            validation.Request.Client.ClientId,
                            "invalid_credentials") is { } auditUnavailable)
                    {
                        return auditUnavailable;
                    }

                    return Html(LoginPage(validation.Request, error), 401);
                }

                security.Events.Write(
                    "login",
                    "success",
                    name,
                    remoteAddress: remote);
                SetSession(context, security, grant);
                return Results.Redirect(
                    "/oauth/authorize?" + AuthorizeQuery(validation.Request));
            });

        app.MapPost(
            "/oauth/authorize",
            async (HttpContext context) =>
            {
                if (EnsureAudit(oauth) is { } unavailable)
                {
                    return unavailable;
                }

                var form = await ReadFormAsync(context);
                if (form is null)
                {
                    return Results.BadRequest(new { error = "A form body is required." });
                }

                var validation = oauth.ValidateAuthorization(
                    Value(form["response_type"]),
                    Value(form["client_id"]),
                    Value(form["redirect_uri"]),
                    Value(form["code_challenge"]),
                    Value(form["code_challenge_method"]),
                    Value(form["scope"]),
                    Value(form["resource"]),
                    form["state"].ToString() is { Length: > 0 } state ? state : null,
                    context);
                if (validation.Request is null)
                {
                    return AuthorizationError(validation);
                }

                var request = validation.Request;
                var identity = security.Authenticate(context);
                if (identity?.SessionId is null
                    || !string.Equals(
                        identity.PrincipalType,
                        RbacPrincipal.HumanType,
                        StringComparison.Ordinal))
                {
                    return Results.Redirect("/oauth/authorize?" + AuthorizeQuery(request));
                }

                var csrf = form["csrf"].ToString();
                if (!security.ValidateCsrfToken(
                        identity,
                        csrf,
                        context.Request.Cookies[SecurityService.CsrfCookie]))
                {
                    if (RecordOAuthFailureOr503(
                            oauth,
                            context,
                            identity,
                            "oauth.authorization.denied",
                            "authorize",
                            request.Client.ClientId,
                            "csrf_rejected") is { } auditUnavailable)
                    {
                        return auditUnavailable;
                    }

                    return Html(
                        SimplePage(
                            "Authorization refused",
                            "The consent form expired or is not from this host. Return to the client and try again."),
                        403);
                }

                var organizationId = oauth.ActiveOrganizationForConsent(identity, out var error);
                if (organizationId is null)
                {
                    return RedirectError(
                        request,
                        "access_denied",
                        error ?? "No active organization.");
                }

                if (!string.Equals(
                        Value(form["organizationId"]),
                        organizationId,
                        StringComparison.Ordinal))
                {
                    if (RecordOAuthFailureOr503(
                            oauth,
                            context,
                            identity,
                            "oauth.authorization.denied",
                            "authorize",
                            request.Client.ClientId,
                            "organization_changed") is { } auditUnavailable)
                    {
                        return auditUnavailable;
                    }

                    return RedirectError(
                        request,
                        "access_denied",
                        "The active organization changed. Start the authorization again.");
                }

                if (!OAuthService.SessionAllowsScopes(identity, request.Scopes))
                {
                    if (RecordOAuthFailureOr503(
                            oauth,
                            context,
                            identity,
                            "oauth.authorization.denied",
                            "authorize",
                            request.Client.ClientId,
                            "session_scope_denied") is { } auditUnavailable)
                    {
                        return auditUnavailable;
                    }

                    return RedirectError(
                        request,
                        "access_denied",
                        "The signed-in session does not have the requested scopes.");
                }

                if (!string.Equals(
                        form["decision"].ToString(),
                        "approve",
                        StringComparison.Ordinal))
                {
                    try
                    {
                        oauth.RecordAuthorizationDecision(
                            context,
                            identity,
                            request.Client,
                            organizationId,
                            request.Scopes,
                            approved: false);
                    }
                    catch (AuditUnavailableException)
                    {
                        return AuditUnavailable();
                    }

                    return RedirectError(
                        request,
                        "access_denied",
                        "The user denied the authorization request.");
                }

                var code = oauth.IssueAuthorizationCode(request, identity, organizationId);
                try
                {
                    oauth.RecordAuthorizationDecision(
                        context,
                        identity,
                        request.Client,
                        organizationId,
                        request.Scopes,
                        approved: true);
                }
                catch (AuditUnavailableException)
                {
                    security.Store.DeleteAuthorizationCode(PasswordHash.Hash(code));
                    return AuditUnavailable();
                }

                return Results.Redirect(RedirectWith(
                    request.RedirectUri,
                    [
                        ("code", code),
                        ("state", request.State),
                        ("iss", oauth.IssuerFor(context)),
                    ]));
            });

        app.MapPost(
            "/oauth/token",
            async (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                context.Response.Headers.Pragma = "no-cache";
                if (EnsureAudit(oauth) is { } unavailable)
                {
                    return unavailable;
                }

                var form = await ReadFormAsync(context);
                if (form is null)
                {
                    return Results.Json(
                        new { error = "invalid_request", error_description = "A form body is required." },
                        statusCode: StatusCodes.Status400BadRequest);
                }

                OAuthTokenIssueResult result;
                try
                {
                    result = oauth.ExchangeAuthorizationCode(
                        Value(form["grant_type"]),
                        Value(form["code"]),
                        Value(form["redirect_uri"]),
                        Value(form["client_id"]),
                        Value(form["code_verifier"]),
                        Value(form["resource"]),
                        context);
                }
                catch (AuditUnavailableException)
                {
                    return AuditUnavailable();
                }

                if (result.Response is not null)
                {
                    return Results.Json(result.Response);
                }

                if (RecordOAuthFailureOr503(
                        oauth,
                        context,
                        null,
                        "oauth.token.denied",
                        "token",
                        Value(form["client_id"]),
                        result.Error ?? "invalid_request") is { } auditUnavailable)
                {
                    return auditUnavailable;
                }

                var status = string.Equals(result.Error, "invalid_client", StringComparison.Ordinal)
                    ? StatusCodes.Status401Unauthorized
                    : StatusCodes.Status400BadRequest;
                return Results.Json(
                    new
                    {
                        error = result.Error ?? "invalid_request",
                        error_description = result.ErrorDescription ?? "The token request failed.",
                    },
                    statusCode: status);
            });

        app.MapPost(
            "/oauth/revoke",
            async (HttpContext context) =>
            {
                context.Response.Headers.CacheControl = "no-store";
                if (EnsureAudit(oauth) is { } unavailable)
                {
                    return unavailable;
                }

                var form = await ReadFormAsync(context);
                if (form is null)
                {
                    return Results.Json(
                        new { error = "invalid_request", error_description = "A form body is required." },
                        statusCode: StatusCodes.Status400BadRequest);
                }

                var token = Value(form["token"]);
                if (string.IsNullOrWhiteSpace(token))
                {
                    return Results.Json(
                        new { error = "invalid_request", error_description = "token is required." },
                        statusCode: StatusCodes.Status400BadRequest);
                }

                try
                {
                    oauth.RevokeToken(token, Value(form["client_id"]), context);
                }
                catch (AuditUnavailableException)
                {
                    return AuditUnavailable();
                }

                return Results.Ok();
            });
    }

    private static IResult ProtectedResourceMetadata(
        OAuthService oauth,
        HttpContext context)
    {
        var issuer = oauth.IssuerFor(context);
        return Results.Json(new
        {
            resource = oauth.ResourceFor(context),
            authorization_servers = new[] { issuer },
            scopes_supported = OAuthService.AllowedScopes,
            bearer_methods_supported = new[] { "header" },
            resource_name = "StoryForge MCP",
        });
    }

    private static IResult AuthorizationServerMetadata(
        OAuthService oauth,
        HttpContext context)
    {
        var issuer = oauth.IssuerFor(context);
        return Results.Json(new
        {
            issuer,
            authorization_endpoint = issuer + "/oauth/authorize",
            token_endpoint = issuer + "/oauth/token",
            revocation_endpoint = issuer + "/oauth/revoke",
            response_types_supported = new[] { "code" },
            grant_types_supported = new[] { "authorization_code" },
            token_endpoint_auth_methods_supported = new[] { "none" },
            revocation_endpoint_auth_methods_supported = new[] { "none" },
            code_challenge_methods_supported = new[] { "S256" },
            scopes_supported = OAuthService.AllowedScopes,
            client_id_metadata_document_supported = false,
        });
    }

    private static IResult AuthorizationError(OAuthAuthorizeValidation validation)
    {
        var message = validation.Error ?? "The authorization request is invalid.";
        if (validation.CanRedirect)
        {
            return Results.Redirect(RedirectWith(
                validation.RedirectUri!,
                [
                    ("error", "invalid_request"),
                    ("error_description", message),
                    ("state", validation.State),
                ]));
        }

        return Results.Json(new { error = "invalid_request", error_description = message },
            statusCode: StatusCodes.Status400BadRequest);
    }

    private static IResult RedirectError(
        OAuthAuthorizeRequest request,
        string error,
        string description) =>
        Results.Redirect(RedirectWith(
            request.RedirectUri,
            [
                ("error", error),
                ("error_description", description),
                ("state", request.State),
            ]));

    private static IResult Html(string body, int statusCode) =>
        Results.Content(body, "text/html; charset=utf-8", statusCode: statusCode);

    private static string LoginPage(OAuthAuthorizeRequest request, string? error)
    {
        var problem = error is null
            ? string.Empty
            : $"<p class=\"error\">{Encode(error)}</p>";
        return SimplePage(
            "Authorize StoryForge MCP",
            $"<p><strong>{Encode(request.Client.ClientName)}</strong> wants to connect to StoryForge.</p>"
            + "<p>Sign in to continue.</p>"
            + problem
            + "<form method=\"post\" action=\"/oauth/login\">"
            + AuthorizeHiddenFields(request)
            + "<label>Name <input name=\"name\" autocomplete=\"username\" required /></label>"
            + "<label>Password <input name=\"password\" type=\"password\" autocomplete=\"current-password\" required /></label>"
            + "<button type=\"submit\">Sign in</button>"
            + "</form>");
    }

    private static string ConsentPage(
        OAuthService oauth,
        OAuthAuthorizeRequest request,
        AuthIdentity identity,
        string organizationId,
        string? csrf)
    {
        var organization = oauth.Rbac.Store.GetOrganization(organizationId);
        var scopes = string.Join(
            ", ",
            request.Scopes.Select(scope => scope switch
            {
                "read" => "Read projects, runs and artifacts",
                "run" => "Create projects and start or cancel runs",
                _ => scope,
            }));
        var hidden = AuthorizeHiddenFields(request)
            + $"<input type=\"hidden\" name=\"csrf\" value=\"{Encode(csrf ?? string.Empty)}\" />"
            + $"<input type=\"hidden\" name=\"organizationId\" value=\"{Encode(organizationId)}\" />";
        return SimplePage(
            "Allow StoryForge MCP access",
            $"<p><strong>{Encode(request.Client.ClientName)}</strong> wants to access StoryForge as "
            + $"<strong>{Encode(identity.DisplayName)}</strong> in organization "
            + $"<strong>{Encode(organization?.Name ?? organizationId)}</strong>.</p>"
            + $"<p>Requested access: {Encode(scopes)}.</p>"
            + "<p>Approve only if you started this MCP client and want it to act for this account and organization.</p>"
            + "<form method=\"post\" action=\"/oauth/authorize\">"
            + hidden
            + "<button type=\"submit\" name=\"decision\" value=\"approve\">Approve</button> "
            + "<button type=\"submit\" name=\"decision\" value=\"deny\" class=\"secondary\">Deny</button>"
            + "</form>");
    }

    private static string SimplePage(string title, string body) =>
        new StringBuilder()
            .Append("<!doctype html><html><head><meta charset=\"utf-8\">")
            .Append("<meta name=\"viewport\" content=\"width=device-width, initial-scale=1\">")
            .Append("<title>").Append(Encode(title)).Append("</title>")
            .Append("<style>body{font-family:system-ui;margin:2rem auto;max-width:34rem;padding:0 1rem}")
            .Append("label{display:block;margin:.8rem 0}input{display:block;width:100%;padding:.5rem;margin:.3rem 0 1rem;box-sizing:border-box}")
            .Append("button{padding:.6rem 1rem;margin-right:.5rem}.secondary{background:#eee;color:#222}")
            .Append(".error{color:#a33a32}</style></head><body>")
            .Append("<h1>").Append(Encode(title)).Append("</h1>")
            .Append(body)
            .Append("</body></html>")
            .ToString();

    private static string AuthorizeHiddenFields(OAuthAuthorizeRequest request)
    {
        var builder = new StringBuilder();
        void Add(string name, string? value)
        {
            if (value is null)
            {
                return;
            }

            builder.Append("<input type=\"hidden\" name=\"")
                .Append(Encode(name))
                .Append("\" value=\"")
                .Append(Encode(value))
                .Append("\" />");
        }

        Add("response_type", "code");
        Add("client_id", request.Client.ClientId);
        Add("redirect_uri", request.RedirectUri);
        Add("code_challenge", request.CodeChallenge);
        Add("code_challenge_method", "S256");
        Add("scope", string.Join(' ', request.Scopes));
        Add("state", request.State);
        Add("resource", request.Resource);
        return builder.ToString();
    }

    private static string AuthorizeQuery(OAuthAuthorizeRequest request) =>
        BuildQuery(
        [
            ("response_type", "code"),
            ("client_id", request.Client.ClientId),
            ("redirect_uri", request.RedirectUri),
            ("code_challenge", request.CodeChallenge),
            ("code_challenge_method", "S256"),
            ("scope", string.Join(' ', request.Scopes)),
            ("state", request.State),
            ("resource", request.Resource),
        ]);

    private static string RedirectWith(
        string redirectUri,
        IEnumerable<(string Name, string? Value)> values)
    {
        var query = BuildQuery(values);
        if (query.Length == 0)
        {
            return redirectUri;
        }

        var separator = redirectUri.Contains('?', StringComparison.Ordinal) ? "&" : "?";
        return redirectUri + separator + query;
    }

    private static string BuildQuery(IEnumerable<(string Name, string? Value)> values) =>
        string.Join(
            "&",
            values
                .Where(item => item.Value is not null)
                .Select(item =>
                    $"{Uri.EscapeDataString(item.Name)}={Uri.EscapeDataString(item.Value!)}"));

    private static async Task<IFormCollection?> ReadFormAsync(HttpContext context)
    {
        if (!context.Request.HasFormContentType)
        {
            return null;
        }

        try
        {
            return await context.Request.ReadFormAsync(context.RequestAborted)
                .ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            return null;
        }
        catch (InvalidOperationException)
        {
            return null;
        }
    }

    private static IResult? EnsureAudit(OAuthService oauth)
    {
        try
        {
            oauth.RequireAuditAvailable();
            return null;
        }
        catch (AuditUnavailableException)
        {
            return AuditUnavailable();
        }
    }

    private static IResult? RecordOAuthFailureOr503(
        OAuthService oauth,
        HttpContext context,
        AuthIdentity? identity,
        string eventType,
        string action,
        string? clientId,
        string? reason)
    {
        try
        {
            oauth.RecordOAuthFailure(
                context,
                identity,
                eventType,
                action,
                clientId,
                reason);
            return null;
        }
        catch (AuditUnavailableException)
        {
            return AuditUnavailable();
        }
    }

    private static IResult AuditUnavailable() =>
        Results.Json(
            new
            {
                error = "temporarily_unavailable",
                error_description =
                    "The audit store is not available; the security-sensitive operation was refused.",
            },
            statusCode: StatusCodes.Status503ServiceUnavailable);

    private static string? Value(string? value) =>
        string.IsNullOrWhiteSpace(value) ? null : value.Trim();

    private static string Encode(string value) => WebUtility.HtmlEncode(value);

    private static void SetSession(
        HttpContext context,
        SecurityService security,
        SessionGrant grant)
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
}
