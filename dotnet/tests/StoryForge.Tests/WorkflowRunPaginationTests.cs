using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Run list pagination applies project access filters before LIMIT/OFFSET.</summary>
public sealed class WorkflowRunPaginationTests
{
    [Fact]
    public async Task Accessible_projects_are_filtered_before_limit_and_offset()
    {
        using var data = new TempDirectory();
        await SetupOwnerAsync(data.Path);
        await using var server = await StartNetworkAsync(data.Path);

        using var owner = Client(server);
        var ownerCsrf = await LoginAsync(owner, "owner", "correct horse battery");
        using var createOrg = await SendAsync(
            owner,
            HttpMethod.Post,
            "/api/organizations",
            new { name = "Second organization" },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createOrg.StatusCode);
        string secondOrgId;
        using (var orgJson = JsonDocument.Parse(await createOrg.Content.ReadAsStringAsync()))
        {
            secondOrgId = orgJson.RootElement.GetProperty("organizationId").GetString()!;
        }

        using var createUser = await SendAsync(
            owner,
            HttpMethod.Post,
            $"/api/organizations/{secondOrgId}/users",
            new
            {
                displayName = "Pager viewer",
                loginName = "pager",
                password = "pager-pass-12345",
                roles = new[] { "viewer" },
            },
            ownerCsrf);
        Assert.Equal(HttpStatusCode.Created, createUser.StatusCode);
        string viewerId;
        using (var userJson = JsonDocument.Parse(await createUser.Content.ReadAsStringAsync()))
        {
            viewerId = userJson.RootElement.GetProperty("userId").GetString()!;
        }

        var database = Path.Combine(data.Path, "runs.db");
        var projects = new ProjectStore(database);
        var store = new WorkflowRunStore(database);
        var hidden = projects.CreateInOrganization(
            "Hidden project",
            null,
            null,
            UserIds.LocalOwner,
            OrganizationIds.LocalOrganization);
        var accessibleOne = projects.CreateInOrganization(
            "Accessible one",
            null,
            null,
            viewerId,
            secondOrgId);
        var accessibleTwo = projects.CreateInOrganization(
            "Accessible two",
            null,
            null,
            viewerId,
            secondOrgId);
        var baseTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        SeedRuns(store, hidden.ProjectId, "run_hidden", 75, baseTime.AddHours(1));
        SeedRuns(store, accessibleOne.ProjectId, "run_accessible_one", 1, baseTime);

        using var viewer = Client(server);
        await LoginAsync(viewer, "pager", "pager-pass-12345");
        using (var single = await GetJsonAsync(viewer, "/api/runs?limit=1"))
        {
            var item = Assert.Single(single.RootElement.EnumerateArray());
            Assert.Equal(
                "run_accessible_one_000",
                item.GetProperty("runId").GetString());
        }

        SeedRuns(store, accessibleTwo.ProjectId, "run_accessible_two", 2, baseTime.AddMinutes(1));
        var expected = new[]
        {
            "run_accessible_two_001",
            "run_accessible_two_000",
            "run_accessible_one_000",
        };
        for (var offset = 0; offset < expected.Length; offset++)
        {
            using var page = await GetJsonAsync(
                viewer,
                $"/api/runs?limit=1&offset={offset}");
            var item = Assert.Single(page.RootElement.EnumerateArray());
            Assert.Equal(expected[offset], item.GetProperty("runId").GetString());
        }

        using (var past = await GetJsonAsync(viewer, "/api/runs?limit=1&offset=3"))
        {
            Assert.Equal(0, past.RootElement.GetArrayLength());
        }
    }

