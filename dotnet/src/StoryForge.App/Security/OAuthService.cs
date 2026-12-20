using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

/// <summary>
/// OAuth 2.1 authorization-code flow with PKCE, RFC 9728 metadata,
/// RFC 8707 audience binding and short-lived API delegation for MCP.
/// </summary>
internal sealed class OAuthService
{
    public const string ProtectedResourcePath = "/mcp";
    public const string ProtocolResourceMetadataPath =
        "/.well-known/oauth-protected-resource";
    public const int AuthorizationCodeLifetimeSeconds = 300;
    public const int McpTokenLifetimeSeconds = 900;
    public const int DelegationLifetimeSeconds = 120;
    public const string McpTokenPrefix = "sf_mcp_";
    public const string DelegationPrefix = "sf_del_";

    public static readonly string[] AllowedScopes = ["read", "run"];

    private readonly SecurityService _security;
    private readonly RbacService _rbac;
    private readonly string _dataDirectory;

    public OAuthService(
        SecurityService security,
        RbacService rbac,
        string dataDirectory)
    {
        _security = security;
        _rbac = rbac;
        _dataDirectory = dataDirectory;
    }

    public SecurityService Security => _security;

    public RbacService Rbac => _rbac;

    public string IssuerFor(HttpContext context) =>
        $"{context.Request.Scheme}://{context.Request.Host.Value.ToLowerInvariant()}";

    public string ResourceFor(HttpContext context) =>
        IssuerFor(context) + ProtectedResourcePath;

    public string ResourceMetadataUrl(HttpContext context) =>
        IssuerFor(context) + ProtocolResourceMetadataPath;

    public void RequireAuditAvailable() => _security.Audit?.RequireAvailable();

