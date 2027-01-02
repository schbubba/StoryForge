using Microsoft.AspNetCore.Builder;
using CronusFlow.App.Audit;
using CronusFlow.Calendar;
using CronusFlow.Operations;

namespace CronusFlow.App.Security;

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
        IOperationsStore? operations = null,
        ICalendarStore? calendar = null,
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
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(rbac);

        MapOrganizations(
            app, security, rbac, audit, operations, calendar, webhooks, webhookVault,
            databases, databaseVault, email, emailVault, emailStates, projects,
            databaseQueries, organizationSync, hostedObjectPurge);
        MapAgents(app, rbac, audit);
        MapProjectMembers(app, security, rbac, audit);
    }
}
