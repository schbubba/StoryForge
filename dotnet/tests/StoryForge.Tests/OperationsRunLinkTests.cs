using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>P2.1 durable run request keys, run links and operation run start.</summary>
public sealed class OperationsRunLinkTests
{
    [Fact]
    public void Run_store_migrates_existing_database_and_scopes_request_keys_by_organization()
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
        Assert.Null(legacy!.RequestKey);
        Assert.Null(legacy.OrganizationId);

        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var loaded = loader.Load(RepositoryPath("workflows/example-story"));
        Assert.True(loaded.IsValid);
        var package = loaded.Package!;
        static WorkflowRunSeed Seed(
            string runId,
            WorkflowPackage package,
            string? organizationId,
            string? requestKey) =>
            new(
                runId,
                package,
                "{}",
                null,
                null,
                null,
                null,
                null,
                null,
                OrganizationId: organizationId,
                RequestKey: requestKey);

        var first = store.CreateRuns([Seed("run_a", package, "org_a", "req-1")]);
        Assert.True(first[0].Created);
        Assert.Equal("run_a", first[0].RunId);

        var duplicate = store.CreateRuns([Seed("run_a_retry", package, "org_a", "req-1")]);
        Assert.False(duplicate[0].Created);
        Assert.Equal("run_a", duplicate[0].RunId);

        var otherOrg = store.CreateRuns([Seed("run_b", package, "org_b", "req-1")]);
        Assert.True(otherOrg[0].Created);
        Assert.Equal("run_b", otherOrg[0].RunId);

        var stored = store.GetRun("run_a");
        Assert.NotNull(stored);
        Assert.Equal("req-1", stored!.RequestKey);
        Assert.Equal("org_a", stored.OrganizationId);
        Assert.Equal("run_a", store.FindRunByRequestKey("org_a", "req-1")?.RunId);
        Assert.Null(store.FindRunByRequestKey("org_a", "missing"));
        Assert.NotNull(store.GetRun("run_legacy"));

        Assert.Throws<ArgumentException>(
            () => store.CreateRuns([Seed("run_bad_key", package, "org_a", "bad key!")]));
        Assert.Throws<ArgumentException>(
            () => store.CreateRuns([Seed("run_no_org", package, null, "req-no-org")]));
        Assert.Throws<ArgumentException>(
            () => store.CreateRuns(
                [Seed("run_long", package, "org_a", new string('x', 129))]));

