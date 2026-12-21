using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

public sealed class AgentApiTests
{
    [Fact]
    public async Task Agent_management_api_enforces_permissions_isolation_and_legacy_conflicts()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var project = await CreateProjectAsync(owner, csrf, "Agent project");

        var created = await CreateAgentAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "Support agent");
        var agent = created.GetProperty("agent");
        var agentId = agent.GetProperty("agentId").GetString()!;
        var serviceIdentityId = agent.GetProperty("serviceIdentityId").GetString()!;
        var rawToken = created.GetProperty("token").GetProperty("token").GetString()!;
        var tokenId = created.GetProperty("token").GetProperty("tokenId").GetString()!;
        Assert.StartsWith("sf_svc_", rawToken, StringComparison.Ordinal);
        Assert.Equal("Support agent", agent.GetProperty("name").GetString());
        Assert.Equal("Test description", agent.GetProperty("description").GetString());
        Assert.Equal("Initial instructions", agent.GetProperty("instructions").GetString());
        Assert.Equal(1, agent.GetProperty("currentInstructionRevision").GetInt32());
        Assert.Equal(64, agent.GetProperty("instructionsSha256").GetString()!.Length);
        Assert.Empty(agent.GetProperty("organizationRoles").EnumerateArray());
        Assert.Empty(agent.GetProperty("projectRoles").EnumerateArray());
        Assert.Equal(
            new[] { "agent", "read" },
            created.GetProperty("token").GetProperty("scopes")
                .EnumerateArray().Select(item => item.GetString()).Order().ToArray());
        Assert.Equal(rawToken[..11], created.GetProperty("token").GetProperty("tokenPrefix").GetString());
        Assert.False(agent.GetRawText().Contains(rawToken, StringComparison.Ordinal));
        var tokenMetadata = Assert.Single(agent.GetProperty("tokens").EnumerateArray());
        Assert.Equal(tokenId, tokenMetadata.GetProperty("tokenId").GetString());
        Assert.False(tokenMetadata.TryGetProperty("token", out _));
        Assert.False(tokenMetadata.TryGetProperty("hash", out _));

        using (var list = await owner.GetAsync(
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var body = await list.Content.ReadAsStringAsync();
            Assert.DoesNotContain(rawToken, body, StringComparison.Ordinal);
            using var json = JsonDocument.Parse(body);
            var listed = Assert.Single(json.RootElement.EnumerateArray());
            Assert.Equal(agentId, listed.GetProperty("agentId").GetString());
        }

        using (var detail = await owner.GetAsync(
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}"))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            var body = await detail.Content.ReadAsStringAsync();
            Assert.DoesNotContain(rawToken, body, StringComparison.Ordinal);
            using var json = JsonDocument.Parse(body);
            Assert.Equal(agentId, json.RootElement.GetProperty("agentId").GetString());
            Assert.Equal(serviceIdentityId, json.RootElement.GetProperty("serviceIdentityId").GetString());
        }

        await CreateUserAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "viewer1",
            "viewer-pass-12345",
            ["viewer"]);
        using (var viewer = Client(server))
        {
            await LoginAsync(viewer, "viewer1", "viewer-pass-12345");
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await viewer.GetAsync(
                    $"/api/organizations/{OrganizationIds.LocalOrganization}/agents")).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await viewer.GetAsync(
                    $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}")).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await viewer.PostAsJsonAsync(
                    $"/api/organizations/{OrganizationIds.LocalOrganization}/agents",
                    new { name = "Denied", instructions = "Denied" })).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await viewer.PatchAsJsonAsync(
                    $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}",
                    new { name = "Denied" })).StatusCode);
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await viewer.PostAsync(
                    $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}/disable",
                    null)).StatusCode);
        }

        await CreateUserAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "admin1",
            "admin-pass-12345",
            ["administrator"]);
        using var admin = Client(server);
        await LoginAsync(admin, "admin1", "admin-pass-12345");
        Assert.Equal(
            HttpStatusCode.OK,
            (await admin.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}/agents")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await admin.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}")).StatusCode);

        var plain = await CreateServiceIdentityAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "plain-service",
            [RbacRoles.Viewer],
            ["read", "run"]);
        var plainServiceId = plain.GetProperty("serviceIdentityId").GetString()!;
        var plainToken = plain.GetProperty("token").GetString()!;
        using var plainClient = Client(server);
        plainClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", plainToken);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await plainClient.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}/agents")).StatusCode);
        using var agentClient = Client(server);
        agentClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", rawToken);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.GetAsync(
                $"/api/organizations/{OrganizationIds.LocalOrganization}/agents")).StatusCode);

        using (var serviceList = await owner.GetAsync(
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities"))
        {
            Assert.Equal(HttpStatusCode.OK, serviceList.StatusCode);
            using var json = JsonDocument.Parse(await serviceList.Content.ReadAsStringAsync());
            var linked = json.RootElement.EnumerateArray()
                .Single(item => item.GetProperty("serviceIdentityId").GetString() == serviceIdentityId);
            Assert.Equal(agentId, linked.GetProperty("agentId").GetString());
            var plainItem = json.RootElement.EnumerateArray()
                .Single(item => item.GetProperty("serviceIdentityId").GetString() == plainServiceId);
            Assert.Equal(JsonValueKind.Null, plainItem.GetProperty("agentId").ValueKind);
        }

        using (var serviceDetail = await owner.GetAsync(
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities/{serviceIdentityId}"))
        {
            Assert.Equal(HttpStatusCode.OK, serviceDetail.StatusCode);
            using var json = JsonDocument.Parse(await serviceDetail.Content.ReadAsStringAsync());
            Assert.Equal(agentId, json.RootElement.GetProperty("agentId").GetString());
        }

        var legacyBase =
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities/{serviceIdentityId}";
        foreach (var (method, path, body) in new[]
        {
            (HttpMethod.Patch, legacyBase, (object?)new { name = "Legacy rename" }),
            (HttpMethod.Delete, legacyBase, null),
            (HttpMethod.Post, legacyBase + "/rotate", new { }),
            (HttpMethod.Put, legacyBase + "/roles", new { roles = new[] { "viewer" } }),
        })
        {
            using var conflict = await SendAsync(owner, method, path, body, csrf);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            var text = await conflict.Content.ReadAsStringAsync();
            Assert.Contains("/agents/", text, StringComparison.Ordinal);
        }

        using (var plainConflict = await SendAsync(
            owner,
            HttpMethod.Patch,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities/{plainServiceId}",
            new { name = "Plain renamed" },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, plainConflict.StatusCode);
        }

        using (var assignProject = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/projects/{project}/service-identities/{serviceIdentityId}",
            new { roles = new[] { RbacRoles.Viewer } },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, assignProject.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await agentClient.GetAsync($"/api/projects/{project}")).StatusCode);
        using (var removeProject = await SendAsync(
            owner,
            HttpMethod.Delete,
            $"/api/projects/{project}/service-identities/{serviceIdentityId}",
            null,
            csrf))
        {
            Assert.Equal(HttpStatusCode.NoContent, removeProject.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await agentClient.GetAsync($"/api/projects/{project}")).StatusCode);

        using (var createOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Other agent tenant" },
            csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createOrg.StatusCode);
        }

        string secondOrganizationId;
        using (var orgList = await owner.GetAsync("/api/organizations"))
        {
            using var json = JsonDocument.Parse(await orgList.Content.ReadAsStringAsync());
            secondOrganizationId = json.RootElement.EnumerateArray()
                .Single(item => item.GetProperty("name").GetString() == "Other agent tenant")
                .GetProperty("organizationId").GetString()!;
        }

        var secondCreated = await CreateAgentAsync(
            owner,
            csrf,
            secondOrganizationId,
            "Other tenant agent");
        var secondAgentId = secondCreated.GetProperty("agent").GetProperty("agentId").GetString()!;

        foreach (var (method, path, body) in new[]
        {
            (HttpMethod.Get, $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{secondAgentId}", (object?)null),
            (HttpMethod.Get, $"/api/organizations/{secondOrganizationId}/agents/{agentId}", null),
            (HttpMethod.Patch, $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{secondAgentId}", new { name = "Cross org" }),
            (HttpMethod.Post, $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{secondAgentId}/disable", null),
            (HttpMethod.Post, $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{secondAgentId}/rotate", new { }),
            (HttpMethod.Get, $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{secondAgentId}/revisions/1", null),
        })
        {
            using var response = await SendAsync(owner, method, path, body, csrf);
            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await admin.GetAsync(
                $"/api/organizations/{secondOrganizationId}/agents")).StatusCode);
    }

    [Fact]
    public async Task Agent_api_updates_rotates_disables_enables_and_revokes_with_token_redaction()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var created = await CreateAgentAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "Lifecycle agent");
        var agent = created.GetProperty("agent");
        var agentId = agent.GetProperty("agentId").GetString()!;
        var serviceIdentityId = agent.GetProperty("serviceIdentityId").GetString()!;
        var rawToken = created.GetProperty("token").GetProperty("token").GetString()!;
        var firstHash = agent.GetProperty("instructionsSha256").GetString()!;
        var agentBase = $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}";

        using var agentClient = Client(server);
        agentClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", rawToken);
        using (var me = await agentClient.GetAsync("/api/auth/me"))
        {
            Assert.Equal(HttpStatusCode.OK, me.StatusCode);
            using var json = JsonDocument.Parse(await me.Content.ReadAsStringAsync());
            Assert.Equal(agentId, json.RootElement.GetProperty("agentId").GetString());
            Assert.Equal(serviceIdentityId, json.RootElement.GetProperty("serviceIdentityId").GetString());
            Assert.Equal("service", json.RootElement.GetProperty("principalType").GetString());
            Assert.Equal(
                new[] { "agent", "read" },
                json.RootElement.GetProperty("scopes")
                    .EnumerateArray().Select(item => item.GetString()).Order().ToArray());
        }

        using (var update = await SendAsync(
            owner,
            HttpMethod.Patch,
            agentBase,
            new
            {
                name = "Renamed agent",
                description = "Updated description",
                instructions = "Second instructions",
                roles = new[] { RbacRoles.Administrator },
            },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            using var json = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
            var updated = json.RootElement;
            Assert.Equal("Renamed agent", updated.GetProperty("name").GetString());
            Assert.Equal("Updated description", updated.GetProperty("description").GetString());
            Assert.Equal("Second instructions", updated.GetProperty("instructions").GetString());
            Assert.Equal(2, updated.GetProperty("currentInstructionRevision").GetInt32());
            Assert.NotEqual(firstHash, updated.GetProperty("instructionsSha256").GetString());
            Assert.Equal(
                new[] { RbacRoles.Administrator },
                updated.GetProperty("organizationRoles")
                    .EnumerateArray().Select(item => item.GetString()).ToArray());
        }

        using (var noOp = await SendAsync(
            owner,
            HttpMethod.Patch,
            agentBase,
            new { instructions = "Second instructions" },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, noOp.StatusCode);
            using var json = JsonDocument.Parse(await noOp.Content.ReadAsStringAsync());
            Assert.Equal(2, json.RootElement.GetProperty("currentInstructionRevision").GetInt32());
        }

        using (var tooLong = await SendAsync(
            owner,
            HttpMethod.Patch,
            agentBase,
            new { instructions = new string('a', 65537) },
            csrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, tooLong.StatusCode);
        }

        using (var ownerRole = await SendAsync(
            owner,
            HttpMethod.Patch,
            agentBase,
            new { roles = new[] { RbacRoles.Owner } },
            csrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, ownerRole.StatusCode);
        }

        using (var putOwnerRole = await SendAsync(
            owner,
            HttpMethod.Put,
            agentBase + "/roles",
            new { roles = new[] { RbacRoles.Owner } },
            csrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, putOwnerRole.StatusCode);
        }

        using (var missingRoles = await SendAsync(
            owner,
            HttpMethod.Put,
            agentBase + "/roles",
            new { },
            csrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingRoles.StatusCode);
        }

        using (var nullRoles = await SendAsync(
            owner,
            HttpMethod.Put,
            agentBase + "/roles",
            new { roles = (string[]?)null },
            csrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, nullRoles.StatusCode);
        }

        using (var clearRoles = await SendAsync(
            owner,
            HttpMethod.Put,
            agentBase + "/roles",
            new { roles = Array.Empty<string>() },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, clearRoles.StatusCode);
            using var json = JsonDocument.Parse(await clearRoles.Content.ReadAsStringAsync());
            Assert.Empty(json.RootElement.GetProperty("organizationRoles").EnumerateArray());
        }

        using (var setRoles = await SendAsync(
            owner,
            HttpMethod.Put,
            agentBase + "/roles",
            new { roles = new[] { RbacRoles.Viewer } },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, setRoles.StatusCode);
            using var json = JsonDocument.Parse(await setRoles.Content.ReadAsStringAsync());
            Assert.Equal(
                new[] { RbacRoles.Viewer },
                json.RootElement.GetProperty("organizationRoles")
                    .EnumerateArray().Select(item => item.GetString()).ToArray());
        }

        string rotatedToken;
        using (var rotate = await SendAsync(
            owner,
            HttpMethod.Post,
            agentBase + "/rotate",
            new { tokenName = "Rotated token", expiresInDays = 30 },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, rotate.StatusCode);
            using var json = JsonDocument.Parse(await rotate.Content.ReadAsStringAsync());
            Assert.Equal(agentId, json.RootElement.GetProperty("agentId").GetString());
            Assert.Equal(serviceIdentityId, json.RootElement.GetProperty("serviceIdentityId").GetString());
            var tokenObject = json.RootElement.GetProperty("token");
            rotatedToken = tokenObject.GetProperty("token").GetString()!;
            Assert.StartsWith("sf_svc_", rotatedToken, StringComparison.Ordinal);
            Assert.Equal(rotatedToken[..11], tokenObject.GetProperty("tokenPrefix").GetString());
            Assert.Equal(
                new[] { "agent", "read" },
                tokenObject.GetProperty("scopes")
                    .EnumerateArray().Select(item => item.GetString()).Order().ToArray());
        }

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await agentClient.GetAsync("/api/agents/me")).StatusCode);
        agentClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", rotatedToken);
        Assert.Equal(
            HttpStatusCode.OK,
            (await agentClient.GetAsync("/api/agents/me")).StatusCode);

        using (var detail = await owner.GetAsync(agentBase))
        {
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
            var body = await detail.Content.ReadAsStringAsync();
            Assert.DoesNotContain(rawToken, body, StringComparison.Ordinal);
            Assert.DoesNotContain(rotatedToken, body, StringComparison.Ordinal);
            using var json = JsonDocument.Parse(body);
            var tokens = json.RootElement.GetProperty("tokens").EnumerateArray().ToArray();
            Assert.Equal(2, tokens.Length);
            Assert.Single(tokens, token => token.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
            Assert.Single(tokens, token => token.GetProperty("revokedAt").ValueKind != JsonValueKind.Null);
        }

        using (var disable = await SendAsync(owner, HttpMethod.Post, agentBase + "/disable", null, csrf))
        {
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
            using var json = JsonDocument.Parse(await disable.Content.ReadAsStringAsync());
            Assert.Equal("disabled", json.RootElement.GetProperty("status").GetString());
            Assert.Single(
                json.RootElement.GetProperty("tokens").EnumerateArray(),
                token => token.GetProperty("revokedAt").ValueKind == JsonValueKind.Null);
        }

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await agentClient.GetAsync("/api/agents/me")).StatusCode);

        using (var enable = await SendAsync(owner, HttpMethod.Post, agentBase + "/enable", null, csrf))
        {
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
            using var json = JsonDocument.Parse(await enable.Content.ReadAsStringAsync());
            Assert.Equal("active", json.RootElement.GetProperty("status").GetString());
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await agentClient.GetAsync("/api/agents/me")).StatusCode);

        using (var revoke = await SendAsync(owner, HttpMethod.Post, agentBase + "/revoke", null, csrf))
        {
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
            using var json = JsonDocument.Parse(await revoke.Content.ReadAsStringAsync());
            Assert.Equal("revoked", json.RootElement.GetProperty("status").GetString());
            Assert.All(
                json.RootElement.GetProperty("tokens").EnumerateArray(),
                token => Assert.NotEqual(
                    JsonValueKind.Null,
                    token.GetProperty("revokedAt").ValueKind));
        }

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await agentClient.GetAsync("/api/agents/me")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync(agentBase + "/revisions/1")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync(agentBase + "/revisions/2")).StatusCode);

        foreach (var (method, path, body) in new[]
        {
            (HttpMethod.Post, agentBase + "/enable", (object?)null),
            (HttpMethod.Post, agentBase + "/disable", null),
            (HttpMethod.Post, agentBase + "/rotate", new { }),
            (HttpMethod.Patch, agentBase, new { name = "Revoked rename" }),
        })
        {
            using var conflict = await SendAsync(owner, method, path, body, csrf);
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
        }

        using (var delete = await SendAsync(
            owner,
            HttpMethod.Delete,
            agentBase,
            null,
            csrf))
        {
            Assert.True(
                delete.StatusCode is HttpStatusCode.NotFound
                    or HttpStatusCode.MethodNotAllowed,
                $"Unexpected delete status {delete.StatusCode}.");
        }
    }

    [Fact]
    public async Task Agent_self_read_and_auth_me_require_linked_agent_and_read_scope()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var first = await CreateAgentAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "Self agent one");
        var second = await CreateAgentAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "Self agent two");
        var firstAgent = first.GetProperty("agent");
        var firstAgentId = firstAgent.GetProperty("agentId").GetString()!;
        var firstServiceId = firstAgent.GetProperty("serviceIdentityId").GetString()!;
        var firstToken = first.GetProperty("token").GetProperty("token").GetString()!;
        var secondAgentId = second.GetProperty("agent").GetProperty("agentId").GetString()!;
        var secondToken = second.GetProperty("token").GetProperty("token").GetString()!;

        using (var ownerMe = await owner.GetAsync("/api/auth/me"))
        {
            using var json = JsonDocument.Parse(await ownerMe.Content.ReadAsStringAsync());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("agentId").ValueKind);
        }

        var plain = await CreateServiceIdentityAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "Self read plain service",
            [RbacRoles.Viewer],
            ["read", "run"]);
        var plainToken = plain.GetProperty("token").GetString()!;
        using var plainClient = Client(server);
        plainClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", plainToken);
        using (var plainMe = await plainClient.GetAsync("/api/auth/me"))
        {
            Assert.Equal(HttpStatusCode.OK, plainMe.StatusCode);
            using var json = JsonDocument.Parse(await plainMe.Content.ReadAsStringAsync());
            Assert.Equal(JsonValueKind.Null, json.RootElement.GetProperty("agentId").ValueKind);
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await plainClient.GetAsync("/api/agents/me")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync("/api/agents/me")).StatusCode);

        using var firstClient = Client(server);
        firstClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", firstToken);
        using (var self = await firstClient.GetAsync("/api/agents/me"))
        {
            Assert.Equal(HttpStatusCode.OK, self.StatusCode);
            var body = await self.Content.ReadAsStringAsync();
            Assert.DoesNotContain(firstToken, body, StringComparison.Ordinal);
            using var json = JsonDocument.Parse(body);
            Assert.Equal(firstAgentId, json.RootElement.GetProperty("agentId").GetString());
            Assert.Equal(firstServiceId, json.RootElement.GetProperty("serviceIdentityId").GetString());
            Assert.Equal("Self agent one", json.RootElement.GetProperty("name").GetString());
            Assert.Equal("Initial instructions", json.RootElement.GetProperty("instructions").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("currentInstructionRevision").GetInt32());
            Assert.Empty(json.RootElement.GetProperty("organizationRoles").EnumerateArray());
        }

        using var secondClient = Client(server);
        secondClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", secondToken);
        using (var self = await secondClient.GetAsync("/api/agents/me"))
        {
            Assert.Equal(HttpStatusCode.OK, self.StatusCode);
            using var json = JsonDocument.Parse(await self.Content.ReadAsStringAsync());
            Assert.Equal(secondAgentId, json.RootElement.GetProperty("agentId").GetString());
        }

        var tampered = await CreateAgentAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "No read agent");
        var tamperedToken = tampered.GetProperty("token").GetProperty("token").GetString()!;
        var tamperedTokenId = tampered.GetProperty("token").GetProperty("tokenId").GetString()!;
        using (var connection = new SqliteConnection($"Data Source={Path.Combine(data.Path, "app.db")}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText =
                "UPDATE service_identity_tokens SET scopes = 'agent' WHERE token_id = $id;";
            command.Parameters.AddWithValue("$id", tamperedTokenId);
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        using var tamperedClient = Client(server);
        tamperedClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", tamperedToken);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await tamperedClient.GetAsync("/api/agents/me")).StatusCode);

        foreach (var forbiddenScopes in new[]
        {
            "admin",
            "read admin",
            "run",
            "approve",
            "audit-read",
        })
        {
            using (var connection = new SqliteConnection($"Data Source={Path.Combine(data.Path, "app.db")}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText =
                    "UPDATE service_identity_tokens SET scopes = $scopes WHERE token_id = $id;";
                command.Parameters.AddWithValue("$scopes", forbiddenScopes);
                command.Parameters.AddWithValue("$id", tamperedTokenId);
                Assert.Equal(1, command.ExecuteNonQuery());
            }

            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await tamperedClient.GetAsync("/api/agents/me")).StatusCode);
        }

        using (var disable = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{firstAgentId}/disable",
            null,
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, disable.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await firstClient.GetAsync("/api/agents/me")).StatusCode);
        using (var enable = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{firstAgentId}/enable",
            null,
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, enable.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await firstClient.GetAsync("/api/agents/me")).StatusCode);
        using (var revoke = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{firstAgentId}/revoke",
            null,
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.Unauthorized,
            (await firstClient.GetAsync("/api/agents/me")).StatusCode);
    }

    [Fact]
    public async Task Agent_revision_history_is_immutable_and_returns_404_when_missing()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var created = await CreateAgentAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "Revision agent",
            instructions: "First\r\ninstructions");
        var agent = created.GetProperty("agent");
        var agentId = agent.GetProperty("agentId").GetString()!;
        var rawToken = created.GetProperty("token").GetProperty("token").GetString()!;
        var revisionBase =
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}/revisions";
        var agentBase =
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}";

        string firstHash;
        using (var first = await owner.GetAsync(revisionBase + "/1"))
        {
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            using var json = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
            Assert.Equal(agentId, json.RootElement.GetProperty("agentId").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("revision").GetInt32());
            Assert.Equal("First\ninstructions", json.RootElement.GetProperty("instructions").GetString());
            firstHash = json.RootElement.GetProperty("instructionsSha256").GetString()!;
            Assert.Equal(64, firstHash.Length);
            Assert.Equal(
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("First\ninstructions")))
                    .ToLowerInvariant(),
                firstHash);
        }

        using (var update = await SendAsync(
            owner,
            HttpMethod.Patch,
            agentBase,
            new { instructions = "Second\r\ninstructions" },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using (var firstAgain = await owner.GetAsync(revisionBase + "/1"))
        {
            Assert.Equal(HttpStatusCode.OK, firstAgain.StatusCode);
            using var json = JsonDocument.Parse(await firstAgain.Content.ReadAsStringAsync());
            Assert.Equal("First\ninstructions", json.RootElement.GetProperty("instructions").GetString());
            Assert.Equal(firstHash, json.RootElement.GetProperty("instructionsSha256").GetString());
        }

        using (var second = await owner.GetAsync(revisionBase + "/2"))
        {
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            using var json = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
            Assert.Equal(2, json.RootElement.GetProperty("revision").GetInt32());
            Assert.Equal("Second\ninstructions", json.RootElement.GetProperty("instructions").GetString());
            Assert.NotEqual(firstHash, json.RootElement.GetProperty("instructionsSha256").GetString());
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync(revisionBase + "/99")).StatusCode);
        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync(revisionBase + "/0")).StatusCode);

        await CreateUserAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "viewer1",
            "viewer-pass-12345",
            ["viewer"]);
        using (var viewer = Client(server))
        {
            await LoginAsync(viewer, "viewer1", "viewer-pass-12345");
            Assert.Equal(
                HttpStatusCode.Forbidden,
                (await viewer.GetAsync(revisionBase + "/1")).StatusCode);
        }

        using var agentClient = Client(server);
        agentClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", rawToken);
        Assert.Equal(
            HttpStatusCode.Forbidden,
            (await agentClient.GetAsync(revisionBase + "/1")).StatusCode);

        using (var createOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Revision other tenant" },
            csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createOrg.StatusCode);
        }

        string otherOrganizationId;
        using (var organizations = await owner.GetAsync("/api/organizations"))
        {
            using var json = JsonDocument.Parse(await organizations.Content.ReadAsStringAsync());
            otherOrganizationId = json.RootElement.EnumerateArray()
                .Single(item => item.GetProperty("name").GetString() == "Revision other tenant")
                .GetProperty("organizationId").GetString()!;
        }

        Assert.Equal(
            HttpStatusCode.NotFound,
            (await owner.GetAsync(
                $"/api/organizations/{otherOrganizationId}/agents/{agentId}/revisions/1")).StatusCode);

        using (var revoke = await SendAsync(owner, HttpMethod.Post, agentBase + "/revoke", null, csrf))
        {
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
        }

        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync(revisionBase + "/1")).StatusCode);
        Assert.Equal(
            HttpStatusCode.OK,
            (await owner.GetAsync(revisionBase + "/2")).StatusCode);

        using var noOp = await SendAsync(
            owner,
            HttpMethod.Patch,
            agentBase,
            new { instructions = "Second instructions" },
            csrf);
        Assert.Equal(HttpStatusCode.Conflict, noOp.StatusCode);
    }

    [Fact]
    public async Task Agent_api_rejects_invalid_create_and_update_without_orphan_rows()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var databasePath = Path.Combine(data.Path, "app.db");
        var tables = new[]
        {
            "organization_agents",
            "organization_agent_revisions",
            "service_identities",
            "service_identity_tokens",
            "role_assignments",
        };
        var before = tables.ToDictionary(table => table, table => CountRows(databasePath, table));

        foreach (var body in new object[]
        {
            new { name = "Owner agent", instructions = "Valid instructions", roles = new[] { RbacRoles.Owner } },
            new { name = "Long agent", instructions = new string('a', 65537), roles = Array.Empty<string>() },
            new { name = "Control agent", instructions = "Bad\u0001instructions", roles = Array.Empty<string>() },
            new { name = " ", instructions = "Valid instructions", roles = Array.Empty<string>() },
            new { name = "Admin scope agent", instructions = "Valid instructions", scopes = new[] { "read", "agent", "admin" } },
            new { name = "Run scope agent", instructions = "Valid instructions", scopes = new[] { "read", "agent", "run" } },
            new { name = "Empty scope agent", instructions = "Valid instructions", scopes = Array.Empty<string>() },
        })
        {
            using var response = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{OrganizationIds.LocalOrganization}/agents",
                body,
                csrf);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        Assert.All(
            tables,
            table => Assert.Equal(before[table], CountRows(databasePath, table)));

        using (var fixedScoped = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents",
            new
            {
                name = "Scoped agent",
                instructions = "Valid instructions",
                scopes = new[] { "read", "agent" },
            },
            csrf))
        {
            Assert.Equal(HttpStatusCode.Created, fixedScoped.StatusCode);
            using var json = JsonDocument.Parse(await fixedScoped.Content.ReadAsStringAsync());
            Assert.Equal(
                new[] { "agent", "read" },
                json.RootElement.GetProperty("token").GetProperty("scopes")
                    .EnumerateArray().Select(item => item.GetString()).Order().ToArray());
        }

        var created = await CreateAgentAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "Atomic agent",
            roles: [RbacRoles.Viewer]);
        var agentId = created.GetProperty("agent").GetProperty("agentId").GetString()!;
        var agentBase = $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}";
        var afterValidCreate = tables.ToDictionary(
            table => table,
            table => CountRows(databasePath, table));

        foreach (var body in new object[]
        {
            new { instructions = new string('a', 65537) },
            new { instructions = "Bad\u0001instructions" },
            new { roles = new[] { RbacRoles.Owner } },
            new { roles = new[] { "not-a-role" } },
        })
        {
            using var response = await SendAsync(owner, HttpMethod.Patch, agentBase, body, csrf);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }

        using (var putRoles = await SendAsync(
            owner,
            HttpMethod.Put,
            agentBase + "/roles",
            new { roles = new[] { RbacRoles.Owner } },
            csrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, putRoles.StatusCode);
        }

        using (var missingRoles = await SendAsync(
            owner,
            HttpMethod.Put,
            agentBase + "/roles",
            new { },
            csrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingRoles.StatusCode);
        }

        using (var rotateInvalidScopes = await SendAsync(
            owner,
            HttpMethod.Post,
            agentBase + "/rotate",
            new { scopes = new[] { "read", "agent", "run" } },
            csrf))
        {
            Assert.Equal(HttpStatusCode.BadRequest, rotateInvalidScopes.StatusCode);
        }

        Assert.All(
            tables,
            table => Assert.Equal(afterValidCreate[table], CountRows(databasePath, table)));
        using var detail = await owner.GetAsync(agentBase);
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        using var detailJson = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        Assert.Equal(1, detailJson.RootElement.GetProperty("currentInstructionRevision").GetInt32());
        Assert.Equal("Initial instructions", detailJson.RootElement.GetProperty("instructions").GetString());
        Assert.Equal(
            new[] { RbacRoles.Viewer },
            detailJson.RootElement.GetProperty("organizationRoles")
                .EnumerateArray().Select(item => item.GetString()).ToArray());
    }

    [Fact]
    public async Task Agent_api_rolls_back_audit_failures_without_orphan_rows()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var created = await CreateAgentAsync(
            owner,
            csrf,
            OrganizationIds.LocalOrganization,
            "Rollback API agent",
            roles: [RbacRoles.Viewer]);
        var agent = created.GetProperty("agent");
        var agentId = agent.GetProperty("agentId").GetString()!;
        var serviceIdentityId = agent.GetProperty("serviceIdentityId").GetString()!;
        var tokenId = created.GetProperty("token").GetProperty("tokenId").GetString()!;
        var agentBase = $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}";
        var databasePath = Path.Combine(data.Path, "app.db");
        var tables = new[]
        {
            "organization_agents",
            "organization_agent_revisions",
            "service_identities",
            "service_identity_tokens",
        };
        var baseline = tables.ToDictionary(table => table, table => CountRows(databasePath, table));
        using var auditConnection = new SqliteConnection($"Data Source={Path.Combine(data.Path, "audit.db")}");
        auditConnection.Open();
        using (var trigger = auditConnection.CreateCommand())
        {
            trigger.CommandText = """
                CREATE TRIGGER fail_agent_audit
                BEFORE INSERT ON audit_events
                BEGIN
                    SELECT RAISE(ABORT, 'forced audit failure');
                END;
                """;
            trigger.ExecuteNonQuery();
        }

        Directory.CreateDirectory(Path.Combine(data.Path, "audit-outbox.ndjson"));

        try
        {
            using (var create = await SendAsync(
                owner,
                HttpMethod.Post,
                $"/api/organizations/{OrganizationIds.LocalOrganization}/agents",
                new
                {
                    name = "Uncommitted API agent",
                    instructions = "Uncommitted instructions",
                },
                csrf))
            {
                Assert.False(create.IsSuccessStatusCode);
            }

            Assert.All(
                tables,
                table => Assert.Equal(baseline[table], CountRows(databasePath, table)));

            using (var update = await SendAsync(
                owner,
                HttpMethod.Patch,
                agentBase,
                new { instructions = "Uncommitted update" },
                csrf))
            {
                Assert.False(update.IsSuccessStatusCode);
            }

            using (var updateDetails = await SendAsync(
                owner,
                HttpMethod.Patch,
                agentBase,
                new { name = "Uncommitted rename" },
                csrf))
            {
                Assert.False(updateDetails.IsSuccessStatusCode);
            }

            using (var updateRoles = await SendAsync(
                owner,
                HttpMethod.Patch,
                agentBase,
                new { roles = new[] { RbacRoles.Manager } },
                csrf))
            {
                Assert.False(updateRoles.IsSuccessStatusCode);
            }

            using (var combinedUpdate = await SendAsync(
                owner,
                HttpMethod.Patch,
                agentBase,
                new
                {
                    name = "Uncommitted combined rename",
                    description = "Uncommitted combined description",
                    instructions = "Uncommitted combined instructions",
                    roles = new[] { RbacRoles.Manager },
                },
                csrf))
            {
                Assert.False(combinedUpdate.IsSuccessStatusCode);
            }

            using (var rotate = await SendAsync(
                owner,
                HttpMethod.Post,
                agentBase + "/rotate",
                new { },
                csrf))
            {
                Assert.False(rotate.IsSuccessStatusCode);
            }

            using (var disable = await SendAsync(
                owner,
                HttpMethod.Post,
                agentBase + "/disable",
                null,
                csrf))
            {
                Assert.False(disable.IsSuccessStatusCode);
            }

            using (var revoke = await SendAsync(
                owner,
                HttpMethod.Post,
                agentBase + "/revoke",
                null,
                csrf))
            {
                Assert.False(revoke.IsSuccessStatusCode);
            }

            Assert.All(
                tables,
                table => Assert.Equal(baseline[table], CountRows(databasePath, table)));
            var detail = await owner.GetStringAsync(agentBase);
            using var json = JsonDocument.Parse(detail);
            Assert.Equal("Rollback API agent", json.RootElement.GetProperty("name").GetString());
            Assert.Equal("Initial instructions", json.RootElement.GetProperty("instructions").GetString());
            Assert.Equal(1, json.RootElement.GetProperty("currentInstructionRevision").GetInt32());
            Assert.Equal("active", json.RootElement.GetProperty("status").GetString());
            Assert.Equal(
                new[] { RbacRoles.Viewer },
                json.RootElement.GetProperty("organizationRoles")
                    .EnumerateArray().Select(item => item.GetString()).ToArray());
            var tokenMetadata = Assert.Single(json.RootElement.GetProperty("tokens").EnumerateArray());
            Assert.Equal(tokenId, tokenMetadata.GetProperty("tokenId").GetString());
            Assert.Equal(JsonValueKind.Null, tokenMetadata.GetProperty("revokedAt").ValueKind);
            Assert.Equal(1, CountRowsByService(databasePath, "service_identity_tokens", serviceIdentityId));
        }
        finally
        {
            using var drop = auditConnection.CreateCommand();
            drop.CommandText = "DROP TRIGGER IF EXISTS fail_agent_audit;";
            drop.ExecuteNonQuery();
        }
    }

    private static long CountRowsByService(string databasePath, string table, string serviceIdentityId)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table} WHERE service_identity_id = $id;";
        command.Parameters.AddWithValue("$id", serviceIdentityId);
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static long CountRows(string databasePath, string table)
    {
        using var connection = new SqliteConnection($"Data Source={databasePath}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM {table};";
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private static async Task<JsonElement> CreateAgentAsync(
        HttpClient owner,
        string csrf,
        string organizationId,
        string name,
        string instructions = "Initial instructions",
        string[]? roles = null)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/agents",
            new
            {
                name,
                description = "Test description",
                instructions,
                roles = roles ?? [],
            },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private static async Task<JsonElement> CreateServiceIdentityAsync(
        HttpClient owner,
        string csrf,
        string organizationId,
        string name,
        string[] roles,
        string[] scopes)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{organizationId}/service-identities",
            new { name, roles, scopes },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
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
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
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
            WorkflowsDirectory = RepositoryPath("workflows"),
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
                "storyforge-agent-api-tests-" + Guid.NewGuid().ToString("N"));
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
