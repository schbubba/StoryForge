using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Connections;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

public sealed class OrganizationRbacTests
{
    [Fact]
    public void Built_in_role_matrix_separates_permissions_and_roles()
    {
        Assert.Equal(
            RbacPermissions.All.Count - RbacPermissions.InstallationScoped.Count,
            RbacCatalog.PermissionsForRole(RbacRoles.Owner).Count);
        Assert.DoesNotContain(
            RbacPermissions.OrganizationOwnershipTransfer,
            RbacCatalog.PermissionsForRole(RbacRoles.Administrator));
        Assert.DoesNotContain(
            RbacPermissions.InstallationManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Owner));
        Assert.DoesNotContain(
            RbacPermissions.AuthManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Administrator));
        Assert.DoesNotContain(
            RbacPermissions.AuditRead,
            RbacCatalog.PermissionsForRole(RbacRoles.Administrator));
        Assert.DoesNotContain(
            RbacPermissions.OrganizationCreate,
            RbacPermissions.InstallationScoped);
        Assert.Contains(
            RbacPermissions.OrganizationRemove,
            RbacCatalog.PermissionsForRole(RbacRoles.Owner));
        Assert.DoesNotContain(
            RbacPermissions.OrganizationRemove,
            RbacCatalog.PermissionsForRole(RbacRoles.Administrator));
        Assert.Contains(
            RbacPermissions.OrganizationCreate,
            RbacCatalog.PermissionsForRole(RbacRoles.Viewer));
        Assert.Contains(
            RbacPermissions.OrganizationMembersManage,
            RbacCatalog.PermissionsForRole(RbacRoles.Administrator));
        Assert.Contains(
            RbacPermissions.WorkflowExecute,
            RbacCatalog.PermissionsForRole(RbacRoles.Contributor));
        Assert.Contains(
            RbacPermissions.ApprovalReview,
            RbacCatalog.PermissionsForRole(RbacRoles.Manager));
        Assert.DoesNotContain(
            RbacPermissions.WorkflowExecute,
            RbacCatalog.PermissionsForRole(RbacRoles.Viewer));
        Assert.DoesNotContain(
            RbacPermissions.ArtifactWrite,
            RbacCatalog.PermissionsForRole(RbacRoles.Viewer));
        Assert.Throws<ArgumentException>(() =>
            RbacCatalog.ValidateRoles(["superuser"], requireAtLeastOne: true));
    }

    [Fact]
    public void Migration_adds_organization_and_credential_columns_to_legacy_database()
    {
        using var data = new TempDirectory();
        var appDb = Path.Combine(data.Path, "app.db");
        using (var connection = new SqliteConnection($"Data Source={appDb}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE organizations (
                    organization_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    owner_user_id TEXT NOT NULL,
                    status TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE TABLE sessions (
                    id_hash TEXT PRIMARY KEY,
                    actor TEXT NOT NULL,
                    scopes TEXT NOT NULL,
                    csrf_hash TEXT NULL,
                    kind TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    revoked_at TEXT NULL
                );
                CREATE TABLE api_tokens (
                    token_id TEXT PRIMARY KEY,
                    name TEXT NOT NULL,
                    prefix TEXT NOT NULL,
                    hash TEXT NOT NULL UNIQUE,
                    scopes TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NULL,
                    last_used_at TEXT NULL,
                    revoked_at TEXT NULL,
                    user_id TEXT NULL
                );
                CREATE TABLE pairing_codes (
                    code_hash TEXT PRIMARY KEY,
                    scopes TEXT NOT NULL,
                    device_name TEXT NOT NULL,
                    created_at TEXT NOT NULL,
                    expires_at TEXT NOT NULL,
                    used_at TEXT NULL,
                    user_id TEXT NULL
                );
                INSERT INTO organizations (
                    organization_id, name, owner_user_id, status, created_at, updated_at)
                VALUES ('org_legacy', 'Legacy org', 'user_legacy', 'active',
                    '2026-01-01T00:00:00.0000000+00:00',
                    '2026-01-01T00:00:00.0000000+00:00');
                """;
            command.ExecuteNonQuery();
        }

        var store = new SecurityStore(appDb);
        var legacy = Assert.Single(
            store.ListOrganizations(),
            organization => organization.OrganizationId == "org_legacy");
        Assert.Null(legacy.Description);
        Assert.Contains(
            RbacRoles.Owner,
            store.GetActiveOrganizationRoles(
                "org_legacy",
                RbacPrincipal.UserType,
                "user_legacy"));
        Assert.Contains(
            store.ListOrganizations(),
            organization => organization.OrganizationId == OrganizationIds.LocalOrganization);

        using (var connection = new SqliteConnection($"Data Source={appDb}"))
        {
            connection.Open();
            foreach (var (table, column) in new[]
            {
                ("organizations", "description"),
                ("sessions", "organization_id"),
                ("api_tokens", "organization_id"),
                ("pairing_codes", "organization_id"),
            })
            {
                using var command = connection.CreateCommand();
                command.CommandText = $"PRAGMA table_info({table});";
                using var reader = command.ExecuteReader();
                var columns = new List<string>();
                while (reader.Read())
                {
                    columns.Add(reader.GetString(1));
                }

                Assert.Contains(column, columns);
            }
        }

        var reopened = new SecurityStore(appDb);
        Assert.Single(
            reopened.ListOrganizations(),
            organization => organization.OrganizationId == "org_legacy");
    }

    [Fact]
    public void Migration_is_idempotent_and_preserves_legacy_projects()
    {
        using var data = new TempDirectory();
        var appDb = Path.Combine(data.Path, "app.db");
        var runsDb = Path.Combine(data.Path, "runs.db");

        var first = new SecurityStore(appDb);
        var organization = first.GetOrganization(OrganizationIds.LocalOrganization);
        Assert.NotNull(organization);
        Assert.Equal(UserIds.LocalOwner, organization!.OwnerUserId);
        Assert.Contains(
            RbacRoles.Owner,
            first.GetActiveOrganizationRoles(
                OrganizationIds.LocalOrganization,
                RbacPrincipal.UserType,
                UserIds.LocalOwner));
        var assignmentCount = first
            .GetAllActiveAssignmentsForPrincipal(
                RbacPrincipal.UserType,
                UserIds.LocalOwner)
            .Count;

        var second = new SecurityStore(appDb);
        Assert.Equal(
            assignmentCount,
            second.GetAllActiveAssignmentsForPrincipal(
                RbacPrincipal.UserType,
                UserIds.LocalOwner).Count);
        Assert.Single(second.ListOrganizations());

        var projects = new ProjectStore(runsDb);
        var project = projects.Create("Legacy project", null, null, "user_legacy");
        using (var connection = new SqliteConnection($"Data Source={runsDb}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE projects SET organization_id = NULL WHERE project_id = $id;";
            command.Parameters.AddWithValue("$id", project.ProjectId);
            command.ExecuteNonQuery();
        }

        var reopened = new ProjectStore(runsDb);
        var migrated = reopened.Get(project.ProjectId);
        Assert.NotNull(migrated);
        Assert.Equal(OrganizationIds.LocalOrganization, migrated!.OrganizationId);
        Assert.Equal("user_legacy", migrated.OwnerUserId);
    }

    [Fact]
    public async Task Organization_roles_project_roles_and_cross_organization_isolation()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");

        var project = await CreateProjectAsync(owner, ownerCsrf, "Org one project");
        var viewer = await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "viewer1",
            "viewer-pass-12345",
            ["viewer"]);
        var viewerId = viewer.GetProperty("userId").GetString()!;

        using var viewerClient = Client(server);
        var (_, viewerCsrf) = await LoginAsync(viewerClient, "viewer1", "viewer-pass-12345");
        using var viewerMe = await viewerClient.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, viewerMe.StatusCode);
        using (var meJson = JsonDocument.Parse(await viewerMe.Content.ReadAsStringAsync()))
        {
            var permissions = meJson.RootElement.GetProperty("permissions")
                .EnumerateArray().Select(item => item.GetString()).ToArray();
            Assert.Contains(RbacPermissions.ProjectRead, permissions);
            Assert.DoesNotContain(RbacPermissions.WorkflowExecute, permissions);
            Assert.Equal(
                "human",
                meJson.RootElement.GetProperty("principalType").GetString());
        }

        using var viewerRead = await viewerClient.GetAsync($"/api/projects/{project}");
        Assert.Equal(HttpStatusCode.OK, viewerRead.StatusCode);
        using var viewerProjectRuns = await viewerClient.GetAsync(
            $"/api/projects/{project}/runs");
        Assert.Equal(HttpStatusCode.OK, viewerProjectRuns.StatusCode);
        using var viewerPatch = await SendAsync(
            viewerClient,
            HttpMethod.Patch,
            $"/api/projects/{project}",
            new { name = "Denied" },
            viewerCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, viewerPatch.StatusCode);
        using var viewerRun = await SendAsync(
            viewerClient,
            HttpMethod.Post,
            "/api/runs",
            new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId = project,
                inputs = new { brief = new { title = "One" }, context = new { } },
            },
            viewerCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, viewerRun.StatusCode);

        // Additive project role: Viewer at organization scope plus Manager at
        // project scope can update the project.
        using var assignManager = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/projects/{project}/members/{viewerId}",
            new { roles = new[] { "manager" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, assignManager.StatusCode);
        using var viewerPatchAllowed = await SendAsync(
            viewerClient,
            HttpMethod.Patch,
            $"/api/projects/{project}",
            new { name = "Updated by project manager" },
            viewerCsrf);
        Assert.Equal(HttpStatusCode.OK, viewerPatchAllowed.StatusCode);

        // A second organization is a separate tenant boundary.
        using var createOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Second organization" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createOrg.StatusCode);
        using var orgJson = JsonDocument.Parse(await createOrg.Content.ReadAsStringAsync());
        var secondOrgId = orgJson.RootElement.GetProperty("organizationId").GetString()!;
        var outsider = await CreateUserAsync(
            owner,
            ownerCsrf,
            secondOrgId,
            "outsider1",
            "outsider-pass-12345",
            ["administrator"]);
        Assert.Equal("outsider1", outsider.GetProperty("loginName").GetString());

        using var outsiderClient = Client(server);
        var (_, outsiderCsrf) = await LoginAsync(
            outsiderClient,
            "outsider1",
            "outsider-pass-12345");
        using var outsiderList = await outsiderClient.GetAsync("/api/projects");
        Assert.Equal(HttpStatusCode.OK, outsiderList.StatusCode);
        using (var listJson = JsonDocument.Parse(await outsiderList.Content.ReadAsStringAsync()))
        {
            Assert.Equal(0, listJson.RootElement.GetArrayLength());
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await outsiderClient.GetAsync($"/api/projects/{project}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await outsiderClient.GetAsync(
                $"/api/runs?projectId={project}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await outsiderClient.GetAsync(
                $"/api/projects/{project}/runs")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await outsiderClient.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}")).StatusCode);
        using var outsiderRun = await SendAsync(
            outsiderClient,
            HttpMethod.Post,
            "/api/runs",
            new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId = project,
                inputs = new { brief = new { title = "One" }, context = new { } },
            },
            outsiderCsrf);
        Assert.Equal(HttpStatusCode.NotFound, outsiderRun.StatusCode);

        using var deniedAudit = await owner.GetAsync(
            "/api/audit/events?eventType=authorization.request.denied");
        Assert.Equal(HttpStatusCode.OK, deniedAudit.StatusCode);
        using var deniedJson = JsonDocument.Parse(
            await deniedAudit.Content.ReadAsStringAsync());
        var deniedItems = deniedJson.RootElement.GetProperty("items");
        Assert.True(deniedItems.GetArrayLength() > 0);
        Assert.Contains(
            deniedItems.EnumerateArray(),
            item => item.GetProperty("actor").GetProperty("type").GetString() == "human");
    }

    [Fact]
    public async Task Installation_authority_is_not_granted_by_organization_or_project_roles()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var project = await CreateProjectAsync(owner, ownerCsrf, "Admin boundary project");
        var admin = await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "orgadmin1",
            "orgadmin-pass-12345",
            ["administrator"]);
        var adminId = admin.GetProperty("userId").GetString()!;

        using var adminClient = Client(server);
        var (_, adminCsrf) = await LoginAsync(
            adminClient,
            "orgadmin1",
            "orgadmin-pass-12345");

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await adminClient.GetAsync("/api/settings")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await adminClient.GetAsync("/api/auth/devices")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await adminClient.GetAsync("/api/auth/tokens")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await adminClient.GetAsync("/api/audit/events")).StatusCode);
        using var adminCreateOrg = await SendAsync(
            adminClient,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Self service organization" },
            adminCsrf);
        Assert.Equal(HttpStatusCode.Created, adminCreateOrg.StatusCode);
        using var adminOrgJson = JsonDocument.Parse(
            await adminCreateOrg.Content.ReadAsStringAsync());
        Assert.Equal(
            adminId,
            adminOrgJson.RootElement.GetProperty("ownerUserId").GetString());
        Assert.True(adminOrgJson.RootElement.GetProperty("isActive").GetBoolean());
        using var adminRemoveLocal = await SendAsync(
            adminClient,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/remove",
            null,
            adminCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, adminRemoveLocal.StatusCode);
        using var adminPatchOrg = await SendAsync(
            adminClient,
            HttpMethod.Patch,
            $"/api/organizations/{OrganizationIds.LocalOrganization}",
            new { name = "Renamed" },
            adminCsrf);
        Assert.Equal(HttpStatusCode.OK, adminPatchOrg.StatusCode);

        using var reservedOwner = await SendAsync(
            adminClient,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/users",
            new
            {
                displayName = "Shadow",
                loginName = "owner",
                password = "shadow-pass-12345",
                roles = new[] { "viewer" },
            },
            adminCsrf);
        Assert.Equal(HttpStatusCode.Conflict, reservedOwner.StatusCode);

        using var adminScope = await SendAsync(
            adminClient,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
            new
            {
                name = "bad-scope",
                roles = new[] { "administrator" },
                scopes = new[] { "admin" },
            },
            adminCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, adminScope.StatusCode);

        using var createService = await SendAsync(
            adminClient,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
            new
            {
                name = "org-service",
                roles = new[] { "administrator" },
                scopes = new[] { "read", "run" },
            },
            adminCsrf);
        Assert.Equal(HttpStatusCode.Created, createService.StatusCode);
        using var serviceJson = JsonDocument.Parse(
            await createService.Content.ReadAsStringAsync());
        var serviceId = serviceJson.RootElement.GetProperty("serviceIdentityId").GetString()!;
        var serviceToken = serviceJson.RootElement.GetProperty("token").GetString()!;

        using var serviceClient = Client(server);
        serviceClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", serviceToken);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.GetAsync("/api/settings")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.GetAsync("/api/audit/events")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.PostAsJsonAsync(
                "/api/organizations",
                new { name = "Service org" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.PostAsJsonAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
                new { name = "nested", roles = new[] { "viewer" } })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}/members")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.GetAsync(
                $"/api/projects/{project}/members")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.GetAsync(
                $"/api/projects/{project}/connections")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.PutAsJsonAsync(
                $"/api/projects/{project}/connections/conn-any",
                new { operations = new[] { "chat" } })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.DeleteAsync(
                $"/api/projects/{project}/connections/conn-any")).StatusCode);

        // A project-scoped Administrator cannot manage the organization or host.
        var projectAdmin = await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "projectadmin1",
            "projectadmin-pass-12345",
            ["viewer"]);
        var projectAdminId = projectAdmin.GetProperty("userId").GetString()!;
        using var assignProjectAdmin = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/projects/{project}/members/{projectAdminId}",
            new { roles = new[] { "administrator" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, assignProjectAdmin.StatusCode);
        using var projectAdminClient = Client(server);
        var (_, projectAdminCsrf) = await LoginAsync(
            projectAdminClient,
            "projectadmin1",
            "projectadmin-pass-12345");
        using var projectAdminPatchOrg = await SendAsync(
            projectAdminClient,
            HttpMethod.Patch,
            $"/api/organizations/{OrganizationIds.LocalOrganization}",
            new { name = "Not allowed" },
            projectAdminCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, projectAdminPatchOrg.StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await projectAdminClient.GetAsync("/api/settings")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await projectAdminClient.GetAsync($"/api/projects/{project}/runs")).StatusCode);
        Assert.NotEqual(adminId, serviceId);
    }

    [Fact]
    public async Task Removing_member_requires_project_ownership_transfer_and_revokes_access()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var project = await CreateProjectAsync(owner, ownerCsrf, "Owned by member");
        var member = await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "member1",
            "member-pass-12345",
            ["viewer"]);
        var memberId = member.GetProperty("userId").GetString()!;
        using var assignManager = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/projects/{project}/members/{memberId}",
            new { roles = new[] { "manager" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, assignManager.StatusCode);
        using var transfer = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/projects/{project}/transfer",
            new { newOwnerUserId = memberId, previousOwnerRole = "viewer" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, transfer.StatusCode);

        using var blockedRemove = await SendAsync(
            owner,
            HttpMethod.Delete,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/members/{memberId}",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Conflict, blockedRemove.StatusCode);

        using var transferBack = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/projects/{project}/transfer",
            new { newOwnerUserId = UserIds.LocalOwner, previousOwnerRole = "viewer" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, transferBack.StatusCode);
        using var remove = await SendAsync(
            owner,
            HttpMethod.Delete,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/members/{memberId}",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.NoContent, remove.StatusCode);

        using var memberClient = Client(server);
        var (_, memberCsrf) = await LoginAsync(
            memberClient,
            "member1",
            "member-pass-12345");
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await memberClient.GetAsync($"/api/projects/{project}")).StatusCode);

        using var reAdd = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/members",
            new { userId = memberId, roles = new[] { "viewer" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, reAdd.StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await memberClient.GetAsync($"/api/projects/{project}")).StatusCode);
        using var patchAfterReAdd = await SendAsync(
            memberClient,
            HttpMethod.Patch,
            $"/api/projects/{project}",
            new { name = "Should be denied" },
            memberCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, patchAfterReAdd.StatusCode);
    }

    [Fact]
    public async Task Member_can_leave_organization_after_transfers_and_keeps_other_memberships()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var project = await CreateProjectAsync(owner, ownerCsrf, "Owned by leaver");

        using var createSecond = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Second organization" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createSecond.StatusCode);
        string secondOrgId;
        using (var secondJson = JsonDocument.Parse(
            await createSecond.Content.ReadAsStringAsync()))
        {
            secondOrgId = secondJson.RootElement
                .GetProperty("organizationId").GetString()!;
        }

        using var switchBack = await SendAsync(
            owner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = OrganizationIds.LocalOrganization },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, switchBack.StatusCode);

        var member = await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "member1",
            "member-pass-12345",
            ["viewer"]);
        var memberId = member.GetProperty("userId").GetString()!;
        using var memberClient = Client(server);
        var (_, memberCsrf) = await LoginAsync(
            memberClient,
            "member1",
            "member-pass-12345");
        using var outsideLeave = await SendAsync(
            memberClient,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/leave",
            null,
            memberCsrf);
        Assert.Equal(HttpStatusCode.NotFound, outsideLeave.StatusCode);

        using var createService = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
            new
            {
                name = "leave-service",
                roles = new[] { "viewer" },
                scopes = new[] { "read" },
            },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createService.StatusCode);
        using var serviceJson = JsonDocument.Parse(
            await createService.Content.ReadAsStringAsync());
        var serviceToken = serviceJson.RootElement.GetProperty("token").GetString()!;
        using var serviceClient = Client(server);
        serviceClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", serviceToken);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.PostAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}/leave",
                null)).StatusCode);

        using var addToSecond = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/members",
            new { userId = memberId, roles = new[] { "viewer" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, addToSecond.StatusCode);

        using var assignManager = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/projects/{project}/members/{memberId}",
            new { roles = new[] { "manager" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, assignManager.StatusCode);
        using var transfer = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/projects/{project}/transfer",
            new { newOwnerUserId = memberId, previousOwnerRole = "viewer" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, transfer.StatusCode);

        using var ownerLeave = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/leave",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Conflict, ownerLeave.StatusCode);

        using var blockedLeave = await SendAsync(
            memberClient,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/leave",
            null,
            memberCsrf);
        Assert.Equal(HttpStatusCode.Conflict, blockedLeave.StatusCode);

        using var transferBack = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/projects/{project}/transfer",
            new { newOwnerUserId = UserIds.LocalOwner, previousOwnerRole = "viewer" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, transferBack.StatusCode);

        using var leave = await SendAsync(
            memberClient,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/leave",
            null,
            memberCsrf);
        Assert.Equal(HttpStatusCode.NoContent, leave.StatusCode);

        using (var list = await memberClient.GetAsync("/api/organizations"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var json = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            var items = json.RootElement.EnumerateArray().ToArray();
            Assert.Single(items);
            Assert.Equal(secondOrgId, items[0].GetProperty("organizationId").GetString());
            Assert.True(items[0].GetProperty("isActive").GetBoolean());
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await memberClient.GetAsync($"/api/projects/{project}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await memberClient.GetAsync($"/api/organizations/{secondOrgId}")).StatusCode);

        using var audit = await owner.GetAsync(
            "/api/audit/events?eventType=organization.member.removed");
        Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
        using var auditJson = JsonDocument.Parse(await audit.Content.ReadAsStringAsync());
        Assert.Contains(
            auditJson.RootElement.GetProperty("items").EnumerateArray(),
            item => item.GetProperty("action").GetString() == "leave_organization"
                && item.GetProperty("metadata").GetRawText()
                    .Contains(memberId, StringComparison.Ordinal));
    }

    [Fact]
    public async Task Ownership_transfer_keeps_one_owner_and_audits_the_change()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var project = await CreateProjectAsync(owner, ownerCsrf, "Transfer project");
        var successor = await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "successor1",
            "successor-pass-12345",
            ["administrator"]);
        var successorId = successor.GetProperty("userId").GetString()!;

        using var transferOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/ownership",
            new { newOwnerUserId = successorId, previousOwnerRole = "administrator" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, transferOrg.StatusCode);
        using (var orgJson = JsonDocument.Parse(await transferOrg.Content.ReadAsStringAsync()))
        {
            Assert.Equal(
                successorId,
                orgJson.RootElement.GetProperty("ownerUserId").GetString());
        }

        using var successorClient = Client(server);
        var (_, successorCsrf) = await LoginAsync(
            successorClient,
            "successor1",
            "successor-pass-12345");
        using var oldOwnerTransfer = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/ownership",
            new { newOwnerUserId = UserIds.LocalOwner },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, oldOwnerTransfer.StatusCode);

        using var removeOwner = await SendAsync(
            successorClient,
            HttpMethod.Delete,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/members/{successorId}",
            null,
            successorCsrf);
        Assert.Equal(HttpStatusCode.Conflict, removeOwner.StatusCode);

        using var transferProject = await SendAsync(
            successorClient,
            HttpMethod.Post,
            $"/api/projects/{project}/transfer",
            new { newOwnerUserId = UserIds.LocalOwner, previousOwnerRole = "viewer" },
            successorCsrf);
        Assert.Equal(HttpStatusCode.OK, transferProject.StatusCode);
        using var projectJson = JsonDocument.Parse(
            await transferProject.Content.ReadAsStringAsync());
        Assert.Equal(
            UserIds.LocalOwner,
            projectJson.RootElement.GetProperty("ownerUserId").GetString());

        using var audit = await owner.GetAsync(
            "/api/audit/events?eventType=organization.ownership.transferred");
        Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
        var auditText = await audit.Content.ReadAsStringAsync();
        Assert.Contains("organization.ownership.transferred", auditText, StringComparison.Ordinal);
        using var projectAudit = await owner.GetAsync(
            "/api/audit/events?eventType=project.ownership.transferred");
        Assert.Equal(HttpStatusCode.OK, projectAudit.StatusCode);
        Assert.Contains(
            "project.ownership.transferred",
            await projectAudit.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Service_identity_rotation_revocation_and_delegated_run_provenance()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var projectA = await CreateProjectAsync(owner, ownerCsrf, "Service project A");
        var projectB = await CreateProjectAsync(owner, ownerCsrf, "Service project B");

        using var createService = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
            new
            {
                name = "worker",
                description = "Delegated worker",
                roles = new[] { "viewer" },
                scopes = new[] { "read", "run" },
            },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createService.StatusCode);
        using var createdJson = JsonDocument.Parse(
            await createService.Content.ReadAsStringAsync());
        var serviceId = createdJson.RootElement.GetProperty("serviceIdentityId").GetString()!;
        var firstToken = createdJson.RootElement.GetProperty("token").GetString()!;
        Assert.StartsWith("sf_svc_", firstToken, StringComparison.Ordinal);

        // Project-scoped Contributor adds workflow execution on one project only.
        using var assignProject = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/projects/{projectA}/service-identities/{serviceId}",
            new { roles = new[] { "contributor" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, assignProject.StatusCode);

        using var serviceClient = Client(server);
        serviceClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", firstToken);
        Assert.Equal(
            HttpStatusCode.OK,
            (await serviceClient.GetAsync($"/api/projects/{projectA}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.GetAsync("/api/connections")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await serviceClient.PostAsJsonAsync(
                "/api/projects",
                new { name = "Not allowed" })).StatusCode);

        using var runA = await serviceClient.PostAsJsonAsync(
            "/api/runs",
            new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId = projectA,
                inputs = new { brief = new { title = "Delegated" }, context = new { } },
            });
        Assert.Equal(HttpStatusCode.Accepted, runA.StatusCode);
        using var runJson = JsonDocument.Parse(await runA.Content.ReadAsStringAsync());
        var runId = runJson.RootElement.GetProperty("runId").GetString()!;

        using var runDetail = await owner.GetAsync($"/api/runs/{runId}");
        Assert.Equal(HttpStatusCode.OK, runDetail.StatusCode);
        using (var detailJson = JsonDocument.Parse(await runDetail.Content.ReadAsStringAsync()))
        {
            Assert.Equal(
                UserIds.LocalOwner,
                detailJson.RootElement.GetProperty("initiatedByUserId").GetString());
            Assert.Equal(
                serviceId,
                detailJson.RootElement.GetProperty("executingServiceIdentityId").GetString());
        }

        using var runB = await serviceClient.PostAsJsonAsync(
            "/api/runs",
            new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId = projectB,
                inputs = new { brief = new { title = "Denied" }, context = new { } },
            });
        Assert.Equal(HttpStatusCode.Forbidden, runB.StatusCode);

        using var rotate = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities/{serviceId}/rotate",
            new { tokenName = "rotated" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, rotate.StatusCode);
        using var rotatedJson = JsonDocument.Parse(await rotate.Content.ReadAsStringAsync());
        var secondToken = rotatedJson.RootElement.GetProperty("token").GetString()!;
        Assert.NotEqual(firstToken, secondToken);

        using var oldTokenClient = Client(server);
        oldTokenClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", firstToken);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await oldTokenClient.GetAsync("/api/projects")).StatusCode);

        using var newTokenClient = Client(server);
        newTokenClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", secondToken);
        Assert.Equal(
            HttpStatusCode.OK,
            (await newTokenClient.GetAsync("/api/projects")).StatusCode);

        using var revoke = await SendAsync(
            owner,
            HttpMethod.Delete,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities/{serviceId}",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await newTokenClient.GetAsync("/api/projects")).StatusCode);

        using var audit = await owner.GetAsync(
            "/api/audit/events?eventType=service_identity.token.rotated");
        Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
        Assert.Contains(
            "service_identity.token.rotated",
            await audit.Content.ReadAsStringAsync(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Organization_admin_cannot_grant_or_list_another_users_personal_connection()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var project = await CreateProjectAsync(owner, ownerCsrf, "Connection boundary");
        await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "connadmin1",
            "connadmin-pass-12345",
            ["administrator"]);
        var member = await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "connmember1",
            "connmember-pass-12345",
            ["viewer"]);
        var memberId = member.GetProperty("userId").GetString()!;

        var now = DateTimeOffset.UtcNow;
        var connectionId = "conn-member-personal";
        var connectionStore = new ConnectionStore(Path.Combine(data.Path, "app.db"));
        connectionStore.CreateUserConnection(new ConnectionRecord(
            connectionId,
            memberId,
            "inference:openai",
            "Member personal",
            null,
            "bearer",
            "{}",
            "connection-" + connectionId,
            "active",
            now,
            now,
            null));
        connectionStore.UpsertGrant(
            project,
            connectionId,
            "inference:openai",
            ["chat"],
            memberId,
            now,
            isDefault: false);

        using var adminClient = Client(server);
        var (_, adminCsrf) = await LoginAsync(
            adminClient,
            "connadmin1",
            "connadmin-pass-12345");
        using var adminList = await adminClient.GetAsync(
            $"/api/projects/{project}/connections");
        Assert.Equal(HttpStatusCode.OK, adminList.StatusCode);
        using (var listJson = JsonDocument.Parse(await adminList.Content.ReadAsStringAsync()))
        {
            Assert.DoesNotContain(
                listJson.RootElement.GetProperty("grants").EnumerateArray(),
                grant => grant.GetProperty("connectionId").GetString() == connectionId);
        }

        using var adminGrant = await SendAsync(
            adminClient,
            HttpMethod.Put,
            $"/api/projects/{project}/connections/{connectionId}",
            new { operations = new[] { "chat" } },
            adminCsrf);
        Assert.Equal(HttpStatusCode.NotFound, adminGrant.StatusCode);
        using var adminRevoke = await SendAsync(
            adminClient,
            HttpMethod.Delete,
            $"/api/projects/{project}/connections/{connectionId}",
            null,
            adminCsrf);
        Assert.Equal(HttpStatusCode.NotFound, adminRevoke.StatusCode);

        using var memberClient = Client(server);
        await LoginAsync(memberClient, "connmember1", "connmember-pass-12345");
        using var memberList = await memberClient.GetAsync(
            $"/api/projects/{project}/connections");
        Assert.Equal(HttpStatusCode.OK, memberList.StatusCode);
        using var memberJson = JsonDocument.Parse(
            await memberList.Content.ReadAsStringAsync());
        Assert.Contains(
            memberJson.RootElement.GetProperty("grants").EnumerateArray(),
            grant => grant.GetProperty("connectionId").GetString() == connectionId);
    }

    [Fact]
    public void Project_ownership_transfer_compensates_when_role_write_fails()
    {
        using var data = new TempDirectory();
        var security = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(data.Path, "runs.db"));
        var rbac = new RbacService(security, projects);
        var project = projects.CreateInOrganization(
            "Compensation project",
            null,
            null,
            UserIds.LocalOwner,
            OrganizationIds.LocalOrganization);

        Assert.Throws<SqliteException>(() => rbac.TransferProjectOwner(
            project.ProjectId,
            "user_other",
            UserIds.LocalOwner,
            "not-a-role",
            UserIds.LocalOwner));
        Assert.Equal(
            UserIds.LocalOwner,
            projects.Get(project.ProjectId)!.OwnerUserId);
    }

    [Fact]
    public void Member_removal_rollback_restores_project_roles()
    {
        using var data = new TempDirectory();
        var security = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(data.Path, "runs.db"));
        var rbac = new RbacService(security, projects);
        var project = projects.CreateInOrganization(
            "Rollback project",
            null,
            null,
            UserIds.LocalOwner,
            OrganizationIds.LocalOrganization);
        var user = security.CreateUserAccount(
            "Rollback member",
            "rollback1",
            "salt",
            "hash");
        security.AddOrganizationMemberRoles(
            OrganizationIds.LocalOrganization,
            user.UserId,
            [RbacRoles.Viewer],
            UserIds.LocalOwner);
        security.SetProjectRoleAssignments(
            OrganizationIds.LocalOrganization,
            project.ProjectId,
            RbacPrincipal.UserType,
            user.UserId,
            [RbacRoles.Manager],
            UserIds.LocalOwner);

        var previousOrganizationRoles = security.GetActiveOrganizationRoles(
            OrganizationIds.LocalOrganization,
            RbacPrincipal.UserType,
            user.UserId);
        var previousProjectRoles = RbacEndpoints.SnapshotProjectRoles(
            rbac,
            OrganizationIds.LocalOrganization,
            user.UserId);
        security.RemoveOrganizationMember(
            OrganizationIds.LocalOrganization,
            user.UserId);
        Assert.Empty(security.GetActiveOrganizationRoles(
            OrganizationIds.LocalOrganization,
            RbacPrincipal.UserType,
            user.UserId));
        Assert.Empty(security.GetActiveProjectRoles(
            project.ProjectId,
            RbacPrincipal.UserType,
            user.UserId));

        RbacEndpoints.RestoreOrganizationMemberRoles(
            rbac,
            OrganizationIds.LocalOrganization,
            user.UserId,
            previousOrganizationRoles,
            previousProjectRoles);
        Assert.Contains(
            RbacRoles.Viewer,
            security.GetActiveOrganizationRoles(
                OrganizationIds.LocalOrganization,
                RbacPrincipal.UserType,
                user.UserId));
        Assert.Contains(
            RbacRoles.Manager,
            security.GetActiveProjectRoles(
                project.ProjectId,
                RbacPrincipal.UserType,
                user.UserId));
    }

    [Fact]
    public async Task Reset_owner_removes_additional_users_roles_organizations_and_service_credentials()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var project = string.Empty;
        var serviceToken = string.Empty;
        var ownerToken = string.Empty;
        await using (var initialServer = await StartNetworkAsync(data.Path))
        {
            using var initialOwner = Client(initialServer);
            var (_, ownerCsrf) = await LoginAsync(
                initialOwner,
                "owner",
                "correct horse battery");
            project = await CreateProjectAsync(
                initialOwner,
                ownerCsrf,
                "Reset cleanup project");
            var viewer = await CreateUserAsync(
                initialOwner,
                ownerCsrf,
                OrganizationIds.LocalOrganization,
                "viewer1",
                "viewer-pass-12345",
                ["viewer"]);
            var viewerId = viewer.GetProperty("userId").GetString()!;
            using var projectRole = await SendAsync(
                initialOwner,
                HttpMethod.Put,
                $"/api/projects/{project}/members/{viewerId}",
                new { roles = new[] { "manager" } },
                ownerCsrf);
            Assert.Equal(HttpStatusCode.OK, projectRole.StatusCode);

            var now = DateTimeOffset.UtcNow;
            var connectionId = "conn-reset-cleanup";
            var connectionStore = new ConnectionStore(Path.Combine(data.Path, "app.db"));
            connectionStore.CreateUserConnection(new ConnectionRecord(
                connectionId,
                viewerId,
                "inference:openai",
                "Reset cleanup connection",
                null,
                "bearer",
                "{}",
                "connection-" + connectionId,
                "active",
                now,
                now,
                null));
            connectionStore.UpsertGrant(
                project,
                connectionId,
                "inference:openai",
                ["chat"],
                viewerId,
                now,
                isDefault: true);
            Assert.NotNull(connectionStore.FindActiveGrant(project, connectionId));
            Assert.NotNull(connectionStore.FindDefault(project, "inference:openai"));

            using var createOrg = await SendAsync(
                initialOwner,
                HttpMethod.Post,
                "/api/organizations",
                new { name = "Second organization" },
                ownerCsrf);
            Assert.Equal(HttpStatusCode.Created, createOrg.StatusCode);
            using var orgJson = JsonDocument.Parse(
                await createOrg.Content.ReadAsStringAsync());
            var secondOrgId = orgJson.RootElement
                .GetProperty("organizationId").GetString()!;
            await CreateUserAsync(
                initialOwner,
                ownerCsrf,
                secondOrgId,
                "outsider1",
                "outsider-pass-12345",
                ["administrator"]);

            using var createService = await SendAsync(
                initialOwner,
                HttpMethod.Post,
                $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
                new
                {
                    name = "reset-worker",
                    roles = new[] { "viewer" },
                    scopes = new[] { "read" },
                },
                ownerCsrf);
            Assert.Equal(HttpStatusCode.Created, createService.StatusCode);
            using var serviceJson = JsonDocument.Parse(
                await createService.Content.ReadAsStringAsync());
            serviceToken = serviceJson.RootElement.GetProperty("token").GetString()!;

            using var tokenResponse = await SendAsync(
                initialOwner,
                HttpMethod.Post,
                "/api/auth/tokens",
                new { name = "reset-read", scopes = new[] { "read" } },
                ownerCsrf);
            Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
            using var tokenJson = JsonDocument.Parse(
                await tokenResponse.Content.ReadAsStringAsync());
            ownerToken = tokenJson.RootElement.GetProperty("token").GetString()!;

            using var pairing = await SendAsync(
                initialOwner,
                HttpMethod.Post,
                "/api/auth/pairing-codes",
                new
                {
                    scopes = new[] { "read" },
                    deviceName = "reset-tablet",
                },
                ownerCsrf);
            Assert.Equal(HttpStatusCode.OK, pairing.StatusCode);
        }

        using var output = new StringWriter();
        var code = await WebCommand.ResetOwnerAsync(
            new WebCommandOptions
            {
                Host = "127.0.0.1",
                DataDirectory = data.Path,
                ResetOwner = true,
            },
            output,
            outputRedirected: false);
        Assert.Equal(0, code);
        Assert.Contains("owner reset", output.ToString(), StringComparison.Ordinal);

        var appDb = Path.Combine(data.Path, "app.db");
        using (var connection = new SqliteConnection($"Data Source={appDb}"))
        {
            connection.Open();
            long Count(string sql)
            {
                using var command = connection.CreateCommand();
                command.CommandText = sql;
                return Convert.ToInt64(command.ExecuteScalar());
            }

            Assert.Equal(0, Count("SELECT COUNT(*) FROM owners"));
            Assert.Equal(0, Count("SELECT COUNT(*) FROM sessions"));
            Assert.Equal(0, Count("SELECT COUNT(*) FROM api_tokens"));
            Assert.Equal(0, Count("SELECT COUNT(*) FROM pairing_codes"));
            Assert.Equal(0, Count("SELECT COUNT(*) FROM user_logins"));
            Assert.Equal(0, Count("SELECT COUNT(*) FROM service_identities"));
            Assert.Equal(0, Count("SELECT COUNT(*) FROM service_identity_tokens"));
            Assert.Equal(0, Count("SELECT COUNT(*) FROM service_connections"));
            Assert.Equal(0, Count("SELECT COUNT(*) FROM project_connection_grants"));
            Assert.Equal(0, Count("SELECT COUNT(*) FROM project_connection_defaults"));
            Assert.Equal(
                1,
                Count($"SELECT COUNT(*) FROM users WHERE user_id = '{UserIds.LocalOwner}'"));
            Assert.Equal(
                0,
                Count($"SELECT COUNT(*) FROM users WHERE user_id <> '{UserIds.LocalOwner}'"));
            Assert.Equal(
                1,
                Count($"SELECT COUNT(*) FROM organizations WHERE organization_id = '{OrganizationIds.LocalOrganization}'"));
            Assert.Equal(1, Count("SELECT COUNT(*) FROM organizations"));
            Assert.Equal(
                1,
                Count($"SELECT COUNT(*) FROM role_assignments WHERE organization_id = '{OrganizationIds.LocalOrganization}' AND principal_type = 'user' AND principal_id = '{UserIds.LocalOwner}' AND role_id = 'owner' AND revoked_at IS NULL"));
            Assert.Equal(1, Count("SELECT COUNT(*) FROM role_assignments"));
        }

        await using (var local = await StartLocalAsync(data.Path))
        {
            using var client = local.CreateClient();
            Assert.False(string.IsNullOrWhiteSpace(local.SetupToken));
            var setup = await client.PostAsJsonAsync(
                "/api/auth/setup",
                new
                {
                    token = local.SetupToken,
                    name = "owner2",
                    password = "new correct horse battery",
                });
            Assert.Equal(HttpStatusCode.OK, setup.StatusCode);
        }

        await using var restartedServer = await StartNetworkAsync(data.Path);
        using var oldViewer = Client(restartedServer);
        using var viewerLogin = await oldViewer.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "viewer1", password = "viewer-pass-12345" });
        Assert.Equal(HttpStatusCode.Unauthorized, viewerLogin.StatusCode);

        using var oldService = Client(restartedServer);
        oldService.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", serviceToken);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await oldService.GetAsync($"/api/projects/{project}")).StatusCode);

        using var oldToken = Client(restartedServer);
        oldToken.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", ownerToken);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await oldToken.GetAsync($"/api/projects/{project}")).StatusCode);

        using var newOwner = Client(restartedServer);
        _ = await LoginAsync(newOwner, "owner2", "new correct horse battery");
        Assert.Equal(
            HttpStatusCode.OK,
            (await newOwner.GetAsync($"/api/projects/{project}")).StatusCode);
        using var connections = JsonDocument.Parse(
            await newOwner.GetStringAsync($"/api/projects/{project}/connections"));
        Assert.Equal(
            0,
            connections.RootElement.GetProperty("grants").GetArrayLength());
    }

    [Fact]
    public async Task Reset_owner_works_when_connection_tables_do_not_exist()
    {
        using var data = new TempDirectory();
        var appDb = Path.Combine(data.Path, "app.db");
        _ = new SecurityStore(appDb);

        using var output = new StringWriter();
        var code = await WebCommand.ResetOwnerAsync(
            new WebCommandOptions
            {
                Host = "127.0.0.1",
                DataDirectory = data.Path,
                ResetOwner = true,
            },
            output,
            outputRedirected: false);

        Assert.Equal(0, code);
        Assert.Contains("owner reset", output.ToString(), StringComparison.Ordinal);
        using var connection = new SqliteConnection($"Data Source={appDb}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'service_connections';";
        Assert.Equal(0, Convert.ToInt64(command.ExecuteScalar()));
    }

    [Fact]
    public async Task Self_service_organization_creation_active_switch_and_direct_id_isolation()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        using var ownerMe = JsonDocument.Parse(await owner.GetStringAsync("/api/auth/me"));
        var ownerId = ownerMe.RootElement.GetProperty("userId").GetString()!;
        Assert.Equal(
            OrganizationIds.LocalOrganization,
            ownerMe.RootElement.GetProperty("activeOrganizationId").GetString());
        var localProject = await CreateProjectAsync(owner, ownerCsrf, "Local project");

        using var createOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Second tenant", description = "Second organization profile" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createOrg.StatusCode);
        using var orgJson = JsonDocument.Parse(await createOrg.Content.ReadAsStringAsync());
        var secondOrgId = orgJson.RootElement.GetProperty("organizationId").GetString()!;
        Assert.NotEqual(OrganizationIds.LocalOrganization, secondOrgId);
        Assert.Equal(ownerId, orgJson.RootElement.GetProperty("ownerUserId").GetString());
        Assert.Equal(
            "Second organization profile",
            orgJson.RootElement.GetProperty("description").GetString());
        Assert.Equal("active", orgJson.RootElement.GetProperty("status").GetString());
        Assert.True(orgJson.RootElement.GetProperty("isActive").GetBoolean());

        using var clearDescription = await SendAsync(
            owner,
            HttpMethod.Patch,
            $"/api/organizations/{secondOrgId}",
            new { description = "" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, clearDescription.StatusCode);
        using (var cleared = JsonDocument.Parse(
            await clearDescription.Content.ReadAsStringAsync()))
        {
            Assert.Equal(
                JsonValueKind.Null,
                cleared.RootElement.GetProperty("description").ValueKind);
        }

        using var meAfterCreate = JsonDocument.Parse(
            await owner.GetStringAsync("/api/auth/me"));
        Assert.Equal(
            secondOrgId,
            meAfterCreate.RootElement.GetProperty("activeOrganizationId").GetString());
        var organizations = meAfterCreate.RootElement.GetProperty("organizations")
            .EnumerateArray().ToArray();
        Assert.Contains(
            organizations,
            item => item.GetProperty("organizationId").GetString() == secondOrgId
                && item.GetProperty("isActive").GetBoolean()
                && item.GetProperty("status").GetString() == "active");
        Assert.Contains(
            organizations,
            item => item.GetProperty("organizationId").GetString()
                    == OrganizationIds.LocalOrganization
                && !item.GetProperty("isActive").GetBoolean());

        var secondProject = await CreateProjectAsync(owner, ownerCsrf, "Second project");
        using (var listB = JsonDocument.Parse(
            await owner.GetStringAsync("/api/projects")))
        {
            var ids = listB.RootElement.EnumerateArray()
                .Select(item => item.GetProperty("projectId").GetString())
                .ToArray();
            Assert.Contains(secondProject, ids);
            Assert.DoesNotContain(localProject, ids);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/projects/{localProject}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync($"/api/projects/{secondProject}")).StatusCode);
        using var mismatchedCreate = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/projects",
            new { name = "Wrong tenant", organizationId = OrganizationIds.LocalOrganization },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.BadRequest, mismatchedCreate.StatusCode);

        using var switchBack = await SendAsync(
            owner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = OrganizationIds.LocalOrganization },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, switchBack.StatusCode);
        using var activeLocal = JsonDocument.Parse(
            await owner.GetStringAsync("/api/organizations/active"));
        Assert.Equal(
            OrganizationIds.LocalOrganization,
            activeLocal.RootElement.GetProperty("organizationId").GetString());
        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync($"/api/projects/{localProject}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/projects/{secondProject}")).StatusCode);
        using (var listLocal = JsonDocument.Parse(
            await owner.GetStringAsync("/api/projects")))
        {
            var ids = listLocal.RootElement.EnumerateArray()
                .Select(item => item.GetProperty("projectId").GetString())
                .ToArray();
            Assert.Contains(localProject, ids);
            Assert.DoesNotContain(secondProject, ids);
        }

        using var missingActive = await SendAsync(
            owner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = "org_missing" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.NotFound, missingActive.StatusCode);
    }

    [Fact]
    public async Task Invitations_accept_reject_revoke_duplicate_and_audit()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "invitee1",
            "invitee-pass-12345",
            ["viewer"]);
        await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "invitee2",
            "invitee-pass-12345",
            ["viewer"]);
        using var createOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Invitation tenant" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createOrg.StatusCode);
        using var orgJson = JsonDocument.Parse(await createOrg.Content.ReadAsStringAsync());
        var secondOrgId = orgJson.RootElement.GetProperty("organizationId").GetString()!;

        using var invite1 = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/invitations",
            new { loginName = "invitee1", roles = new[] { "manager", "contributor" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, invite1.StatusCode);
        using var invite1Json = JsonDocument.Parse(await invite1.Content.ReadAsStringAsync());
        var invitation1 = invite1Json.RootElement.GetProperty("invitationId").GetString()!;
        Assert.Equal("pending", invite1Json.RootElement.GetProperty("status").GetString());
        Assert.Equal(
            "invitee1",
            invite1Json.RootElement.GetProperty("invitedDisplayName").GetString());
        Assert.Equal(
            "invitee1",
            invite1Json.RootElement.GetProperty("invitedLoginName").GetString());

        using var invite2 = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/invitations",
            new { loginName = "invitee2", roles = new[] { "viewer" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, invite2.StatusCode);
        using var invite2Json = JsonDocument.Parse(await invite2.Content.ReadAsStringAsync());
        var invitation2 = invite2Json.RootElement.GetProperty("invitationId").GetString()!;

        using var duplicateInvite = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/invitations",
            new { loginName = "invitee2", roles = new[] { "viewer" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Conflict, duplicateInvite.StatusCode);

        using var invitee1 = Client(server);
        var (_, invitee1Csrf) = await LoginAsync(
            invitee1,
            "invitee1",
            "invitee-pass-12345");
        using (var pending = JsonDocument.Parse(
            await invitee1.GetStringAsync("/api/invitations")))
        {
            Assert.Equal(1, pending.RootElement.GetArrayLength());
            Assert.Equal(
                invitation1,
                pending.RootElement[0].GetProperty("invitationId").GetString());
            Assert.Equal(
                secondOrgId,
                pending.RootElement[0].GetProperty("organizationId").GetString());
        }

        using var accept = await SendAsync(
            invitee1,
            HttpMethod.Post,
            $"/api/invitations/{invitation1}/accept",
            null,
            invitee1Csrf);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);
        using (var accepted = JsonDocument.Parse(await accept.Content.ReadAsStringAsync()))
        {
            Assert.Equal("accepted", accepted.RootElement.GetProperty("status").GetString());
        }

        using (var pendingAfter = JsonDocument.Parse(
            await invitee1.GetStringAsync("/api/invitations")))
        {
            Assert.Equal(0, pendingAfter.RootElement.GetArrayLength());
        }

        using var switchToSecond = await SendAsync(
            invitee1,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = secondOrgId },
            invitee1Csrf);
        Assert.Equal(HttpStatusCode.OK, switchToSecond.StatusCode);
        using (var me = JsonDocument.Parse(await invitee1.GetStringAsync("/api/auth/me")))
        {
            Assert.Equal(
                secondOrgId,
                me.RootElement.GetProperty("activeOrganizationId").GetString());
            var tenant = me.RootElement.GetProperty("organizations")
                .EnumerateArray()
                .Single(item => item.GetProperty("organizationId").GetString() == secondOrgId);
            var roles = tenant.GetProperty("roles").EnumerateArray()
                .Select(item => item.GetString())
                .ToArray();
            Assert.Contains(RbacRoles.Manager, roles);
            Assert.Contains(RbacRoles.Contributor, roles);
        }

        using var invitee2 = Client(server);
        var (_, invitee2Csrf) = await LoginAsync(
            invitee2,
            "invitee2",
            "invitee-pass-12345");
        using (var pending = JsonDocument.Parse(
            await invitee2.GetStringAsync("/api/invitations")))
        {
            Assert.Equal(1, pending.RootElement.GetArrayLength());
            Assert.Equal(
                invitation2,
                pending.RootElement[0].GetProperty("invitationId").GetString());
        }

        using var reject = await SendAsync(
            invitee2,
            HttpMethod.Post,
            $"/api/invitations/{invitation2}/reject",
            null,
            invitee2Csrf);
        Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
        using (var rejected = JsonDocument.Parse(await reject.Content.ReadAsStringAsync()))
        {
            Assert.Equal("rejected", rejected.RootElement.GetProperty("status").GetString());
        }

        using var wrongInvitee = await SendAsync(
            invitee1,
            HttpMethod.Post,
            $"/api/invitations/{invitation2}/accept",
            null,
            invitee1Csrf);
        Assert.Equal(HttpStatusCode.NotFound, wrongInvitee.StatusCode);

        using var nonMemberList = await invitee2.GetAsync(
            $"/api/organizations/{secondOrgId}/invitations");
        Assert.Equal(HttpStatusCode.NotFound, nonMemberList.StatusCode);

        using var reInvite = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/invitations",
            new { loginName = "invitee2", roles = new[] { "viewer" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, reInvite.StatusCode);
        using var reInviteJson = JsonDocument.Parse(await reInvite.Content.ReadAsStringAsync());
        var invitation3 = reInviteJson.RootElement.GetProperty("invitationId").GetString()!;
        using var revoke = await SendAsync(
            owner,
            HttpMethod.Delete,
            $"/api/organizations/{secondOrgId}/invitations/{invitation3}",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        using (var pendingAfterRevoke = JsonDocument.Parse(
            await invitee2.GetStringAsync("/api/invitations")))
        {
            Assert.Equal(0, pendingAfterRevoke.RootElement.GetArrayLength());
        }

        using var existingMemberInvite = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/invitations",
            new { loginName = "invitee1", roles = new[] { "viewer" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Conflict, existingMemberInvite.StatusCode);

        foreach (var action in new[]
        {
            "organization.created",
            "organization.invitation.created",
            "organization.invitation.accepted",
            "organization.invitation.rejected",
            "organization.invitation.revoked",
        })
        {
            var auditText = await owner.GetStringAsync(
                $"/api/audit/events?eventType={action}");
            Assert.Contains(action, auditText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Ownership_transfer_requires_active_member_and_org_lifecycle_disables_and_removes()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "member1",
            "member-pass-12345",
            ["viewer"]);
        await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "outsider2",
            "outsider-pass-12345",
            ["viewer"]);
        using var createOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Lifecycle tenant" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createOrg.StatusCode);
        using var orgJson = JsonDocument.Parse(await createOrg.Content.ReadAsStringAsync());
        var secondOrgId = orgJson.RootElement.GetProperty("organizationId").GetString()!;
        var project = await CreateProjectAsync(owner, ownerCsrf, "Lifecycle project");

        using var localRemove = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/remove",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Conflict, localRemove.StatusCode);

        using var createService = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/service-identities",
            new
            {
                name = "lifecycle-service",
                roles = new[] { "viewer" },
                scopes = new[] { "read" },
            },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createService.StatusCode);
        using var serviceJson = JsonDocument.Parse(
            await createService.Content.ReadAsStringAsync());
        var serviceToken = serviceJson.RootElement.GetProperty("token").GetString()!;

        using var inviteMember = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/invitations",
            new { loginName = "member1", roles = new[] { "viewer" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, inviteMember.StatusCode);
        using var inviteMemberJson = JsonDocument.Parse(
            await inviteMember.Content.ReadAsStringAsync());
        var memberInviteId = inviteMemberJson.RootElement
            .GetProperty("invitationId").GetString()!;

        using var disable = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/disable",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        using (var disabled = JsonDocument.Parse(await disable.Content.ReadAsStringAsync()))
        {
            Assert.Equal("disabled", disabled.RootElement.GetProperty("status").GetString());
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/projects/{project}")).StatusCode);
        using var serviceClient = Client(server);
        serviceClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", serviceToken);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await serviceClient.GetAsync("/api/auth/me")).StatusCode);
        using var disabledInvite = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/invitations",
            new { loginName = "outsider2", roles = new[] { "viewer" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Conflict, disabledInvite.StatusCode);

        using var member = Client(server);
        var (_, memberCsrf) = await LoginAsync(member, "member1", "member-pass-12345");
        using (var hiddenInvitations = JsonDocument.Parse(
            await member.GetStringAsync("/api/invitations")))
        {
            Assert.Equal(0, hiddenInvitations.RootElement.GetArrayLength());
        }

        using var acceptWhileDisabled = await SendAsync(
            member,
            HttpMethod.Post,
            $"/api/invitations/{memberInviteId}/accept",
            null,
            memberCsrf);
        Assert.Equal(HttpStatusCode.Conflict, acceptWhileDisabled.StatusCode);

        using var enable = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/enable",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync($"/api/projects/{project}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await serviceClient.GetAsync("/api/auth/me")).StatusCode);
        using (var visibleInvitations = JsonDocument.Parse(
            await member.GetStringAsync("/api/invitations")))
        {
            Assert.Equal(1, visibleInvitations.RootElement.GetArrayLength());
            Assert.Equal(
                memberInviteId,
                visibleInvitations.RootElement[0].GetProperty("invitationId").GetString());
        }

        using var accept = await SendAsync(
            member,
            HttpMethod.Post,
            $"/api/invitations/{memberInviteId}/accept",
            null,
            memberCsrf);
        Assert.Equal(HttpStatusCode.OK, accept.StatusCode);

        using var outsider2 = Client(server);
        using var outsider2Login = await outsider2.PostAsJsonAsync(
            "/api/auth/login",
            new { name = "outsider2", password = "outsider-pass-12345" });
        Assert.Equal(HttpStatusCode.OK, outsider2Login.StatusCode);
        using var outsider2Me = JsonDocument.Parse(
            await outsider2.GetStringAsync("/api/auth/me"));
        var outsider2Id = outsider2Me.RootElement.GetProperty("userId").GetString()!;
        var memberMe = JsonDocument.Parse(
            await member.GetStringAsync("/api/auth/me"));
        var memberId = memberMe.RootElement.GetProperty("userId").GetString()!;

        using var nonMemberTransfer = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/ownership",
            new { newOwnerUserId = outsider2Id, previousOwnerRole = "administrator" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.NotFound, nonMemberTransfer.StatusCode);
        using (var unchanged = JsonDocument.Parse(
            await owner.GetStringAsync($"/api/organizations/{secondOrgId}")))
        {
            Assert.NotEqual(
                outsider2Id,
                unchanged.RootElement.GetProperty("ownerUserId").GetString());
        }

        using var transfer = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/ownership",
            new { newOwnerUserId = memberId, previousOwnerRole = "administrator" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, transfer.StatusCode);
        using (var transferred = JsonDocument.Parse(await transfer.Content.ReadAsStringAsync()))
        {
            Assert.Equal(
                memberId,
                transferred.RootElement.GetProperty("ownerUserId").GetString());
        }

        using var oldOwnerDisable = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/disable",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Forbidden, oldOwnerDisable.StatusCode);

        using var memberSwitch = await SendAsync(
            member,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = secondOrgId },
            memberCsrf);
        Assert.Equal(HttpStatusCode.OK, memberSwitch.StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await member.GetAsync($"/api/projects/{project}")).StatusCode);

        using var pendingInviteOutsider = await SendAsync(
            member,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/invitations",
            new { loginName = "outsider2", roles = new[] { "viewer" } },
            memberCsrf);
        Assert.Equal(HttpStatusCode.Created, pendingInviteOutsider.StatusCode);

        using var memberDisable = await SendAsync(
            member,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/disable",
            null,
            memberCsrf);
        Assert.Equal(HttpStatusCode.OK, memberDisable.StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await member.GetAsync($"/api/projects/{project}")).StatusCode);
        using var memberEnable = await SendAsync(
            member,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/enable",
            null,
            memberCsrf);
        Assert.Equal(HttpStatusCode.OK, memberEnable.StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await member.GetAsync($"/api/projects/{project}")).StatusCode);

        using var remove = await SendAsync(
            member,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/remove",
            null,
            memberCsrf);
        Assert.Equal(HttpStatusCode.OK, remove.StatusCode);
        using (var removed = JsonDocument.Parse(await remove.Content.ReadAsStringAsync()))
        {
            Assert.Equal("removed", removed.RootElement.GetProperty("status").GetString());
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync($"/api/organizations/{secondOrgId}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await member.GetAsync($"/api/projects/{project}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await serviceClient.GetAsync("/api/auth/me")).StatusCode);
        using (var outsiderInvitations = JsonDocument.Parse(
            await outsider2.GetStringAsync("/api/invitations")))
        {
            Assert.Equal(0, outsiderInvitations.RootElement.GetArrayLength());
        }

        using (var ownerMeAfter = JsonDocument.Parse(
            await owner.GetStringAsync("/api/auth/me")))
        {
            var ids = ownerMeAfter.RootElement.GetProperty("organizations")
                .EnumerateArray()
                .Select(item => item.GetProperty("organizationId").GetString())
                .ToArray();
            Assert.DoesNotContain(secondOrgId, ids);
            Assert.Contains(OrganizationIds.LocalOrganization, ids);
        }

        foreach (var action in new[]
        {
            "organization.disabled",
            "organization.enabled",
            "organization.removed",
            "organization.ownership.transferred",
            "organization.invitation.accepted",
        })
        {
            var auditText = await owner.GetStringAsync(
                $"/api/audit/events?eventType={action}");
            Assert.Contains(action, auditText, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Credential_organization_binding_limits_tokens_and_paired_devices()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var localProject = await CreateProjectAsync(owner, ownerCsrf, "Bound local project");
        using var createOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Bound tenant" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createOrg.StatusCode);
        using var orgJson = JsonDocument.Parse(await createOrg.Content.ReadAsStringAsync());
        var secondOrgId = orgJson.RootElement.GetProperty("organizationId").GetString()!;
        var secondProject = await CreateProjectAsync(owner, ownerCsrf, "Bound tenant project");

        using var tokenResponse = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/auth/tokens",
            new { name = "bound-read", scopes = new[] { "read", "run" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, tokenResponse.StatusCode);
        using var tokenJson = JsonDocument.Parse(await tokenResponse.Content.ReadAsStringAsync());
        var token = tokenJson.RootElement.GetProperty("token").GetString()!;

        using var switchLocal = await SendAsync(
            owner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = OrganizationIds.LocalOrganization },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, switchLocal.StatusCode);

        using var tokenClient = Client(server);
        tokenClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
        using var tokenMe = await tokenClient.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, tokenMe.StatusCode);
        using (var meJson = JsonDocument.Parse(await tokenMe.Content.ReadAsStringAsync()))
        {
            Assert.Equal(
                secondOrgId,
                meJson.RootElement.GetProperty("activeOrganizationId").GetString());
            var organizations = meJson.RootElement.GetProperty("organizations")
                .EnumerateArray().ToArray();
            Assert.Single(organizations);
            Assert.Equal(
                secondOrgId,
                organizations[0].GetProperty("organizationId").GetString());
        }

        using (var tokenProjects = JsonDocument.Parse(
            await tokenClient.GetStringAsync("/api/projects")))
        {
            var ids = tokenProjects.RootElement.EnumerateArray()
                .Select(item => item.GetProperty("projectId").GetString())
                .ToArray();
            Assert.Contains(secondProject, ids);
            Assert.DoesNotContain(localProject, ids);
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await tokenClient.GetAsync($"/api/projects/{secondProject}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await tokenClient.GetAsync($"/api/projects/{localProject}")).StatusCode);
        using var tokenSwitch = await tokenClient.PutAsJsonAsync(
            "/api/organizations/active",
            new { organizationId = OrganizationIds.LocalOrganization });
        Assert.Equal(HttpStatusCode.Forbidden, tokenSwitch.StatusCode);

        using var disableSecond = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/disable",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, disableSecond.StatusCode);
        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await tokenClient.GetAsync("/api/auth/me")).StatusCode);
        using var enableSecond = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/enable",
            null,
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, enableSecond.StatusCode);
        using var selectSecond = await SendAsync(
            owner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = secondOrgId },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, selectSecond.StatusCode);

        using var pairingResponse = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/auth/pairing-codes",
            new { scopes = new[] { "read" }, deviceName = "bound-device" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.OK, pairingResponse.StatusCode);
        using var pairingJson = JsonDocument.Parse(await pairingResponse.Content.ReadAsStringAsync());
        var code = pairingJson.RootElement.GetProperty("code").GetString()!;

        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = false,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        using var device = new HttpClient(handler) { BaseAddress = server.BaseAddress };
        using var pairForm = new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["code"] = code,
            ["deviceName"] = "bound-device",
        });
        using var pairPost = await device.PostAsync("/pair", pairForm);
        Assert.Equal(HttpStatusCode.Redirect, pairPost.StatusCode);
        using var deviceMe = await device.GetAsync("/api/auth/me");
        Assert.Equal(HttpStatusCode.OK, deviceMe.StatusCode);
        using (var meJson = JsonDocument.Parse(await deviceMe.Content.ReadAsStringAsync()))
        {
            Assert.Equal(
                secondOrgId,
                meJson.RootElement.GetProperty("activeOrganizationId").GetString());
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await device.GetAsync($"/api/projects/{secondProject}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await device.GetAsync($"/api/projects/{localProject}")).StatusCode);
    }

    [Fact]
    public async Task Invitation_by_login_name_resolves_installation_owner()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        await CreateUserAsync(
            owner,
            ownerCsrf,
            OrganizationIds.LocalOrganization,
            "orgadmin",
            "orgadmin-pass-12345",
            ["administrator"]);

        using var admin = Client(server);
        var (_, adminCsrf) = await LoginAsync(
            admin,
            "orgadmin",
            "orgadmin-pass-12345");
        using var createOrg = await SendAsync(
            admin,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Inviting tenant" },
            adminCsrf);
        Assert.Equal(HttpStatusCode.Created, createOrg.StatusCode);
        using var orgJson = JsonDocument.Parse(
            await createOrg.Content.ReadAsStringAsync());
        var organizationId = orgJson.RootElement.GetProperty("organizationId").GetString()!;

        using var inviteOwner = await SendAsync(
            admin,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/invitations",
            new { loginName = "owner", roles = new[] { "viewer" } },
            adminCsrf);
        Assert.True(
            inviteOwner.StatusCode == HttpStatusCode.Created,
            await inviteOwner.Content.ReadAsStringAsync());
        using var inviteJson = JsonDocument.Parse(
            await inviteOwner.Content.ReadAsStringAsync());
        var invitationId = inviteJson.RootElement.GetProperty("invitationId").GetString()!;
        Assert.Equal(
            UserIds.LocalOwner,
            inviteJson.RootElement.GetProperty("invitedUserId").GetString());
        Assert.False(string.IsNullOrWhiteSpace(
            inviteJson.RootElement.GetProperty("invitedDisplayName").GetString()));
        using (var pending = JsonDocument.Parse(
            await owner.GetStringAsync("/api/invitations")))
        {
            Assert.Contains(
                pending.RootElement.EnumerateArray(),
                item => item.GetProperty("invitationId").GetString() == invitationId);
        }
    }

    [Fact]
    public async Task Bound_credential_cannot_cross_organization_invitations_or_create_organizations()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");
        using var createBoundOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Bound credential tenant" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createBoundOrg.StatusCode);
        using var boundOrgJson = JsonDocument.Parse(
            await createBoundOrg.Content.ReadAsStringAsync());
        var boundOrgId = boundOrgJson.RootElement.GetProperty("organizationId").GetString()!;
        using var createInvitee = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{boundOrgId}/users",
            new
            {
                displayName = "Invitee",
                loginName = "invitee",
                password = "invitee-pass-12345",
                roles = new[] { "viewer" },
            },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createInvitee.StatusCode);

        using var invitee = Client(server);
        await LoginAsync(invitee, "invitee", "invitee-pass-12345");
        using var inviteeMe = JsonDocument.Parse(
            await invitee.GetStringAsync("/api/auth/me"));
        var inviteeId = inviteeMe.RootElement.GetProperty("userId").GetString()!;
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var token = "sf_" + Guid.NewGuid().ToString("N");
        var now = DateTimeOffset.UtcNow;
        store.CreateToken(
            new TokenRecord(
                "tok_" + Guid.NewGuid().ToString("N"),
                "bound-admin",
                token[..11],
                new[] { "read", "run", "admin" },
                now,
                now.AddDays(1),
                null,
                null,
                inviteeId,
                boundOrgId),
            PasswordHash.Hash(token));

        using var createInvitingOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Inviting tenant" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createInvitingOrg.StatusCode);
        using var invitingOrgJson = JsonDocument.Parse(
            await createInvitingOrg.Content.ReadAsStringAsync());
        var invitingOrgId = invitingOrgJson.RootElement
            .GetProperty("organizationId").GetString()!;
        using var inviteInvitee = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{invitingOrgId}/invitations",
            new { loginName = "invitee", roles = new[] { "viewer" } },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, inviteInvitee.StatusCode);
        using var inviteJson = JsonDocument.Parse(
            await inviteInvitee.Content.ReadAsStringAsync());
        var invitationId = inviteJson.RootElement.GetProperty("invitationId").GetString()!;

        using (var userInvitations = JsonDocument.Parse(
            await invitee.GetStringAsync("/api/invitations")))
        {
            Assert.Contains(
                userInvitations.RootElement.EnumerateArray(),
                item => item.GetProperty("invitationId").GetString() == invitationId);
        }

        using var bound = Client(server);
        bound.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);
        using (var boundMeResponse = await bound.GetAsync("/api/auth/me"))
        {
            var boundMeText = await boundMeResponse.Content.ReadAsStringAsync();
            Assert.True(
                boundMeResponse.StatusCode == HttpStatusCode.OK,
                boundMeText + " user=" + store.GetUser(inviteeId)?.Status
                    + " org=" + store.GetOrganization(boundOrgId)?.Status
                    + " invitee=" + inviteeId);
            using var boundMe = JsonDocument.Parse(boundMeText);
            Assert.Equal(
                boundOrgId,
                boundMe.RootElement.GetProperty("activeOrganizationId").GetString());
        }
        using (var boundInvitationsResponse = await bound.GetAsync("/api/invitations"))
        {
            var boundInvitationsText =
                await boundInvitationsResponse.Content.ReadAsStringAsync();
            Assert.True(
                boundInvitationsResponse.StatusCode == HttpStatusCode.OK,
                boundInvitationsText);
            using var boundInvitations = JsonDocument.Parse(boundInvitationsText);
            Assert.Equal(0, boundInvitations.RootElement.GetArrayLength());
        }
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await bound.PostAsync(
                $"/api/invitations/{invitationId}/accept",
                content: null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await bound.PostAsync(
                $"/api/invitations/{invitationId}/reject",
                content: null)).StatusCode);
        using var boundCreate = await bound.PostAsJsonAsync(
            "/api/organizations",
            new { name = "Bound create must fail" });
        Assert.Equal(HttpStatusCode.Forbidden, boundCreate.StatusCode);
        using (var stillPending = JsonDocument.Parse(
            await invitee.GetStringAsync("/api/invitations")))
        {
            Assert.Contains(
                stillPending.RootElement.EnumerateArray(),
                item => item.GetProperty("invitationId").GetString() == invitationId);
        }
    }

    private static async Task<string> CreateProjectAsync(
        HttpClient owner,
        string csrf,
        string name)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/projects",
            new { name },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("projectId").GetString()!;
    }

    private static async Task<JsonElement> CreateUserAsync(
        HttpClient owner,
        string csrf,
        string organizationId,
        string loginName,
        string password,
        string[] roles)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/users",
            new
            {
                displayName = loginName,
                loginName,
                password,
                roles,
            },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        return await client.SendAsync(request);
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await StartLocalAsync(data);
        using var client = local.CreateClient();
        var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<WebServerHandle> StartLocalAsync(string data) =>
        await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });

    private static Task<WebServerHandle> StartNetworkAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-rbac-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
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
