using System.Net;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Operations;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// Foundation for the operations bounded context: store, permissions, route
/// policy, organization isolation and API conventions.
/// </summary>
public sealed class OperationsFoundationTests
{
    private static readonly string[] ApprovedOperationsPermissions =
    [
        "operations.read",
        "operations.write",
        "operations.work.write",
        "operations.work.assign",
        "operations.decision.review",
        "operations.definitions.read",
        "operations.definitions.manage",
        "operations.rules.read",
        "operations.rules.manage",
        "operations.resources.manage",
        "operations.reservations.write",
        "operations.integrations.manage",
    ];

    [Fact]
    public void Store_creates_database_from_empty_and_pre_existing_directories()
    {
        using var root = new TempDirectory();
        var emptyData = Path.Combine(root.Path, "new", "data");
        var emptyDatabase = Path.Combine(emptyData, "operations.db");
        var store = new OperationsStore(emptyDatabase);

        Assert.True(File.Exists(emptyDatabase));
        Assert.Equal(Path.GetFullPath(emptyDatabase), store.DatabasePath);
        Assert.Equal(store.SchemaVersion, store.AppliedMigrations()[^1].Version);
        Assert.Equal("operations_foundation", store.AppliedMigrations()[0].Name);
        Assert.Equal(
            "operations_definitions_and_core",
            store.AppliedMigrations()[1].Name);
        using (var connection = new SqliteConnection($"Data Source={emptyDatabase}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA journal_mode;";
            Assert.Equal("wal", command.ExecuteScalar() as string);
        }

        var existingData = Path.Combine(root.Path, "existing");
        Directory.CreateDirectory(existingData);
        var marker = Path.Combine(existingData, "marker.txt");
        File.WriteAllText(marker, "keep");
        var existingDatabase = Path.Combine(existingData, "operations.db");
        var existingStore = new OperationsStore(existingDatabase);

        Assert.True(File.Exists(existingDatabase));
        Assert.Equal(Path.GetFullPath(existingDatabase), existingStore.DatabasePath);
        Assert.Equal("keep", File.ReadAllText(marker));
    }

    [Fact]
    public void Store_migrations_are_idempotent_and_reopen_without_losing_data()
    {
        using var root = new TempDirectory();
        var database = Path.Combine(root.Path, "data", "operations.db");
        var store = new OperationsStore(database);
        var createdAt = DateTimeOffset.UtcNow;
        store.SaveIdempotency(new OperationsIdempotencyRecord(
            "org_a",
            "key-1",
            "fingerprint-a",
            201,
            "application/json",
            "/api/operations/op_1",
            "{\"operationId\":\"op_1\"}",
            "op_1",
            createdAt));

        store.Initialize();
        var reopened = new OperationsStore(database);
        reopened.Initialize();

        var migrations = reopened.AppliedMigrations();
        Assert.Equal(14, migrations.Count);
        Assert.Equal(1, migrations[0].Version);
        Assert.Equal("operations_foundation", migrations[0].Name);
        Assert.Equal(2, migrations[1].Version);
        Assert.Equal("operations_definitions_and_core", migrations[1].Name);
        Assert.Equal(3, migrations[2].Version);
        Assert.Equal("operations_teams_queues_work_items", migrations[2].Name);
        Assert.Equal(4, migrations[3].Version);
        Assert.Equal("operations_views_and_timeline_indexes", migrations[3].Name);
        Assert.Equal(5, migrations[4].Version);
        Assert.Equal("operations_resource_links_and_versions", migrations[4].Name);
        Assert.Equal(6, migrations[5].Version);
        Assert.Equal("operations_run_outbox_and_observations", migrations[5].Name);
        Assert.Equal(7, migrations[6].Version);
        Assert.Equal("operations_business_events", migrations[6].Name);
        Assert.Equal(8, migrations[7].Version);
        Assert.Equal("operations_rules_and_triggers", migrations[7].Name);
        Assert.Equal(9, migrations[8].Version);
        Assert.Equal("operations_automation_identity_and_rule_runs", migrations[8].Name);
        Assert.Equal(10, migrations[9].Version);
        Assert.Equal("operations_time_triggers", migrations[9].Name);
        Assert.Equal(11, migrations[10].Version);
        Assert.Equal("operations_calendars_and_risk", migrations[10].Name);
        Assert.Equal(12, migrations[11].Version);
        Assert.Equal("operations_resources_and_reservations", migrations[11].Name);
        Assert.Equal(13, migrations[12].Version);
        Assert.Equal("operations_integrations", migrations[12].Name);
        Assert.Equal(14, migrations[13].Version);
        Assert.Equal("operations_saved_views", migrations[13].Name);
        using (var connection = new SqliteConnection($"Data Source={database}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM schema_migrations;";
            Assert.Equal(14L, (long)command.ExecuteScalar()!);
        }

        Assert.True(reopened.TryGetIdempotency("org_a", "key-1", out var record));
        Assert.Equal("op_1", record.ResourceId);
        Assert.Equal("fingerprint-a", record.RequestFingerprint);
        Assert.Equal(201, record.ResponseStatus);
        Assert.Equal(createdAt, record.CreatedAt);
    }

    [Fact]
    public void Store_idempotency_keys_are_scoped_by_organization()
    {
        using var root = new TempDirectory();
        var store = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        var now = DateTimeOffset.UtcNow;
        var organizationA = new OperationsIdempotencyRecord(
            "org_a",
            "same-key",
            "fingerprint-a",
            201,
            "application/json",
            null,
            "{\"operationId\":\"op_a\"}",
            "op_a",
            now);
        store.SaveIdempotency(organizationA);

        Assert.True(store.TryGetIdempotency("org_a", "same-key", out var loadedA));
        Assert.Equal("fingerprint-a", loadedA.RequestFingerprint);
        Assert.False(store.TryGetIdempotency("org_b", "same-key", out _));

        var organizationB = organizationA with
        {
            OrganizationId = "org_b",
            RequestFingerprint = "fingerprint-b",
            ResponseBody = "{\"operationId\":\"op_b\"}",
            ResourceId = "op_b",
        };
        store.SaveIdempotency(organizationB);

        Assert.True(store.TryGetIdempotency("org_a", "same-key", out loadedA));
        Assert.Equal("fingerprint-a", loadedA.RequestFingerprint);
        Assert.Equal("op_a", loadedA.ResourceId);
        Assert.True(store.TryGetIdempotency("org_b", "same-key", out var loadedB));
        Assert.Equal("fingerprint-b", loadedB.RequestFingerprint);
        Assert.Equal("op_b", loadedB.ResourceId);

        Assert.Equal(1, store.PurgeIdempotencyBefore("org_a", now.AddDays(1)));
        Assert.False(store.TryGetIdempotency("org_a", "same-key", out _));
        Assert.True(store.TryGetIdempotency("org_b", "same-key", out _));
    }

    [Fact]
    public void Permissions_are_exactly_the_approved_phase_one_and_phase_three_names()
    {
        var actual = RbacPermissions.All
            .Where(permission => permission.StartsWith("operations.", StringComparison.Ordinal))
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();
        var expected = ApprovedOperationsPermissions
            .OrderBy(permission => permission, StringComparer.Ordinal)
            .ToArray();
        Assert.Equal(expected, actual);
        Assert.Contains(RbacPermissions.OperationsIntegrationsManage, RbacPermissions.All);

        Assert.Contains(RbacPermissions.OperationsWorkWrite, RbacPermissions.ProjectScoped);
        Assert.DoesNotContain(
            RbacPermissions.OperationsWorkWrite,
            RbacPermissions.OrganizationScoped);
        foreach (var organizationScoped in new[]
                 {
                     RbacPermissions.OperationsRead,
                     RbacPermissions.OperationsWrite,
                     RbacPermissions.OperationsWorkAssign,
                     RbacPermissions.OperationsDecisionReview,
                     RbacPermissions.OperationsDefinitionsRead,
                     RbacPermissions.OperationsDefinitionsManage,
                     RbacPermissions.OperationsRulesRead,
                     RbacPermissions.OperationsRulesManage,
                     RbacPermissions.OperationsResourcesManage,
                     RbacPermissions.OperationsReservationsWrite,
                 })
        {
            Assert.Contains(organizationScoped, RbacPermissions.OrganizationScoped);
            Assert.DoesNotContain(organizationScoped, RbacPermissions.ProjectScoped);
        }
    }

    [Fact]
    public void Built_in_roles_allow_and_deny_the_operations_permissions()
    {
        foreach (var role in RbacRoles.All)
        {
            Assert.Contains(
                RbacPermissions.OperationsRead,
                RbacCatalog.PermissionsForRole(role));
        }

        foreach (var role in new[]
                 {
                     RbacRoles.Owner,
                     RbacRoles.Administrator,
                     RbacRoles.Manager,
                 })
        {
            var permissions = RbacCatalog.PermissionsForRole(role);
            Assert.Contains(RbacPermissions.OperationsWrite, permissions);
            Assert.Contains(RbacPermissions.OperationsWorkWrite, permissions);
            Assert.Contains(RbacPermissions.OperationsWorkAssign, permissions);
            Assert.Contains(RbacPermissions.OperationsDecisionReview, permissions);
            Assert.Contains(RbacPermissions.OperationsDefinitionsRead, permissions);
            Assert.Contains(RbacPermissions.OperationsResourcesManage, permissions);
            Assert.Contains(RbacPermissions.OperationsReservationsWrite, permissions);
        }

        foreach (var role in new[] { RbacRoles.Owner, RbacRoles.Administrator })
        {
            Assert.Contains(
                RbacPermissions.OperationsDefinitionsManage,
                RbacCatalog.PermissionsForRole(role));
        }

        Assert.DoesNotContain(
            RbacPermissions.OperationsDefinitionsManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Manager));
        Assert.DoesNotContain(
            RbacPermissions.OperationsDefinitionsRead,
            RbacCatalog.PermissionsForRole(RbacRoles.Contributor));

        var contributor = RbacCatalog.PermissionsForRole(RbacRoles.Contributor);
        Assert.Contains(RbacPermissions.OperationsRead, contributor);
        Assert.Contains(RbacPermissions.OperationsWorkWrite, contributor);
        foreach (var denied in new[]
                 {
                     RbacPermissions.OperationsWrite,
                     RbacPermissions.OperationsWorkAssign,
                     RbacPermissions.OperationsDecisionReview,
                     RbacPermissions.OperationsDefinitionsRead,
                     RbacPermissions.OperationsDefinitionsManage,
                     RbacPermissions.OperationsResourcesManage,
                     RbacPermissions.OperationsReservationsWrite,
                 })
        {
            Assert.DoesNotContain(denied, contributor);
        }

        var viewer = RbacCatalog.PermissionsForRole(RbacRoles.Viewer);
        Assert.Contains(RbacPermissions.OperationsRead, viewer);
        foreach (var denied in new[]
                 {
                     RbacPermissions.OperationsWrite,
                     RbacPermissions.OperationsWorkWrite,
                     RbacPermissions.OperationsWorkAssign,
                     RbacPermissions.OperationsDecisionReview,
                     RbacPermissions.OperationsDefinitionsRead,
                     RbacPermissions.OperationsDefinitionsManage,
                     RbacPermissions.OperationsResourcesManage,
                     RbacPermissions.OperationsReservationsWrite,
                 })
        {
            Assert.DoesNotContain(denied, viewer);
        }
    }

    [Fact]
    public void Credential_scopes_narrow_operations_permissions_without_widening_agent_scope()
    {
        var read = RbacCatalog.PermissionsForScopes(["read"]);
        Assert.Contains(RbacPermissions.OperationsRead, read);
        Assert.Contains(RbacPermissions.OperationsDefinitionsRead, read);
        foreach (var denied in new[]
                 {
                     RbacPermissions.OperationsWrite,
                     RbacPermissions.OperationsWorkWrite,
                     RbacPermissions.OperationsWorkAssign,
                     RbacPermissions.OperationsDecisionReview,
                     RbacPermissions.OperationsDefinitionsManage,
                 })
        {
            Assert.DoesNotContain(denied, read);
        }

        var agent = RbacCatalog.PermissionsForScopes(["agent"]);
        Assert.True(new HashSet<string>(StringComparer.Ordinal)
        {
            RbacPermissions.WorkflowRead,
            RbacPermissions.WorkflowExecute,
            RbacPermissions.ProjectRead,
            RbacPermissions.ArtifactRead,
            RbacPermissions.ReportingRead,
        }.SetEquals(agent));
        foreach (var permission in ApprovedOperationsPermissions)
        {
            Assert.DoesNotContain(permission, agent);
            Assert.DoesNotContain(permission, RbacCatalog.PermissionsForScopes(["run"]));
            Assert.DoesNotContain(permission, RbacCatalog.PermissionsForScopes(["approve"]));
        }

        var combined = RbacCatalog.PermissionsForScopes(["read", "agent"]);
        foreach (var denied in new[]
                 {
                     RbacPermissions.OperationsWrite,
                     RbacPermissions.OperationsWorkWrite,
                     RbacPermissions.OperationsWorkAssign,
                     RbacPermissions.OperationsDecisionReview,
                     RbacPermissions.OperationsDefinitionsManage,
                 })
        {
            Assert.DoesNotContain(denied, combined);
        }

        var admin = RbacCatalog.PermissionsForScopes(["admin"]);
        foreach (var permission in ApprovedOperationsPermissions)
        {
            Assert.Contains(permission, admin);
        }

        Assert.Contains(
            RbacPermissions.OperationsRulesRead,
            RbacCatalog.PermissionsForScopes(["read"]));
        foreach (var permission in new[]
                 {
                     RbacPermissions.OperationsRulesRead,
                     RbacPermissions.OperationsRulesManage,
                     RbacPermissions.OperationsResourcesManage,
                     RbacPermissions.OperationsReservationsWrite,
                 })
        {
            foreach (var scope in new[] { "run", "agent", "approve" })
            {
                Assert.DoesNotContain(
                    permission, RbacCatalog.PermissionsForScopes([scope]));
            }
        }

        Assert.DoesNotContain(
            RbacPermissions.OperationsRulesManage,
            RbacCatalog.PermissionsForScopes(["read"]));
    }

    [Fact]
    public void Route_policy_maps_operations_routes_to_approved_permissions_and_human_only_decisions()
    {
        foreach (var (method, pattern, permission, humanOnly) in new[]
                 {
                     ("GET", "/api/operations", RbacPermissions.OperationsRead, false),
                     ("POST", "/api/operations", RbacPermissions.OperationsWrite, false),
                     ("GET", "/api/operations/{operationId}", RbacPermissions.OperationsRead, false),
                     ("PATCH", "/api/operations/{operationId}", RbacPermissions.OperationsWrite, false),
                     ("POST", "/api/operations/{operationId}/close",
                         RbacPermissions.OperationsWrite, false),
                     ("POST", "/api/operations/{operationId}/cancel",
                         RbacPermissions.OperationsWrite, false),
                     ("GET", "/api/operations/timeline", RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/today", RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/overdue", RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/views/at-risk",
                         RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/views/bottlenecks",
                         RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/organization-time-zone",
                         RbacPermissions.OperationsRead, false),
                     ("PUT", "/api/operations/organization-time-zone",
                         RbacPermissions.OperationsResourcesManage, true),
                     ("GET", "/api/operations/calendars",
                         RbacPermissions.OperationsRead, false),
                     ("POST", "/api/operations/calendars",
                         RbacPermissions.OperationsResourcesManage, true),
                     ("GET", "/api/operations/calendars/{calendarId}",
                         RbacPermissions.OperationsRead, false),
                     ("PATCH", "/api/operations/calendars/{calendarId}",
                         RbacPermissions.OperationsResourcesManage, true),
                     ("DELETE", "/api/operations/calendars/{calendarId}",
                         RbacPermissions.OperationsResourcesManage, true),
                     ("GET", "/api/operations/resource-types",
                         RbacPermissions.OperationsRead, false),
                     ("POST", "/api/operations/resource-types",
                         RbacPermissions.OperationsResourcesManage, true),
                     ("GET", "/api/operations/resource-types/{resourceTypeId}",
                         RbacPermissions.OperationsRead, false),
                     ("PATCH", "/api/operations/resource-types/{resourceTypeId}",
                         RbacPermissions.OperationsResourcesManage, true),
                     ("DELETE", "/api/operations/resource-types/{resourceTypeId}",
                         RbacPermissions.OperationsResourcesManage, true),
                     ("GET", "/api/operations/resources",
                         RbacPermissions.OperationsRead, false),
                     ("POST", "/api/operations/resources",
                         RbacPermissions.OperationsResourcesManage, true),
                     ("GET", "/api/operations/resources/{resourceId}",
                         RbacPermissions.OperationsRead, false),
                     ("PATCH", "/api/operations/resources/{resourceId}",
                         RbacPermissions.OperationsResourcesManage, true),
                     ("DELETE", "/api/operations/resources/{resourceId}",
                         RbacPermissions.OperationsResourcesManage, true),
                     ("GET", "/api/operations/resources/{resourceId}/availability",
                         RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/resources/{resourceId}/alternatives",
                         RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/reservations",
                         RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/reservations/{reservationSetId}",
                         RbacPermissions.OperationsRead, false),
                     ("POST", "/api/operations/reservations",
                         RbacPermissions.OperationsReservationsWrite, false),
                     ("POST", "/api/operations/reservations/{reservationSetId}/confirm",
                         RbacPermissions.OperationsReservationsWrite, false),
                     ("POST", "/api/operations/reservations/{reservationSetId}/move",
                         RbacPermissions.OperationsReservationsWrite, false),
                     ("POST", "/api/operations/reservations/{reservationSetId}/cancel",
                         RbacPermissions.OperationsReservationsWrite, false),
                     ("POST", "/api/operations/reservations/{reservationSetId}/fulfill",
                         RbacPermissions.OperationsReservationsWrite, false),
                     ("POST", "/api/operations/reservations/{reservationSetId}/mark-no-show",
                         RbacPermissions.OperationsReservationsWrite, false),
                     ("GET", "/api/operations/risk-policy",
                         RbacPermissions.OperationsRead, false),
                     ("PUT", "/api/operations/risk-policy",
                         RbacPermissions.OperationsRulesManage, true),
                     ("GET", "/api/operations/decisions", RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/{operationId}/timeline",
                         RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/operation-types",
                         RbacPermissions.OperationsDefinitionsRead, true),
                     ("POST", "/api/operations/operation-types",
                         RbacPermissions.OperationsDefinitionsManage, true),
                     ("GET", "/api/operations/record-types",
                         RbacPermissions.OperationsDefinitionsRead, true),
                     ("POST", "/api/operations/work-items",
                         RbacPermissions.OperationsWorkWrite, false),
                     ("POST", "/api/operations/work-items/{workItemId}/assign",
                         RbacPermissions.OperationsWorkAssign, false),
                     ("POST", "/api/operations/work-items/{workItemId}/decision",
                         RbacPermissions.OperationsDecisionReview, true),
                     ("GET", "/api/operations/queues", RbacPermissions.OperationsRead, false),
                     ("POST", "/api/operations/queues",
                         RbacPermissions.OperationsWorkAssign, false),
                     ("GET", "/api/operations/teams", RbacPermissions.OperationsRead, false),
                     ("POST", "/api/operations/teams",
                         RbacPermissions.OperationsWorkAssign, false),
                     ("PATCH", "/api/operations/teams/{teamId}",
                         RbacPermissions.OperationsWorkAssign, false),
                     ("DELETE", "/api/operations/teams/{teamId}",
                         RbacPermissions.OperationsWorkAssign, false),
                     ("GET", "/api/operations/work-items", RbacPermissions.OperationsRead, false),
                     ("PATCH", "/api/operations/work-items/{workItemId}",
                         RbacPermissions.OperationsWorkWrite, false),
                     ("POST", "/api/operations/work-items/{workItemId}/transition",
                         RbacPermissions.OperationsWorkWrite, false),
                     ("POST", "/api/operations/work-items/{workItemId}/reassign",
                         RbacPermissions.OperationsWorkAssign, false),
                     ("POST", "/api/operations/work-items/{workItemId}/complete",
                         RbacPermissions.OperationsWorkWrite, false),
                     ("POST", "/api/operations/work-items/{workItemId}/cancel",
                         RbacPermissions.OperationsWorkWrite, false),
                     ("GET", "/api/operations/work-items/{workItemId}/events",
                         RbacPermissions.OperationsRead, false),
                     ("GET", "/api/operations/work-items/{workItemId}/dependencies",
                         RbacPermissions.OperationsRead, false),
                     ("POST", "/api/operations/work-items/{workItemId}/dependencies",
                         RbacPermissions.OperationsWorkWrite, false),
                     ("DELETE", "/api/operations/work-items/{workItemId}/dependencies/{dependsOnWorkItemId}",
                         RbacPermissions.OperationsWorkWrite, false),
                     ("GET", "/api/operations/work-items/{workItemId}/decisions",
                         RbacPermissions.OperationsRead, false),
                 })
        {
            Assert.True(
                RbacRoutePolicy.TryGetRequirement(method, pattern, out var requirement),
                $"{method} {pattern}");
            Assert.Equal(permission, requirement.Permission);
            Assert.Equal(RbacScopeKind.AnyOrganization, requirement.Kind);
            Assert.Equal(humanOnly, requirement.HumanOnly);
            Assert.Contains(requirement.Permission, ApprovedOperationsPermissions);
        }
    }

    [Fact]
    public void Scope_resolution_uses_active_or_bound_organization_and_enforces_roles()
    {
        using var root = new TempDirectory();
        var security = new SecurityStore(Path.Combine(root.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(root.Path, "runs.db"));
        var rbac = new RbacService(security, projects);

        var ownerA = security.CreateUserAccount("Owner A", "owner-a", "salt", "hash");
        var ownerB = security.CreateUserAccount("Owner B", "owner-b", "salt", "hash");
        var contributor = security.CreateUserAccount(
            "Contributor A",
            "contributor-a",
            "salt",
            "hash");
        var organizationA = security.CreateOrganization("Org A", null, ownerA.UserId);
        var organizationB = security.CreateOrganization("Org B", null, ownerB.UserId);
        security.SetUserActiveOrganization(ownerA.UserId, organizationA.OrganizationId);
        security.SetUserActiveOrganization(ownerB.UserId, organizationB.OrganizationId);
        security.SetUserActiveOrganization(contributor.UserId, organizationA.OrganizationId);
        security.SetOrganizationMemberRoles(
            organizationA.OrganizationId,
            contributor.UserId,
            [RbacRoles.Contributor],
            ownerA.UserId);
        var project = projects.CreateInOrganization(
            "Project A",
            null,
            null,
            ownerA.UserId,
            organizationA.OrganizationId);
        security.SetOrganizationMemberRoles(
            organizationA.OrganizationId,
            contributor.UserId,
            [RbacRoles.Viewer],
            ownerA.UserId);
        security.SetProjectRoleAssignments(
            organizationA.OrganizationId,
            project.ProjectId,
            RbacPrincipal.UserType,
            contributor.UserId,
            [RbacRoles.Contributor],
            ownerA.UserId);
        var service = security.CreateServiceIdentity(
            organizationB.OrganizationId,
            "Bound service",
            null,
            [RbacRoles.Manager],
            ownerB.UserId,
            "tok_service",
            "sf_test",
            "hash-service",
            ["read"],
            null);

        var ownerContext = ContextForHuman(ownerA, "owner");
        Assert.True(
            OperationsEndpointSupport.TryResolveScope(
                ownerContext,
                rbac,
                RbacPermissions.OperationsWrite,
                out var ownerScope,
                out var ownerError),
            ownerError?.ToString());
        Assert.Equal(organizationA.OrganizationId, ownerScope.OrganizationId);
        Assert.Null(ownerError);
        Assert.Equal(ownerA.UserId, ownerScope.Principal.Id);

        var contributorContext = ContextForHuman(contributor, "device");
        Assert.True(
            OperationsEndpointSupport.TryResolveScope(
                contributorContext,
                rbac,
                RbacPermissions.OperationsWorkWrite,
                out var contributorScope,
                out _));
        Assert.Equal(organizationA.OrganizationId, contributorScope.OrganizationId);
        Assert.False(
            OperationsEndpointSupport.TryResolveScope(
                contributorContext,
                rbac,
                RbacPermissions.OperationsWrite,
                out _,
                out var denied));
        Assert.NotNull(denied);
        Assert.Equal(StatusCodes.Status403Forbidden, ((IStatusCodeHttpResult)denied).StatusCode);

        var serviceContext = ContextForIdentity(new AuthIdentity(
            "Bound service",
            ["read"],
            "service-token",
            null,
            null,
            PrincipalType: RbacPrincipal.ServiceType,
            ServiceIdentityId: service.ServiceIdentityId));
        Assert.True(
            OperationsEndpointSupport.TryResolveScope(
                serviceContext,
                rbac,
                RbacPermissions.OperationsRead,
                out var serviceScope,
                out _));
        Assert.Equal(organizationB.OrganizationId, serviceScope.OrganizationId);
        Assert.False(
            OperationsEndpointSupport.TryResolveScope(
                serviceContext,
                rbac,
                RbacPermissions.OperationsWrite,
                out _,
                out var serviceDenied));
        Assert.Equal(
            StatusCodes.Status403Forbidden,
            ((IStatusCodeHttpResult)serviceDenied!).StatusCode);
    }

    [Fact]
    public async Task Cross_organization_resources_and_missing_permission_return_404_or_403()
    {
        using var root = new TempDirectory();
        var operations = new OperationsStore(Path.Combine(root.Path, "operations.db"));
        operations.SaveIdempotency(new OperationsIdempotencyRecord(
            "org_a",
            "key-a",
            "fingerprint-a",
            201,
            "application/json",
            null,
            "{\"operationId\":\"op_a\"}",
            "op_a",
            DateTimeOffset.UtcNow));

        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/operations";
        context.Request.Headers["X-Request-Id"] = "trace-isolation";
        context.TraceIdentifier = "trace-isolation";
        var scopeB = new OperationsScope(
            "org_b",
            new RbacPrincipal(RbacPrincipal.UserType, "user_b"));
        Assert.False(operations.TryGetIdempotency(scopeB.OrganizationId, "key-a", out _));
        var notFound = OperationsEndpointSupport.EnsureOwned(
            context,
            scopeB,
            "org_a",
            "operation",
            "op_a");
        Assert.NotNull(notFound);
        var response = await ExecuteAsync(notFound!);
        Assert.Equal(StatusCodes.Status404NotFound, response.Status);
        Assert.Contains("application/problem+json", response.ContentType);
        using (var document = JsonDocument.Parse(response.Body))
        {
            var rootElement = document.RootElement;
            Assert.Equal("operations.not-found", rootElement.GetProperty("code").GetString());
            Assert.Equal(404, rootElement.GetProperty("status").GetInt32());
            Assert.Equal("trace-isolation", rootElement.GetProperty("traceId").GetString());
        }

        Assert.Null(OperationsEndpointSupport.EnsureOwned(
            context,
            scopeB,
            "org_b",
            "operation",
            "op_b"));

        var forbiddenContext = new DefaultHttpContext
        {
            TraceIdentifier = "trace-isolation",
        };
        var forbidden = OperationsProblems.Forbidden(forbiddenContext);
        var forbiddenResponse = await ExecuteAsync(forbidden);
        Assert.Equal(StatusCodes.Status403Forbidden, forbiddenResponse.Status);
        Assert.Contains("application/problem+json", forbiddenResponse.ContentType);

        context.Request.Headers["Idempotency-Key"] = "bad key";
        var badKey = OperationsEndpointSupport.RequireIdempotencyKey(context, out var key);
        Assert.NotNull(badKey);
        Assert.Equal(string.Empty, key);
        var badKeyResponse = await ExecuteAsync(badKey!);
        Assert.Equal(StatusCodes.Status400BadRequest, badKeyResponse.Status);
        Assert.Contains("operations.idempotency-key-required", badKeyResponse.Body);

        context.Request.Headers["Idempotency-Key"] = "valid-key";
        Assert.Null(OperationsEndpointSupport.RequireIdempotencyKey(context, out var validKey));
        Assert.Equal("valid-key", validKey);
        var fingerprint = OperationsEndpointSupport.Fingerprint(
            context.Request,
            Encoding.UTF8.GetBytes("{}"));
        Assert.Contains("POST", fingerprint);
    }

    [Fact]
    public async Task Host_start_creates_operations_database_in_empty_and_existing_data_directories()
    {
        using var root = new TempDirectory();
        var emptyData = Path.Combine(root.Path, "empty-host");
        await using (var server = await StartLocalAsync(emptyData))
        {
            using var client = server.CreateClient();
            using var health = await client.GetAsync("/api/health");
            Assert.Equal(HttpStatusCode.OK, health.StatusCode);
        }

        var emptyDatabase = Path.Combine(emptyData, "operations.db");
        Assert.True(File.Exists(emptyDatabase));
        using (var connection = new SqliteConnection($"Data Source={emptyDatabase}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "SELECT COUNT(*) FROM schema_migrations;";
            Assert.Equal(14L, (long)command.ExecuteScalar()!);
        }

        var existingData = Path.Combine(root.Path, "existing-host");
        Directory.CreateDirectory(existingData);
        var marker = Path.Combine(existingData, "marker.txt");
        await File.WriteAllTextAsync(marker, "keep");
        await using (var server = await StartLocalAsync(existingData))
        {
            using var client = server.CreateClient();
            using var info = await client.GetAsync("/api/info");
            Assert.Equal(HttpStatusCode.OK, info.StatusCode);
        }

        Assert.True(File.Exists(Path.Combine(existingData, "operations.db")));
        Assert.Equal("keep", await File.ReadAllTextAsync(marker));
    }

    private static DefaultHttpContext ContextForHuman(
        UserRecord user,
        string kind)
    {
        return ContextForIdentity(new AuthIdentity(
            user.DisplayName,
            SecurityService.AllScopes,
            kind,
            null,
            null,
            user.UserId,
            user.DisplayName));
    }

    private static DefaultHttpContext ContextForIdentity(AuthIdentity identity)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/operations";
        context.Request.Headers["X-Request-Id"] = "trace-operations";
        context.Items["storivara.identity"] = identity;
        return context;
    }

    private static async Task<(int Status, string ContentType, string Body)> ExecuteAsync(
        IResult result)
    {
        using var services = new ServiceCollection()
            .AddLogging()
            .AddOptions()
            .BuildServiceProvider();
        var context = new DefaultHttpContext
        {
            RequestServices = services,
        };
        context.Request.Headers["X-Request-Id"] = "trace-isolation";
        context.Response.Body = new MemoryStream();
        await result.ExecuteAsync(context);
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        return (
            context.Response.StatusCode,
            context.Response.ContentType ?? string.Empty,
            await reader.ReadToEndAsync());
    }

    private static Task<WebServerHandle> StartLocalAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-operations-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
