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
}
