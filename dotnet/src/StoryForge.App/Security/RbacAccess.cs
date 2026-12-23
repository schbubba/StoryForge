using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.Core.Organizations;

namespace StoryForge.App.Security;

/// <summary>
/// Enforces RBAC after credential authentication. It resolves route resources,
/// hides unknown and forbidden resources behind consistent 404/403 responses,
/// and records denied attempts in the audit trail.
/// </summary>
internal static class RbacAccess
{
    private static readonly string[] PublicPaths =
    [
        "/api/operations/integrations/inbound",
        "/api/auth/login",
        "/api/auth/setup",
        "/api/health",
        "/api/health/ready/summary",
        "/api/info",
        "/pair",
        "/openapi.app.json",
    ];

    public static void UseAuthorization(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(rbac);

        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "/";
            var isInbound = context.Request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase)
                && path.StartsWith("/api/operations/integrations/inbound/", StringComparison.OrdinalIgnoreCase);
            if (!path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
                || isInbound
                || PublicPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            var identity = context.Items["storivara.identity"] as AuthIdentity;
            if (identity is null)
            {
                await WriteError(
                        context,
                        StatusCodes.Status401Unauthorized,
                        "Authentication required.")
                    .ConfigureAwait(false);
                return;
            }

            var endpoint = context.GetEndpoint();
            if (endpoint is null)
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            var pattern = (endpoint as RouteEndpoint)?.RoutePattern.RawText
                ?? context.Request.Path.Value
                ?? "/";
            if (!RbacRoutePolicy.TryGetRequirement(
                    context.Request.Method,
                    pattern,
                    out var requirement))
            {
                // A known route with another method returns 405, and the UI
                // fallback returns 404 for an unknown API path. Both are
                // routing outcomes, not authorization decisions.
                if (endpoint is not RouteEndpoint)
                {
                    await next(context).ConfigureAwait(false);
                    return;
                }

                if (endpoint is RouteEndpoint routeEndpoint
                    && ((routeEndpoint.RoutePattern.RawText ?? string.Empty)
                            .StartsWith("{*", StringComparison.Ordinal)
                        || RbacRoutePolicy.HasPattern(pattern)))
                {
                    await next(context).ConfigureAwait(false);
                    return;
                }

                await Deny(
                        context,
                        rbac,
                        audit,
                        identity,
                        StatusCodes.Status403Forbidden,
                        "This action is not permitted.",
                        permission: null)
                    .ConfigureAwait(false);
                return;
            }

            var principal = RbacPrincipal.From(identity);
            if (!rbac.IsActive(principal))
            {
                await Deny(
                        context,
                        rbac,
                        audit,
                        identity,
                        StatusCodes.Status403Forbidden,
                        "The principal is not active.",
                        requirement.Permission)
                    .ConfigureAwait(false);
                return;
            }

            if (requirement.HumanOnly
                && string.Equals(identity.PrincipalType, RbacPrincipal.ServiceType,
                    StringComparison.Ordinal))
            {
                await Deny(
                        context,
                        rbac,
                        audit,
                        identity,
                        StatusCodes.Status403Forbidden,
                        "This action is not permitted.",
                        requirement.Permission)
                    .ConfigureAwait(false);
                return;
            }

            if (rbac.DeniesAgentApproval(principal, requirement.Permission))
            {
                await Deny(
                        context,
                        rbac,
                        audit,
                        identity,
                        StatusCodes.Status403Forbidden,
                        "Agent-linked identities cannot approve.",
                        requirement.Permission)
                    .ConfigureAwait(false);
                return;
            }

            switch (requirement.Kind)
            {
                case RbacScopeKind.Authenticated:
                    break;
                case RbacScopeKind.HumanSelf:
                    if (string.Equals(identity.PrincipalType, RbacPrincipal.ServiceType,
                            StringComparison.Ordinal))
                    {
                        await Deny(
                                context,
                                rbac,
                                audit,
                                identity,
                                StatusCodes.Status403Forbidden,
                                "This action is not permitted.",
                                requirement.Permission)
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                case RbacScopeKind.Organization:
                {
                    var organizationId = RouteValue(context, "organizationId");
                    var organization = string.IsNullOrWhiteSpace(organizationId)
                        ? null
                        : rbac.Store.GetOrganization(organizationId);
                    if (organization is null
                        || !rbac.CanSeeOrganization(principal, organization.OrganizationId))
                    {
                        await WriteNotFound(
                                context,
                                $"Organization '{organizationId}' was not found.")
                            .ConfigureAwait(false);
                        return;
                    }

                    if (!rbac.HasOrganizationPermission(
                            principal,
                            organization.OrganizationId,
                            requirement.Permission!))
                    {
                        await Deny(
                                context,
                                rbac,
                                audit,
                                identity,
                                StatusCodes.Status403Forbidden,
                                "You do not have permission to perform this action.",
                                requirement.Permission)
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                }
                case RbacScopeKind.ProjectList:
                {
                    var projectId = context.Request.Query["projectId"].FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(projectId)
                        && rbac.GetProject(projectId) is { } project)
                    {
                        if (!rbac.IsProjectVisible(principal, project))
                        {
                            await WriteNotFound(
                                    context,
                                    $"Project '{projectId}' was not found.")
                                .ConfigureAwait(false);
                            return;
                        }

                        if (!rbac.HasProjectPermission(
                                principal,
                                project,
                                requirement.Permission!))
                        {
                            await Deny(
                                    context,
                                    rbac,
                                    audit,
                                    identity,
                                    StatusCodes.Status403Forbidden,
                                    "You do not have permission to perform this action.",
                                    requirement.Permission)
                                .ConfigureAwait(false);
                            return;
                        }
                    }

                    break;
                }
                case RbacScopeKind.Project:
                {
                    var projectId = RouteValue(context, "projectId")
                        ?? context.Request.Query["projectId"].FirstOrDefault();
                    var runId = RouteValue(context, "runId");
                    var batchId = RouteValue(context, "batchId");
                    var artifactId = RouteValue(context, "artifactId");
                    var revisionId = RouteValue(context, "revisionId");
                    var exportId = RouteValue(context, "exportId");
                    int? version = int.TryParse(
                        RouteValue(context, "version"),
                        out var parsedVersion)
                        ? parsedVersion
                        : null;
                    var resolvedProjectId = rbac.ResolveProjectIdForRequest(
                        projectId,
                        runId,
                        batchId,
                        artifactId,
                        version,
                        revisionId,
                        exportId);
                    if (string.IsNullOrWhiteSpace(resolvedProjectId))
                    {
                        // A missing/unknown resource id is left for the handler's
                        // own 404. An ambiguous artifact or legacy export without a
                        // sidecar needs a global permission check; the handler still
                        // applies its local-owner or visibility filter.
                        if (!string.IsNullOrWhiteSpace(artifactId)
                            || !string.IsNullOrWhiteSpace(exportId))
                        {
                            if (!rbac.HasAnyPermission(principal, requirement.Permission!))
                            {
                                await Deny(
                                        context,
                                        rbac,
                                        audit,
                                        identity,
                                        StatusCodes.Status403Forbidden,
                                        "You do not have permission to perform this action.",
                                        requirement.Permission)
                                    .ConfigureAwait(false);
                                return;
                            }
                        }

                        break;
                    }

                    var project = rbac.GetProject(resolvedProjectId);
                    if (project is null)
                    {
                        await WriteNotFound(
                                context,
                                $"Project '{resolvedProjectId}' was not found.")
                            .ConfigureAwait(false);
                        return;
                    }

                    if (!rbac.IsProjectVisible(principal, project))
                    {
                        await WriteNotFound(
                                context,
                                ResourceNotFoundMessage(
                                    projectId,
                                    runId,
                                    batchId,
                                    artifactId,
                                    version,
                                    revisionId,
                                    exportId,
                                    resolvedProjectId))
                            .ConfigureAwait(false);
                        return;
                    }

                    if (!rbac.HasProjectPermission(
                            principal,
                            project,
                            requirement.Permission!))
                    {
                        await Deny(
                                context,
                                rbac,
                                audit,
                                identity,
                                StatusCodes.Status403Forbidden,
                                "You do not have permission to perform this action.",
                                requirement.Permission)
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                }
                case RbacScopeKind.AnyOrganization:
                    if (!rbac.HasAnyPermission(principal, requirement.Permission!))
                    {
                        await Deny(
                                context,
                                rbac,
                                audit,
                                identity,
                                StatusCodes.Status403Forbidden,
                                "You do not have permission to perform this action.",
                                requirement.Permission)
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                case RbacScopeKind.ActiveOrganization:
                {
                    var activeOrganizationId = rbac.EffectiveActiveOrganizationId(principal);
                    var allowed = activeOrganizationId is not null
                        && rbac.HasOrganizationPermission(
                            principal,
                            activeOrganizationId,
                            requirement.Permission!);
                    if (!allowed
                        && activeOrganizationId is not null
                        && requirement.AgentProjectRead
                        && rbac.IsAgentLinked(principal)
                        && rbac.HasAnyPermission(principal, requirement.Permission!))
                    {
                        allowed = true;
                    }

                    if (!allowed)
                    {
                        await Deny(
                                context,
                                rbac,
                                audit,
                                identity,
                                StatusCodes.Status403Forbidden,
                                "You do not have permission to perform this action.",
                                requirement.Permission)
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                }
            }

            await next(context).ConfigureAwait(false);
        });
    }

    private static string ResourceNotFoundMessage(
        string? projectId,
        string? runId,
        string? batchId,
        string? artifactId,
        int? version,
        string? revisionId,
        string? exportId,
        string resolvedProjectId)
    {
        if (!string.IsNullOrWhiteSpace(runId))
        {
            return $"Run '{runId}' was not found.";
        }

        if (!string.IsNullOrWhiteSpace(batchId))
        {
            return $"Batch '{batchId}' was not found.";
        }

        if (!string.IsNullOrWhiteSpace(revisionId))
        {
            return $"Revision '{revisionId}' was not found.";
        }

        if (!string.IsNullOrWhiteSpace(artifactId))
        {
            return version is null
                ? $"Artifact '{artifactId}' was not found."
                : $"Artifact '{artifactId}@{version}' was not found.";
        }

        if (!string.IsNullOrWhiteSpace(exportId))
        {
            return $"Export '{exportId}' was not found.";
        }

        return $"Project '{projectId ?? resolvedProjectId}' was not found.";
    }

    private static async Task Deny(
        HttpContext context,
        RbacService rbac,
        AuditTrail? audit,
        AuthIdentity identity,
        int status,
        string message,
        string? permission)
    {
        RecordDenied(context, audit, identity, message, permission);
        await WriteError(context, status, message).ConfigureAwait(false);
    }

    private static void RecordDenied(
        HttpContext context,
        AuditTrail? audit,
        AuthIdentity identity,
        string reason,
        string? permission)
    {
        if (audit is null)
        {
            return;
        }

        var isService = string.Equals(
            identity.PrincipalType,
            RbacPrincipal.ServiceType,
            StringComparison.Ordinal);
        var actor = new AuditActorRef(
            isService ? "service" : "human",
            null,
            AuditQueryParser.Bound(identity.Actor, 128) ?? "anonymous");
        var path = AuditQueryParser.Bound(context.Request.Path.Value, 200) ?? "/";
        var method = AuditQueryParser.Bound(context.Request.Method, 16) ?? "GET";
        audit.RecordBestEffort(new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            "authorization.request.denied",
            "authorization",
            DateTimeOffset.UtcNow,
            "denied",
            "warning",
            actor,
            null,
            new AuditTargetRef("api_route", path),
            "access",
            reason,
            JsonSerializer.SerializeToElement(
                new { method, path, permission },
                AuditContract.Json),
            new AuditSourceRef(
                AuditService.HostProducer,
                null,
                null,
                null,
                AuditQueryParser.Bound(context.TraceIdentifier, 128),
                null,
                AuditQueryParser.Bound(
                    context.Connection.RemoteIpAddress?.ToString(),
                    128))));
    }

    private static async Task WriteNotFound(HttpContext context, string message) =>
        await WriteError(context, StatusCodes.Status404NotFound, message)
            .ConfigureAwait(false);

    private static async Task WriteError(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new { error = message })
            .ConfigureAwait(false);
    }

    private static string? RouteValue(HttpContext context, string name) =>
        context.Request.RouteValues.TryGetValue(name, out var value)
            ? value?.ToString()
            : null;
}