    [Fact]
    public void Legacy_owner_filter_paginates_before_limit_and_handles_empty_sets()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "runs.db");
        var store = new WorkflowRunStore(database);
        var projects = new ProjectStore(database);
        var api = CreateApi(store, projects);
        var hidden = projects.Create("Hidden", null, null, "user_other");
        var ownedOne = projects.Create("Owned one", null, null, "user_owner");
        var ownedTwo = projects.Create("Owned two", null, null, "user_owner");
        var baseTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        SeedRuns(store, hidden.ProjectId, "run_other", 75, baseTime.AddHours(1));
        SeedRuns(store, ownedOne.ProjectId, "run_owned_one", 1, baseTime);
        SeedRuns(store, ownedTwo.ProjectId, "run_owned_two", 2, baseTime.AddMinutes(1));

        var expected = new[]
        {
            "run_owned_two_001",
            "run_owned_two_000",
            "run_owned_one_000",
        };
        var newest = Assert.Single(api.List(
            limit: 1,
            offset: 0,
            ownerUserId: "user_owner"));
        Assert.Equal(expected[0], newest.RunId);

        for (var offset = 0; offset < expected.Length; offset++)
        {
            var page = api.List(
                limit: 1,
                offset: offset,
                ownerUserId: "user_owner");
            Assert.Equal(expected[offset], Assert.Single(page).RunId);
        }

        Assert.Empty(api.List(limit: 1, offset: 3, ownerUserId: "user_owner"));
        Assert.Empty(api.List(limit: 10, ownerUserId: "user_without_projects"));
        Assert.Empty(api.List(
            limit: 10,
            accessibleProjectIds: new HashSet<string>(StringComparer.Ordinal)));
        Assert.Equal(
            expected[2],
            Assert.Single(api.List(
                limit: 10,
                projectId: ownedOne.ProjectId,
                ownerUserId: "user_owner")).RunId);
        Assert.Empty(api.List(
            limit: 10,
            projectId: hidden.ProjectId,
            ownerUserId: "user_owner"));
    }

    [Fact]
    public void Unfiltered_list_keeps_newest_first_ordering_and_limit()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "runs.db");
        var store = new WorkflowRunStore(database);
        var projects = new ProjectStore(database);
        var api = CreateApi(store, projects);
        var first = projects.Create("First", null);
        var second = projects.Create("Second", null);
        var baseTime = new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero);
        SeedRuns(store, first.ProjectId, "run_first", 2, baseTime);
        SeedRuns(store, second.ProjectId, "run_second", 2, baseTime.AddMinutes(1));

        var all = api.List();
        Assert.Equal(
            new[]
            {
                "run_second_001",
                "run_second_000",
                "run_first_001",
                "run_first_000",
            },
            all.Select(item => item.RunId).ToArray());
        var limited = api.List(limit: 2);
        Assert.Equal(
            new[] { "run_second_001", "run_second_000" },
            limited.Select(item => item.RunId).ToArray());
    }

    private static WorkflowRunApi CreateApi(WorkflowRunStore store, ProjectStore projects)
    {
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var service = new WorkflowRunService(store, loader, new FakeRuntime());
        return new WorkflowRunApi(service, loader, projects, autoRun: false);
    }

    private static WorkflowPackage Package() => new(
        "package",
        "schema",
        "artifact-test",
        "Pagination test",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

    private static void SeedRuns(
        WorkflowRunStore store,
        string projectId,
        string prefix,
        int count,
        DateTimeOffset start)
    {
        var package = Package();
        var seeds = new List<WorkflowRunSeed>(count);
        for (var index = 0; index < count; index++)
        {
            seeds.Add(new WorkflowRunSeed(
                $"{prefix}_{index:000}",
                package,
                "{}",
                null,
                null,
                projectId,
                null,
                null,
                null));
        }

        store.CreateRuns(seeds);
        using var connection = new SqliteConnection($"Data Source={store.DatabasePath}");
        connection.Open();
        using var transaction = connection.BeginTransaction();
        for (var index = 0; index < count; index++)
        {
            var createdAt = start
                .AddSeconds(index)
                .ToUniversalTime()
                .ToString("O", System.Globalization.CultureInfo.InvariantCulture);
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE runs
                SET created_at = $created, updated_at = $created
                WHERE run_id = $id;
                """;
            command.Parameters.AddWithValue("$created", createdAt);
            command.Parameters.AddWithValue("$id", $"{prefix}_{index:000}");
            Assert.Equal(1, command.ExecuteNonQuery());
        }

        transaction.Commit();
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        var body = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, body);
        return JsonDocument.Parse(body);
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

    private static async Task<string> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        using var response = await client.PostAsJsonAsync(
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
        return pair[(pair.IndexOf('=') + 1)..];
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

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The runtime must not run.");
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-run-pagination-" + Guid.NewGuid().ToString("N"));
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
