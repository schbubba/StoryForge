using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.Core.Organizations;

namespace StoryForge.App.Web.Workflows;

/// <summary>Shared active-organization resolution for workflow endpoints.</summary>
internal static class WorkflowEndpointSupport
{
    public static IResult? RequireActiveOrganization(
        HttpContext context,
        RbacService? rbac,
        out string organizationId)
    {
        if (rbac is null)
        {
            organizationId = OrganizationIds.LocalOrganization;
            return null;
        }

        var principal = RbacEndpointSupport.Principal(context);
        if (principal is null)
        {
            organizationId = string.Empty;
            return Results.Json(
                new { error = "Authentication required." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var active = rbac.EffectiveActiveOrganizationId(principal);
        if (string.IsNullOrWhiteSpace(active)
            || !WorkflowStorageLayout.IsValidOrganizationId(active))
        {
            organizationId = string.Empty;
            return RbacEndpointSupport.Forbidden();
        }

        organizationId = active;
        return null;
    }
}
