using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal static partial class RbacEndpoints
{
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
}