    public OAuthAuthorizeValidation ValidateAuthorization(
        string? responseType,
        string? clientId,
        string? redirectUri,
        string? codeChallenge,
        string? codeChallengeMethod,
        string? scope,
        string? resource,
        string? state,
        HttpContext context)
    {
        var client = OAuthClientRegistry.Find(_dataDirectory, clientId);
        if (client is null)
        {
            return new OAuthAuthorizeValidation(
                null,
                null,
                state,
                null,
                "Unknown OAuth client.");
        }

        var redirect = redirectUri?.Trim();
        if (string.IsNullOrWhiteSpace(redirect)
            || !client.RedirectUris.Contains(redirect, StringComparer.Ordinal)
            || !IsAllowedRedirectUri(redirect))
        {
            return new OAuthAuthorizeValidation(
                client,
                null,
                state,
                null,
                "The redirect_uri is not registered for this client.");
        }

        if (!string.Equals(responseType, "code", StringComparison.Ordinal))
        {
            return new OAuthAuthorizeValidation(
                client,
                redirect,
                state,
                null,
                "Only response_type=code is supported.");
        }

        if (!string.Equals(codeChallengeMethod, "S256", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(codeChallenge)
            || codeChallenge.Length is < 43 or > 128
            || !IsBase64Url(codeChallenge))
        {
            return new OAuthAuthorizeValidation(
                client,
                redirect,
                state,
                null,
                "PKCE with S256 and a valid code_challenge is required.");
        }

        if (state is not null && state.Length > 512)
        {
            return new OAuthAuthorizeValidation(
                client,
                redirect,
                state,
                null,
                "The state value is too long.");
        }

        var scopes = ParseScopes(scope);
        if (scopes.Length == 0)
        {
            return new OAuthAuthorizeValidation(
                client,
                redirect,
                state,
                null,
                "At least one supported scope is required.");
        }

        if (scopes.Any(item => !AllowedScopes.Contains(item, StringComparer.Ordinal))
            || scopes.Any(item => !client.Scopes.Contains(item, StringComparer.Ordinal)))
        {
            return new OAuthAuthorizeValidation(
                client,
                redirect,
                state,
                null,
                "The requested scope is not allowed for this client.");
        }

        var expectedResource = ResourceFor(context);
        var requestedResource = string.IsNullOrWhiteSpace(resource)
            ? expectedResource
            : resource.Trim();
        if (!string.Equals(requestedResource, expectedResource, StringComparison.Ordinal))
        {
            return new OAuthAuthorizeValidation(
                client,
                redirect,
                state,
                null,
                "The resource indicator does not match this MCP resource.");
        }

        return new OAuthAuthorizeValidation(
            client,
            redirect,
            state,
            new OAuthAuthorizeRequest(
                client,
                redirect,
                scopes,
                codeChallenge,
                state,
                requestedResource),
            null);
    }

    public static bool SessionAllowsScopes(
        AuthIdentity identity,
        IEnumerable<string> scopes) =>
        scopes.All(identity.Has);

    public string? ActiveOrganizationForConsent(
        AuthIdentity identity,
        out string? error)
    {
        error = null;
        if (!string.Equals(
                identity.PrincipalType,
                RbacPrincipal.HumanType,
                StringComparison.Ordinal))
        {
            error = "Human login is required for MCP authorization.";
            return null;
        }

        var principal = RbacPrincipal.From(identity);
        if (!_rbac.IsActive(principal))
        {
            error = "The user account or organization is not active.";
            return null;
        }

        var organizationId = _rbac.EffectiveActiveOrganizationId(principal);
        if (string.IsNullOrWhiteSpace(organizationId))
        {
            error = "No active organization is available for this user.";
            return null;
        }

        return organizationId;
    }

    public string IssueAuthorizationCode(
        OAuthAuthorizeRequest request,
        AuthIdentity identity,
        string organizationId)
    {
        var code = NewSecret();
        var now = DateTimeOffset.UtcNow;
        _security.Store.CreateAuthorizationCode(new AuthorizationCodeRecord(
            PasswordHash.Hash(code),
            request.Client.ClientId,
            request.RedirectUri,
            identity.UserId,
            organizationId,
            request.Scopes,
            request.CodeChallenge,
            request.Resource,
            now,
            now.AddSeconds(AuthorizationCodeLifetimeSeconds),
            null));
        return code;
    }

    public OAuthTokenIssueResult ExchangeAuthorizationCode(
        string? grantType,
        string? code,
        string? redirectUri,
        string? clientId,
        string? codeVerifier,
        string? resource,
        HttpContext context)
    {
        OAuthTokenIssueResult Fail(string description) =>
            new(null, "invalid_grant", description);

        RequireAuditAvailable();

        if (!string.Equals(grantType, "authorization_code", StringComparison.Ordinal))
        {
            return new(null, "unsupported_grant_type",
                "Only grant_type=authorization_code is supported.");
        }

        if (string.IsNullOrWhiteSpace(code)
            || string.IsNullOrWhiteSpace(redirectUri)
            || string.IsNullOrWhiteSpace(clientId)
            || string.IsNullOrWhiteSpace(codeVerifier))
        {
            return new(null, "invalid_request", "Required token parameters are missing.");
        }

        var client = OAuthClientRegistry.Find(_dataDirectory, clientId);
        if (client is null)
        {
            return new(null, "invalid_client", "The OAuth client is not configured.");
        }

        var record = _security.Store.TakeAuthorizationCode(
            PasswordHash.Hash(code.Trim()),
            DateTimeOffset.UtcNow);
        if (record is null)
        {
            return Fail("The authorization code is invalid, used or expired.");
        }

        if (!string.Equals(record.ClientId, client.ClientId, StringComparison.Ordinal)
            || !string.Equals(record.RedirectUri, redirectUri.Trim(), StringComparison.Ordinal)
            || !client.RedirectUris.Contains(record.RedirectUri, StringComparer.Ordinal))
        {
            return Fail("The authorization code does not match this client or redirect_uri.");
        }

        if (!IsValidCodeVerifier(codeVerifier))
        {
            return Fail("The PKCE code_verifier is invalid.");
        }

        var computedChallenge = Base64UrlEncode(
            SHA256.HashData(Encoding.ASCII.GetBytes(codeVerifier)));
        if (!FixedTimeEquals(computedChallenge, record.CodeChallenge))
        {
            return Fail("The PKCE code_verifier does not match the authorization request.");
        }

        var expectedResource = ResourceFor(context);
        if (!string.Equals(record.Resource, expectedResource, StringComparison.Ordinal)
            || (!string.IsNullOrWhiteSpace(resource)
                && !string.Equals(resource.Trim(), record.Resource, StringComparison.Ordinal)))
        {
            return Fail("The resource indicator does not match the authorization request.");
        }

        if (record.Scopes.Length == 0
            || record.Scopes.Any(scope => !AllowedScopes.Contains(scope, StringComparer.Ordinal))
            || record.Scopes.Any(scope => !client.Scopes.Contains(scope, StringComparer.Ordinal)))
        {
            return Fail("The authorization scopes are no longer allowed.");
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            record.UserId,
            null,
            record.OrganizationId);
        if (!_rbac.IsActive(principal)
            || !_rbac.CanSeeOrganization(principal, record.OrganizationId))
        {
            return Fail("The user or organization is no longer active.");
        }

        var now = DateTimeOffset.UtcNow;
        var rawToken = McpTokenPrefix + NewSecret();
        var tokenId = NewSecret()[..16];
        var token = new McpTokenRecord(
            tokenId,
            client.ClientName,
            rawToken[..11],
            client.ClientId,
            record.UserId,
            record.OrganizationId,
            record.Scopes,
            record.Resource,
            now,
            now.AddSeconds(McpTokenLifetimeSeconds),
            null,
            null);
        _security.Store.CreateMcpToken(token, PasswordHash.Hash(rawToken));
        try
        {
            RecordAudit(
                context,
                "human",
                record.UserId,
                _security.Store.GetUser(record.UserId)?.DisplayName ?? record.UserId,
                "oauth.token.issued",
                "authentication",
                "issue",
                "success",
                "info",
                "oauth_client",
                client.ClientId,
                new
                {
                    clientId = client.ClientId,
                    organizationId = record.OrganizationId,
                    scopes = record.Scopes,
                });
        }
        catch
        {
            _security.Store.DeleteMcpToken(token.TokenId);
            throw;
        }

        return new OAuthTokenIssueResult(
            new OAuthTokenResponse(
                rawToken,
                "Bearer",
                McpTokenLifetimeSeconds,
                string.Join(' ', record.Scopes)),
            null,
            null);
    }

    public McpTokenRecord? RevokeToken(
        string? token,
        string? clientId,
        HttpContext context)
    {
        RequireAuditAvailable();
        if (string.IsNullOrWhiteSpace(token))
        {
            return null;
        }

        var record = _security.Store.FindMcpToken(PasswordHash.Hash(token.Trim()));
        if (record is null
            || (!string.IsNullOrWhiteSpace(clientId)
                && !string.Equals(clientId.Trim(), record.ClientId, StringComparison.Ordinal)))
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        _security.Store.RevokeMcpToken(record.TokenId, now);
        _security.Store.RevokeDelegationsForToken(record.TokenId, now);
        RecordAudit(
            context,
            "human",
            record.UserId,
            _security.Store.GetUser(record.UserId)?.DisplayName ?? record.UserId,
            "oauth.token.revoked",
            "authentication",
            "revoke",
            "success",
            "info",
            "oauth_client",
            record.ClientId,
            new { tokenId = record.TokenId, organizationId = record.OrganizationId });
        return record;
    }

    public McpAuthResult AuthenticateMcp(HttpContext context)
    {
        var authorization = context.Request.Headers.Authorization.ToString();
        if (!authorization.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            return new McpAuthResult(null, null, "authentication_required");
        }

        var rawToken = authorization[7..].Trim();
        if (rawToken.Length == 0)
        {
            return new McpAuthResult(null, null, "authentication_required");
        }

        var record = _security.Store.FindMcpToken(PasswordHash.Hash(rawToken));
        if (record is null)
        {
            return new McpAuthResult(null, null, "invalid_token");
        }

        if (record.RevokedAt is not null)
        {
            return new McpAuthResult(null, null, "revoked_token");
        }

        var now = DateTimeOffset.UtcNow;
        if (record.ExpiresAt <= now)
        {
            return new McpAuthResult(null, null, "expired_token");
        }

        if (!string.Equals(record.Audience, ResourceFor(context), StringComparison.Ordinal))
        {
            return new McpAuthResult(null, null, "wrong_audience");
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            record.UserId,
            RbacCatalog.PermissionsForScopes(record.Scopes),
            record.OrganizationId);
        if (!_rbac.IsActive(principal)
            || !_rbac.CanSeeOrganization(principal, record.OrganizationId))
        {
            return new McpAuthResult(null, null, "inactive_principal");
        }

        _security.Store.MarkMcpTokenUsed(record.TokenId, now);
        var displayName = _security.Store.GetUser(record.UserId)?.DisplayName
            ?? record.UserId;
        var identity = new AuthIdentity(
            record.Name,
            record.Scopes,
            "mcp-token",
            null,
            null,
            record.UserId,
            displayName,
            RbacPrincipal.HumanType,
            OrganizationId: record.OrganizationId);
        return new McpAuthResult(identity, record, null);
    }

    public CreatedMcpDelegation CreateDelegation(
        McpTokenRecord token,
        AuthIdentity identity)
    {
        var raw = DelegationPrefix + NewSecret();
        var now = DateTimeOffset.UtcNow;
        _security.Store.CleanupOAuth(now);
        var record = new McpDelegationRecord(
            NewSecret()[..16],
            token.TokenId,
            identity.Actor,
            identity.UserId,
            token.OrganizationId,
            token.Scopes,
            token.Audience,
            now,
            now.AddSeconds(DelegationLifetimeSeconds),
            null);
        _security.Store.CreateMcpDelegation(record, PasswordHash.Hash(raw));
        return new CreatedMcpDelegation(record.DelegationId, raw);
    }

    public void RevokeDelegation(string delegationId) =>
        _security.Store.RevokeMcpDelegation(delegationId, DateTimeOffset.UtcNow);

    public void RecordAuthorizationDecision(
        HttpContext context,
        AuthIdentity identity,
        OAuthClient client,
        string organizationId,
        string[] scopes,
        bool approved)
    {
        RecordAudit(
            context,
            "human",
            identity.UserId,
            identity.DisplayName,
            approved ? "oauth.authorization.approved" : "oauth.authorization.denied",
            "authentication",
            "authorize",
            approved ? "success" : "denied",
            approved ? "info" : "warning",
            "oauth_client",
            client.ClientId,
            new
            {
                clientId = client.ClientId,
                organizationId,
                scopes,
            });
    }

    public void RecordMcpRequest(
        HttpContext context,
        AuthIdentity? identity,
        McpTokenRecord? token,
        string outcome,
        int status,
        string? reason = null)
    {
        var actorType = identity is null ? "anonymous" : "human";
        var actorId = identity?.UserId;
        var actorName = identity?.DisplayName ?? "anonymous";
        var mcpMethod = AuditQueryParser.Bound(
            context.Request.Headers["Mcp-Method"].ToString(),
            120);
        var mcpName = AuditQueryParser.Bound(
            context.Request.Headers["Mcp-Name"].ToString(),
            200);
        RecordAudit(
            context,
            actorType,
            actorId,
            actorName,
            "mcp.request",
            "data_access",
            "request",
            outcome,
            outcome == "success" ? "info" : "warning",
            "mcp_resource",
            ProtectedResourcePath,
            new
            {
                protocolVersion = "2026-07-28",
                status,
                clientId = token?.ClientId,
                organizationId = identity?.OrganizationId,
                mcpMethod,
                mcpName,
            },
            reason);
    }

    public void RecordOAuthFailure(
        HttpContext context,
        AuthIdentity? identity,
        string eventType,
        string action,
        string? clientId,
        string? reason)
    {
        RecordAudit(
            context,
            identity is null ? "anonymous" : "human",
            identity?.UserId,
            identity?.DisplayName ?? "anonymous",
            eventType,
            "authentication",
            action,
            "denied",
            "warning",
            clientId is null ? null : "oauth_client",
            clientId,
            clientId is null ? null : new { clientId },
            reason);
    }

    private void RecordAudit(
        HttpContext context,
        string actorType,
        string? actorId,
        string actorName,
        string eventType,
        string category,
        string action,
        string outcome,
        string severity,
        string? targetType,
        string? targetId,
        object? metadata = null,
        string? reason = null)
    {
        var audit = _security.Audit;
        if (audit is null)
        {
            return;
        }

        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            eventType,
            category,
            DateTimeOffset.UtcNow,
            outcome,
            severity,
            new AuditActorRef(
                actorType,
                actorId,
                AuditQueryParser.Bound(actorName, 128) ?? "anonymous"),
            null,
            targetType is null ? null : new AuditTargetRef(targetType, targetId),
            action,
            reason,
            metadata is null
                ? null
                : JsonSerializer.SerializeToElement(metadata, AuditContract.Json),
            new AuditSourceRef(
                AuditService.HostProducer,
                null,
                null,
                null,
                AuditQueryParser.Bound(context.TraceIdentifier, 128),
                null,
                AuditQueryParser.Bound(
                    context.Connection.RemoteIpAddress?.ToString(),
                    128)));
        audit.Record(submission);
    }

    private static string[] ParseScopes(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return ["read"];
        }

        return value
            .Split(' ', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsAllowedRedirectUri(string value)
    {
        if (!Uri.TryCreate(value, UriKind.Absolute, out var uri)
            || !string.IsNullOrEmpty(uri.Fragment)
            || uri.UserInfo.Length > 0)
        {
            return false;
        }

        if (string.Equals(uri.Scheme, Uri.UriSchemeHttps, StringComparison.Ordinal))
        {
            return true;
        }

        return string.Equals(uri.Scheme, Uri.UriSchemeHttp, StringComparison.Ordinal)
            && Web.WebRequestGuard.IsLoopbackHost(uri.Host);
    }

    private static bool IsBase64Url(string value) =>
        value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '_');

    private static bool IsValidCodeVerifier(string value) =>
        value.Length is >= 43 and <= 128
        && value.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '-' or '.' or '_' or '~');

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private static string NewSecret() =>
        Base64UrlEncode(RandomNumberGenerator.GetBytes(32));

    private static bool FixedTimeEquals(string left, string right) =>
        CryptographicOperations.FixedTimeEquals(
            Encoding.UTF8.GetBytes(left),
            Encoding.UTF8.GetBytes(right));
}
