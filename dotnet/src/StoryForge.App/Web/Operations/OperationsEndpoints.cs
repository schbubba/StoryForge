using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Shared operations API registration. Later slices add routes to this group
/// after their entries are added to the central RBAC route map. This slice adds
/// no feature routes.
/// </summary>
internal static class OperationsEndpoints
{
    public const string RoutePrefix = "/api/operations";

    public static RouteGroupBuilder Map(
        WebApplication app,
        OperationsStore store,
        RbacService rbac,
        AuditTrail? audit)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        _ = audit;
        return app.MapGroup(RoutePrefix);
    }
}
