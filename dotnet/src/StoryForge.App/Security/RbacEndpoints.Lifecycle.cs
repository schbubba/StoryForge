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
}
