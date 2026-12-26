using StoryForge.App.Security;

namespace StoryForge.Tests;

/// <summary>
/// Platform calendar permission catalog, built-in role intent, human-only
/// default-deny route policy and preservation of existing roles and scopes.
/// C3 adds policy contracts only; handlers arrive with later slices.
/// </summary>
public sealed class CalendarRbacTests
{
    private static readonly string[] CalendarPermissions =
    [
        RbacPermissions.CalendarRead,
        RbacPermissions.CalendarWrite,
        RbacPermissions.CalendarManage,
        RbacPermissions.CalendarConnectionsManage,
    ];

    [Fact]
    public void Calendar_permissions_follow_the_design_role_matrix_and_scopes()
    {
        foreach (var permission in CalendarPermissions)
        {
            Assert.Contains(permission, RbacPermissions.All);
            Assert.Contains(permission, RbacPermissions.OrganizationScoped);
        }

        foreach (var permission in new[]
                 {
                     RbacPermissions.CalendarRead,
                     RbacPermissions.CalendarWrite,
                     RbacPermissions.CalendarManage,
                 })
        {
            Assert.Contains(permission, RbacPermissions.ProjectScoped);
        }

        Assert.DoesNotContain(
            RbacPermissions.CalendarConnectionsManage,
            RbacPermissions.ProjectScoped);

        AssertCalendarRole(
            RbacRoles.Owner,
            read: true,
            write: true,
            manage: true,
            connections: true);
        AssertCalendarRole(
            RbacRoles.Administrator,
            read: true,
            write: true,
            manage: true,
            connections: true);
        AssertCalendarRole(
            RbacRoles.Manager,
            read: true,
            write: true,
            manage: true,
            connections: false);
        AssertCalendarRole(
            RbacRoles.Contributor,
            read: true,
            write: true,
            manage: false,
            connections: false);
        AssertCalendarRole(
            RbacRoles.Viewer,
            read: true,
            write: false,
            manage: false,
            connections: false);
    }

    [Fact]
    public void Calendar_permissions_do_not_weaken_existing_roles_or_routes()
    {
        var owner = RbacCatalog.PermissionsForRole(RbacRoles.Owner);
        Assert.Contains(RbacPermissions.OrganizationRemove, owner);
        Assert.Contains(RbacPermissions.OperationsIntegrationsManage, owner);

        var administrator = RbacCatalog.PermissionsForRole(RbacRoles.Administrator);
        Assert.DoesNotContain(RbacPermissions.OrganizationRemove, administrator);
        Assert.Contains(RbacPermissions.OperationsIntegrationsManage, administrator);

        var manager = RbacCatalog.PermissionsForRole(RbacRoles.Manager);
        Assert.Contains(RbacPermissions.OperationsRulesRead, manager);
        Assert.DoesNotContain(RbacPermissions.ReportingManage, manager);

        var contributor = RbacCatalog.PermissionsForRole(RbacRoles.Contributor);
        Assert.Contains(RbacPermissions.OperationsWorkWrite, contributor);
        Assert.Contains(RbacPermissions.ReportingGenerate, contributor);
        Assert.DoesNotContain(RbacPermissions.OperationsWrite, contributor);

        var viewer = RbacCatalog.PermissionsForRole(RbacRoles.Viewer);
        Assert.Contains(RbacPermissions.OperationsRead, viewer);
        Assert.Contains(RbacPermissions.ReportingRead, viewer);
        Assert.DoesNotContain(RbacPermissions.OperationsWrite, viewer);
        Assert.DoesNotContain(RbacPermissions.ReportingGenerate, viewer);
    }

    [Fact]
    public void Service_and_agent_scopes_never_grant_calendar_permissions()
    {
        foreach (var scope in new[]
                 {
                     "read",
                     "run",
                     "approve",
                     "agent",
                     "audit-read",
                     "audit-export",
                     "audit-admin",
                 })
        {
            var permissions = RbacCatalog.PermissionsForScopes([scope]);
            foreach (var permission in CalendarPermissions)
            {
                Assert.DoesNotContain(permission, permissions);
            }
        }

        foreach (var scopes in new[]
                 {
                     new[] { "read", "run", "approve" },
                     new[] { "read", "agent" },
                     new[] { "read", "run", "approve", "agent" },
                 })
        {
            var permissions = RbacCatalog.PermissionsForScopes(scopes);
            foreach (var permission in CalendarPermissions)
            {
                Assert.DoesNotContain(permission, permissions);
            }
        }

        // Human login sessions and admin-scoped human tokens carry the admin
        // scope; the human-only route policy still rejects service identities.
        var admin = RbacCatalog.PermissionsForScopes(["admin"]);
        foreach (var permission in CalendarPermissions)
        {
            Assert.Contains(permission, admin);
        }
    }

