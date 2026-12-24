using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

/// <summary>Agent RBAC, the agent token scope and capability-aware route gates.</summary>
public sealed class AgentRbacTests
{
    private const string RedirectUri = "http://127.0.0.1:9999/callback";

    [Fact]
    public async Task Mcp_host_routes_start_and_cancel_work_with_agent_token_and_create_project_is_denied()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var (agent, rawToken) = CreateStoredAgent(store, "MCP route agent", []);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var project = await CreateProjectAsync(owner, csrf, "MCP route project");
        using (var assign = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/projects/{project}/service-identities/{agent.ServiceIdentityId}",
            new { roles = new[] { RbacRoles.Contributor } },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
        }

        using var agentClient = Client(server);
        agentClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", rawToken);

        string runId;
        using (var start = new HttpRequestMessage(HttpMethod.Post, "/api/runs")
        {
            Content = JsonContent.Create(new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId = project,
                inputs = new { brief = new { title = "MCP start_run" }, context = new { } },
            }),
        })
        {
            start.Headers.Add("Idempotency-Key", Guid.NewGuid().ToString("N"));
            using var response = await agentClient.SendAsync(start);
            Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
            using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            runId = json.RootElement.GetProperty("runId").GetString()!;
        }

        using (var cancel = await agentClient.PostAsync($"/api/runs/{runId}/cancel", null))
        {
            Assert.True(
                cancel.StatusCode is HttpStatusCode.OK
                    or HttpStatusCode.NotFound
                    or HttpStatusCode.Conflict,
                $"Unexpected cancel status {cancel.StatusCode}.");
        }

        using var createProject = await agentClient.PostAsJsonAsync(
            "/api/projects",
            new { name = "MCP create_project denied" });
        Assert.Equal(HttpStatusCode.Forbidden, createProject.StatusCode);
    }

    [Fact]
    public void Agent_permissions_and_agent_scope_map_are_exact()
    {
        Assert.Contains(RbacPermissions.OrganizationAgentsRead, RbacPermissions.All);
        Assert.Contains(RbacPermissions.OrganizationAgentsManage, RbacPermissions.All);
        Assert.Contains(
            RbacPermissions.OrganizationAgentsRead,
            RbacPermissions.OrganizationScoped);
        Assert.Contains(
            RbacPermissions.OrganizationAgentsManage,
            RbacPermissions.OrganizationScoped);

        foreach (var role in new[] { RbacRoles.Owner, RbacRoles.Administrator })
        {
            var permissions = RbacCatalog.PermissionsForRole(role);
            Assert.Contains(RbacPermissions.OrganizationAgentsRead, permissions);
            Assert.Contains(RbacPermissions.OrganizationAgentsManage, permissions);
        }

        foreach (var role in new[] { RbacRoles.Manager, RbacRoles.Contributor, RbacRoles.Viewer })
        {
            var permissions = RbacCatalog.PermissionsForRole(role);
            Assert.DoesNotContain(RbacPermissions.OrganizationAgentsRead, permissions);
            Assert.DoesNotContain(RbacPermissions.OrganizationAgentsManage, permissions);
        }

        var exact = new HashSet<string>(StringComparer.Ordinal)
        {
            RbacPermissions.WorkflowRead,
            RbacPermissions.WorkflowExecute,
            RbacPermissions.ProjectRead,
            RbacPermissions.ArtifactRead,
            RbacPermissions.ReportingRead,
        };
        var agent = RbacCatalog.PermissionsForScopes(["agent"]);
        Assert.True(exact.SetEquals(agent));

        var combined = RbacCatalog.PermissionsForScopes(["read", "agent"]);
        foreach (var forbidden in new[]
        {
            RbacPermissions.ApprovalReview,
            RbacPermissions.WorkflowWrite,
            RbacPermissions.ProjectCreate,
            RbacPermissions.ProjectUpdate,
            RbacPermissions.ProjectExport,
            RbacPermissions.ArtifactWrite,
            RbacPermissions.OrganizationAgentsRead,
            RbacPermissions.OrganizationAgentsManage,
            RbacPermissions.ConnectionManage,
            RbacPermissions.InstallationManage,
            RbacPermissions.AuthManage,
            RbacPermissions.AuditRead,
            RbacPermissions.AuditExport,
            RbacPermissions.AuditManage,
            RbacPermissions.ReportingManage,
            RbacPermissions.ReportingGenerate,
        })
        {
            Assert.DoesNotContain(forbidden, agent);
            Assert.DoesNotContain(forbidden, combined);
        }
    }

    [Fact]
    public async Task Route_scope_gate_accepts_agent_only_on_execution_routes_and_rejects_run_writes()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        var endpoints = ((IEndpointRouteBuilder)server.App).DataSources
            .SelectMany(source => source.Endpoints)
            .OfType<RouteEndpoint>()
            .ToList();

        var runRoutes = endpoints
            .Select(endpoint => new
            {
                Endpoint = endpoint,
                Required = endpoint.Metadata.GetMetadata<RequiredScope>(),
                Method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.FirstOrDefault()
                    ?? string.Empty,
                Pattern = endpoint.RoutePattern.RawText ?? string.Empty,
            })
            .Where(item => item.Required?.Scope == "run")
            .Select(item => new
            {
                item.Endpoint,
                item.Required,
                item.Method,
                item.Pattern,
                Key = $"{item.Method} {item.Pattern}",
            })
            .ToList();

        var executionRoutes = new HashSet<string>(StringComparer.Ordinal)
        {
            "POST /api/runs",
            "POST /api/runs/{runId}/retry",
            "POST /api/runs/{runId}/steps/{stepId}/retry",
            "POST /api/runs/{runId}/resume",
            "POST /api/runs/{runId}/cancel",
            "POST /api/batches",
            "POST /api/batches/{batchId}/cancel",
            "POST /api/workflow-builder/drafts/{draftId}/test",
        };

        var actualExecution = runRoutes
            .Where(item => item.Required!.AgentExecution)
            .Select(item => item.Key)
            .ToHashSet(StringComparer.Ordinal);
        Assert.True(executionRoutes.SetEquals(actualExecution));

        var runOnlyWrites = new[]
        {
            "POST /api/projects",
            "PATCH /api/projects/{projectId}",
            "POST /api/projects/{projectId}/exports",
            "POST /api/projects/{projectId}/uploads",
            "POST /api/projects/{projectId}/qa/reports",
            "POST /api/projects/{projectId}/qa/gate",
            "POST /api/projects/{projectId}/qa/judgments",
            "POST /api/projects/{projectId}/qa/calibration",
            "POST /api/projects/{projectId}/qa/reviews",
            "POST /api/artifacts/{artifactId}/versions/{version:int}/ratings",
            "POST /api/artifacts/{artifactId}/versions/{version:int}/revisions",
            "GET /api/workflows/{id}/{version}/export",
            "GET /api/workflow-builder/drafts/{draftId}/export",
        };
        foreach (var write in runOnlyWrites)
        {
            var route = Assert.Single(runRoutes, item => item.Key == write);
            Assert.False(route.Required!.AgentExecution, write);
        }

        var agent = ServiceIdentity(["read", "agent"], "agent_test");
        var agentReadOnly = ServiceIdentity(["read"], "agent_test");
        var agentWithRunScope = ServiceIdentity(["read", "run", "agent"], "agent_test");
        var agentWithRunOnly = ServiceIdentity(["read", "run"], "agent_test");
        var plainRun = ServiceIdentity(["read", "run"], null);
        var plainAgentScope = ServiceIdentity(["read", "agent"], null);
        foreach (var route in runRoutes)
        {
            var isExecution = executionRoutes.Contains(route.Key);
            Assert.Equal(
                isExecution,
                SecurityService.Allows(agent, route.Method, "/api/test", route.Endpoint));
            Assert.Equal(
                isExecution,
                SecurityService.Allows(
                    agentWithRunScope,
                    route.Method,
                    "/api/test",
                    route.Endpoint));
            Assert.False(
                SecurityService.Allows(
                    agentWithRunOnly,
                    route.Method,
                    "/api/test",
                    route.Endpoint),
                route.Key);
            Assert.False(
                SecurityService.Allows(agentReadOnly, route.Method, "/api/test", route.Endpoint),
                route.Key);
            Assert.True(
                SecurityService.Allows(plainRun, route.Method, "/api/test", route.Endpoint),
                route.Key);
            Assert.False(
                SecurityService.Allows(plainAgentScope, route.Method, "/api/test", route.Endpoint),
                route.Key);
        }

        var draftCreate = endpoints.Single(endpoint =>
            endpoint.RoutePattern.RawText == "/api/workflow-builder/drafts"
            && endpoint.Metadata.GetMetadata<HttpMethodMetadata>()!
                .HttpMethods.Contains("POST"));
        Assert.False(SecurityService.Allows(
            ServiceIdentity(["read", "agent", "admin"], "agent_test"),
            "POST",
            "/api/workflow-builder/drafts",
            draftCreate));

        var approveRoutes = endpoints
            .Select(endpoint => new
            {
                Endpoint = endpoint,
                Required = endpoint.Metadata.GetMetadata<RequiredScope>(),
                Method = endpoint.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods.FirstOrDefault()
                    ?? string.Empty,
            })
            .Where(item => item.Required?.Scope == "approve")
            .ToList();
        Assert.NotEmpty(approveRoutes);

        var agentWithApprove = ServiceIdentity(["read", "agent", "approve"], "agent_test");
        var plainApprove = ServiceIdentity(["read", "approve"], null);
        var humanApprove = new AuthIdentity(
            "owner",
            ["read", "approve"],
            "session",
            "session",
            "csrf",
            UserIds.LocalOwner,
            "Owner",
            RbacPrincipal.HumanType);
        foreach (var route in approveRoutes)
        {
            Assert.False(SecurityService.Allows(
                agentWithApprove,
                route.Method,
                "/api/test",
                route.Endpoint));
            Assert.False(SecurityService.Allows(
                agent,
                route.Method,
                "/api/test",
                route.Endpoint));
            Assert.True(SecurityService.Allows(
                plainApprove,
                route.Method,
                "/api/test",
                route.Endpoint));
            Assert.True(SecurityService.Allows(
                humanApprove,
                route.Method,
                "/api/test",
                route.Endpoint));
        }
    }

    [Fact]
    public async Task Scope_issuance_rejects_agent_on_non_agent_paths()
    {
        using var data = new TempDirectory();
        WriteOAuthClients(data.Path);
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        using var badService = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
            new
            {
                name = "agent-scope-service",
                roles = new[] { RbacRoles.Viewer },
                scopes = new[] { "read", "agent" },
            },
            csrf);
        Assert.Equal(HttpStatusCode.BadRequest, badService.StatusCode);
        Assert.Contains(
            "agent scope",
            await badService.Content.ReadAsStringAsync(),
            StringComparison.OrdinalIgnoreCase);

        using var plainCreate = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
            new
            {
                name = "plain-service",
                roles = new[] { RbacRoles.Viewer },
                scopes = new[] { "read", "run" },
            },
            csrf);
        Assert.Equal(HttpStatusCode.Created, plainCreate.StatusCode);
        string plainServiceId;
        string plainToken;
        using (var created = JsonDocument.Parse(await plainCreate.Content.ReadAsStringAsync()))
        {
            plainServiceId = created.RootElement.GetProperty("serviceIdentityId").GetString()!;
            plainToken = created.RootElement.GetProperty("token").GetString()!;
        }

        using var plainClient = Client(server);
        plainClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", plainToken);
        Assert.Equal(
            HttpStatusCode.OK,
            (await plainClient.GetAsync("/api/projects")).StatusCode);

        using var badRotate = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities/{plainServiceId}/rotate",
            new { scopes = new[] { "read", "agent" } },
            csrf);
        Assert.Equal(HttpStatusCode.BadRequest, badRotate.StatusCode);
        using var plainStillWorks = Client(server);
        plainStillWorks.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", plainToken);
        Assert.Equal(
            HttpStatusCode.OK,
            (await plainStillWorks.GetAsync("/api/projects")).StatusCode);

        var directIssuer = new SecurityStore(Path.Combine(data.Path, "app.db"));
        Assert.Throws<ArgumentException>(() => directIssuer.CreateServiceIdentityToken(
            OrganizationIds.LocalOrganization,
            plainServiceId,
            "st_direct_agent_scope",
            "Direct agent scope",
            "sf_svc_direct",
            PasswordHash.Hash("direct-agent-scope-token"),
            ["read", "agent"],
            UserIds.LocalOwner,
            null,
            revokeExisting: false));
        Assert.Throws<ArgumentException>(() => directIssuer.CreateServiceIdentity(
            OrganizationIds.LocalOrganization,
            "direct-agent-scope-service",
            null,
            [RbacRoles.Viewer],
            UserIds.LocalOwner,
            "st_direct_new",
            "sf_svc_direct2",
            PasswordHash.Hash("direct-agent-scope-identity"),
            ["read", "agent"],
            null));

        using var badToken = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/auth/tokens",
            new { name = "bad-token", scopes = new[] { "read", "agent" } },
            csrf);
        Assert.Equal(HttpStatusCode.BadRequest, badToken.StatusCode);

        using var badPairing = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/auth/pairing-codes",
            new { deviceName = "bad-device", scopes = new[] { "read", "agent" } },
            csrf);
        Assert.Equal(HttpStatusCode.BadRequest, badPairing.StatusCode);

        Assert.DoesNotContain("agent", OAuthService.AllowedScopes);
        var challenge = Base64Url(RandomNumberGenerator.GetBytes(32));
        var issuer = $"{server.BaseAddress.Scheme}://{server.BaseAddress.Authority}";
        foreach (var clientId in new[] { "agent-unlisted-client", "agent-configured-client" })
        {
            var path = QueryHelpers.AddQueryString(
                "/oauth/authorize",
                new Dictionary<string, string?>
                {
                    ["response_type"] = "code",
                    ["client_id"] = clientId,
                    ["redirect_uri"] = RedirectUri,
                    ["code_challenge"] = challenge,
                    ["code_challenge_method"] = "S256",
                    ["scope"] = "agent",
                    ["state"] = "state-1",
                    ["resource"] = issuer + "/mcp",
                }!);
            using var client = Client(server, allowAutoRedirect: false);
            using var response = await client.GetAsync(path);
            Assert.Equal(HttpStatusCode.Redirect, response.StatusCode);
            var query = QueryHelpers.ParseQuery(response.Headers.Location!.Query);
            Assert.Equal("invalid_request", query["error"].ToString());
            Assert.False(query.ContainsKey("code"));
        }
    }

    [Fact]
    public async Task Agent_zero_org_roles_visibility_discovery_execution_and_approval_gates()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var (agent, rawToken) = CreateStoredAgent(store, "RBAC agent", []);
        var (_, orgToken) = CreateStoredAgent(
            store,
            "Organization role agent",
            [RbacRoles.Viewer]);
        var (_, noRoleToken) = CreateStoredAgent(store, "No role agent", []);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var project = await CreateProjectAsync(owner, csrf, "Agent visible project");
        var unassigned = await CreateProjectAsync(owner, csrf, "Agent unassigned project");
        var secondOrganizationId = await CreateOrganizationAsync(owner, csrf, "Other agent tenant");
        using (var switchSecond = await SendAsync(
            owner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = secondOrganizationId },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchSecond.StatusCode);
        }

        var otherOrganizationProject = await CreateProjectAsync(
            owner,
            csrf,
            "Other tenant project");
        using (var switchLocal = await SendAsync(
            owner,
            HttpMethod.Put,
            "/api/organizations/active",
            new { organizationId = OrganizationIds.LocalOrganization },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchLocal.StatusCode);
        }

        store.SetProjectRoleAssignments(
            secondOrganizationId,
            otherOrganizationProject,
            RbacPrincipal.ServiceType,
            agent.ServiceIdentityId,
            [RbacRoles.Viewer],
            UserIds.LocalOwner);
        Assert.Contains(
            RbacRoles.Viewer,
            store.GetActiveProjectRoles(
                otherOrganizationProject,
                RbacPrincipal.ServiceType,
                agent.ServiceIdentityId));

        using (var assign = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/projects/{project}/service-identities/{agent.ServiceIdentityId}",
            new { roles = new[] { RbacRoles.Manager } },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, assign.StatusCode);
        }

        using var createDraft = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/workflow-builder/drafts",
            new { template = "text-generation" },
            csrf);
        Assert.Equal(HttpStatusCode.Created, createDraft.StatusCode);
        string draftId;
        using (var draftJson = JsonDocument.Parse(await createDraft.Content.ReadAsStringAsync()))
        {
            draftId = draftJson.RootElement.GetProperty("draftId").GetString()!;
        }

        using var agentClient = Client(server);
        agentClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", rawToken);
        using var orgAgentClient = Client(server);
        orgAgentClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", orgToken);
        using var noRoleClient = Client(server);
        noRoleClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", noRoleToken);

        using (var projectsResponse = await agentClient.GetAsync("/api/projects"))
        {
            Assert.Equal(HttpStatusCode.OK, projectsResponse.StatusCode);
            using var projectsJson = JsonDocument.Parse(
                await projectsResponse.Content.ReadAsStringAsync());
            var visible = projectsJson.RootElement.EnumerateArray()
                .Select(item => item.GetProperty("projectId").GetString())
                .ToArray();
            Assert.Equal(new[] { project }, visible);
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await agentClient.GetAsync($"/api/projects/{project}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await agentClient.GetAsync($"/api/projects/{unassigned}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await agentClient.GetAsync($"/api/projects/{otherOrganizationProject}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await agentClient.GetAsync(
                $"/api/organizations/{secondOrganizationId}")).StatusCode);

        using (var organizations = await agentClient.GetAsync("/api/organizations"))
        {
            Assert.Equal(HttpStatusCode.OK, organizations.StatusCode);
            using var organizationsJson = JsonDocument.Parse(
                await organizations.Content.ReadAsStringAsync());
            var ids = organizationsJson.RootElement.EnumerateArray()
                .Select(item => item.GetProperty("organizationId").GetString())
                .ToArray();
            Assert.Equal(new[] { OrganizationIds.LocalOrganization }, ids);
        }

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await noRoleClient.GetAsync("/api/workflows")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await noRoleClient.GetAsync("/api/workflow-contracts")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await noRoleClient.GetAsync("/api/workflows/example-story/1.0.0")).StatusCode);

        var ownerCatalogBody = await owner.GetStringAsync("/api/workflows");
        var agentCatalogBody = await agentClient.GetStringAsync("/api/workflows");
        using var ownerCatalog = JsonDocument.Parse(ownerCatalogBody);
        using var agentCatalog = JsonDocument.Parse(agentCatalogBody);
        var ownerPackages = ownerCatalog.RootElement.GetProperty("packages")
            .EnumerateArray()
            .Select(item => new
            {
                Id = item.GetProperty("id").GetString()!,
                Version = item.GetProperty("version").GetString()!,
            })
            .ToArray();
        var agentPackages = agentCatalog.RootElement.GetProperty("packages")
            .EnumerateArray()
            .Select(item => $"{item.GetProperty("id").GetString()}@{item.GetProperty("version").GetString()}")
            .Order(StringComparer.Ordinal)
            .ToArray();
        Assert.True(ownerPackages.Length >= 2);
        Assert.Equal(
            ownerPackages.Select(item => $"{item.Id}@{item.Version}")
                .Order(StringComparer.Ordinal),
            agentPackages);
        foreach (var package in ownerPackages)
        {
            using var detail = await agentClient.GetAsync(
                $"/api/workflows/{Uri.EscapeDataString(package.Id)}/{Uri.EscapeDataString(package.Version)}");
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        }

        var ownerContracts = await owner.GetStringAsync("/api/workflow-contracts");
        var agentContracts = await agentClient.GetStringAsync("/api/workflow-contracts");
        Assert.Equal(ownerContracts, agentContracts);

        Assert.Equal(
            HttpStatusCode.OK,
            (await orgAgentClient.GetAsync("/api/workflows")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.GetAsync(
                $"/api/workflow-builder/drafts/{draftId}/export")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await orgAgentClient.GetAsync(
                $"/api/workflow-builder/drafts/{draftId}/export")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await orgAgentClient.GetAsync(
                "/api/workflows/example-story/1.0.0/export")).StatusCode);

        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.GetAsync("/api/workflow-builder/templates")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.GetAsync("/api/workflow-builder/drafts")).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.PostAsJsonAsync(
                "/api/workflows/validate",
                new { path = "example-story" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.PostAsJsonAsync(
                "/api/projects",
                new { name = "Denied project" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await SendJsonAsync(
                agentClient,
                HttpMethod.Patch,
                $"/api/projects/{project}",
                new { name = "Denied update" })).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.PostAsync($"/api/projects/{project}/exports", null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.PostAsync($"/api/projects/{project}/qa/reports", null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.PostAsync($"/api/projects/{project}/uploads", null)).StatusCode);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.GetAsync(
                "/api/workflows/example-story/1.0.0/export")).StatusCode);

        string runId;
        using (var startRun = await agentClient.PostAsJsonAsync(
            "/api/runs",
            new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId = project,
                inputs = new { brief = new { title = "Agent run" }, context = new { } },
            }))
        {
            Assert.Equal(HttpStatusCode.Accepted, startRun.StatusCode);
            using var runJson = JsonDocument.Parse(await startRun.Content.ReadAsStringAsync());
            runId = runJson.RootElement.GetProperty("runId").GetString()!;
        }

        using (var cancelRun = await agentClient.PostAsync($"/api/runs/{runId}/cancel", null))
        {
            Assert.True(
                cancelRun.StatusCode is HttpStatusCode.OK
                    or HttpStatusCode.NotFound
                    or HttpStatusCode.Conflict,
                $"Unexpected cancel status {cancelRun.StatusCode}.");
        }

        foreach (var (method, path) in new[]
        {
            (HttpMethod.Post, $"/api/runs/{runId}/retry"),
            (HttpMethod.Post, $"/api/runs/{runId}/steps/step_missing/retry"),
            (HttpMethod.Post, $"/api/runs/{runId}/resume"),
        })
        {
            using var response = await SendJsonAsync(agentClient, method, path, null);
            Assert.NotEqual(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.NotEqual(HttpStatusCode.Unauthorized, response.StatusCode);
        }

        string batchId;
        using (var createBatch = await agentClient.PostAsJsonAsync(
            "/api/batches",
            new
            {
                projectId = project,
                workflowId = "example-story",
                version = "1.0.0",
                items = new[] { new { inputs = new { } } },
            }))
        {
            Assert.Equal(HttpStatusCode.Created, createBatch.StatusCode);
            using var batchJson = JsonDocument.Parse(await createBatch.Content.ReadAsStringAsync());
            batchId = batchJson.RootElement.GetProperty("batchId").GetString()!;
        }

        using (var cancelBatch = await agentClient.PostAsync(
            $"/api/batches/{batchId}/cancel",
            null))
        {
            Assert.NotEqual(HttpStatusCode.Forbidden, cancelBatch.StatusCode);
            Assert.NotEqual(HttpStatusCode.Unauthorized, cancelBatch.StatusCode);
        }

        using (var draftTest = await agentClient.PostAsJsonAsync(
            $"/api/workflow-builder/drafts/{draftId}/test",
            new { projectId = project, inputs = new { } }))
        {
            Assert.Equal(HttpStatusCode.Accepted, draftTest.StatusCode);
        }

        Assert.Contains(
            RbacPermissions.ApprovalReview,
            RbacCatalog.PermissionsForRole(RbacRoles.Manager));
        var decisionPath = $"/api/runs/{runId}/steps/step_missing/decision";
        using (var deniedDecision = await agentClient.PostAsJsonAsync(
            decisionPath,
            new { decision = "approve" }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, deniedDecision.StatusCode);
        }

        using (var connection = new SqliteConnection(
            $"Data Source={Path.Combine(data.Path, "app.db")}"))
        {
            connection.Open();
            using var tamper = connection.CreateCommand();
            tamper.CommandText = """
                UPDATE service_identity_tokens
                SET scopes = 'read agent approve'
                WHERE service_identity_id = $id;
                """;
            tamper.Parameters.AddWithValue("$id", agent.ServiceIdentityId);
            tamper.ExecuteNonQuery();
        }

        using (var tamperedDecision = await agentClient.PostAsJsonAsync(
            decisionPath,
            new { decision = "approve" }))
        {
            Assert.Equal(HttpStatusCode.Forbidden, tamperedDecision.StatusCode);
        }

        Assert.Throws<ArgumentException>(() =>
            AgentTokenRules.Validate(["read", "agent", "approve"]));
        var approvalIssuer = new SecurityStore(Path.Combine(data.Path, "app.db"));
        Assert.Throws<ArgumentException>(() => approvalIssuer.CreateServiceIdentityToken(
            OrganizationIds.LocalOrganization,
            agent.ServiceIdentityId,
            "st_bad_approve",
            "Bad approve token",
            "sf_svc_bad3",
            PasswordHash.Hash("bad-approve-token"),
            ["read", "agent", "approve"],
            UserIds.LocalOwner,
            null,
            revokeExisting: true));
    }

    [Fact]
    public void Agent_approval_deny_helper_blocks_only_agent_linked_principals()
    {
        using var data = new TempDirectory();
        var store = new SecurityStore(Path.Combine(data.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(data.Path, "runs.db"));
        var rbac = new RbacService(store, projects);
        var (agent, _) = CreateStoredAgent(store, "Approval helper agent", []);

        var linked = RbacPrincipal.From(
            ServiceIdentity(["read", "agent", "approve"], agent.AgentId));
        Assert.True(rbac.DeniesAgentApproval(linked, RbacPermissions.ApprovalReview));
        Assert.False(rbac.DeniesAgentApproval(linked, RbacPermissions.WorkflowRead));

        var plain = RbacPrincipal.From(ServiceIdentity(["read", "approve"], null));
        Assert.False(rbac.DeniesAgentApproval(plain, RbacPermissions.ApprovalReview));

        var human = RbacPrincipal.From(new AuthIdentity(
            "Owner",
            ["read", "approve"],
            "user-token",
            null,
            null,
            UserIds.LocalOwner,
            "Owner",
            RbacPrincipal.UserType,
            UserIds.LocalOwner,
            UserIds.LocalOwner,
            null,
            null));
        Assert.False(rbac.DeniesAgentApproval(human, RbacPermissions.ApprovalReview));
    }

    private static (AgentRecord Agent, string Token) CreateStoredAgent(
        SecurityStore store,
        string name,
        IReadOnlyList<string> roles)
    {
        var rawToken = "sf_svc_" + Guid.NewGuid().ToString("N");
        var agent = store.CreateAgent(
            OrganizationIds.LocalOrganization,
            name,
            null,
            "Agent instructions",
            roles,
            UserIds.LocalOwner,
            "st_" + Guid.NewGuid().ToString("N"),
            name + " token",
            rawToken[..11],
            PasswordHash.Hash(rawToken),
            AgentTokenRules.FixedScopes,
            DateTimeOffset.UtcNow.AddDays(1));
        return (agent, rawToken);
    }

    private static AuthIdentity ServiceIdentity(string[] scopes, string? agentId) =>
        new(
            "Agent",
            scopes,
            "service-token",
            null,
            null,
            UserIds.LocalOwner,
            "Agent",
            RbacPrincipal.ServiceType,
            "svc_test",
            UserIds.LocalOwner,
            null,
            agentId);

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

    private static async Task<HttpResponseMessage> SendJsonAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        return await client.SendAsync(request);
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

    private static async Task<string> CreateOrganizationAsync(
        HttpClient owner,
        string csrf,
        string name)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("organizationId").GetString()!;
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
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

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

    private static HttpClient Client(WebServerHandle server, bool allowAutoRedirect = true)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = allowAutoRedirect,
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

    private static void WriteOAuthClients(string data)
    {
        var json = JsonSerializer.Serialize(new
        {
            clients = new[]
            {
                new
                {
                    clientId = "agent-unlisted-client",
                    clientName = "Unlisted Agent Scope Client",
                    redirectUris = new[] { RedirectUri },
                    scopes = new[] { "read", "run" },
                },
                new
                {
                    clientId = "agent-configured-client",
                    clientName = "Configured Agent Scope Client",
                    redirectUris = new[] { RedirectUri },
                    scopes = new[] { "read", "agent" },
                },
            },
        });
        File.WriteAllText(Path.Combine(data, OAuthClientRegistry.FileName), json);
    }

    private static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static string RepositoryPath(params string[] segments)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        var root = directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
        return Path.Combine(new[] { root }.Concat(segments).ToArray());
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-agent-rbac-tests-" + Guid.NewGuid().ToString("N"));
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
