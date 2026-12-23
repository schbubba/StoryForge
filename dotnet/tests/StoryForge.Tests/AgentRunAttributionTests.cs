using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Executing agent attribution stored on workflow runs (#883).</summary>
public sealed class AgentRunAttributionTests
{
    [Fact]
    public async Task Run_attribution_is_snapshotted_for_single_batch_and_draft_runs()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
        var project = await CreateProjectAsync(owner, csrf, "Attribution project");

        var created = await CreateAgentAsync(
            owner,
            csrf,
            "Snapshot agent",
            "First instructions");
        var agent = created.GetProperty("agent");
        var agentId = agent.GetProperty("agentId").GetString()!;
        var serviceId = agent.GetProperty("serviceIdentityId").GetString()!;
        var token = created.GetProperty("token").GetProperty("token").GetString()!;
        var firstHash = agent.GetProperty("instructionsSha256").GetString()!;
        Assert.Equal(1, agent.GetProperty("currentInstructionRevision").GetInt32());
        await AssignProjectAsync(owner, csrf, project, serviceId, "contributor");

        using var agentClient = Client(server);
        agentClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", token);

        var firstSingle = await StartSingleRunAsync(agentClient, project, "First single");
        var firstBatch = await StartBatchAsync(agentClient, project, 2);
        var draftId = await CreateDraftAsync(owner, csrf);
        var firstDraft = await StartDraftTestAsync(agentClient, project, draftId);

        foreach (var runId in firstBatch.Prepend(firstSingle).Append(firstDraft))
        {
            await AssertRunAttributionAsync(
                owner,
                runId,
                agentId,
                "Snapshot agent",
                1,
                firstHash,
                serviceId);
        }

        await AssertRunSummaryAttributionAsync(
            owner,
            project,
            firstSingle,
            agentId,
            "Snapshot agent",
            1,
            firstHash,
            serviceId);
        await AssertRunSummaryAttributionAsync(
            owner,
            project,
            firstBatch[0],
            agentId,
            "Snapshot agent",
            1,
            firstHash,
            serviceId);
        await AssertRunSummaryAttributionAsync(
            owner,
            project,
            firstDraft,
            agentId,
            "Snapshot agent",
            1,
            firstHash,
            serviceId);

        var agentBase =
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}";
        int secondRevision;
        string secondHash;
        using (var update = await SendAsync(
            owner,
            HttpMethod.Patch,
            agentBase,
            new { instructions = "Second instructions" },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            using var json = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
            secondRevision = json.RootElement.GetProperty("currentInstructionRevision").GetInt32();
            secondHash = json.RootElement.GetProperty("instructionsSha256").GetString()!;
            Assert.Equal(2, secondRevision);
            Assert.NotEqual(firstHash, secondHash);
            Assert.Equal("Snapshot agent", json.RootElement.GetProperty("name").GetString());
        }

        var secondSingle = await StartSingleRunAsync(agentClient, project, "Second single");
        await AssertRunAttributionAsync(
            owner,
            secondSingle,
            agentId,
            "Snapshot agent",
            secondRevision,
            secondHash,
            serviceId);

        using (var rename = await SendAsync(
            owner,
            HttpMethod.Patch,
            agentBase,
            new { name = "Renamed agent" },
            csrf))
        {
            Assert.Equal(HttpStatusCode.OK, rename.StatusCode);
            using var json = JsonDocument.Parse(await rename.Content.ReadAsStringAsync());
            Assert.Equal("Renamed agent", json.RootElement.GetProperty("name").GetString());
            Assert.Equal(secondRevision, json.RootElement.GetProperty("currentInstructionRevision").GetInt32());
            Assert.Equal(secondHash, json.RootElement.GetProperty("instructionsSha256").GetString());
        }

        var secondBatch = await StartBatchAsync(agentClient, project, 1);
        var secondDraft = await StartDraftTestAsync(agentClient, project, draftId);
        await AssertRunAttributionAsync(
            owner,
            secondSingle,
            agentId,
            "Snapshot agent",
            secondRevision,
            secondHash,
            serviceId);
        foreach (var runId in secondBatch.Append(secondDraft))
        {
            await AssertRunAttributionAsync(
                owner,
                runId,
                agentId,
                "Renamed agent",
                secondRevision,
                secondHash,
                serviceId);
        }

        await AssertRunSummaryAttributionAsync(
            owner,
            project,
            secondSingle,
            agentId,
            "Snapshot agent",
            secondRevision,
            secondHash,
            serviceId);
        await AssertRunSummaryAttributionAsync(
            owner,
            project,
            secondBatch[0],
            agentId,
            "Renamed agent",
            secondRevision,
            secondHash,
            serviceId);
        await AssertRunSummaryAttributionAsync(
            owner,
            project,
            secondDraft,
            agentId,
            "Renamed agent",
            secondRevision,
            secondHash,
            serviceId);

        foreach (var runId in firstBatch.Prepend(firstSingle).Append(firstDraft))
        {
            await AssertRunAttributionAsync(
                owner,
                runId,
                agentId,
                "Snapshot agent",
                1,
                firstHash,
                serviceId);
        }

        var humanRun = await StartSingleRunAsync(owner, csrf, project, "Human run");
        await AssertNullAttributionAsync(owner, humanRun, serviceId: null);
        await AssertNullSummaryAttributionAsync(owner, project, humanRun, serviceId: null);

        var plain = await CreateServiceIdentityAsync(owner, csrf, "plain-runner");
        var plainServiceId = plain.GetProperty("serviceIdentityId").GetString()!;
        var plainToken = plain.GetProperty("token").GetString()!;
        await AssignProjectAsync(owner, csrf, project, plainServiceId, "contributor");
        using var plainClient = Client(server);
        plainClient.DefaultRequestHeaders.Authorization =
            new AuthenticationHeaderValue("Bearer", plainToken);
        var plainRun = await StartSingleRunAsync(plainClient, project, "Plain service run");
        await AssertNullAttributionAsync(owner, plainRun, plainServiceId);
        await AssertNullSummaryAttributionAsync(owner, project, plainRun, plainServiceId);

        using var auditResponse = await owner.GetAsync(
            "/api/audit/events?eventType=run.started&limit=200");
        Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
        using var auditJson = JsonDocument.Parse(await auditResponse.Content.ReadAsStringAsync());
        var auditEvents = auditJson.RootElement.GetProperty("items")
            .EnumerateArray()
            .Where(item => item.TryGetProperty("target", out var target)
                && target.TryGetProperty("id", out var targetId)
                && targetId.ValueKind == JsonValueKind.String)
            .GroupBy(item => item.GetProperty("target").GetProperty("id").GetString()!, StringComparer.Ordinal)
            .ToDictionary(group => group.Key, group => group.Last(), StringComparer.Ordinal);

        foreach (var (runId, name, revision, hash) in new[]
        {
            (firstSingle, "Snapshot agent", 1, firstHash),
            (secondSingle, "Snapshot agent", secondRevision, secondHash),
            (firstDraft, "Snapshot agent", 1, firstHash),
            (secondDraft, "Renamed agent", secondRevision, secondHash),
        })
        {
            AssertAuditMetadata(
                auditEvents,
                runId,
                serviceId,
                agentId,
                name,
                revision,
                hash);
        }

        foreach (var runId in firstBatch)
        {
            AssertAuditMetadata(
                auditEvents,
                runId,
                serviceId,
                agentId,
                "Snapshot agent",
                1,
                firstHash);
        }

        foreach (var runId in secondBatch)
        {
            AssertAuditMetadata(
                auditEvents,
                runId,
                serviceId,
                agentId,
                "Renamed agent",
                secondRevision,
                secondHash);
        }

        AssertNullAuditMetadata(auditEvents, humanRun, serviceId: null);
        AssertNullAuditMetadata(auditEvents, plainRun, plainServiceId);
    }

    [Fact]
    public async Task Run_detail_keeps_stored_attribution_when_security_reset_removes_agent_and_revision()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        string runId;
        string agentId;
        string serviceId;
        string storedHash;
        string currentHash;

        await using (var server = await StartNetworkAsync(data.Path))
        {
            using var owner = Client(server);
            var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");
            var project = await CreateProjectAsync(owner, csrf, "Reset attribution project");
            var created = await CreateAgentAsync(
                owner,
                csrf,
                "Reset agent",
                "First instructions");
            var agent = created.GetProperty("agent");
            agentId = agent.GetProperty("agentId").GetString()!;
            serviceId = agent.GetProperty("serviceIdentityId").GetString()!;
            storedHash = agent.GetProperty("instructionsSha256").GetString()!;
            var token = created.GetProperty("token").GetProperty("token").GetString()!;
            await AssignProjectAsync(owner, csrf, project, serviceId, "contributor");

            using var agentClient = Client(server);
            agentClient.DefaultRequestHeaders.Authorization =
                new AuthenticationHeaderValue("Bearer", token);
            runId = await StartSingleRunAsync(agentClient, project, "Run before reset");

            using var update = await SendAsync(
                owner,
                HttpMethod.Patch,
                $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}",
                new { instructions = "Current secret instructions" },
                csrf);
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            using var updated = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
            Assert.Equal(2, updated.RootElement.GetProperty("currentInstructionRevision").GetInt32());
            currentHash = updated.RootElement.GetProperty("instructionsSha256").GetString()!;
            Assert.NotEqual(storedHash, currentHash);
        }

        var security = new SecurityStore(Path.Combine(data.Path, "app.db"));
        security.ResetSecurity();
        Assert.Null(security.GetAgent(OrganizationIds.LocalOrganization, agentId));
        Assert.Null(security.GetAgentRevision(OrganizationIds.LocalOrganization, agentId, 1));
        Assert.Null(security.GetAgentRevision(OrganizationIds.LocalOrganization, agentId, 2));

        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data.Path,
            WorkflowsDirectory = TestWorkflowPackages.AllDirectory,
            UiDirectory = Path.Combine(data.Path, "no-ui"),
        });
        using var client = local.CreateClient();

        using var detail = await client.GetAsync($"/api/runs/{runId}");
        Assert.Equal(HttpStatusCode.OK, detail.StatusCode);
        var detailBody = await detail.Content.ReadAsStringAsync();
        Assert.DoesNotContain("Current secret instructions", detailBody, StringComparison.Ordinal);
        using var json = JsonDocument.Parse(detailBody);
        var root = json.RootElement;
        Assert.Equal(agentId, root.GetProperty("executingAgentId").GetString());
        Assert.Equal("Reset agent", root.GetProperty("executingAgentName").GetString());
        Assert.Equal(1, root.GetProperty("executingAgentInstructionRevision").GetInt32());
        Assert.Equal(storedHash, root.GetProperty("executingAgentInstructionSha256").GetString());
        Assert.Equal(serviceId, root.GetProperty("executingServiceIdentityId").GetString());

        using var revision = await client.GetAsync(
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents/{agentId}/revisions/1");
        Assert.Equal(HttpStatusCode.NotFound, revision.StatusCode);
    }

    [Fact]
    public void Store_migrates_nullable_agent_attribution_columns_and_preserves_existing_runs()
    {
        using var data = new TempDirectory();
        var path = Path.Combine(data.Path, "runs.db");
        using (var connection = new SqliteConnection($"Data Source={path}"))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                CREATE TABLE runs (
                    run_id TEXT PRIMARY KEY,
                    workflow_id TEXT NOT NULL,
                    workflow_version TEXT NOT NULL,
                    package_path TEXT NOT NULL,
                    status TEXT NOT NULL,
                    provider TEXT NULL,
                    model TEXT NULL,
                    inputs_json TEXT NOT NULL,
                    error TEXT NULL,
                    created_at TEXT NOT NULL,
                    updated_at TEXT NOT NULL
                );
                CREATE TABLE approvals (
                    run_id TEXT NOT NULL,
                    step_id TEXT NOT NULL,
                    round INTEGER NOT NULL DEFAULT 1,
                    decision TEXT NOT NULL,
                    actor TEXT NOT NULL,
                    note TEXT NULL,
                    decided_at TEXT NOT NULL,
                    PRIMARY KEY (run_id, step_id, round)
                );
                INSERT INTO runs (
                    run_id, workflow_id, workflow_version, package_path, status,
                    provider, model, inputs_json, error, created_at, updated_at)
                VALUES (
                    'run_legacy', 'example-story', '1.0.0', '/tmp/example-story', 'succeeded',
                    NULL, NULL, '{}', NULL,
                    '2026-12-01T00:00:00.0000000+00:00',
                    '2026-12-01T00:00:00.0000000+00:00');
                """;
            command.ExecuteNonQuery();
        }

        var store = new WorkflowRunStore(path);
        var legacy = store.GetRun("run_legacy");
        Assert.NotNull(legacy);
        Assert.Null(legacy!.ExecutingAgentId);
        Assert.Null(legacy.ExecutingAgentName);
        Assert.Null(legacy.ExecutingAgentInstructionRevision);
        Assert.Null(legacy.ExecutingAgentInstructionSha256);

        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var loaded = loader.Load(RepositoryPath("workflows/example-story"));
        Assert.True(loaded.IsValid);
        store.CreateRun(
            "run_attributed",
            loaded.Package!,
            "{}",
            null,
            null,
            initiatedByUserId: UserIds.LocalOwner,
            executingServiceIdentityId: "svc_attributed",
            executingAgentId: "agent_attributed",
            executingAgentName: "Attributed agent",
            executingAgentInstructionRevision: 3,
            executingAgentInstructionSha256: "attributed-sha");
        var attributed = store.GetRun("run_attributed");
        Assert.NotNull(attributed);
        Assert.Equal("svc_attributed", attributed!.ExecutingServiceIdentityId);
        Assert.Equal("agent_attributed", attributed.ExecutingAgentId);
        Assert.Equal("Attributed agent", attributed.ExecutingAgentName);
        Assert.Equal(3, attributed.ExecutingAgentInstructionRevision);
        Assert.Equal("attributed-sha", attributed.ExecutingAgentInstructionSha256);
        Assert.NotNull(store.GetRun("run_legacy"));

        using var verify = new SqliteConnection($"Data Source={path}");
        verify.Open();
        using var columns = verify.CreateCommand();
        columns.CommandText = "PRAGMA table_info(runs);";
        var info = new Dictionary<string, (string Type, long NotNull)>(StringComparer.Ordinal);
        using (var reader = columns.ExecuteReader())
        {
            while (reader.Read())
            {
                info[reader.GetString(1)] = (reader.GetString(2), reader.GetInt64(3));
            }
        }

        Assert.Equal(("TEXT", 0L), info["executing_agent_id"]);
        Assert.Equal(("TEXT", 0L), info["executing_agent_name"]);
        Assert.Equal(("INTEGER", 0L), info["executing_agent_instruction_revision"]);
        Assert.Equal(("TEXT", 0L), info["executing_agent_instruction_sha256"]);
    }

    private static async Task AssertRunAttributionAsync(
        HttpClient owner,
        string runId,
        string expectedAgentId,
        string expectedName,
        int expectedRevision,
        string expectedHash,
        string expectedServiceId)
    {
        using var response = await owner.GetAsync($"/api/runs/{runId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.Equal(expectedAgentId, root.GetProperty("executingAgentId").GetString());
        Assert.Equal(expectedName, root.GetProperty("executingAgentName").GetString());
        Assert.Equal(expectedRevision, root.GetProperty("executingAgentInstructionRevision").GetInt32());
        Assert.Equal(expectedHash, root.GetProperty("executingAgentInstructionSha256").GetString());
        Assert.Equal(expectedServiceId, root.GetProperty("executingServiceIdentityId").GetString());
        Assert.Equal(UserIds.LocalOwner, root.GetProperty("initiatedByUserId").GetString());
    }

    private static async Task AssertRunSummaryAttributionAsync(
        HttpClient owner,
        string projectId,
        string runId,
        string expectedAgentId,
        string expectedName,
        int expectedRevision,
        string expectedHash,
        string expectedServiceId)
    {
        using var response = await owner.GetAsync(
            $"/api/runs?projectId={Uri.EscapeDataString(projectId)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var item = json.RootElement.EnumerateArray()
            .Single(entry => entry.GetProperty("runId").GetString() == runId);
        Assert.Equal(expectedAgentId, item.GetProperty("executingAgentId").GetString());
        Assert.Equal(expectedName, item.GetProperty("executingAgentName").GetString());
        Assert.Equal(expectedRevision, item.GetProperty("executingAgentInstructionRevision").GetInt32());
        Assert.Equal(expectedHash, item.GetProperty("executingAgentInstructionSha256").GetString());
        Assert.Equal(expectedServiceId, item.GetProperty("executingServiceIdentityId").GetString());
        Assert.Equal(UserIds.LocalOwner, item.GetProperty("initiatedByUserId").GetString());
    }

    private static async Task AssertNullSummaryAttributionAsync(
        HttpClient owner,
        string projectId,
        string runId,
        string? serviceId)
    {
        using var response = await owner.GetAsync(
            $"/api/runs?projectId={Uri.EscapeDataString(projectId)}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var item = json.RootElement.EnumerateArray()
            .Single(entry => entry.GetProperty("runId").GetString() == runId);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("executingAgentId").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("executingAgentName").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("executingAgentInstructionRevision").ValueKind);
        Assert.Equal(JsonValueKind.Null, item.GetProperty("executingAgentInstructionSha256").ValueKind);
        Assert.Equal(serviceId, item.GetProperty("executingServiceIdentityId").GetString());
    }

    private static async Task AssertNullAttributionAsync(
        HttpClient owner,
        string runId,
        string? serviceId)
    {
        using var response = await owner.GetAsync($"/api/runs/{runId}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var root = json.RootElement;
        Assert.Equal(JsonValueKind.Null, root.GetProperty("executingAgentId").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("executingAgentName").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("executingAgentInstructionRevision").ValueKind);
        Assert.Equal(JsonValueKind.Null, root.GetProperty("executingAgentInstructionSha256").ValueKind);
        Assert.Equal(serviceId, root.GetProperty("executingServiceIdentityId").GetString());
    }

    private static void AssertAuditMetadata(
        IReadOnlyDictionary<string, JsonElement> events,
        string runId,
        string serviceId,
        string agentId,
        string name,
        int revision,
        string hash)
    {
        Assert.True(events.TryGetValue(runId, out var entry), $"Missing run.started audit for {runId}");
        var metadata = entry.GetProperty("metadata");
        var actor = entry.GetProperty("actor");
        Assert.Equal("agent", actor.GetProperty("type").GetString());
        Assert.Equal(agentId, actor.GetProperty("id").GetString());
        Assert.Equal(serviceId, metadata.GetProperty("executingServiceIdentityId").GetString());
        Assert.Equal(agentId, metadata.GetProperty("executingAgentId").GetString());
        Assert.Equal(name, metadata.GetProperty("executingAgentName").GetString());
        Assert.Equal(revision, metadata.GetProperty("executingAgentInstructionRevision").GetInt32());
        Assert.Equal(hash, metadata.GetProperty("executingAgentInstructionSha256").GetString());
    }

    private static void AssertNullAuditMetadata(
        IReadOnlyDictionary<string, JsonElement> events,
        string runId,
        string? serviceId)
    {
        Assert.True(events.TryGetValue(runId, out var entry), $"Missing run.started audit for {runId}");
        var actor = entry.GetProperty("actor");
        if (serviceId is null)
        {
            Assert.Equal("human", actor.GetProperty("type").GetString());
        }
        else
        {
            Assert.Equal("service", actor.GetProperty("type").GetString());
            Assert.Equal(JsonValueKind.Null, actor.GetProperty("id").ValueKind);
        }
        var metadata = entry.GetProperty("metadata");
        Assert.Equal(serviceId, metadata.GetProperty("executingServiceIdentityId").GetString());
        Assert.Equal(JsonValueKind.Null, metadata.GetProperty("executingAgentId").ValueKind);
        Assert.Equal(JsonValueKind.Null, metadata.GetProperty("executingAgentName").ValueKind);
        Assert.Equal(JsonValueKind.Null, metadata.GetProperty("executingAgentInstructionRevision").ValueKind);
        Assert.Equal(JsonValueKind.Null, metadata.GetProperty("executingAgentInstructionSha256").ValueKind);
    }

    private static async Task<string> StartSingleRunAsync(
        HttpClient client,
        string projectId,
        string title)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/runs",
            new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId,
                inputs = new { brief = new { title }, context = new { } },
            });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("runId").GetString()!;
    }

    private static async Task<string> StartSingleRunAsync(
        HttpClient owner,
        string csrf,
        string projectId,
        string title)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/runs",
            new
            {
                workflowId = "short-drama-episode",
                version = "1.0.0",
                projectId,
                inputs = new { brief = new { title }, context = new { } },
            },
            csrf);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("runId").GetString()!;
    }

    private static async Task<string[]> StartBatchAsync(
        HttpClient client,
        string projectId,
        int itemCount)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/batches",
            new
            {
                projectId,
                workflowId = "example-story",
                version = "1.0.0",
                items = Enumerable.Range(0, itemCount)
                    .Select(_ => new { inputs = new { } })
                    .ToArray(),
            });
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("runs")
            .EnumerateArray()
            .Select(item => item.GetProperty("runId").GetString()!)
            .ToArray();
    }

    private static async Task<string> CreateDraftAsync(HttpClient owner, string csrf)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/workflow-builder/drafts",
            new { template = "text-generation" },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("draftId").GetString()!;
    }

    private static async Task<string> StartDraftTestAsync(
        HttpClient client,
        string projectId,
        string draftId)
    {
        using var response = await client.PostAsJsonAsync(
            $"/api/workflow-builder/drafts/{draftId}/test",
            new { projectId, inputs = new { } });
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.GetProperty("runId").GetString()!;
    }

    private static async Task AssignProjectAsync(
        HttpClient owner,
        string csrf,
        string projectId,
        string serviceIdentityId,
        string role)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Put,
            $"/api/projects/{projectId}/service-identities/{serviceIdentityId}",
            new { roles = new[] { role } },
            csrf);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static async Task<JsonElement> CreateAgentAsync(
        HttpClient owner,
        string csrf,
        string name,
        string instructions)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/agents",
            new
            {
                name,
                description = "Attribution test agent",
                instructions,
                roles = Array.Empty<string>(),
            },
            csrf);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var json = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return json.RootElement.Clone();
    }

    private static async Task<JsonElement> CreateServiceIdentityAsync(
        HttpClient owner,
        string csrf,
        string name)
    {
        using var response = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/service-identities",
            new
            {
                name,
                roles = new[] { RbacRoles.Viewer },
                scopes = new[] { "read", "run" },
            },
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

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new CookieContainer(),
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
                "storyforge-agent-attribution-tests-" + Guid.NewGuid().ToString("N"));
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
