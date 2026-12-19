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

/// <summary>
/// Organization, membership, ownership and service-identity routes. The RBAC
/// middleware checks the route permission; handlers validate body values and
/// cross-resource organization boundaries.
/// </summary>
internal static class RbacEndpoints
{
    private static readonly Regex LoginNamePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.@-]{2,63}$",
        RegexOptions.CultureInvariant);

    public static void Map(
        WebApplication app,
        SecurityService security,
        RbacService rbac,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(rbac);

        MapOrganizations(app, security, rbac, audit);
        MapProjectMembers(app, security, rbac, audit);
    }

    private static void MapOrganizations(
        WebApplication app,
        SecurityService security,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            "/api/organizations",
            (HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                if (principal is null)
                {
                    return Unauthorized();
                }

                return Results.Ok(rbac.ListOrganizations(principal)
                    .Select(organization => OrganizationDto(rbac, principal, organization))
                    .ToArray());
            });

        app.MapGet(
            "/api/organizations/active",
            (HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                if (principal is null)
                {
                    return Unauthorized();
                }

                var active = rbac.ActiveOrganization(principal);
                return active is null
                    ? Results.NotFound(new { error = "No active organization." })
                    : Results.Ok(OrganizationDto(rbac, principal, active));
            });

        app.MapPut(
            "/api/organizations/active",
            (ActiveOrganizationRequest request, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                if (principal is null)
                {
                    return Unauthorized();
                }

                var organizationId = (request.OrganizationId ?? string.Empty).Trim();
                if (organizationId.Length == 0)
                {
                    return Results.BadRequest(new { error = "organizationId is required." });
                }

                var organization = rbac.Store.GetOrganization(organizationId);
                if (organization is null
                    || !rbac.CanSeeOrganization(principal, organizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                if (!string.Equals(organization.Status, "active", StringComparison.Ordinal))
                {
                    return Results.Conflict(new
                    {
                        error = $"Organization '{organizationId}' is {organization.Status} and cannot be selected.",
                    });
                }

                if (!rbac.TrySetActiveOrganization(principal, organizationId))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                return Results.Ok(OrganizationDto(rbac, principal, organization));
            });

        app.MapPost(
            "/api/organizations",
            (OrganizationCreateRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!RbacEndpointSupport.IsHuman(context))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                string name;
                string? description;
                try
                {
                    name = ValidateName(request.Name, "Organization name", 120);
                    description = ValidateOptionalText(request.Description, "description", 500);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var principal = RbacEndpointSupport.Principal(context)!;
                if (principal.OrganizationId is not null)
                {
                    return Results.Json(
                        new { error = "An organization-bound credential cannot create organizations." },
                        statusCode: StatusCodes.Status403Forbidden);
                }

                var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context))
                    ?? UserIds.LocalOwner;
                var created = rbac.Store.CreateOrganization(name, description, actor);
                rbac.TrySetActiveOrganization(principal, created.OrganizationId);
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "organization.created",
                    "administration",
                    "create",
                    "success",
                    "info",
                    "organization",
                    created.OrganizationId,
                    new { name = created.Name, description = created.Description },
                    rollback: () => rbac.Store.DeleteOrganizationForRollback(created.OrganizationId));
                return Results.Created(
                    $"/api/organizations/{created.OrganizationId}",
                    OrganizationDto(rbac, principal, created));
            });

        app.MapGet(
            "/api/organizations/{organizationId}",
            (string organizationId, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var organization = rbac.Store.GetOrganization(organizationId);
                if (principal is null
                    || organization is null
                    || !rbac.CanSeeOrganization(principal, organization.OrganizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                return Results.Ok(OrganizationDto(rbac, principal, organization));
            });

        app.MapPatch(
            "/api/organizations/{organizationId}",
            (string organizationId, OrganizationUpdateRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var previous = rbac.Store.GetOrganization(organizationId);
                if (previous is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                string name;
                string? description;
                try
                {
                    name = request.Name is null
                        ? previous.Name
                        : ValidateName(request.Name, "Organization name", 120);
                    description = request.Description is null
                        ? previous.Description
                        : ValidateOptionalText(request.Description, "description", 500);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var updated = rbac.Store.UpdateOrganization(organizationId, name, description);
                if (updated is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "organization.updated",
                    "administration",
                    "update",
                    "success",
                    "info",
                    "organization",
                    organizationId,
                    new { name = updated.Name, description = updated.Description },
                    rollback: () => rbac.Store.UpdateOrganization(
                        organizationId,
                        previous.Name,
                        previous.Description));
                return Results.Ok(OrganizationDto(
                    rbac,
                    RbacEndpointSupport.Principal(context)!,
                    updated));
            });

        MapOrganizationLifecycle(app, rbac, audit);
        MapOrganizationInvitations(app, rbac, audit);

        app.MapGet(
            "/api/organizations/{organizationId}/members",
            (string organizationId, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var organization = rbac.Store.GetOrganization(organizationId);
                if (principal is null
                    || organization is null
                    || !rbac.CanSeeOrganization(principal, organization.OrganizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                var members = rbac.Store.GetOrganizationMembers(organizationId)
                    .Select(MemberDto)
                    .ToArray();
                return Results.Ok(new { organizationId, members });
            });

        app.MapPost(
            "/api/organizations/{organizationId}/members",
            (string organizationId, OrganizationMemberRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (rbac.Store.GetOrganization(organizationId) is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                var userId = (request.UserId ?? string.Empty).Trim();
                if (userId.Length == 0)
                {
                    return Results.BadRequest(new { error = "userId is required." });
                }

                var user = rbac.Store.GetUser(userId);
                if (user is null || !string.Equals(user.Status, "active", StringComparison.Ordinal))
                {
                    return Results.NotFound(new { error = $"User '{userId}' was not found." });
                }

                string[] roles;
                try
                {
                    roles = ValidateAssignableRoles(request.Roles, requireAtLeastOne: true);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var previous = rbac.Store.GetActiveOrganizationRoles(
                    organizationId,
                    RbacPrincipal.UserType,
                    userId);
                var previousProjectRoles = SnapshotProjectRoles(rbac, organizationId, userId);
                var updated = rbac.Store.AddOrganizationMemberRoles(
                    organizationId,
                    userId,
                    roles,
                    RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context)));
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "organization.member.added",
                    "administration",
                    "add_member",
                    "success",
                    "info",
                    "organization",
                    organizationId,
                    new { userId, roles = updated },
                    rollback: () => RestoreOrganizationMemberRoles(
                        rbac,
                        organizationId,
                        userId,
                        previous,
                        previousProjectRoles));
                return Results.Ok(new
                {
                    organizationId,
                    userId,
                    displayName = user.DisplayName,
                    roles = updated,
                });
            });

        app.MapPut(
            "/api/organizations/{organizationId}/members/{userId}",
            (
                string organizationId,
                string userId,
                OrganizationMemberRequest request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var organization = rbac.Store.GetOrganization(organizationId);
                if (organization is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                if (string.Equals(organization.OwnerUserId, userId, StringComparison.Ordinal))
                {
                    return Results.Conflict(new
                    {
                        error = "Transfer organization ownership before changing the owner's role.",
                    });
                }

                var user = rbac.Store.GetUser(userId);
                if (user is null || !string.Equals(user.Status, "active", StringComparison.Ordinal))
                {
                    return Results.NotFound(new { error = $"User '{userId}' was not found." });
                }

                string[] roles;
                try
                {
                    roles = ValidateAssignableRoles(request.Roles, requireAtLeastOne: false);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var previous = rbac.Store.GetActiveOrganizationRoles(
                    organizationId,
                    RbacPrincipal.UserType,
                    userId);
                var previousProjectRoles = SnapshotProjectRoles(rbac, organizationId, userId);
                IReadOnlyList<string> updated;
                if (roles.Length == 0)
                {
                    if (rbac.UserOwnsProjectsInOrganization(organizationId, userId))
                    {
                        return Results.Conflict(new
                        {
                            error = "Transfer project ownership before removing this member.",
                        });
                    }

                    rbac.Store.RemoveOrganizationMember(organizationId, userId);
                    updated = [];
                }
                else
                {
                    updated = rbac.Store.SetOrganizationMemberRoles(
                        organizationId,
                        userId,
                        roles,
                        RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context)));
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    roles.Length == 0
                        ? "organization.member.removed"
                        : "organization.member.roles.updated",
                    "administration",
                    roles.Length == 0 ? "remove_member" : "update_member_roles",
                    "success",
                    "info",
                    "organization",
                    organizationId,
                    new { userId, roles = updated },
                    rollback: () => RestoreOrganizationMemberRoles(
                        rbac,
                        organizationId,
                        userId,
                        previous,
                        previousProjectRoles));
                return Results.Ok(new
                {
                    organizationId,
                    userId,
                    displayName = user.DisplayName,
                    roles = updated,
                });
            });

        app.MapDelete(
            "/api/organizations/{organizationId}/members/{userId}",
            (string organizationId, string userId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var organization = rbac.Store.GetOrganization(organizationId);
                if (organization is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                if (string.Equals(organization.OwnerUserId, userId, StringComparison.Ordinal))
                {
                    return Results.Conflict(new
                    {
                        error = "Transfer organization ownership before removing the owner.",
                    });
                }

                if (rbac.UserOwnsProjectsInOrganization(organizationId, userId))
                {
                    return Results.Conflict(new
                    {
                        error = "Transfer project ownership before removing this member.",
                    });
                }

                var previous = rbac.Store.GetActiveOrganizationRoles(
                    organizationId,
                    RbacPrincipal.UserType,
                    userId);
                var previousProjectRoles = SnapshotProjectRoles(rbac, organizationId, userId);
                rbac.Store.RemoveOrganizationMember(organizationId, userId);
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "organization.member.removed",
                    "administration",
                    "remove_member",
                    "success",
                    "info",
                    "organization",
                    organizationId,
                    new { userId },
                    rollback: () => RestoreOrganizationMemberRoles(
                        rbac,
                        organizationId,
                        userId,
                        previous,
                        previousProjectRoles));
                return Results.NoContent();
            });

        app.MapPost(
            "/api/organizations/{organizationId}/users",
            (string organizationId, OrganizationUserCreateRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (!RbacEndpointSupport.IsHuman(context))
                {
                    return RbacEndpointSupport.Forbidden();
                }

                if (rbac.Store.GetOrganization(organizationId) is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                var displayName = ValidateName(request.DisplayName, "Display name", 120);
                var loginName = (request.LoginName ?? string.Empty).Trim();
                if (!LoginNamePattern.IsMatch(loginName))
                {
                    return Results.BadRequest(new
                    {
                        error = "loginName must be 3 to 64 letters, digits or . _ @ - characters.",
                    });
                }

                var password = request.Password ?? string.Empty;
                if (password.Length < 12)
                {
                    return Results.BadRequest(new
                    {
                        error = "The password must be at least 12 characters.",
                    });
                }

                string[] roles;
                try
                {
                    roles = ValidateAssignableRoles(request.Roles, requireAtLeastOne: true);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context));
                var (salt, hash) = PasswordHash.Create(password);
                UserRecord created;
                try
                {
                    created = rbac.Store.CreateUserAccount(displayName, loginName, salt, hash);
                }
                catch (ArgumentException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }

                try
                {
                    var assigned = rbac.Store.AddOrganizationMemberRoles(
                        organizationId,
                        created.UserId,
                        roles,
                        actor);
                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "organization.user_created",
                        "administration",
                        "create_user",
                        "success",
                        "info",
                        "user",
                        created.UserId,
                        new { organizationId, loginName, roles = assigned },
                        rollback: () => rbac.Store.DeleteUserForRollback(created.UserId));
                    return Results.Created(
                        $"/api/organizations/{organizationId}/members/{created.UserId}",
                        new
                        {
                            organizationId,
                            userId = created.UserId,
                            displayName = created.DisplayName,
                            loginName,
                            roles = assigned,
                        });
                }
                catch (Exception exception) when (exception is ArgumentException or KeyNotFoundException)
                {
                    rbac.Store.DeleteUserForRollback(created.UserId);
                    return Results.BadRequest(new { error = exception.Message });
                }
            });

        app.MapPost(
            "/api/organizations/{organizationId}/ownership",
            (string organizationId, OrganizationOwnershipRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var organization = rbac.Store.GetOrganization(organizationId);
                if (organization is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                var newOwnerId = (request.NewOwnerUserId ?? string.Empty).Trim();
                if (newOwnerId.Length == 0)
                {
                    return Results.BadRequest(new { error = "newOwnerUserId is required." });
                }

                var newOwner = rbac.Store.GetUser(newOwnerId);
                if (newOwner is null || !string.Equals(newOwner.Status, "active", StringComparison.Ordinal))
                {
                    return Results.NotFound(new { error = $"User '{newOwnerId}' was not found." });
                }

                if (!string.Equals(organization.OwnerUserId, newOwnerId, StringComparison.Ordinal)
                    && !rbac.Store.HasActiveOrganizationRole(
                        organizationId,
                        RbacPrincipal.UserType,
                        newOwnerId))
                {
                    return Results.NotFound(new
                    {
                        error = $"User '{newOwnerId}' was not found in this organization.",
                    });
                }

                string previousOwnerRole;
                try
                {
                    previousOwnerRole = ValidateAssignableRoles(
                        [request.PreviousOwnerRole ?? RbacRoles.Administrator],
                        requireAtLeastOne: true)[0];
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var previousOwnerId = organization.OwnerUserId;
                var previousOwnerRoles = rbac.Store.GetActiveOrganizationRoles(
                    organizationId,
                    RbacPrincipal.UserType,
                    previousOwnerId);
                var newOwnerRoles = rbac.Store.GetActiveOrganizationRoles(
                    organizationId,
                    RbacPrincipal.UserType,
                    newOwnerId);
                var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context));
                OrganizationRecord updated;
                try
                {
                    updated = rbac.Store.TransferOrganizationOwner(
                        organizationId,
                        newOwnerId,
                        previousOwnerRole,
                        actor);
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "organization.ownership.transferred",
                    "administration",
                    "transfer_ownership",
                    "success",
                    "warning",
                    "organization",
                    organizationId,
                    new
                    {
                        previousOwnerUserId = previousOwnerId,
                        newOwnerUserId = newOwnerId,
                        previousOwnerRole,
                    },
                    rollback: () => rbac.Store.RestoreOrganizationOwner(
                        organizationId,
                        previousOwnerId,
                        previousOwnerRoles,
                        newOwnerId,
                        newOwnerRoles));
                return Results.Ok(OrganizationDto(
                    rbac,
                    RbacEndpointSupport.Principal(context)!,
                    updated));
            });

        MapServiceIdentities(app, security, rbac, audit);
    }

    private static void MapOrganizationLifecycle(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        void MapLifecycle(
            string suffix,
            string targetStatus,
            string action,
            string auditAction)
        {
            app.MapPost(
                $"/api/organizations/{{organizationId}}/{suffix}",
                (string organizationId, HttpContext context) =>
                {
                    if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    var organization = rbac.Store.GetOrganization(organizationId);
                    if (organization is null)
                    {
                        return OrganizationNotFound(organizationId);
                    }

                    if (string.Equals(
                            organization.OrganizationId,
                            OrganizationIds.LocalOrganization,
                            StringComparison.Ordinal)
                        && targetStatus == "removed")
                    {
                        return Results.Conflict(new
                        {
                            error = "The local organization cannot be removed.",
                        });
                    }

                    OrganizationLifecycleSnapshot snapshot;
                    OrganizationRecord? updated;
                    try
                    {
                        snapshot = rbac.Store.SnapshotOrganizationLifecycle(organizationId);
                        updated = rbac.Store.SetOrganizationStatus(organizationId, targetStatus);
                    }
                    catch (InvalidOperationException exception)
                    {
                        return Results.Conflict(new { error = exception.Message });
                    }

                    if (updated is null)
                    {
                        return OrganizationNotFound(organizationId);
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        auditAction,
                        "administration",
                        action,
                        "success",
                        targetStatus == "removed" ? "warning" : "info",
                        "organization",
                        organizationId,
                        new { name = updated.Name, status = updated.Status },
                        rollback: () => rbac.Store.RestoreOrganizationLifecycle(snapshot));
                    return Results.Ok(OrganizationDto(
                        rbac,
                        RbacEndpointSupport.Principal(context)!,
                        updated));
                });
        }

        MapLifecycle("disable", "disabled", "disable", "organization.disabled");
        MapLifecycle("enable", "active", "enable", "organization.enabled");
        MapLifecycle("remove", "removed", "remove", "organization.removed");
    }

    private static void MapOrganizationInvitations(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            "/api/organizations/{organizationId}/invitations",
            (string organizationId, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var organization = rbac.Store.GetOrganization(organizationId);
                if (principal is null
                    || organization is null
                    || !rbac.CanSeeOrganization(principal, organizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                return Results.Ok(rbac.Store.ListOrganizationInvitations(organizationId)
                    .Select(InvitationDto)
                    .ToArray());
            });

        app.MapPost(
            "/api/organizations/{organizationId}/invitations",
            (string organizationId, OrganizationInvitationRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var organization = rbac.Store.GetOrganization(organizationId);
                if (organization is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                if (!string.Equals(organization.Status, "active", StringComparison.Ordinal))
                {
                    return Results.Conflict(new
                    {
                        error = $"Organization '{organizationId}' is {organization.Status} and cannot receive invitations.",
                    });
                }

                var userId = (request.UserId ?? string.Empty).Trim();
                var loginName = (request.LoginName ?? string.Empty).Trim();
                UserRecord? target = null;
                if (userId.Length > 0)
                {
                    target = rbac.Store.GetUser(userId);
                }
                else if (loginName.Length > 0)
                {
                    var login = rbac.Store.FindUserLogin(loginName);
                    target = login is null ? null : rbac.Store.GetUser(login.UserId);
                    if (target is null
                        && string.Equals(
                            rbac.Store.GetOwner()?.Name,
                            loginName,
                            StringComparison.Ordinal))
                    {
                        target = rbac.Store.GetUser(UserIds.LocalOwner);
                    }
                }

                if (target is null
                    || !string.Equals(target.Status, "active", StringComparison.Ordinal))
                {
                    var lookup = userId.Length > 0 ? userId : loginName;
                    return Results.NotFound(new
                    {
                        error = $"User '{lookup}' was not found.",
                    });
                }

                string[] roles;
                try
                {
                    roles = ValidateAssignableRoles(request.Roles, requireAtLeastOne: true);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                OrganizationInvitationRecord created;
                try
                {
                    created = rbac.Store.CreateOrganizationInvitation(
                        organizationId,
                        target.UserId,
                        roles,
                        RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context)));
                }
                catch (KeyNotFoundException exception)
                {
                    return Results.NotFound(new { error = exception.Message });
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "organization.invitation.created",
                    "administration",
                    "create_invitation",
                    "success",
                    "info",
                    "organization",
                    organizationId,
                    new { invitationId = created.InvitationId, target.UserId, roles = created.Roles },
                    rollback: () =>
                        rbac.Store.DeleteOrganizationInvitationForRollback(created.InvitationId));
                return Results.Created(
                    $"/api/organizations/{organizationId}/invitations/{created.InvitationId}",
                    InvitationDto(created));
            });

        app.MapDelete(
            "/api/organizations/{organizationId}/invitations/{invitationId}",
            (string organizationId, string invitationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var previous = rbac.Store.FindOrganizationInvitation(invitationId);
                if (previous is null
                    || !string.Equals(
                        previous.OrganizationId,
                        organizationId,
                        StringComparison.Ordinal))
                {
                    return InvitationNotFound(invitationId);
                }

                OrganizationInvitationRecord? revoked;
                try
                {
                    revoked = rbac.Store.RevokeOrganizationInvitation(
                        organizationId,
                        invitationId);
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }

                if (revoked is null)
                {
                    return InvitationNotFound(invitationId);
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "organization.invitation.revoked",
                    "administration",
                    "revoke_invitation",
                    "success",
                    "info",
                    "organization",
                    organizationId,
                    new { invitationId, previous.InvitedUserId },
                    rollback: () => rbac.Store.RestoreOrganizationInvitation(
                        invitationId,
                        previous.Status,
                        previous.RespondedAt));
                return Results.NoContent();
            });

        app.MapGet(
            "/api/invitations",
            (HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                if (principal is null || !principal.IsUser)
                {
                    return Unauthorized();
                }

                return Results.Ok(rbac.Store.ListPendingInvitationsForUser(principal.Id)
                    .Where(invitation =>
                        principal.OrganizationId is null
                        || string.Equals(
                            invitation.OrganizationId,
                            principal.OrganizationId,
                            StringComparison.Ordinal))
                    .Select(InvitationDto)
                    .ToArray());
            });

        app.MapPost(
            "/api/invitations/{invitationId}/accept",
            (string invitationId, HttpContext context) => AcceptOrRejectInvitation(
                rbac,
                audit,
                context,
                invitationId,
                accept: true));

        app.MapPost(
            "/api/invitations/{invitationId}/reject",
            (string invitationId, HttpContext context) => AcceptOrRejectInvitation(
                rbac,
                audit,
                context,
                invitationId,
                accept: false));
    }

    private static IResult AcceptOrRejectInvitation(
        RbacService rbac,
        AuditTrail? audit,
        HttpContext context,
        string invitationId,
        bool accept)
    {
        if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
        {
            return unavailable;
        }

        var principal = RbacEndpointSupport.Principal(context);
        if (principal is null || !principal.IsUser)
        {
            return Unauthorized();
        }

        var previous = rbac.Store.FindOrganizationInvitation(invitationId);
        if (previous is null
            || !string.Equals(previous.InvitedUserId, principal.Id, StringComparison.Ordinal)
            || (principal.OrganizationId is not null
                && !string.Equals(
                    previous.OrganizationId,
                    principal.OrganizationId,
                    StringComparison.Ordinal)))
        {
            return InvitationNotFound(invitationId);
        }

        var previousRoles = rbac.Store.GetActiveOrganizationRoles(
            previous.OrganizationId,
            RbacPrincipal.UserType,
            principal.Id);
        var previousProjectRoles = SnapshotProjectRoles(
            rbac,
            previous.OrganizationId,
            principal.Id);
        OrganizationInvitationRecord? updated;
        try
        {
            updated = accept
                ? rbac.Store.AcceptOrganizationInvitation(invitationId, principal.Id)
                : rbac.Store.RejectOrganizationInvitation(invitationId, principal.Id);
        }
        catch (InvalidOperationException exception)
        {
            return Results.Conflict(new { error = exception.Message });
        }

        if (updated is null)
        {
            return InvitationNotFound(invitationId);
        }

        AuditEndpointSupport.Record(
            context,
            audit,
            accept
                ? "organization.invitation.accepted"
                : "organization.invitation.rejected",
            "administration",
            accept ? "accept_invitation" : "reject_invitation",
            "success",
            "info",
            "organization",
            updated.OrganizationId,
            new { invitationId, roles = updated.Roles },
            rollback: () =>
            {
                rbac.Store.RestoreOrganizationInvitation(
                    invitationId,
                    previous.Status,
                    previous.RespondedAt);
                if (accept)
                {
                    RestoreOrganizationMemberRoles(
                        rbac,
                        previous.OrganizationId,
                        principal.Id,
                        previousRoles,
                        previousProjectRoles);
                }
            });
        return Results.Ok(InvitationDto(updated));
    }

    private static void MapServiceIdentities(
        WebApplication app,
        SecurityService security,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            "/api/organizations/{organizationId}/service-identities",
            (string organizationId, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var organization = rbac.Store.GetOrganization(organizationId);
                if (principal is null
                    || organization is null
                    || !rbac.CanSeeOrganization(principal, organization.OrganizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                return Results.Ok(rbac.Store.ListServiceIdentities(organizationId)
                    .Select(identity => ServiceIdentityDto(rbac, identity))
                    .ToArray());
            });

        app.MapGet(
            "/api/organizations/{organizationId}/service-identities/{serviceIdentityId}",
            (string organizationId, string serviceIdentityId, HttpContext context) =>
            {
                var principal = RbacEndpointSupport.Principal(context);
                var organization = rbac.Store.GetOrganization(organizationId);
                var identity = rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId);
                return principal is null
                    || organization is null
                    || identity is null
                    || !rbac.CanSeeOrganization(principal, organization.OrganizationId)
                    ? Results.NotFound(new
                    {
                        error = $"Service identity '{serviceIdentityId}' was not found.",
                    })
                    : Results.Ok(ServiceIdentityDto(rbac, identity));
            });

        app.MapPost(
            "/api/organizations/{organizationId}/service-identities",
            (string organizationId, ServiceIdentityCreateRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                if (rbac.Store.GetOrganization(organizationId) is null)
                {
                    return OrganizationNotFound(organizationId);
                }

                string name;
                string? description;
                string[] roles;
                string[] scopes;
                DateTimeOffset? expiresAt;
                try
                {
                    name = ValidateName(request.Name, "Service identity name", 120);
                    description = ValidateOptionalText(request.Description, "description", 500);
                    roles = ValidateAssignableRoles(request.Roles, requireAtLeastOne: true);
                    scopes = ValidateScopes(request.Scopes);
                    expiresAt = ResolveExpiry(request.ExpiresInDays);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var token = NewServiceToken();
                var tokenId = "st_" + Guid.NewGuid().ToString("N");
                var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context));
                var created = rbac.Store.CreateServiceIdentity(
                    organizationId,
                    name,
                    description,
                    roles,
                    actor,
                    tokenId,
                    token.Prefix,
                    token.Hash,
                    scopes,
                    expiresAt,
                    string.IsNullOrWhiteSpace(request.TokenName) ? name : request.TokenName.Trim());
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "service_identity.created",
                    "credentials",
                    "create",
                    "success",
                    "info",
                    "service_identity",
                    created.ServiceIdentityId,
                    new
                    {
                        organizationId,
                        name,
                        roles,
                        scopes,
                        tokenId,
                        tokenPrefix = token.Prefix,
                        expiresAt,
                    },
                    rollback: () => rbac.Store.DeleteServiceIdentityForRollback(
                        created.ServiceIdentityId));
                return Results.Created(
                    $"/api/organizations/{organizationId}/service-identities/{created.ServiceIdentityId}",
                    new
                    {
                        serviceIdentityId = created.ServiceIdentityId,
                        organizationId,
                        name = created.Name,
                        description = created.Description,
                        status = created.Status,
                        roles = created.OrganizationRoles,
                        tokenId,
                        tokenPrefix = token.Prefix,
                        token = token.Raw,
                        scopes,
                        expiresAt,
                        createdAt = created.CreatedAt,
                    });
            });

        app.MapPatch(
            "/api/organizations/{organizationId}/service-identities/{serviceIdentityId}",
            (
                string organizationId,
                string serviceIdentityId,
                ServiceIdentityUpdateRequest request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var previous = rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId);
                if (previous is null)
                {
                    return ServiceIdentityNotFound(serviceIdentityId);
                }

                string name;
                string? description;
                try
                {
                    name = request.Name is null
                        ? previous.Name
                        : ValidateName(request.Name, "Service identity name", 120);
                    description = request.Description is null
                        ? previous.Description
                        : ValidateOptionalText(request.Description, "description", 500);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var updated = rbac.Store.UpdateServiceIdentity(
                    organizationId,
                    serviceIdentityId,
                    name,
                    description);
                if (updated is null)
                {
                    return ServiceIdentityNotFound(serviceIdentityId);
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "service_identity.updated",
                    "credentials",
                    "update",
                    "success",
                    "info",
                    "service_identity",
                    serviceIdentityId,
                    new { organizationId, name },
                    rollback: () => rbac.Store.UpdateServiceIdentity(
                        organizationId,
                        serviceIdentityId,
                        previous.Name,
                        previous.Description));
                return Results.Ok(ServiceIdentityDto(rbac, updated));
            });

        app.MapDelete(
            "/api/organizations/{organizationId}/service-identities/{serviceIdentityId}",
            (string organizationId, string serviceIdentityId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var previous = rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId);
                if (previous is null)
                {
                    return ServiceIdentityNotFound(serviceIdentityId);
                }

                var activeTokens = rbac.Store.ListServiceIdentityTokens(serviceIdentityId)
                    .Where(token => token.RevokedAt is null)
                    .Select(token => token.TokenId)
                    .ToArray();
                if (!rbac.Store.SetServiceIdentityStatus(
                        organizationId,
                        serviceIdentityId,
                        "revoked",
                        revokeTokens: true))
                {
                    return ServiceIdentityNotFound(serviceIdentityId);
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "service_identity.revoked",
                    "credentials",
                    "revoke",
                    "success",
                    "warning",
                    "service_identity",
                    serviceIdentityId,
                    new { organizationId, revokedTokenCount = activeTokens.Length },
                    rollback: () =>
                    {
                        rbac.Store.RestoreServiceIdentityStatus(
                            organizationId,
                            serviceIdentityId,
                            previous.Status,
                            null);
                        foreach (var tokenId in activeTokens)
                        {
                            rbac.Store.RestoreServiceIdentityToken(tokenId);
                        }
                    });
                return Results.NoContent();
            });

        app.MapPost(
            "/api/organizations/{organizationId}/service-identities/{serviceIdentityId}/rotate",
            (
                string organizationId,
                string serviceIdentityId,
                ServiceIdentityRotateRequest request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var identity = rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId);
                if (identity is null)
                {
                    return ServiceIdentityNotFound(serviceIdentityId);
                }

                if (!string.Equals(identity.Status, "active", StringComparison.Ordinal))
                {
                    return Results.Conflict(new
                    {
                        error = $"Service identity '{serviceIdentityId}' is {identity.Status}.",
                    });
                }

                var existingTokens = rbac.Store.ListServiceIdentityTokens(serviceIdentityId);
                var activeTokens = existingTokens
                    .Where(token => token.RevokedAt is null)
                    .Select(token => token.TokenId)
                    .ToArray();
                string[] scopes;
                DateTimeOffset? expiresAt;
                try
                {
                    var fallbackScopes = existingTokens
                        .FirstOrDefault(token => token.RevokedAt is null)?.Scopes;
                    scopes = ValidateScopes(request.Scopes ?? fallbackScopes);
                    expiresAt = ResolveExpiry(request.ExpiresInDays);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var token = NewServiceToken();
                var tokenId = "st_" + Guid.NewGuid().ToString("N");
                var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context));
                var created = rbac.Store.CreateServiceIdentityToken(
                    organizationId,
                    serviceIdentityId,
                    tokenId,
                    string.IsNullOrWhiteSpace(request.TokenName)
                        ? identity.Name
                        : request.TokenName.Trim(),
                    token.Prefix,
                    token.Hash,
                    scopes,
                    actor,
                    expiresAt,
                    revokeExisting: true);
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "service_identity.token.rotated",
                    "credentials",
                    "rotate_token",
                    "success",
                    "warning",
                    "service_identity",
                    serviceIdentityId,
                    new
                    {
                        organizationId,
                        tokenId,
                        tokenPrefix = token.Prefix,
                        scopes,
                        expiresAt,
                        revokedTokenCount = activeTokens.Length,
                    },
                    rollback: () =>
                    {
                        rbac.Store.DeleteServiceTokenForRollback(tokenId);
                        foreach (var oldTokenId in activeTokens)
                        {
                            rbac.Store.RestoreServiceIdentityToken(oldTokenId);
                        }
                    });
                return Results.Ok(new
                {
                    serviceIdentityId,
                    tokenId = created.TokenId,
                    name = created.Name,
                    prefix = created.Prefix,
                    token = token.Raw,
                    scopes = created.Scopes,
                    expiresAt = created.ExpiresAt,
                    createdAt = created.CreatedAt,
                });
            });

        app.MapPut(
            "/api/organizations/{organizationId}/service-identities/{serviceIdentityId}/roles",
            (
                string organizationId,
                string serviceIdentityId,
                ServiceIdentityRolesRequest request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var identity = rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId);
                if (identity is null)
                {
                    return ServiceIdentityNotFound(serviceIdentityId);
                }

                string[] roles;
                try
                {
                    roles = ValidateAssignableRoles(request.Roles, requireAtLeastOne: true);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var previous = identity.OrganizationRoles;
                var updated = rbac.Store.SetServiceIdentityRoles(
                    organizationId,
                    serviceIdentityId,
                    roles,
                    RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context)));
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "service_identity.roles.updated",
                    "credentials",
                    "update_roles",
                    "success",
                    "info",
                    "service_identity",
                    serviceIdentityId,
                    new { organizationId, roles = updated },
                    rollback: () => rbac.Store.SetServiceIdentityRoles(
                        organizationId,
                        serviceIdentityId,
                        previous,
                        RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context))));
                return Results.Ok(new
                {
                    serviceIdentityId,
                    organizationId,
                    roles = updated,
                });
            });
    }

    private static void MapProjectMembers(
        WebApplication app,
        SecurityService security,
        RbacService rbac,
        AuditTrail? audit)
    {
        app.MapGet(
            "/api/projects/{projectId}/members",
            (string projectId, HttpContext context) =>
            {
                var project = rbac.GetProject(projectId);
                if (project is null)
                {
                    return ProjectNotFound(projectId);
                }

                return Results.Ok(new
                {
                    projectId,
                    organizationId = RbacService.EffectiveOrganizationId(project),
                    ownerUserId = RbacService.EffectiveProjectOwner(project),
                    members = rbac.ProjectMembers(project).Select(member => new
                    {
                        principalType = member.PrincipalType,
                        principalId = member.PrincipalId,
                        displayName = member.DisplayName,
                        status = member.Status,
                        roles = member.Roles,
                        isOwner = member.IsOwner,
                    }).ToArray(),
                });
            });

        app.MapPut(
            "/api/projects/{projectId}/members/{userId}",
            (string projectId, string userId, ProjectMemberRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var project = rbac.GetProject(projectId);
                if (project is null)
                {
                    return ProjectNotFound(projectId);
                }

                var organizationId = RbacService.EffectiveOrganizationId(project);
                var user = rbac.Store.GetUser(userId);
                if (user is null
                    || !string.Equals(user.Status, "active", StringComparison.Ordinal)
                    || !rbac.CanSeeOrganization(
                        new RbacPrincipal(RbacPrincipal.UserType, userId),
                        organizationId))
                {
                    return Results.NotFound(new
                    {
                        error = $"User '{userId}' was not found in this organization.",
                    });
                }

                string[] roles;
                try
                {
                    roles = ValidateAssignableRoles(request.Roles, requireAtLeastOne: true);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var previous = rbac.Store.GetActiveProjectRoles(
                    projectId,
                    RbacPrincipal.UserType,
                    userId);
                var updated = rbac.Store.SetProjectRoleAssignments(
                    organizationId,
                    projectId,
                    RbacPrincipal.UserType,
                    userId,
                    roles,
                    RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context)));
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "project.member.roles.updated",
                    "projects",
                    "update_member_roles",
                    "success",
                    "info",
                    "project",
                    projectId,
                    new { userId, roles = updated },
                    rollback: () => rbac.Store.SetProjectRoleAssignments(
                        organizationId,
                        projectId,
                        RbacPrincipal.UserType,
                        userId,
                        previous,
                        RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context))));
                return Results.Ok(new
                {
                    projectId,
                    principalType = RbacPrincipal.UserType,
                    principalId = userId,
                    displayName = user.DisplayName,
                    roles = updated,
                });
            });

        app.MapDelete(
            "/api/projects/{projectId}/members/{userId}",
            (string projectId, string userId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var project = rbac.GetProject(projectId);
                if (project is null)
                {
                    return ProjectNotFound(projectId);
                }

                if (string.Equals(
                        RbacService.EffectiveProjectOwner(project),
                        userId,
                        StringComparison.Ordinal))
                {
                    return Results.Conflict(new
                    {
                        error = "Transfer project ownership before removing the owner.",
                    });
                }

                var organizationId = RbacService.EffectiveOrganizationId(project);
                var previous = rbac.Store.GetActiveProjectRoles(
                    projectId,
                    RbacPrincipal.UserType,
                    userId);
                rbac.Store.RemoveProjectRoleAssignments(
                    projectId,
                    RbacPrincipal.UserType,
                    userId);
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "project.member.removed",
                    "projects",
                    "remove_member",
                    "success",
                    "info",
                    "project",
                    projectId,
                    new { userId },
                    rollback: () => rbac.Store.SetProjectRoleAssignments(
                        organizationId,
                        projectId,
                        RbacPrincipal.UserType,
                        userId,
                        previous,
                        RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context))));
                return Results.NoContent();
            });

        app.MapPut(
            "/api/projects/{projectId}/service-identities/{serviceIdentityId}",
            (
                string projectId,
                string serviceIdentityId,
                ProjectMemberRequest request,
                HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var project = rbac.GetProject(projectId);
                if (project is null)
                {
                    return ProjectNotFound(projectId);
                }

                var organizationId = RbacService.EffectiveOrganizationId(project);
                var identity = rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId);
                if (identity is null)
                {
                    return ServiceIdentityNotFound(serviceIdentityId);
                }

                string[] roles;
                try
                {
                    roles = ValidateAssignableRoles(request.Roles, requireAtLeastOne: true);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var previous = rbac.Store.GetActiveProjectRoles(
                    projectId,
                    RbacPrincipal.ServiceType,
                    serviceIdentityId);
                var updated = rbac.Store.SetProjectRoleAssignments(
                    organizationId,
                    projectId,
                    RbacPrincipal.ServiceType,
                    serviceIdentityId,
                    roles,
                    RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context)));
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "project.service_identity.roles.updated",
                    "projects",
                    "update_service_identity_roles",
                    "success",
                    "info",
                    "project",
                    projectId,
                    new { serviceIdentityId, roles = updated },
                    rollback: () => rbac.Store.SetProjectRoleAssignments(
                        organizationId,
                        projectId,
                        RbacPrincipal.ServiceType,
                        serviceIdentityId,
                        previous,
                        RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context))));
                return Results.Ok(new
                {
                    projectId,
                    principalType = RbacPrincipal.ServiceType,
                    principalId = serviceIdentityId,
                    displayName = identity.Name,
                    roles = updated,
                });
            });

        app.MapDelete(
            "/api/projects/{projectId}/service-identities/{serviceIdentityId}",
            (string projectId, string serviceIdentityId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var project = rbac.GetProject(projectId);
                if (project is null)
                {
                    return ProjectNotFound(projectId);
                }

                var organizationId = RbacService.EffectiveOrganizationId(project);
                if (rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId) is null)
                {
                    return ServiceIdentityNotFound(serviceIdentityId);
                }

                var previous = rbac.Store.GetActiveProjectRoles(
                    projectId,
                    RbacPrincipal.ServiceType,
                    serviceIdentityId);
                rbac.Store.RemoveProjectRoleAssignments(
                    projectId,
                    RbacPrincipal.ServiceType,
                    serviceIdentityId);
                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "project.service_identity.removed",
                    "projects",
                    "remove_service_identity",
                    "success",
                    "info",
                    "project",
                    projectId,
                    new { serviceIdentityId },
                    rollback: () => rbac.Store.SetProjectRoleAssignments(
                        organizationId,
                        projectId,
                        RbacPrincipal.ServiceType,
                        serviceIdentityId,
                        previous,
                        RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context))));
                return Results.NoContent();
            });

        app.MapPost(
            "/api/projects/{projectId}/transfer",
            (string projectId, ProjectOwnershipRequest request, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var project = rbac.GetProject(projectId);
                if (project is null)
                {
                    return ProjectNotFound(projectId);
                }

                var organizationId = RbacService.EffectiveOrganizationId(project);
                var newOwnerId = (request.NewOwnerUserId ?? string.Empty).Trim();
                if (newOwnerId.Length == 0)
                {
                    return Results.BadRequest(new { error = "newOwnerUserId is required." });
                }

                var newOwner = rbac.Store.GetUser(newOwnerId);
                if (newOwner is null
                    || !string.Equals(newOwner.Status, "active", StringComparison.Ordinal)
                    || !rbac.CanSeeOrganization(
                        new RbacPrincipal(RbacPrincipal.UserType, newOwnerId),
                        organizationId))
                {
                    return Results.NotFound(new
                    {
                        error = $"User '{newOwnerId}' was not found in this organization.",
                    });
                }

                string previousOwnerRole;
                try
                {
                    previousOwnerRole = ValidateAssignableRoles(
                        [request.PreviousOwnerRole ?? RbacRoles.Viewer],
                        requireAtLeastOne: true)[0];
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new { error = exception.Message });
                }

                var previousOwnerId = RbacService.EffectiveProjectOwner(project);
                var previousOwnerRoles = rbac.Store.GetActiveProjectRoles(
                    projectId,
                    RbacPrincipal.UserType,
                    previousOwnerId);
                var newOwnerRoles = rbac.Store.GetActiveProjectRoles(
                    projectId,
                    RbacPrincipal.UserType,
                    newOwnerId);
                var actor = RbacEndpointSupport.OwnerIdOf(RbacEndpointSupport.Identity(context));
                var updated = rbac.TransferProjectOwner(
                    projectId,
                    newOwnerId,
                    previousOwnerId,
                    previousOwnerRole,
                    actor);
                if (updated is null)
                {
                    return ProjectNotFound(projectId);
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "project.ownership.transferred",
                    "projects",
                    "transfer_ownership",
                    "success",
                    "warning",
                    "project",
                    projectId,
                    new
                    {
                        previousOwnerUserId = previousOwnerId,
                        newOwnerUserId = newOwnerId,
                        previousOwnerRole,
                    },
                    rollback: () => rbac.RestoreProjectOwnership(
                        projectId,
                        previousOwnerId,
                        previousOwnerRoles,
                        newOwnerId,
                        newOwnerRoles,
                        actor));
                return Results.Ok(new
                {
                    projectId,
                    ownerUserId = newOwnerId,
                    previousOwnerUserId = previousOwnerId,
                    previousOwnerRole,
                });
            });
    }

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
