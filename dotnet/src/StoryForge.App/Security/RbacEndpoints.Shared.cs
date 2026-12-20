using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed record OrganizationCreateRequest(string? Name, string? Description);

internal sealed record OrganizationUpdateRequest(string? Name, string? Description);

internal sealed record OrganizationInvitationRequest(
    string? UserId,
    string? LoginName,
    string[]? Roles);

internal sealed record ActiveOrganizationRequest(string? OrganizationId);

internal sealed record OrganizationMemberRequest(string? UserId, string[]? Roles);

internal sealed record OrganizationUserCreateRequest(
    string? DisplayName,
    string? LoginName,
    string? Password,
    string[]? Roles);

internal sealed record OrganizationOwnershipRequest(
    string? NewOwnerUserId,
    string? PreviousOwnerRole);

internal sealed record ProjectMemberRequest(string[]? Roles);

internal sealed record ProjectOwnershipRequest(
    string? NewOwnerUserId,
    string? PreviousOwnerRole);

internal sealed record ServiceIdentityCreateRequest(
    string? Name,
    string? Description,
    string[]? Roles,
    string[]? Scopes,
    int? ExpiresInDays,
    string? TokenName);

internal sealed record ServiceIdentityUpdateRequest(string? Name, string? Description);

internal sealed record ServiceIdentityRotateRequest(
    string? TokenName,
    string[]? Scopes,
    int? ExpiresInDays);

internal sealed record ServiceIdentityRolesRequest(string[]? Roles);

