using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Users;
using CronusFlow.Operations;

namespace CronusFlow.App.Security;

internal static partial class RbacEndpoints
{
    private static void MapOrganizations(
        WebApplication app,
        SecurityService security,
        RbacService rbac,
        AuditTrail? audit,
        IOperationsStore? operations = null,
        CronusFlow.Calendar.ICalendarStore? calendar = null,
        CronusFlow.Webhooks.IWebhooksStore? webhooks = null,
        CronusFlow.App.Web.Webhooks.IWebhookSecretVault? webhookVault = null,
        CronusFlow.Databases.IDatabasesStore? databases = null,
        CronusFlow.App.Web.Databases.IDatabaseSecretVault? databaseVault = null,
        CronusFlow.Email.IEmailStore? email = null,
        CronusFlow.App.Web.Email.IEmailSecretVault? emailVault = null,
        CronusFlow.App.Web.Email.EmailOAuthStateStore? emailStates = null,
        CronusFlow.Conductor.Projects.ProjectStore? projects = null,
        CronusFlow.App.Web.Databases.DatabaseQueryService? databaseQueries = null,
        OrganizationSecurityBridge? organizationSync = null,
        Func<string, CancellationToken, Task>? hostedObjectPurge = null)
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
            async (OrganizationCreateRequest request, HttpContext context) =>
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
                if (organizationSync is not null)
                {
                    // The security write is already committed. Flush the outbox
                    // outside the security store so follow-up module writes see
                    // the organization projection immediately; failures stay
                    // pending for reconciliation and never fail this response.
                    await organizationSync
                        .ProcessPendingBestEffortAsync(context.RequestAborted)
                        .ConfigureAwait(false);
                }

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

        MapOrganizationHierarchy(app, rbac, audit);
        MapOrganizationLifecycle(
            app, rbac, audit, operations, calendar, webhooks, webhookVault,
            databases, databaseVault, email, emailVault, emailStates, projects,
            databaseQueries, hostedObjectPurge);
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
            "/api/organizations/{organizationId}/leave",
            (string organizationId, HttpContext context) =>
            {
                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var principal = RbacEndpointSupport.Principal(context);
                var userId = RbacEndpointSupport.UserId(context);
                if (principal is null || userId is null)
                {
                    return RbacEndpointSupport.Forbidden();
                }

                var organization = rbac.Store.GetOrganization(organizationId);
                if (organization is null || !rbac.CanSeeOrganization(principal, organizationId))
                {
                    return OrganizationNotFound(organizationId);
                }

                if (string.Equals(organization.OwnerUserId, userId, StringComparison.Ordinal))
                {
                    return Results.Conflict(new
                    {
                        error = "Transfer organization ownership before leaving the organization.",
                    });
                }

                if (rbac.UserOwnsProjectsInOrganization(organizationId, userId))
                {
                    return Results.Conflict(new
                    {
                        error = "Transfer project ownership before leaving this organization.",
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
                    "leave_organization",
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
}
