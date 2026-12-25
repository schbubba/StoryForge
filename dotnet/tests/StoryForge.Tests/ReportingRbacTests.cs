using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

/// <summary>
/// Reporting permission catalog, role and scope intent, and central route
/// policies. R4 adds policy contracts only; reporting handlers arrive later.
/// </summary>
public sealed class ReportingRbacTests
{
    [Fact]
    public void Reporting_permissions_follow_role_and_scope_intent()
    {
        foreach (var permission in new[]
                 {
                     RbacPermissions.ReportingRead,
                     RbacPermissions.ReportingManage,
                     RbacPermissions.ReportingGenerate,
                 })
        {
            Assert.Contains(permission, RbacPermissions.All);
            Assert.Contains(permission, RbacPermissions.OrganizationScoped);
        }

        Assert.Contains(RbacPermissions.ReportingRead, RbacPermissions.ProjectScoped);
        Assert.Contains(RbacPermissions.ReportingGenerate, RbacPermissions.ProjectScoped);
        Assert.DoesNotContain(RbacPermissions.ReportingManage, RbacPermissions.ProjectScoped);

        foreach (var role in RbacRoles.All)
        {
            Assert.Contains(
                RbacPermissions.ReportingRead,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var role in new[]
                 {
                     RbacRoles.Owner,
                     RbacRoles.Administrator,
                     RbacRoles.Manager,
                     RbacRoles.Contributor,
                 })
        {
            Assert.Contains(
                RbacPermissions.ReportingGenerate,
                RbacCatalog.PermissionsForRole(role));
        }

        Assert.DoesNotContain(
            RbacPermissions.ReportingGenerate,
            RbacCatalog.PermissionsForRole(RbacRoles.Viewer));
        Assert.DoesNotContain(
            RbacPermissions.ReportingManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Viewer));
        Assert.DoesNotContain(
            RbacPermissions.ReportingManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Contributor));
        Assert.DoesNotContain(
            RbacPermissions.ReportingManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Manager));

        foreach (var role in new[] { RbacRoles.Owner, RbacRoles.Administrator })
        {
            var permissions = RbacCatalog.PermissionsForRole(role);
            Assert.Contains(RbacPermissions.ReportingRead, permissions);
            Assert.Contains(RbacPermissions.ReportingManage, permissions);
            Assert.Contains(RbacPermissions.ReportingGenerate, permissions);
        }
    }

    [Fact]
    public void Service_and_agent_scopes_allow_report_reads_but_never_manage_or_generate()
    {
        foreach (var scope in new[] { "read", "agent", "admin" })
        {
            Assert.Contains(
                RbacPermissions.ReportingRead,
                RbacCatalog.PermissionsForScopes([scope]));
        }

        foreach (var scope in new[]
                 {
                     "read",
                     "run",
                     "agent",
                     "approve",
                     "audit-read",
                     "audit-export",
                     "audit-admin",
                 })
        {
            var permissions = RbacCatalog.PermissionsForScopes([scope]);
            Assert.DoesNotContain(RbacPermissions.ReportingManage, permissions);
            Assert.DoesNotContain(RbacPermissions.ReportingGenerate, permissions);
        }

        // Human login sessions and admin-scoped human tokens carry the admin
        // scope; service identities and agent tokens cannot receive it.
        var admin = RbacCatalog.PermissionsForScopes(["admin"]);
        Assert.Contains(RbacPermissions.ReportingManage, admin);
        Assert.Contains(RbacPermissions.ReportingGenerate, admin);

        var serviceToken = RbacCatalog.PermissionsForScopes(["read", "run", "approve"]);
        Assert.Contains(RbacPermissions.ReportingRead, serviceToken);
        Assert.DoesNotContain(RbacPermissions.ReportingManage, serviceToken);
        Assert.DoesNotContain(RbacPermissions.ReportingGenerate, serviceToken);

        var agentToken = RbacCatalog.PermissionsForScopes(["read", "agent"]);
        Assert.Contains(RbacPermissions.ReportingRead, agentToken);
        Assert.DoesNotContain(RbacPermissions.ReportingManage, agentToken);
        Assert.DoesNotContain(RbacPermissions.ReportingGenerate, agentToken);
    }

    [Fact]
    public void Project_membership_alone_does_not_grant_organization_document_access()
    {
        var root = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-reporting-rbac-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var security = new SecurityStore(Path.Combine(root, "app.db"));
            var projects = new ProjectStore(Path.Combine(root, "runs.db"));
            var rbac = new RbacService(security, projects);
            var project = projects.CreateInOrganization(
                "Reporting project",
                null,
                null,
                UserIds.LocalOwner,
                OrganizationIds.LocalOrganization);
            var user = security.CreateUserAccount(
                "Project member",
                "projectmember",
                "salt",
                "hash");
            security.SetProjectRoleAssignments(
                OrganizationIds.LocalOrganization,
                project.ProjectId,
                RbacPrincipal.UserType,
                user.UserId,
                [RbacRoles.Manager],
                UserIds.LocalOwner);
            var principal = new RbacPrincipal(RbacPrincipal.UserType, user.UserId);

            Assert.False(rbac.CanSeeOrganization(
                principal,
                OrganizationIds.LocalOrganization));
            Assert.False(rbac.HasOrganizationPermission(
                principal,
                OrganizationIds.LocalOrganization,
                RbacPermissions.ReportingRead));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(root, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    [Fact]
    public void Reporting_routes_map_to_permissions_and_human_only_mutations()
    {
        foreach (var (method, pattern) in new[]
                 {
                     ("GET", "/api/organizations/{organizationId}/documents"),
                     ("GET", "/api/organizations/{organizationId}/documents/{artifactId}/versions/{version:int}"),
                     ("GET", "/api/organizations/{organizationId}/documents/{artifactId}/versions/{version:int}/content"),
                     ("GET", "/api/organizations/{organizationId}/reporting/catalog"),
                     ("GET", "/api/organizations/{organizationId}/reporting/definitions"),
                     ("GET", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}"),
                     ("GET", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}"),
                     ("GET", "/api/organizations/{organizationId}/reporting/templates"),
                     ("GET", "/api/organizations/{organizationId}/reporting/templates/{templateKey}"),
                     ("GET", "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}"),
                     ("GET", "/api/organizations/{organizationId}/reporting/branding"),
                     ("GET", "/api/organizations/{organizationId}/reporting/generations"),
                     ("GET", "/api/organizations/{organizationId}/reporting/generations/{generationId}"),
                     ("GET", "/api/projects/{projectId}/reporting/catalog"),
                     ("GET", "/api/projects/{projectId}/reporting/definitions"),
                     ("GET", "/api/projects/{projectId}/reporting/generations"),
                     ("GET", "/api/projects/{projectId}/reporting/generations/{generationId}"),
                     ("GET", "/api/projects/{projectId}/reporting/generations/{generationId}/download"),
                 })
        {
            Assert.True(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement),
                $"{method} {pattern}");
            Assert.Equal(RbacPermissions.ReportingRead, requirement.Permission);
            Assert.Equal(
                pattern.StartsWith("/api/organizations/", StringComparison.Ordinal)
                    ? RbacScopeKind.Organization
                    : RbacScopeKind.Project,
                requirement.Kind);
            Assert.False(requirement.HumanOnly, $"{method} {pattern}");
        }

        foreach (var (method, pattern) in new[]
                 {
                     ("POST", "/api/organizations/{organizationId}/reporting/definitions"),
                     ("POST", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions"),
                     ("PUT", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}"),
                     ("POST", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}/publish"),
                     ("POST", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}/archive"),
                     ("POST", "/api/organizations/{organizationId}/reporting/templates"),
                     ("POST", "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions"),
                     ("PUT", "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}"),
                     ("POST", "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}/publish"),
                     ("POST", "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}/archive"),
                     ("PUT", "/api/organizations/{organizationId}/reporting/branding"),
                 })
        {
            Assert.True(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement),
                $"{method} {pattern}");
            Assert.Equal(RbacPermissions.ReportingManage, requirement.Permission);
            Assert.Equal(RbacScopeKind.Organization, requirement.Kind);
            Assert.True(requirement.HumanOnly, $"{method} {pattern}");
        }

        foreach (var (method, pattern) in new[]
                 {
                     ("POST", "/api/organizations/{organizationId}/reporting/preview"),
                     ("POST", "/api/organizations/{organizationId}/reporting/generations"),
                     ("POST", "/api/organizations/{organizationId}/reporting/generations/{generationId}/refresh"),
                     ("POST", "/api/organizations/{organizationId}/reporting/generations/{generationId}/regenerate"),
                     ("POST", "/api/organizations/{organizationId}/reporting/generations/{generationId}/cancel"),
                     ("POST", "/api/projects/{projectId}/reporting/preview"),
                     ("POST", "/api/projects/{projectId}/reporting/generations"),
                     ("POST", "/api/projects/{projectId}/reporting/generations/{generationId}/refresh"),
                     ("POST", "/api/projects/{projectId}/reporting/generations/{generationId}/regenerate"),
                     ("POST", "/api/projects/{projectId}/reporting/generations/{generationId}/cancel"),
                 })
        {
            Assert.True(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement),
                $"{method} {pattern}");
            Assert.Equal(RbacPermissions.ReportingGenerate, requirement.Permission);
            Assert.Equal(
                pattern.StartsWith("/api/organizations/", StringComparison.Ordinal)
                    ? RbacScopeKind.Organization
                    : RbacScopeKind.Project,
                requirement.Kind);
            Assert.True(requirement.HumanOnly, $"{method} {pattern}");
        }
    }
}