internal static partial class RbacEndpoints
{
    private static readonly Regex LoginNamePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.@-]{2,63}$",
        RegexOptions.CultureInvariant);

    private static object OrganizationDto(
        RbacService rbac,
        RbacPrincipal principal,
        OrganizationRecord organization) =>
        new
        {
            organizationId = organization.OrganizationId,
            name = organization.Name,
            description = organization.Description,
            ownerUserId = organization.OwnerUserId,
            status = organization.Status,
            isActive = string.Equals(
                rbac.EffectiveActiveOrganizationId(principal),
                organization.OrganizationId,
                StringComparison.Ordinal),
            roles = rbac.OrganizationRoles(principal, organization.OrganizationId),
            permissions = rbac.OrganizationPermissions(principal, organization.OrganizationId)
                .OrderBy(permission => permission, StringComparer.Ordinal)
                .ToArray(),
            createdAt = organization.CreatedAt,
            updatedAt = organization.UpdatedAt,
        };

    private static object InvitationDto(OrganizationInvitationRecord invitation) =>
        new
        {
            invitationId = invitation.InvitationId,
            organizationId = invitation.OrganizationId,
            organizationName = invitation.OrganizationName,
            invitedUserId = invitation.InvitedUserId,
            invitedDisplayName = invitation.InvitedDisplayName,
            invitedLoginName = invitation.InvitedLoginName,
            invitedByUserId = invitation.InvitedByUserId,
            roles = invitation.Roles,
            status = invitation.Status,
            createdAt = invitation.CreatedAt,
            updatedAt = invitation.UpdatedAt,
            respondedAt = invitation.RespondedAt,
        };

    private static object MemberDto(OrganizationMemberRecord member) =>
        new
        {
            userId = member.UserId,
            displayName = member.DisplayName,
            status = member.Status,
            loginName = member.LoginName,
            roles = member.Roles,
            isOwner = member.IsOwner,
        };

    private static object ServiceIdentityDto(
        RbacService rbac,
        ServiceIdentityRecord identity) =>
        new
        {
            serviceIdentityId = identity.ServiceIdentityId,
            organizationId = identity.OrganizationId,
            name = identity.Name,
            description = identity.Description,
            status = identity.Status,
            createdByUserId = identity.CreatedByUserId,
            roles = identity.OrganizationRoles,
            createdAt = identity.CreatedAt,
            updatedAt = identity.UpdatedAt,
            tokens = rbac.Store.ListServiceIdentityTokens(identity.ServiceIdentityId)
                .Select(token => new
                {
                    tokenId = token.TokenId,
                    name = token.Name,
                    prefix = token.Prefix,
                    scopes = token.Scopes,
                    createdAt = token.CreatedAt,
                    expiresAt = token.ExpiresAt,
                    lastUsedAt = token.LastUsedAt,
                    revokedAt = token.RevokedAt,
                })
                .ToArray(),
        };

    internal static IReadOnlyList<(string ProjectId, IReadOnlyList<string> Roles)> SnapshotProjectRoles(
        RbacService rbac,
        string organizationId,
        string userId) =>
        rbac.Store.GetAllActiveAssignmentsForPrincipal(RbacPrincipal.UserType, userId)
            .Where(assignment =>
                string.Equals(assignment.ScopeType, "project", StringComparison.Ordinal)
                && string.Equals(assignment.OrganizationId, organizationId, StringComparison.Ordinal))
            .GroupBy(assignment => assignment.ScopeId, StringComparer.Ordinal)
            .Select(group => (
                ProjectId: group.Key,
                Roles: (IReadOnlyList<string>)group
                    .Select(assignment => assignment.RoleId)
                    .Distinct(StringComparer.Ordinal)
                    .ToArray()))
            .ToArray();

    internal static void RestoreOrganizationMemberRoles(
        RbacService rbac,
        string organizationId,
        string userId,
        IReadOnlyList<string> previous,
        IReadOnlyList<(string ProjectId, IReadOnlyList<string> Roles)> projectRoles)
    {
        if (previous.Count == 0)
        {
            rbac.Store.RemoveOrganizationMember(organizationId, userId);
        }
        else
        {
            rbac.Store.SetOrganizationMemberRoles(
                organizationId,
                userId,
                previous,
                null);
        }

        foreach (var (projectId, roles) in projectRoles)
        {
            rbac.Store.SetProjectRoleAssignments(
                organizationId,
                projectId,
                RbacPrincipal.UserType,
                userId,
                roles,
                null);
        }
    }

    private static string[] ValidateAssignableRoles(
        IReadOnlyList<string>? requested,
        bool requireAtLeastOne)
    {
        var roles = RbacCatalog.ValidateRoles(requested, requireAtLeastOne);
        if (roles.Contains(RbacRoles.Owner, StringComparer.Ordinal))
        {
            throw new ArgumentException(
                "Use the ownership transfer route to change the owner.");
        }

        return roles.ToArray();
    }

    private static string[] ValidateScopes(string[]? requested)
    {
        var allowed = new[] { "read", "run", "approve" };
        var scopes = requested is null || requested.Length == 0
            ? new[] { "read", "run" }
            : requested.Select(scope => (scope ?? string.Empty).Trim())
                .Where(scope => scope.Length > 0)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
        if (scopes.Length == 0)
        {
            throw new ArgumentException("At least one scope is required.");
        }

        foreach (var scope in scopes)
        {
            if (!allowed.Contains(scope, StringComparer.Ordinal))
            {
                throw new ArgumentException(
                    "Service identity scopes may only be read, run or approve.");
            }
        }

        return scopes;
    }

    private static DateTimeOffset? ResolveExpiry(int? expiresInDays)
    {
        if (expiresInDays is null)
        {
            return DateTimeOffset.UtcNow.AddDays(90);
        }

        if (expiresInDays is <= 0 or > 3650)
        {
            throw new ArgumentException("expiresInDays must be between 1 and 3650.");
        }

        return DateTimeOffset.UtcNow.AddDays(expiresInDays.Value);
    }

    private static string ValidateName(string? value, string label, int maxLength)
    {
        var text = (value ?? string.Empty).Trim();
        if (text.Length == 0 || text.Length > maxLength || text.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"{label} must be 1 to {maxLength} characters without control characters.");
        }

        return text;
    }

    private static string? ValidateOptionalText(string? value, string label, int maxLength)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length == 0)
        {
            return null;
        }

        if (text.Length > maxLength || text.Any(char.IsControl))
        {
            throw new ArgumentException(
                $"{label} must be at most {maxLength} characters without control characters.");
        }

        return text;
    }

    private static (string Raw, string Prefix, string Hash) NewServiceToken()
    {
        var raw = "sf_svc_" + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32))
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');
        return (raw, raw[..11], PasswordHash.Hash(raw));
    }

    private static IResult Unauthorized() =>
        Results.Json(
            new { error = "Authentication required." },
            statusCode: StatusCodes.Status401Unauthorized);

    private static IResult OrganizationNotFound(string organizationId) =>
        Results.NotFound(new { error = $"Organization '{organizationId}' was not found." });

    private static IResult InvitationNotFound(string invitationId) =>
        Results.NotFound(new { error = $"Invitation '{invitationId}' was not found." });

    private static IResult ProjectNotFound(string projectId) =>
        Results.NotFound(new { error = $"Project '{projectId}' was not found." });

    private static IResult ServiceIdentityNotFound(string serviceIdentityId) =>
        Results.NotFound(new
        {
            error = $"Service identity '{serviceIdentityId}' was not found.",
        });
}
