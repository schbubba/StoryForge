using Microsoft.AspNetCore.Builder;
using StoryForge.App.Audit;
using StoryForge.Calendar;
using StoryForge.Operations;

namespace StoryForge.App.Security;

/// <summary>
/// Organization, membership, ownership and service-identity routes. The RBAC
/// middleware checks the route permission; handlers validate body values and
/// cross-resource organization boundaries.
/// </summary>
internal static partial class RbacEndpoints
{
    public static void Map(
        WebApplication app,
        SecurityService security,
        RbacService rbac,
        AuditTrail? audit = null,
        OperationsStore? operations = null,
        CalendarStore? calendar = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(rbac);

        MapOrganizations(app, security, rbac, audit, operations, calendar);
        MapAgents(app, rbac, audit);
        MapProjectMembers(app, security, rbac, audit);
    }
}
