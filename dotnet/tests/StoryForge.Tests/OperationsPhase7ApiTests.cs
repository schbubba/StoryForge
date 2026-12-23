using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Operations;
using StoryForge.Core.Organizations;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// Phase 7 HTTP proof for the new operational visibility, saved-view,
/// related-operation and export routes. The tests use the real host process
/// and real persisted stores.
/// </summary>
public sealed class OperationsPhase7ApiTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private static readonly OperationsActor Owner = new("human", "user_owner");

    [Fact]
    public async Task Local_host_serves_home_reports_related_saved_views_and_audited_exports()
    {
        using var data = new TempDirectory();
        var databasePath = Path.Combine(data.Path, "operations.db");
        const string organizationId = OrganizationIds.LocalOrganization;
        var store = new OperationsStore(databasePath);
        ImportSample(store, organizationId);
        var operation = store.CreateOperation(
            organizationId, "engagement", null, "API engagement", null, null, null,
            null,
            Json("""{"engagement_summary":"Phase 7 API","service_line":"advisory"}"""),
            Owner, BaseTime);
        var queue = store.CreateQueue(
            organizationId, "API intake queue", null, null, Owner, BaseTime).Current;
        store.CreateWorkItem(
            organizationId,
            new WorkItemCreateInput(
                "task", "Due today", null, "normal", operation.OperationId,
                null, BaseTime.AddHours(2), null, null),
            Owner, BaseTime);
        store.CreateWorkItem(
            organizationId,
            new WorkItemCreateInput(
                "task", "Overdue", null, null, operation.OperationId,
                null, BaseTime.AddDays(-1), null, null),
            Owner, BaseTime.AddMinutes(1));
        var unclaimed = store.CreateWorkItem(
            organizationId,
            new WorkItemCreateInput(
                "task", "Unclaimed queue work", null, "normal", operation.OperationId,
                queue.QueueId, null, null, null),
            Owner, BaseTime.AddMinutes(1)).Current;
        Assert.Null(unclaimed.AssigneeId);
        var decisionWork = store.CreateWorkItem(
            organizationId,
            new WorkItemCreateInput(
                "task", "Decision work", null, "normal", operation.OperationId,
                null, null, null, null),
            Owner, BaseTime.AddMinutes(2)).Current;
        store.CreateWorkItemDecision(
            organizationId, decisionWork.WorkItemId, "Approve API work?",
            null, null, null, null, null, Owner, BaseTime.AddMinutes(3));
        store.CreateCommitment(
            organizationId, operation.OperationId, "delivery", "At risk promise",
            BaseTime.AddHours(30), null, null, "UTC", null, Owner, BaseTime);

        var connection = store.CreateConnection(
            organizationId,
            new IntegrationConnectionWriteInput(
                "API hook", "webhook", "vault://integrations/phase7-api",
                null, JsonSerializer.SerializeToElement(
                    new { endpointUrl = "https://example.test/hook" })),
            BaseTime).Current;
        store.CreateGrant(
            organizationId, connection.ConnectionId,
            new IntegrationGrantWriteInput(
                "rule", "rule_1", [IntegrationActionOperations.NotificationDeliver], null),
            BaseTime);
        store.EnqueueIntegrationAction(
            organizationId,
            new IntegrationActionEnqueueInput(
                connection.ConnectionId,
                IntegrationActionOperations.NotificationDeliver,
                "rule_1", "notif:phase7-api:1",
                JsonSerializer.SerializeToElement(new
                {
                    conditionKey = "overdue",
                    attentionType = "deadline",
                    severity = "high",
                    ruleId = "rule_1",
                })),
            BaseTime);
        var claimed = Assert.Single(store.ClaimDueIntegrationActions(
            "dispatcher", BaseTime.AddSeconds(30), BaseTime.AddSeconds(1)));
        Assert.NotNull(store.FailIntegrationAction(
            organizationId, claimed.ActionId, "dispatcher", "provider.rejected",
            "Provider rejected the hook.", 1, TimeSpan.Zero, BaseTime.AddSeconds(2)));

        Assert.NotNull(store.CreateOperationLink(
            organizationId, operation.OperationId, "evidence", "run", "run_failed_api",
            "user_owner", Owner, BaseTime.AddMinutes(4)));
        store.SyncObservedRunState(
            organizationId, "run_failed_api", null, "failed", null, 1,
            BaseTime.AddMinutes(5));

        using (var sqlite = new SqliteConnection($"Data Source={databasePath};Pooling=False"))
        {
            sqlite.Open();
            using var insert = sqlite.CreateCommand();
            insert.CommandText = """
                INSERT INTO business_events (
                    event_id, organization_id, event_type, subject_type, subject_id,
                    source, correlation_id, event_key, payload_json, occurred_at, created_at)
                VALUES (
                    'evt_api_pii', $organization, 'integration.event.received',
                    'integration_endpoint', 'inend_api', 'integration', NULL, 'api-pii',
                    '{"email":"api-person@example.test","contact_phone":"555-0199","safe":"kept"}',
                    $time, $time);
                """;
            insert.Parameters.AddWithValue("$organization", organizationId);
            insert.Parameters.AddWithValue("$time", BaseTime.ToString("O"));
            insert.ExecuteNonQuery();
        }

        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        using (var home = await client.GetAsync(
                   "/api/operations/home?asOf=2026-12-23T10:00:00Z"))
        {
            Assert.Equal(HttpStatusCode.OK, home.StatusCode);
            using var body = JsonDocument.Parse(await home.Content.ReadAsStringAsync());
            Assert.Equal(
                BaseTime,
                DateTimeOffset.Parse(body.RootElement.GetProperty("asOf").GetString()!));
            Assert.Equal("UTC", body.RootElement.GetProperty("timeZone").GetString());
            var counts = body.RootElement.GetProperty("counts");
            Assert.Equal(1, counts.GetProperty("dueToday").GetInt32());
            Assert.Equal(1, counts.GetProperty("overdueWorkItems").GetInt32());
            Assert.Equal(4, counts.GetProperty("openWorkItems").GetInt32());
            Assert.Equal(1, counts.GetProperty("waitingDecisions").GetInt32());
            Assert.Equal(0, counts.GetProperty("failedRuleRuns").GetInt32());
            Assert.Equal(1, counts.GetProperty("failedIntegrationActions").GetInt32());
            Assert.Equal(1, counts.GetProperty("unclaimedQueueWork").GetInt32());
            Assert.Equal(1, counts.GetProperty("failedLinkedRuns").GetInt32());
            Assert.Equal(0, counts.GetProperty("reservationConflicts").GetInt32());
        }

        using (var report = await client.GetAsync(
                   "/api/operations/reports/summary?asOf=2026-12-23T10:00:00Z"))
        {
            Assert.Equal(HttpStatusCode.OK, report.StatusCode);
            using var body = JsonDocument.Parse(await report.Content.ReadAsStringAsync());
            Assert.Equal(
                BaseTime,
                DateTimeOffset.Parse(body.RootElement.GetProperty("asOf").GetString()!));
            var counts = body.RootElement.GetProperty("counts");
            Assert.Equal(1, counts.GetProperty("unclaimedQueueWork").GetInt32());
            Assert.Equal(1, counts.GetProperty("failedLinkedRuns").GetInt32());
            Assert.NotEmpty(body.RootElement.GetProperty("aging").EnumerateArray());
            var queueRow = Assert.Single(
                body.RootElement.GetProperty("byQueue").EnumerateArray(),
                item => item.GetProperty("queueId").GetString() == queue.QueueId);
            Assert.Equal(1, queueRow.GetProperty("openWorkItems").GetInt32());
            Assert.Equal(0, queueRow.GetProperty("overdueWorkItems").GetInt32());
        }

        using (var related = await client.GetAsync(
                   "/api/operations/related?targetType=run&targetId=run_failed_api"))
        {
            Assert.Equal(HttpStatusCode.OK, related.StatusCode);
            using var body = JsonDocument.Parse(await related.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(operation.OperationId, item.GetProperty("operationId").GetString());
            Assert.Equal("evidence", item.GetProperty("relation").GetString());
        }

        using (var missingKey = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/saved-views",
                   new { name = "My view", viewType = "work_items" }))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
            await AssertProblemAsync(missingKey, "operations.idempotency-key-required");
        }

        string viewId;
        string etag;
        using (var created = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/saved-views",
                   new
                   {
                       name = "Open work",
                       viewType = "work_items",
                       filters = new { status = "open" },
                       display = new { density = "compact" },
                       shared = false,
                   }, idempotencyKey: "view-api-1"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            etag = created.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(etag));
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            viewId = body.RootElement.GetProperty("viewId").GetString()!;
            Assert.Equal(1, body.RootElement.GetProperty("version").GetInt32());
            Assert.False(body.RootElement.GetProperty("shared").GetBoolean());
        }

        using (var replay = await SendAsync(
                   client, HttpMethod.Post, "/api/operations/saved-views",
                   new
                   {
                       name = "Open work",
                       viewType = "work_items",
                       filters = new { status = "open" },
                       display = new { density = "compact" },
                       shared = false,
                   }, idempotencyKey: "view-api-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
            using var body = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
            Assert.Equal(viewId, body.RootElement.GetProperty("viewId").GetString());
        }

        using (var list = await client.GetAsync("/api/operations/saved-views"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var body = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(viewId, item.GetProperty("viewId").GetString());
        }

        using (var get = await client.GetAsync($"/api/operations/saved-views/{viewId}"))
        {
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            Assert.Equal(etag, get.Headers.ETag?.Tag);
        }

        using (var stale = await SendNetworkAsync(
                   client, HttpMethod.Patch, $"/api/operations/saved-views/{viewId}",
                   new { name = "Should fail", viewType = "work_items" },
                   csrf: string.Empty, idempotencyKey: "view-patch-stale",
                   ifMatch: "\"view_stale:99\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
            await AssertProblemAsync(stale, null);
        }

        using (var updated = await SendAsync(
                   client, HttpMethod.Patch, $"/api/operations/saved-views/{viewId}",
                   new
                   {
                       name = "Renamed work",
                       viewType = "work_items",
                       shared = true,
                   }, idempotencyKey: "view-patch-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            using var body = JsonDocument.Parse(await updated.Content.ReadAsStringAsync());
            Assert.Equal(2, body.RootElement.GetProperty("version").GetInt32());
            Assert.True(body.RootElement.GetProperty("shared").GetBoolean());
            Assert.Equal("Renamed work", body.RootElement.GetProperty("name").GetString());
            etag = updated.Headers.ETag?.Tag ?? etag;
        }

        using (var deleted = await SendAsync(
                   client, HttpMethod.Delete, $"/api/operations/saved-views/{viewId}",
                   null, idempotencyKey: "view-delete-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);
        }

        using (var gone = await client.GetAsync($"/api/operations/saved-views/{viewId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
            await AssertProblemAsync(gone, null);
        }

        using (var exported = await client.GetAsync(
                   "/api/operations/export?dataset=work_items&format=json&limit=1"
                   + "&from=2026-12-22T00:00:00%2B00:00&to=2026-12-24T00:00:00%2B00:00"))
        {
            Assert.Equal(HttpStatusCode.OK, exported.StatusCode);
            using var body = JsonDocument.Parse(await exported.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.GetProperty("truncated").GetBoolean());
            var rows = body.RootElement.GetProperty("rows");
            Assert.Equal(1, rows.GetArrayLength());
            var columns = body.RootElement.GetProperty("columns")
                .EnumerateArray().Select(item => item.GetString()).ToList();
            Assert.Contains("work_item_id", columns);
            Assert.DoesNotContain("title", columns);
            Assert.DoesNotContain("description", columns);
            Assert.DoesNotContain("assignee_id", columns);
            Assert.False(rows[0].TryGetProperty("title", out _));
        }

        using (var csv = await client.GetAsync(
                   "/api/operations/export?dataset=events&format=csv"
                   + "&from=2026-12-22T00:00:00%2B00:00&to=2026-12-24T00:00:00%2B00:00"))
        {
            Assert.Equal(HttpStatusCode.OK, csv.StatusCode);
            Assert.Equal("text/csv", csv.Content.Headers.ContentType?.MediaType);
            Assert.Equal("attachment", csv.Content.Headers.ContentDisposition?.DispositionType);
            var text = await csv.Content.ReadAsStringAsync();
            Assert.Contains("event_id", text, StringComparison.Ordinal);
            Assert.Contains("kept", text, StringComparison.Ordinal);
            Assert.DoesNotContain("api-person@example.test", text, StringComparison.Ordinal);
            Assert.DoesNotContain("555-0199", text, StringComparison.Ordinal);
        }

        using (var audit = await client.GetAsync(
                   "/api/audit/events?eventType=operations.data.exported&limit=20"))
        {
            Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
            var raw = await audit.Content.ReadAsStringAsync();
            using var body = JsonDocument.Parse(raw);
            var events = body.RootElement.GetProperty("items").EnumerateArray()
                .ToList();
            Assert.True(events.Count >= 2);
            var jsonExport = Assert.Single(events, item =>
                item.GetProperty("metadata").TryGetProperty("dataset", out var dataset)
                && dataset.GetString() == "work_items");
            var metadata = jsonExport.GetProperty("metadata");
            Assert.Equal("json", metadata.GetProperty("format").GetString());
            Assert.Equal(1, metadata.GetProperty("rowCount").GetInt32());
            Assert.True(metadata.GetProperty("truncated").GetBoolean());
            Assert.Equal(1, metadata.GetProperty("limit").GetInt32());
            Assert.Equal("2026-12-22T00:00:00Z", metadata.GetProperty("from").GetString());
            Assert.Equal("2026-12-24T00:00:00Z", metadata.GetProperty("to").GetString());
            Assert.DoesNotContain("api-person@example.test", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("555-0199", raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Network_host_isolates_organizations_and_enforces_saved_view_ownership()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);
        using var owner = Client(server);
        var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");

        string orgA;
        using (var active = await owner.GetAsync("/api/organizations/active"))
        {
            Assert.Equal(HttpStatusCode.OK, active.StatusCode);
            using var body = JsonDocument.Parse(await active.Content.ReadAsStringAsync());
            orgA = body.RootElement.GetProperty("organizationId").GetString()!;
        }

        using (var createUser = await SendNetworkAsync(
                   owner, HttpMethod.Post,
                   $"/api/organizations/{OrganizationIds.LocalOrganization}/users",
                   new
                   {
                       displayName = "viewer1",
                       loginName = "viewer1",
                       password = "viewer1-pass-12345",
                       roles = new[] { "viewer" },
                   }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createUser.StatusCode);
        }

        string viewId;
        string etag;
        using (var created = await SendNetworkAsync(
                   owner, HttpMethod.Post, "/api/operations/saved-views",
                   new
                   {
                       name = "Shared owner view",
                       viewType = "today",
                       shared = true,
                   }, ownerCsrf, "owner-view-1"))
        {
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            etag = created.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            viewId = body.RootElement.GetProperty("viewId").GetString()!;
        }

        using var viewer = Client(server);
        var (_, viewerCsrf) = await LoginAsync(viewer, "viewer1", "viewer1-pass-12345");
        using (var viewerList = await viewer.GetAsync("/api/operations/saved-views"))
        {
            Assert.Equal(HttpStatusCode.OK, viewerList.StatusCode);
            using var body = JsonDocument.Parse(await viewerList.Content.ReadAsStringAsync());
            var item = Assert.Single(body.RootElement.GetProperty("items").EnumerateArray());
            Assert.Equal(viewId, item.GetProperty("viewId").GetString());
        }

        using (var viewerGet = await viewer.GetAsync($"/api/operations/saved-views/{viewId}"))
        {
            Assert.Equal(HttpStatusCode.OK, viewerGet.StatusCode);
        }

        using (var viewerPatch = await SendNetworkAsync(
                   viewer, HttpMethod.Patch, $"/api/operations/saved-views/{viewId}",
                   new { name = "Viewer hijack", viewType = "today" },
                   viewerCsrf, "viewer-patch-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerPatch.StatusCode);
            await AssertProblemAsync(viewerPatch, null);
        }

        using (var viewerDelete = await SendNetworkAsync(
                   viewer, HttpMethod.Delete, $"/api/operations/saved-views/{viewId}",
                   null, viewerCsrf, "viewer-delete-1", ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerDelete.StatusCode);
        }

        string orgB;
        using (var createdOrg = await SendNetworkAsync(
                   owner, HttpMethod.Post, "/api/organizations",
                   new { name = "Phase 7 second organization" }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, createdOrg.StatusCode);
            using var body = JsonDocument.Parse(await createdOrg.Content.ReadAsStringAsync());
            orgB = body.RootElement.GetProperty("organizationId").GetString()!;
        }
        Assert.NotEqual(orgA, orgB);

        using (var switchOrg = await SendNetworkAsync(
                   owner, HttpMethod.Put, "/api/organizations/active",
                   new { organizationId = orgB }, ownerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
        }

        using (var crossGet = await owner.GetAsync($"/api/operations/saved-views/{viewId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, crossGet.StatusCode);
            await AssertProblemAsync(crossGet, null);
        }

        using (var listB = await owner.GetAsync("/api/operations/saved-views"))
        {
            Assert.Equal(HttpStatusCode.OK, listB.StatusCode);
            using var body = JsonDocument.Parse(await listB.Content.ReadAsStringAsync());
            Assert.Empty(body.RootElement.GetProperty("items").EnumerateArray());
        }

        using (var homeB = await owner.GetAsync(
                   "/api/operations/home?asOf=2026-12-23T10:00:00Z"))
        {
            Assert.Equal(HttpStatusCode.OK, homeB.StatusCode);
            using var body = JsonDocument.Parse(await homeB.Content.ReadAsStringAsync());
            var counts = body.RootElement.GetProperty("counts");
            Assert.Equal(0, counts.GetProperty("openWorkItems").GetInt32());
            Assert.Equal(0, counts.GetProperty("failedLinkedRuns").GetInt32());
        }

        using (var exportB = await owner.GetAsync(
                   "/api/operations/export?dataset=work_items&format=json"))
        {
            Assert.Equal(HttpStatusCode.OK, exportB.StatusCode);
            using var body = JsonDocument.Parse(await exportB.Content.ReadAsStringAsync());
            Assert.Empty(body.RootElement.GetProperty("rows").EnumerateArray());
        }

        using var anonymous = server.CreateClient();
        foreach (var path in new[]
                 {
                     "/api/operations/home",
                     "/api/operations/reports/summary",
                     "/api/operations/related?targetType=run&targetId=run_missing",
                     "/api/operations/saved-views",
                     "/api/operations/export?dataset=work_items",
                 })
        {
            using var denied = await anonymous.GetAsync(path);
            Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
        }
    }

    private static async Task AssertProblemAsync(
        HttpResponseMessage response,
        string? expectedCode)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal((int)response.StatusCode, body.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("detail").GetString()));
        if (expectedCode is not null)
        {
            Assert.Equal(expectedCode, body.RootElement.GetProperty("code").GetString());
        }
    }

    private static void ImportSample(OperationsStore store, string organizationId)
    {
        var catalog = new OperationsSampleCatalog(RepositoryPath("samples"));
        var sample = catalog.Find("professional-services", "v1")
            ?? throw new InvalidOperationException("Professional services sample was not found.");
        foreach (var draft in sample.OperationTypes)
        {
            store.CreateOperationTypeDraft(organizationId, draft, BaseTime);
            store.PublishOperationType(organizationId, draft.TypeKey, 1, BaseTime);
        }

        foreach (var draft in sample.RecordTypes)
        {
            store.CreateRecordTypeDraft(organizationId, draft, BaseTime);
            store.PublishRecordType(organizationId, draft.TypeKey, 1, BaseTime);
        }
    }

    private static JsonElement Json(string json)
    {
        using var document = JsonDocument.Parse(json);
        return document.RootElement.Clone();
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
            CookieContainer = new CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(new X509Certificate2(certificate)),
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

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey = null,
        string? ifMatch = null) =>
        await SendNetworkAsync(
            client, method, path, body, csrf: null, idempotencyKey, ifMatch);

    private static async Task<HttpResponseMessage> SendNetworkAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? csrf,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (!string.IsNullOrEmpty(csrf))
        {
            request.Headers.Add("X-CSRF-Token", csrf);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

        return await client.SendAsync(request);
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
                "storyforge-operations-phase7-api-" + Guid.NewGuid().ToString("N"));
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
