using System.Security.Cryptography;
using System.Text.RegularExpressions;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Operations;

namespace StoryForge.App.Security;

internal static partial class RbacEndpoints
{
    private static void MapOrganizationLifecycle(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit,
        OperationsStore? operations = null,
        StoryForge.Calendar.CalendarStore? calendar = null)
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

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && operations is not null)
                    {
                        try
                        {
                            // Organization removal deletes the organization's
                            // operations data, including records and timeline.
                            // Purge before recording audit success so a failed
                            // purge never leaves a success audit entry behind.
                            operations.PurgeOrganization(organizationId);
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's operations data could not be removed.",
                                },
                                statusCode: StatusCodes.Status500InternalServerError);
                        }
                    }

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && calendar is not null)
                    {
                        try
                        {
                            // Calendar-owned rows, including connection vault://
                            // references, are removed with the organization.
                            calendar.PurgeOrganization(organizationId);
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's calendar data could not be removed.",
                                },
                                statusCode: StatusCodes.Status500InternalServerError);
                        }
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