        using var verify = new SqliteConnection($"Data Source={path}");
        verify.Open();
        using var index = verify.CreateCommand();
        index.CommandText = """
            SELECT sql FROM sqlite_master
            WHERE type = 'index' AND name = 'runs_org_request_key';
            """;
        var sql = index.ExecuteScalar() as string;
        Assert.NotNull(sql);
        Assert.Contains("request_key IS NOT NULL", sql, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Concurrent_starts_with_one_request_key_create_one_run()
    {
        using var data = new TempDirectory();
        var store = new WorkflowRunStore(Path.Combine(data.Path, "runs.db"));
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var package = loader.Load(RepositoryPath("workflows/example-story")).Package!;

        var tasks = Enumerable.Range(0, 8)
            .Select(index => Task.Run(() => store.CreateRuns(
                [
                    new WorkflowRunSeed(
                        $"run_concurrent_{index}",
                        package,
                        "{}",
                        null,
                        null,
                        null,
                        null,
                        null,
                        null,
                        OrganizationId: "org_a",
                        RequestKey: "same-request"),
                ])[0]))
            .ToArray();
        var results = await Task.WhenAll(tasks);

        var winner = Assert.Single(results, result => result.Created);
        Assert.All(results, result => Assert.Equal(winner.RunId, result.RunId));
        var runs = store.ListRuns();
        Assert.Single(runs, run => run.RequestKey == "same-request");
    }

    [Fact]
    public async Task Local_host_persists_request_keys_links_versions_and_operation_run_starts()
    {
        using var data = new TempDirectory();
        string operationId;
        string projectId;
        string workItemId;
        string operationRunId;
        string directRunId;
        string workItemLinkId;

        await using (var server = await StartLocalAsync(data.Path))
        using (var client = server.CreateClient())
        {
            using (var import = await SendAsync(client, HttpMethod.Post,
                       "/api/operations/definition-samples/import",
                       new { sampleKey = "professional-services", version = "v1" },
                       idempotencyKey: "import"))
            {
                Assert.Equal(HttpStatusCode.OK, import.StatusCode);
            }

            using (var operation = await SendAsync(client, HttpMethod.Post, "/api/operations", new
                   {
                       operationTypeKey = "engagement",
                       title = "Run link engagement",
                       fields = new { engagement_summary = "Intake", service_line = "advisory" },
                   }, idempotencyKey: "op"))
            {
                Assert.Equal(HttpStatusCode.Created, operation.StatusCode);
                using var body = JsonDocument.Parse(await operation.Content.ReadAsStringAsync());
                operationId = body.RootElement.GetProperty("operationId").GetString()!;
            }

            using (var project = await client.PostAsJsonAsync(
                       "/api/projects", new { name = "Run link project" }))
            {
                Assert.Equal(HttpStatusCode.Created, project.StatusCode);
                using var body = JsonDocument.Parse(await project.Content.ReadAsStringAsync());
                projectId = body.RootElement.GetProperty("projectId").GetString()!;
            }

            using (var workItem = await SendAsync(client, HttpMethod.Post,
                       "/api/operations/work-items", new
                       {
                           title = "Link work item",
                           kind = "task",
                           operationId,
                       }, idempotencyKey: "work"))
            {
                Assert.Equal(HttpStatusCode.Created, workItem.StatusCode);
                using var body = JsonDocument.Parse(await workItem.Content.ReadAsStringAsync());
                workItemId = body.RootElement.GetProperty("workItemId").GetString()!;
            }

            using (var projectLink = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/{operationId}/links", new
                       {
                           relation = "project_context",
                           targetType = "project",
                           targetId = projectId,
                       }, idempotencyKey: "op-project"))
            {
                Assert.Equal(HttpStatusCode.Created, projectLink.StatusCode);
            }

            using (var badConnections = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/{operationId}/runs", new
                       {
                           workflowId = "example-story",
                           version = "1.0.0",
                           inputs = new { },
                           connections = new { provider = 1 },
                           requestKey = "op-run-bad",
                       }, idempotencyKey: "op-run-bad-connections"))
            {
                Assert.Equal(HttpStatusCode.BadRequest, badConnections.StatusCode);
            }

            using (var start = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/{operationId}/runs", new
                       {
                           workflowId = "example-story",
                           version = "1.0.0",
                           inputs = new { },
                           requestKey = "op-run-req-1",
                       }, idempotencyKey: "op-run-1"))
            {
                Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
                using var body = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
                operationRunId = body.RootElement.GetProperty("runId").GetString()!;
                Assert.Equal("op-run-req-1", body.RootElement.GetProperty("requestKey").GetString());
                Assert.False(body.RootElement.GetProperty("reused").GetBoolean());
                var link = body.RootElement.GetProperty("link");
                Assert.Equal("operation", link.GetProperty("sourceType").GetString());
                Assert.Equal("run", link.GetProperty("targetType").GetString());
                Assert.Equal(operationRunId, link.GetProperty("targetId").GetString());
                Assert.Equal("assigned_run", link.GetProperty("relation").GetString());
            }

