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

                if (RejectAgentLinkedServiceIdentity(
                        rbac,
                        organizationId,
                        serviceIdentityId) is { } agentConflict)
                {
                    return agentConflict;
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

                if (RejectAgentLinkedServiceIdentity(
                        rbac,
                        organizationId,
                        serviceIdentityId) is { } agentConflict)
                {
                    return agentConflict;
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

                if (RejectAgentLinkedServiceIdentity(
                        rbac,
                        organizationId,
                        serviceIdentityId) is { } agentConflict)
                {
                    return agentConflict;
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

                if (RejectAgentLinkedServiceIdentity(
                        rbac,
                        organizationId,
                        serviceIdentityId) is { } agentConflict)
                {
                    return agentConflict;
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

    private static IResult? RejectAgentLinkedServiceIdentity(
        RbacService rbac,
        string organizationId,
        string serviceIdentityId)
    {
        var agentId = rbac.Store.GetAgentIdForServiceIdentity(serviceIdentityId);
        return agentId is null
            ? null
            : Results.Conflict(new
            {
                error = $"Service identity '{serviceIdentityId}' belongs to agent '{agentId}'. " +
                    $"Manage it through /api/organizations/{organizationId}/agents/{agentId}.",
            });
    }
}
