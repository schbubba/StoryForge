namespace StoryForge.App.Security;

/// <summary>A human user or a service identity acting in an organization.</summary>
internal sealed record RbacPrincipal(
    string Type,
    string Id,
    IReadOnlySet<string>? ScopePermissions = null,
    string? OrganizationId = null,
    string? AgentId = null)
{
    public const string HumanType = "human";
    public const string UserType = "user";
    public const string ServiceType = "service";

    public bool IsUser => string.Equals(Type, UserType, StringComparison.Ordinal);

    public bool IsService => string.Equals(Type, ServiceType, StringComparison.Ordinal);

    public bool IsAgent => !string.IsNullOrWhiteSpace(AgentId);

    public static RbacPrincipal From(AuthIdentity identity)
    {
        ArgumentNullException.ThrowIfNull(identity);
        if (string.Equals(identity.PrincipalType, RbacPrincipal.ServiceType, StringComparison.Ordinal)
            && !string.IsNullOrWhiteSpace(identity.ServiceIdentityId))
        {
            return new RbacPrincipal(
                ServiceType,
                identity.ServiceIdentityId,
                RbacCatalog.PermissionsForScopes(identity.Scopes),
                identity.OrganizationId,
                identity.AgentId);
        }

        return new RbacPrincipal(
            UserType,
            identity.UserId,
            RbacCatalog.PermissionsForScopes(identity.Scopes),
            identity.OrganizationId);
    }

    public static RbacPrincipal FromContext(Microsoft.AspNetCore.Http.HttpContext context)
    {
        var identity = context.Items["storivara.identity"] as AuthIdentity
            ?? throw new InvalidOperationException("The request has no authenticated identity.");
        return From(identity);
    }
}

internal sealed record OrganizationRecord(
    string OrganizationId,
    string Name,
    string? Description,
    string OwnerUserId,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

internal sealed record OrganizationInvitationRecord(
    string InvitationId,
    string OrganizationId,
    string OrganizationName,
    string InvitedUserId,
    string InvitedByUserId,
    string[] Roles,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RespondedAt,
    string InvitedDisplayName,
    string InvitedLoginName);

internal sealed record OrganizationLifecycleSnapshot(
    OrganizationRecord Organization,
    IReadOnlyList<string> ActiveInvitationIds,
    IReadOnlyList<string> ActiveServiceTokenIds,
    IReadOnlyList<string> ActiveServiceIdentityIds,
    IReadOnlyList<string> DisabledServiceIdentityIds);

internal sealed record RoleAssignmentRecord(
    string AssignmentId,
    string OrganizationId,
    string ScopeType,
    string ScopeId,
    string PrincipalType,
    string PrincipalId,
    string RoleId,
    string? AssignedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RevokedAt);

internal sealed record OrganizationMemberRecord(
    string OrganizationId,
    string UserId,
    string DisplayName,
    string Status,
    IReadOnlyList<string> Roles,
    bool IsOwner,
    string? LoginName);

internal sealed record ProjectMemberRecord(
    string ProjectId,
    string OrganizationId,
    string PrincipalType,
    string PrincipalId,
    string DisplayName,
    string Status,
    IReadOnlyList<string> Roles,
    bool IsOwner);

internal sealed record ServiceIdentityRecord(
    string ServiceIdentityId,
    string OrganizationId,
    string Name,
    string? Description,
    string Status,
    string? CreatedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    IReadOnlyList<string> OrganizationRoles);

internal sealed record ServiceIdentityTokenRecord(
    string TokenId,
    string ServiceIdentityId,
    string OrganizationId,
    string Name,
    string Prefix,
    string[] Scopes,
    string? CreatedByUserId,
    DateTimeOffset CreatedAt,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset? LastUsedAt,
    DateTimeOffset? RevokedAt);

internal sealed record CreatedServiceIdentity(
    string ServiceIdentityId,
    string OrganizationId,
    string Name,
    string? Description,
    string Status,
    IReadOnlyList<string> OrganizationRoles,
    string TokenId,
    string TokenPrefix,
    string Token,
    string[] Scopes,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt);

internal sealed record CreatedServiceIdentityToken(
    string ServiceIdentityId,
    string TokenId,
    string Name,
    string Prefix,
    string Token,
    string[] Scopes,
    DateTimeOffset? ExpiresAt,
    DateTimeOffset CreatedAt);

internal sealed record UserLoginRecord(
    string UserId,
    string DisplayName,
    string Status,
    string LoginName,
    string Salt,
    string Hash);