            using (var replay = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/{operationId}/runs", new
                       {
                           workflowId = "example-story",
                           version = "1.0.0",
                           inputs = new { },
                           requestKey = "op-run-req-1",
                       }, idempotencyKey: "op-run-1"))
            {
                Assert.Equal(HttpStatusCode.Accepted, replay.StatusCode);
                Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var values));
                Assert.Equal("true", values!.Single());
                using var body = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
                Assert.Equal(operationRunId, body.RootElement.GetProperty("runId").GetString());
            }

            using (var retry = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/{operationId}/runs", new
                       {
                           workflowId = "example-story",
                           version = "1.0.0",
                           inputs = new { },
                           requestKey = "op-run-req-1",
                       }, idempotencyKey: "op-run-2"))
            {
                Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
                using var body = JsonDocument.Parse(await retry.Content.ReadAsStringAsync());
                Assert.Equal(operationRunId, body.RootElement.GetProperty("runId").GetString());
                Assert.True(body.RootElement.GetProperty("reused").GetBoolean());
                Assert.Equal(
                    "operation",
                    body.RootElement.GetProperty("link").GetProperty("sourceType").GetString());
            }

            using (var links = await client.GetAsync($"/api/operations/{operationId}/links"))
            {
                Assert.Equal(HttpStatusCode.OK, links.StatusCode);
                using var body = JsonDocument.Parse(await links.Content.ReadAsStringAsync());
                Assert.Single(
                    body.RootElement.GetProperty("items").EnumerateArray(),
                    item => item.GetProperty("targetType").GetString() == "run");
            }

            using (var start = await SendAsync(client, HttpMethod.Post, "/api/runs", new
                   {
                       projectId,
                       workflowId = "example-story",
                       version = "1.0.0",
                       inputs = new { },
                       requestKey = "direct-run-req-1",
                   }))
            {
                Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
                using var body = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
                directRunId = body.RootElement.GetProperty("runId").GetString()!;
                Assert.Equal(
                    "direct-run-req-1",
                    body.RootElement.GetProperty("requestKey").GetString());
                Assert.False(body.RootElement.GetProperty("reused").GetBoolean());
            }

            using (var retry = await SendAsync(client, HttpMethod.Post, "/api/runs", new
                   {
                       projectId,
                       workflowId = "example-story",
                       version = "1.0.0",
                       inputs = new { },
                       requestKey = "direct-run-req-1",
                   }))
            {
                Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
                using var body = JsonDocument.Parse(await retry.Content.ReadAsStringAsync());
                Assert.Equal(directRunId, body.RootElement.GetProperty("runId").GetString());
                Assert.True(body.RootElement.GetProperty("reused").GetBoolean());
            }

            using (var wrongVersion = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/{operationId}/links", new
                       {
                           relation = "assigned_run",
                           targetType = "run",
                           targetId = operationRunId,
                           targetVersion = 1,
                       }, idempotencyKey: "run-with-version"))
            {
                Assert.Equal(HttpStatusCode.BadRequest, wrongVersion.StatusCode);
            }

            using (var secondProject = await client.PostAsJsonAsync(
                       "/api/projects", new { name = "Second run link project" }))
            {
                Assert.Equal(HttpStatusCode.Created, secondProject.StatusCode);
                using var body = JsonDocument.Parse(await secondProject.Content.ReadAsStringAsync());
                var secondProjectId = body.RootElement.GetProperty("projectId").GetString()!;
                using var crossProject = await SendAsync(client, HttpMethod.Post, "/api/runs", new
                {
                    projectId = secondProjectId,
                    workflowId = "example-story",
                    version = "1.0.0",
                    inputs = new { },
                    requestKey = "direct-run-req-1",
                });
                Assert.Equal(HttpStatusCode.Conflict, crossProject.StatusCode);
                using var crossOperation = await SendAsync(client, HttpMethod.Post,
                    $"/api/operations/{operationId}/runs", new
                    {
                        workflowId = "example-story",
                        version = "1.0.0",
                        projectId = secondProjectId,
                        inputs = new { },
                        requestKey = "op-run-req-1",
                    }, idempotencyKey: "op-run-cross-project");
                Assert.Equal(HttpStatusCode.Conflict, crossOperation.StatusCode);
            }

            using (var workItemLink = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/work-items/{workItemId}/links", new
                       {
                           relation = "related",
                           targetType = "operation",
                           targetId = operationId,
                       }, idempotencyKey: "work-item-link"))
            {
                var workItemLinkText = await workItemLink.Content.ReadAsStringAsync();
                Assert.True(
                    workItemLink.StatusCode == HttpStatusCode.Created,
                    $"{(int)workItemLink.StatusCode}: {workItemLinkText}");
                using var body = JsonDocument.Parse(workItemLinkText);
                workItemLinkId = body.RootElement.GetProperty("linkId").GetString()!;
                Assert.Equal("work_item", body.RootElement.GetProperty("sourceType").GetString());
                Assert.Equal(workItemId, body.RootElement.GetProperty("sourceId").GetString());
                Assert.Equal("operation", body.RootElement.GetProperty("targetType").GetString());
                Assert.Equal(operationId, body.RootElement.GetProperty("operationId").GetString());
            }

            using (var runLink = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/work-items/{workItemId}/links", new
                       {
                           relation = "evidence",
                           targetType = "run",
                           targetId = operationRunId,
                       }, idempotencyKey: "work-item-run-link"))
            {
                Assert.Equal(HttpStatusCode.Created, runLink.StatusCode);
            }

            using (var missingVersion = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/{operationId}/links", new
                       {
                           relation = "evidence",
                           targetType = "artifact",
                           targetId = "art_1",
                       }, idempotencyKey: "artifact-no-version"))
            {
                Assert.Equal(HttpStatusCode.BadRequest, missingVersion.StatusCode);
            }

            using (var connection = new SqliteConnection(
                       $"Data Source={Path.Combine(data.Path, "runs.db")}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    INSERT INTO project_artifacts (
                        project_id, artifact_id, version, artifact_type, status,
                        content_hash, run_id, step_id, attempt, created_at, slot)
                    VALUES (
                        $project, 'art_1', 1, 'draft', 'approved', NULL,
                        $run, 'draft', 1, '2026-12-22T00:00:00.0000000+00:00', '');
                    """;
                command.Parameters.AddWithValue("$project", projectId);
                command.Parameters.AddWithValue("$run", directRunId);
                command.ExecuteNonQuery();
            }

            using (var missingArtifact = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/{operationId}/links", new
                       {
                           relation = "evidence",
                           targetType = "artifact",
                           targetId = "art_1",
                           targetVersion = 2,
                       }, idempotencyKey: "artifact-wrong-version"))
            {
                Assert.Equal(HttpStatusCode.NotFound, missingArtifact.StatusCode);
            }

            using (var artifactLink = await SendAsync(client, HttpMethod.Post,
                       $"/api/operations/{operationId}/links", new
                       {
                           relation = "evidence",
                           targetType = "artifact",
                           targetId = "art_1",
                           targetVersion = 1,
                       }, idempotencyKey: "artifact-version"))
            {
                Assert.Equal(HttpStatusCode.Created, artifactLink.StatusCode);
                using var body = JsonDocument.Parse(await artifactLink.Content.ReadAsStringAsync());
                Assert.Equal(1, body.RootElement.GetProperty("targetVersion").GetInt32());
            }

            using (var deleteLink = await client.DeleteAsync(
                       $"/api/operations/work-items/{workItemId}/links/{workItemLinkId}"))
            {
                Assert.Equal(HttpStatusCode.NoContent, deleteLink.StatusCode);
            }

            using (var list = await client.GetAsync(
                       $"/api/operations/work-items/{workItemId}/links"))
            {
                Assert.Equal(HttpStatusCode.OK, list.StatusCode);
                using var body = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
                var items = body.RootElement.GetProperty("items").EnumerateArray().ToList();
                Assert.Single(items);
                Assert.Equal("run", items[0].GetProperty("targetType").GetString());
            }

            using (var auditResponse = await client.GetAsync("/api/audit/events?limit=200"))
            {
                Assert.Equal(HttpStatusCode.OK, auditResponse.StatusCode);
                using var audit = JsonDocument.Parse(await auditResponse.Content.ReadAsStringAsync());
                var events = audit.RootElement.GetProperty("items").EnumerateArray().ToList();
                var artifactAudit = events.Single(item =>
                    item.GetProperty("eventType").GetString() == "operation.link.created"
                    && item.GetProperty("metadata").TryGetProperty("targetVersion", out var version)
                    && version.GetInt32() == 1);
                Assert.Equal(
                    "artifact",
                    artifactAudit.GetProperty("metadata").GetProperty("targetType").GetString());
                Assert.Contains(
                    events,
                    item => item.GetProperty("eventType").GetString() == "operation.link.created"
                        && item.GetProperty("metadata").TryGetProperty("sourceType", out var source)
                        && source.GetString() == "work_item");
            }
        }

        await using (var restarted = await StartLocalAsync(data.Path))
        using (var client = restarted.CreateClient())
        {
            using (var retry = await SendAsync(client, HttpMethod.Post, "/api/runs", new
                   {
                       projectId,
                       workflowId = "example-story",
                       version = "1.0.0",
                       inputs = new { },
                       requestKey = "direct-run-req-1",
                   }))
            {
                Assert.Equal(HttpStatusCode.Accepted, retry.StatusCode);
                using var body = JsonDocument.Parse(await retry.Content.ReadAsStringAsync());
                Assert.Equal(directRunId, body.RootElement.GetProperty("runId").GetString());
                Assert.True(body.RootElement.GetProperty("reused").GetBoolean());
            }

            using (var runs = await client.GetAsync("/api/runs"))
            {
                Assert.Equal(HttpStatusCode.OK, runs.StatusCode);
                using var body = JsonDocument.Parse(await runs.Content.ReadAsStringAsync());
                var items = body.RootElement.EnumerateArray().ToList();
                Assert.Equal(2, items.Count);
                Assert.Single(
                    items,
                    item => item.GetProperty("requestKey").GetString() == "direct-run-req-1");
                Assert.Single(
                    items,
                    item => item.GetProperty("requestKey").GetString() == "op-run-req-1");
            }
        }
    }

    [Fact]
    public async Task Network_links_and_operation_run_start_refuse_another_organizations_targets()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, csrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string projectA;
        using (var project = await SendNetworkAsync(owner, HttpMethod.Post, "/api/projects",
                   new { name = "Org A project" }, csrf))
        {
            Assert.Equal(HttpStatusCode.Created, project.StatusCode);
            using var body = JsonDocument.Parse(await project.Content.ReadAsStringAsync());
            projectA = body.RootElement.GetProperty("projectId").GetString()!;
        }

        string runA;
        using (var start = await SendNetworkAsync(owner, HttpMethod.Post, "/api/runs", new
               {
                   projectId = projectA,
                   workflowId = "example-story",
                   version = "1.0.0",
                   inputs = new { },
                   requestKey = "org-a-run",
               }, csrf, "run-a"))
        {
            Assert.Equal(HttpStatusCode.Accepted, start.StatusCode);
            using var body = JsonDocument.Parse(await start.Content.ReadAsStringAsync());
            runA = body.RootElement.GetProperty("runId").GetString()!;
        }

        using (var import = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   csrf, "import-a"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        string operationA;
        using (var operation = await SendNetworkAsync(owner, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Org A engagement",
                   fields = new { engagement_summary = "Intake", service_line = "advisory" },
               }, csrf, "op-a"))
        {
            Assert.Equal(HttpStatusCode.Created, operation.StatusCode);
            using var body = JsonDocument.Parse(await operation.Content.ReadAsStringAsync());
            operationA = body.RootElement.GetProperty("operationId").GetString()!;
        }

        string workItemA;
        using (var workItem = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/work-items", new { title = "Org A task" }, csrf, "work-a"))
        {
            Assert.Equal(HttpStatusCode.Created, workItem.StatusCode);
            using var body = JsonDocument.Parse(await workItem.Content.ReadAsStringAsync());
            workItemA = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        string orgB;
        using (var createdOrg = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/organizations", new { name = "Other link org" }, csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var body = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            orgB = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        using (var switchOrg = await SendNetworkAsync(owner, HttpMethod.Put,
                   "/api/organizations/active", new { organizationId = orgB }, csrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
        }

        string workItemB;
        using (var workItem = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/work-items", new { title = "Org B task" }, csrf, "work-b"))
        {
            Assert.Equal(HttpStatusCode.Created, workItem.StatusCode);
            using var body = JsonDocument.Parse(await workItem.Content.ReadAsStringAsync());
            workItemB = body.RootElement.GetProperty("workItemId").GetString()!;
        }

        foreach (var (relation, targetType, targetId, key) in new[]
                 {
                     ("project_context", "project", projectA, "b-project"),
                     ("evidence", "run", runA, "b-run"),
                     ("related", "operation", operationA, "b-operation"),
                     ("tracks", "work_item", workItemA, "b-work"),
                 })
        {
            using var crossLink = await SendNetworkAsync(owner, HttpMethod.Post,
                $"/api/operations/work-items/{workItemB}/links", new
                {
                    relation,
                    targetType,
                    targetId,
                }, csrf, key);
            Assert.True(
                crossLink.StatusCode == HttpStatusCode.NotFound,
                await crossLink.Content.ReadAsStringAsync());
        }

        using (var import = await SendNetworkAsync(owner, HttpMethod.Post,
                   "/api/operations/definition-samples/import",
                   new { sampleKey = "professional-services", version = "v1" },
                   csrf, "import-b"))
        {
            Assert.Equal(HttpStatusCode.OK, import.StatusCode);
        }

        string operationB;
        using (var operation = await SendNetworkAsync(owner, HttpMethod.Post, "/api/operations", new
               {
                   operationTypeKey = "engagement",
                   title = "Org B engagement",
                   fields = new { engagement_summary = "Intake", service_line = "advisory" },
               }, csrf, "op-b"))
        {
            Assert.Equal(HttpStatusCode.Created, operation.StatusCode);
            using var body = JsonDocument.Parse(await operation.Content.ReadAsStringAsync());
            operationB = body.RootElement.GetProperty("operationId").GetString()!;
        }

        using (var crossStart = await SendNetworkAsync(owner, HttpMethod.Post,
                   $"/api/operations/{operationB}/runs", new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId = projectA,
                       inputs = new { },
                       requestKey = "org-b-run",
                   }, csrf, "b-run-start"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossStart.StatusCode);
        }

        using (var links = await owner.GetAsync(
                   $"/api/operations/work-items/{workItemB}/links"))
        {
            Assert.Equal(HttpStatusCode.OK, links.StatusCode);
            using var body = JsonDocument.Parse(await links.Content.ReadAsStringAsync());
            Assert.Equal(0, body.RootElement.GetProperty("items").GetArrayLength());
        }

        using (var createViewer = await SendNetworkAsync(owner, HttpMethod.Post,
                   $"/api/organizations/{orgB}/users", new
                   {
                       displayName = "linkviewer",
                       loginName = "linkviewer",
                       password = "linkviewer-pass-12345",
                       roles = new[] { "viewer" },
                   }, csrf))
        {
            Assert.Equal(HttpStatusCode.Created, createViewer.StatusCode);
        }

        using var viewer = Client(server);
        var (_, viewerCsrf) = await LoginAsync(viewer, "linkviewer", "linkviewer-pass-12345");
        using (var viewerLinks = await viewer.GetAsync(
                   $"/api/operations/work-items/{workItemB}/links"))
        {
            Assert.Equal(HttpStatusCode.OK, viewerLinks.StatusCode);
        }

        using (var viewerLink = await SendNetworkAsync(viewer, HttpMethod.Post,
                   $"/api/operations/work-items/{workItemB}/links", new
                   {
                       relation = "related",
                       targetType = "work_item",
                       targetId = workItemB,
                   }, viewerCsrf, "v-link"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerLink.StatusCode);
        }

        using (var viewerStart = await SendNetworkAsync(viewer, HttpMethod.Post,
                   $"/api/operations/{operationB}/runs", new
                   {
                       workflowId = "example-story",
                       version = "1.0.0",
                       projectId = projectA,
                       inputs = new { },
                   }, viewerCsrf, "v-start"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerStart.StatusCode);
        }
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendNetworkAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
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
            CookieContainer = new System.Net.CookieContainer(),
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
                "storyforge-operations-run-link-" + Guid.NewGuid().ToString("N"));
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