    [Fact]
    public void Calendar_routes_are_human_only_and_unknown_calendar_routes_deny_by_default()
    {
        var routes = new (string Method, string Pattern, string Permission)[]
        {
            ("GET", "/api/calendar/entries", RbacPermissions.CalendarRead),
            ("GET", "/api/calendar/calendars", RbacPermissions.CalendarRead),
            ("POST", "/api/calendar/calendars", RbacPermissions.CalendarWrite),
            ("GET", "/api/calendar/calendars/{calendarId}", RbacPermissions.CalendarRead),
            ("PATCH", "/api/calendar/calendars/{calendarId}", RbacPermissions.CalendarWrite),
            ("DELETE", "/api/calendar/calendars/{calendarId}", RbacPermissions.CalendarWrite),
            ("GET", "/api/calendar/events/{eventId}", RbacPermissions.CalendarRead),
            ("POST", "/api/calendar/events", RbacPermissions.CalendarWrite),
            ("PATCH", "/api/calendar/events/{eventId}", RbacPermissions.CalendarWrite),
            ("POST", "/api/calendar/events/{eventId}/cancel", RbacPermissions.CalendarWrite),
            ("PATCH", "/api/calendar/events/{eventId}/occurrences/{occurrenceKey}",
                RbacPermissions.CalendarWrite),
            ("DELETE", "/api/calendar/events/{eventId}/occurrences/{occurrenceKey}",
                RbacPermissions.CalendarWrite),
            ("GET", "/api/calendar/events/{eventId}/export.ics",
                RbacPermissions.CalendarRead),
            ("GET", "/api/calendar/feeds", RbacPermissions.CalendarWrite),
            ("POST", "/api/calendar/feeds", RbacPermissions.CalendarWrite),
            ("PATCH", "/api/calendar/feeds/{feedId}", RbacPermissions.CalendarWrite),
            ("DELETE", "/api/calendar/feeds/{feedId}", RbacPermissions.CalendarWrite),
            ("POST", "/api/calendar/feeds/{feedId}/rotate", RbacPermissions.CalendarWrite),
            ("POST", "/api/calendar/connections/google/start",
                RbacPermissions.CalendarWrite),
            ("GET", "/api/calendar/connections/google/callback",
                RbacPermissions.CalendarWrite),
            ("GET", "/api/calendar/connections", RbacPermissions.CalendarWrite),
            ("DELETE", "/api/calendar/connections/{connectionId}",
                RbacPermissions.CalendarWrite),
            ("POST", "/api/calendar/connections/{connectionId}/sync",
                RbacPermissions.CalendarWrite),
            ("GET", "/api/calendar/sync/status", RbacPermissions.CalendarWrite),
        };

        foreach (var (method, pattern, permission) in routes)
        {
            Assert.True(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement),
                $"{method} {pattern}");
            Assert.Equal(permission, requirement.Permission);
            Assert.Equal(RbacScopeKind.ActiveOrganization, requirement.Kind);
            Assert.True(requirement.HumanOnly, $"{method} {pattern}");
        }

        foreach (var (method, pattern) in new[]
                 {
                     ("POST", "/api/calendar/entries"),
                     ("PUT", "/api/calendar/calendars/{calendarId}"),
                     ("DELETE", "/api/calendar/calendars"),
                     ("GET", "/api/calendar/admin"),
                     ("POST", "/api/calendar/events/{eventId}/cancel/extra"),
                     ("GET", "/api/calendar/feeds/{feedId}"),
                     ("GET", "/api/calendar/connections/google"),
                     ("PUT", "/api/calendar/connections/{connectionId}"),
                     ("POST", "/api/calendar/sync/status"),
                 })
        {
            Assert.False(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out _),
                $"{method} {pattern}");
        }

        // The public capability feed is token-authorized in the feed slice and
        // deliberately is not a human-only RBAC API route.
        Assert.False(RbacRoutePolicy.TryGetRequirement(
            "GET",
            "/calendar/feeds/{token}.ics",
            out _));
        Assert.False(RbacRoutePolicy.TryGetRequirement(
            "GET",
            "/api/calendar/feeds/{token}.ics",
            out _));
    }

    private static void AssertCalendarRole(
        string role,
        bool read,
        bool write,
        bool manage,
        bool connections)
    {
        var permissions = RbacCatalog.PermissionsForRole(role);
        Assert.Equal(read, permissions.Contains(RbacPermissions.CalendarRead));
        Assert.Equal(write, permissions.Contains(RbacPermissions.CalendarWrite));
        Assert.Equal(manage, permissions.Contains(RbacPermissions.CalendarManage));
        Assert.Equal(
            connections,
            permissions.Contains(RbacPermissions.CalendarConnectionsManage));
    }
}
