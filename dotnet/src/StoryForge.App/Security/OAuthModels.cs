using System.Text.Json.Serialization;

namespace StoryForge.App.Security;

internal sealed record OAuthClient(
    string ClientId,
    string ClientName,
    string[] RedirectUris,
    string[] Scopes);

internal sealed record OAuthAuthorizeRequest(
    OAuthClient Client,
    string RedirectUri,
    string[] Scopes,
    string CodeChallenge,
    string? State,
    string Resource);

internal sealed record OAuthAuthorizeValidation(
    OAuthClient? Client,
    string? RedirectUri,
    string? State,
    OAuthAuthorizeRequest? Request,
    string? Error)
{
    public bool CanRedirect => Client is not null && RedirectUri is not null;
}

internal sealed record OAuthTokenResponse(
    [property: JsonPropertyName("access_token")] string AccessToken,
    [property: JsonPropertyName("token_type")] string TokenType,
    [property: JsonPropertyName("expires_in")] int ExpiresIn,
    [property: JsonPropertyName("scope")] string Scope);

internal sealed record OAuthTokenIssueResult(
    OAuthTokenResponse? Response,
    string? Error,
    string? ErrorDescription);

internal sealed record AuthorizationCodeRecord(
    string CodeHash,
    string ClientId,
    string RedirectUri,
    string UserId,
    string OrganizationId,
    string[] Scopes,
    string CodeChallenge,
    string Resource,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? UsedAt);

internal sealed record McpTokenRecord(
    string TokenId,
    string Name,
    string Prefix,
    string ClientId,
    string UserId,
    string OrganizationId,
    string[] Scopes,
    string Audience,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt);

internal sealed record McpDelegationRecord(
    string DelegationId,
    string McpTokenId,
    string Actor,
    string UserId,
    string OrganizationId,
    string[] Scopes,
    string Audience,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt);

internal sealed record CreatedMcpDelegation(
    string DelegationId,
    string Token);

internal sealed record McpAuthResult(
    AuthIdentity? Identity,
    McpTokenRecord? Token,
    string? Error);
