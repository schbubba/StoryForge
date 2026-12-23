using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed record OwnerRecord(
    string Name,
    string Salt,
    string Hash,
    string UserId = UserIds.LocalOwner);

internal sealed record SessionRecord(
    string IdHash,
    string Actor,
    string[] Scopes,
    string? CsrfHash,
    string Kind,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? RevokedAt,
    string UserId = UserIds.LocalOwner,
    string? OrganizationId = null);

internal sealed record TokenRecord(
    string TokenId,
    string Name,
    string Prefix,
    string[] Scopes,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt,
    string UserId = UserIds.LocalOwner,
    string? OrganizationId = null);

internal sealed record PairingCodeRecord(
    string CodeHash,
    string[] Scopes,
    string DeviceName,
    DateTimeOffset CreatedAt,
    DateTimeOffset ExpiresAt,
    DateTimeOffset? UsedAt,
    string UserId = UserIds.LocalOwner,
    string? OrganizationId = null);

internal sealed record UserRecord(
    string UserId,
    string DisplayName,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DisabledAt);

internal sealed record UserPreferencesRecord(
    string UserId,
    string PreferencesJson,
    DateTimeOffset? UpdatedAt);
