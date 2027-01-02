using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using CronusFlow.App.Audit;
using CronusFlow.Core.Organizations;
using CronusFlow.Operations;

namespace CronusFlow.App.Security;

internal static partial class RbacEndpoints
{
    private static void MapOrganizationLifecycle(
        WebApplication app,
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
        Func<string, CancellationToken, Task>? hostedObjectPurge = null)
    {
        void MapLifecycle(
            string suffix,
            string targetStatus,
            string action,
            string auditAction)
        {
            app.MapPost(
                $"/api/organizations/{{organizationId}}/{suffix}",
                async (string organizationId, HttpContext context) =>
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

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal))
                    {
                        var removed = await RemoveOrganizationDataAsync(
                            rbac,
                            snapshot,
                            organizationId,
                            context.RequestAborted,
                            operations,
                            calendar,
                            webhooks,
                            webhookVault,
                            databases,
                            databaseVault,
                            email,
                            emailVault,
                            emailStates,
                            databaseQueries,
                            hostedObjectPurge);
                        if (removed is not null)
                        {
                            return removed;
                        }
                    }

                    if (string.Equals(targetStatus, "removed", StringComparison.Ordinal)
                        && projects is not null)
                    {
                        try
                        {
                            // Organization removal removes the organization's project
                            // dated records and operational idempotency state too.
                            projects.PurgeOrganization(organizationId);
                        }
                        catch (Exception)
                        {
                            rbac.Store.RestoreOrganizationLifecycle(snapshot);
                            return Results.Json(
                                new
                                {
                                    error = "The organization's project dated records could not be removed.",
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

    private static async Task<IResult?> RemoveOrganizationDataAsync(
        RbacService rbac,
        OrganizationLifecycleSnapshot snapshot,
        string organizationId,
        CancellationToken cancellationToken,
        IOperationsStore? operations,
        CronusFlow.Calendar.ICalendarStore? calendar,
        CronusFlow.Webhooks.IWebhooksStore? webhooks,
        CronusFlow.App.Web.Webhooks.IWebhookSecretVault? webhookVault,
        CronusFlow.Databases.IDatabasesStore? databases,
        CronusFlow.App.Web.Databases.IDatabaseSecretVault? databaseVault,
        CronusFlow.Email.IEmailStore? email,
        CronusFlow.App.Web.Email.IEmailSecretVault? emailVault,
        CronusFlow.App.Web.Email.EmailOAuthStateStore? emailStates,
        CronusFlow.App.Web.Databases.DatabaseQueryService? databaseQueries,
        Func<string, CancellationToken, Task>? hostedObjectPurge)
    {
        var subscriptions = webhooks?.ListSubscriptions(organizationId) ?? [];
        var inboundEndpoints = webhooks?.ListInboundEndpoints(organizationId) ?? [];
        var databaseConnections = databases?
            .ListConnections(organizationId, includeDeleted: true)
            .Where(connection => connection.SecretReference is not null)
            .ToArray() ?? [];
        var emailConnections = email?.ListConnections(organizationId) ?? [];
        var hasWebhookSecrets = subscriptions.Count > 0 || inboundEndpoints.Count > 0;
        var hasDatabaseSecrets = databaseConnections.Length > 0;
        var hasEmailSecrets = emailConnections.Count > 0;

        // Fail closed before any secret removal or row purge: every vault that
        // holds an organization secret must be reachable and must answer each
        // status check. A missing vault boundary also refuses the removal so
        // no vault:// reference is removed while its secret is left orphaned.
        if (hasWebhookSecrets && webhookVault is null)
        {
            rbac.Store.RestoreOrganizationLifecycle(snapshot);
            return Results.Json(
                new { error = "The organization's webhook secrets could not be removed." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (hasDatabaseSecrets && databaseVault is null)
        {
            rbac.Store.RestoreOrganizationLifecycle(snapshot);
            return Results.Json(
                new { error = "The organization's database secrets could not be removed." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (hasEmailSecrets && emailVault is null)
        {
            rbac.Store.RestoreOrganizationLifecycle(snapshot);
            return Results.Json(
                new { error = "The organization's email secrets could not be removed." },
                statusCode: StatusCodes.Status503ServiceUnavailable);
        }

        if (hasWebhookSecrets && webhookVault is not null)
        {
            try
            {
                foreach (var subscription in subscriptions)
                {
                    await webhookVault.GetStatusAsync(
                            "subscriptions",
                            organizationId,
                            subscription.SubscriptionId,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                foreach (var endpoint in inboundEndpoints)
                {
                    await webhookVault.GetStatusAsync(
                            "inbound",
                            organizationId,
                            endpoint.EndpointId,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's webhook secrets could not be removed." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }

        if (hasDatabaseSecrets && databaseVault is not null)
        {
            try
            {
                foreach (var connection in databaseConnections)
                {
                    await databaseVault.GetStatusAsync(
                            organizationId,
                            connection.ConnectionId,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's database secrets could not be removed." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }

        if (hasEmailSecrets && emailVault is not null)
        {
            try
            {
                foreach (var connection in emailConnections)
                {
                    await emailVault.GetStatusAsync(
                            organizationId,
                            connection.ConnectionId,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's email secrets could not be removed." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }

        // Stop active database work before remote or vault cleanup starts.
        databaseQueries?.CancelOrganization(organizationId);

        // Remove every vault entry before deleting any module row, so a vault
        // failure aborts with all organization rows and secrets intact.
        if (hasWebhookSecrets && webhookVault is not null)
        {
            try
            {
                foreach (var subscription in subscriptions)
                {
                    await webhookVault.RemoveAsync(
                            "subscriptions",
                            organizationId,
                            subscription.SubscriptionId,
                            cancellationToken)
                        .ConfigureAwait(false);
                }

                foreach (var endpoint in inboundEndpoints)
                {
                    await webhookVault.RemoveAsync(
                            "inbound",
                            organizationId,
                            endpoint.EndpointId,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's webhook secrets could not be removed." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }

        if (hasDatabaseSecrets && databaseVault is not null)
        {
            try
            {
                foreach (var connection in databaseConnections)
                {
                    await databaseVault.RemoveAsync(
                            organizationId,
                            connection.ConnectionId,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's database secrets could not be removed." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }

        if (hasEmailSecrets && emailVault is not null)
        {
            try
            {
                foreach (var connection in emailConnections)
                {
                    await emailVault.RemoveAsync(
                            organizationId,
                            connection.ConnectionId,
                            cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's email secrets could not be removed." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }

        if (operations is not null)
        {
            try
            {
                // Organization removal deletes the organization's operations
                // data, including records and timeline. Purge before recording
                // audit success so a failed purge never leaves a success audit
                // entry behind.
                operations.PurgeOrganization(organizationId);
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's operations data could not be removed." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        if (calendar is not null)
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
                    new { error = "The organization's calendar data could not be removed." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        if (webhooks is not null)
        {
            try
            {
                webhooks.PurgeOrganization(organizationId);
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's webhooks data could not be removed." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        if (databases is not null)
        {
            try
            {
                databases.PurgeOrganization(organizationId);
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's databases data could not be removed." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }
        }

        if (email is not null)
        {
            try
            {
                email.PurgeOrganization(organizationId);
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's email data could not be removed." },
                    statusCode: StatusCodes.Status500InternalServerError);
            }

            emailStates?.ClearOrganization(organizationId);
        }

        if (hostedObjectPurge is not null)
        {
            try
            {
                await hostedObjectPurge(organizationId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception)
            {
                rbac.Store.RestoreOrganizationLifecycle(snapshot);
                return Results.Json(
                    new { error = "The organization's hosted objects could not be removed." },
                    statusCode: StatusCodes.Status503ServiceUnavailable);
            }
        }

        return null;
    }
}
