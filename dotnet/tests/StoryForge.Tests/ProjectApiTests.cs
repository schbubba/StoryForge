using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;

namespace StoryForge.Tests;

/// <summary>The host serves projects and refuses a run without an active project.</summary>
public sealed class ProjectApiTests
{
    [Fact]
    public async Task Host_creates_lists_archives_and_restores_projects()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await new WebCommand()
                .StartAsync(new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var empty = await GetJsonAsync(client, "/api/projects");
            Assert.Equal(0, empty.RootElement.GetArrayLength());

            using var created = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "First project", description = "A body of work." });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var createdBody = await created.Content.ReadAsStringAsync();
            Assert.DoesNotContain(data, createdBody);
            using var createdJson = JsonDocument.Parse(createdBody);
            var projectId = createdJson.RootElement.GetProperty("projectId").GetString();
            Assert.False(string.IsNullOrWhiteSpace(projectId));
            Assert.Equal(
                "active",
                createdJson.RootElement.GetProperty("status").GetString());

            using var list = await GetJsonAsync(client, "/api/projects");
            var listed = Assert.Single(list.RootElement.EnumerateArray());
            Assert.Equal(projectId, listed.GetProperty("projectId").GetString());
            Assert.Equal(0, listed.GetProperty("runCount").GetInt32());

            using var detail = await GetJsonAsync(client, $"/api/projects/{projectId}");
            Assert.Equal(
                "First project",
                detail.RootElement.GetProperty("name").GetString());

            using var patched = await client.PatchAsJsonAsync(
                $"/api/projects/{projectId}",
                new { name = "Renamed" });
            Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
            using var patchedJson = JsonDocument.Parse(
                await patched.Content.ReadAsStringAsync());
            Assert.Equal("Renamed", patchedJson.RootElement.GetProperty("name").GetString());
            Assert.Equal(
                "A body of work.",
                patchedJson.RootElement.GetProperty("description").GetString());

            using var invalid = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "   " });
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

            using var missing = await client.GetAsync("/api/projects/project_missing");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

            using var archived = await client.PostAsync(
                $"/api/projects/{projectId}/archive",
                null);
            Assert.Equal(HttpStatusCode.OK, archived.StatusCode);
            using var archivedJson = JsonDocument.Parse(
                await archived.Content.ReadAsStringAsync());
            Assert.Equal(
                "archived",
                archivedJson.RootElement.GetProperty("status").GetString());

            using var hidden = await GetJsonAsync(client, "/api/projects");
            Assert.Equal(0, hidden.RootElement.GetArrayLength());
            using var withArchived = await GetJsonAsync(
                client,
                "/api/projects?includeArchived=true");
            Assert.Equal(1, withArchived.RootElement.GetArrayLength());

            using var archiveAgain = await client.PostAsync(
                $"/api/projects/{projectId}/archive",
                null);
            Assert.Equal(HttpStatusCode.Conflict, archiveAgain.StatusCode);

            using var restored = await client.PostAsync(
                $"/api/projects/{projectId}/restore",
                null);
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
            using var restoredJson = JsonDocument.Parse(
                await restored.Content.ReadAsStringAsync());
            Assert.Equal(
                "active",
                restoredJson.RootElement.GetProperty("status").GetString());

            using var restoreAgain = await client.PostAsync(
                $"/api/projects/{projectId}/restore",
                null);
            Assert.Equal(HttpStatusCode.Conflict, restoreAgain.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_pages_the_project_list()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await new WebCommand()
                .StartAsync(new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();
            var ids = new List<string>();
            for (var index = 1; index <= 3; index++)
            {
                using var created = await client.PostAsJsonAsync(
                    "/api/projects",
                    new { name = $"Paged project {index}" });
                Assert.Equal(HttpStatusCode.Created, created.StatusCode);
                using var createdJson = JsonDocument.Parse(
                    await created.Content.ReadAsStringAsync());
                ids.Add(createdJson.RootElement.GetProperty("projectId").GetString()!);
            }

            using var first = await GetJsonAsync(
                client,
                "/api/projects?limit=2&offset=0");
            using var second = await GetJsonAsync(
                client,
                "/api/projects?limit=2&offset=2");
            var paged = first.RootElement.EnumerateArray()
                .Concat(second.RootElement.EnumerateArray())
                .Select(item => item.GetProperty("projectId").GetString()!)
                .ToArray();

            Assert.Equal(2, first.RootElement.GetArrayLength());
            Assert.Equal(1, second.RootElement.GetArrayLength());
            Assert.Equal(ids.OrderBy(id => id), paged.OrderBy(id => id));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_starts_a_run_only_in_an_active_project()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await new WebCommand()
                .StartAsync(new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var created = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Runs project" });
            using var createdJson = JsonDocument.Parse(
                await created.Content.ReadAsStringAsync());
            var projectId = createdJson.RootElement.GetProperty("projectId").GetString();

            using var noProject = await client.PostAsJsonAsync(
                "/api/runs",
                new { workflowId = "short-drama-episode", version = "1.0.0" });
            Assert.Equal(HttpStatusCode.BadRequest, noProject.StatusCode);

            using var unknownProject = await client.PostAsJsonAsync(
                "/api/runs",
                new
                {
                    workflowId = "short-drama-episode",
                    version = "1.0.0",
                    projectId = "project_missing",
                });
            Assert.Equal(HttpStatusCode.NotFound, unknownProject.StatusCode);

            using var started = await client.PostAsJsonAsync(
                "/api/runs",
                new
                {
                    workflowId = "short-drama-episode",
                    version = "1.0.0",
                    projectId,
                    inputs = new { brief = new { title = "One" }, context = new { } },
                });
            Assert.Equal(HttpStatusCode.Accepted, started.StatusCode);
            using var startedJson = JsonDocument.Parse(
                await started.Content.ReadAsStringAsync());
            var runId = startedJson.RootElement.GetProperty("runId").GetString();

            using var run = await GetJsonAsync(client, $"/api/runs/{runId}");
            Assert.Equal(
                projectId,
                run.RootElement.GetProperty("projectId").GetString());

            using var runList = await GetJsonAsync(client, "/api/runs");
            var listed = Assert.Single(runList.RootElement.EnumerateArray());
            Assert.Equal(projectId, listed.GetProperty("projectId").GetString());

            await WaitForTerminalAsync(client, runId!);

            using var archived = await client.PostAsync(
                $"/api/projects/{projectId}/archive",
                null);
            Assert.Equal(HttpStatusCode.OK, archived.StatusCode);

            using var refused = await client.PostAsJsonAsync(
                "/api/runs",
                new
                {
                    workflowId = "short-drama-episode",
                    version = "1.0.0",
                    projectId,
                });
            Assert.Equal(HttpStatusCode.Conflict, refused.StatusCode);

            using var restored = await client.PostAsync(
                $"/api/projects/{projectId}/restore",
                null);
            Assert.Equal(HttpStatusCode.OK, restored.StatusCode);
            using var keptRun = await GetJsonAsync(client, $"/api/runs/{runId}");
            Assert.Equal(runId, keptRun.RootElement.GetProperty("runId").GetString());
            using var keptArtifacts = await GetJsonAsync(
                client,
                $"/api/projects/{projectId}/artifacts");
            Assert.True(keptArtifacts.RootElement.GetProperty("total").GetInt32() >= 0);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_stores_safe_settings_and_refuses_secrets()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await new WebCommand()
                .StartAsync(new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var created = await client.PostAsJsonAsync(
                "/api/projects",
                new
                {
                    name = "Settings project",
                    settings = new
                    {
                        version = 1,
                        defaultProvider = "local",
                        defaultModel = "story-model",
                        requireApproval = true,
                        reviewer = "sam",
                        retentionPolicy = "archive",
                    },
                });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            using var createdJson = JsonDocument.Parse(
                await created.Content.ReadAsStringAsync());
            var projectId = createdJson.RootElement.GetProperty("projectId").GetString()!;
            var settings = createdJson.RootElement.GetProperty("settings");
            Assert.Equal("local", settings.GetProperty("defaultProvider").GetString());
            Assert.Equal("story-model", settings.GetProperty("defaultModel").GetString());
            Assert.True(settings.GetProperty("requireApproval").GetBoolean());

            using var patched = await client.PatchAsJsonAsync(
                $"/api/projects/{projectId}",
                new { settings = new { defaultModel = "other-model" } });
            Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
            using var patchedJson = JsonDocument.Parse(
                await patched.Content.ReadAsStringAsync());
            var patchedSettings = patchedJson.RootElement.GetProperty("settings");
            Assert.Equal(
                "other-model",
                patchedSettings.GetProperty("defaultModel").GetString());
            Assert.Equal(
                "local",
                patchedSettings.GetProperty("defaultProvider").GetString());
            Assert.True(patchedSettings.GetProperty("requireApproval").GetBoolean());
            Assert.Equal("sam", patchedSettings.GetProperty("reviewer").GetString());

            using var unknown = await client.PatchAsJsonAsync(
                $"/api/projects/{projectId}",
                new { settings = new { favouriteColour = "blue" } });
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

            using var secretKey = await client.PatchAsJsonAsync(
                $"/api/projects/{projectId}",
                new { settings = new { apiKey = "abc" } });
            Assert.Equal(HttpStatusCode.BadRequest, secretKey.StatusCode);
            Assert.Contains(
                "host-wide",
                await secretKey.Content.ReadAsStringAsync());

            using var secretValue = await client.PatchAsJsonAsync(
                $"/api/projects/{projectId}",
                new { settings = new { defaultProvider = "sk-not-a-real-key" } });
            Assert.Equal(HttpStatusCode.BadRequest, secretValue.StatusCode);

            using var afterRefusals = await GetJsonAsync(
                client,
                $"/api/projects/{projectId}");
            Assert.Equal(
                "other-model",
                afterRefusals.RootElement
                    .GetProperty("settings")
                    .GetProperty("defaultModel")
                    .GetString());
            Assert.False(afterRefusals.RootElement
                .GetProperty("settings")
                .TryGetProperty("apiKey", out _));

            using var approvals = await GetJsonAsync(
                client,
                $"/api/projects/{projectId}/approvals");
            Assert.Equal(0, approvals.RootElement.GetArrayLength());

            using var unknownApprovals = await client.GetAsync(
                "/api/projects/project_missing/approvals");
            Assert.Equal(HttpStatusCode.NotFound, unknownApprovals.StatusCode);

            using var delete = await client.DeleteAsync($"/api/projects/{projectId}");
            Assert.Contains(
                delete.StatusCode,
                new[] { HttpStatusCode.MethodNotAllowed, HttpStatusCode.NotFound });
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_run_overrides_a_hint_and_keeps_the_project_settings()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await new WebCommand()
                .StartAsync(new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var created = await client.PostAsJsonAsync(
                "/api/projects",
                new
                {
                    name = "Hint project",
                    settings = new
                    {
                        defaultProvider = "local",
                        defaultModel = "project-model",
                    },
                });
            using var createdJson = JsonDocument.Parse(
                await created.Content.ReadAsStringAsync());
            var projectId = createdJson.RootElement.GetProperty("projectId").GetString();

            using var overridden = await client.PostAsJsonAsync(
                "/api/runs",
                new
                {
                    workflowId = "short-drama-episode",
                    version = "1.0.0",
                    projectId,
                    model = "run-model",
                    inputs = new { brief = new { title = "One" }, context = new { } },
                });
            Assert.Equal(HttpStatusCode.Accepted, overridden.StatusCode);
            using var overriddenJson = JsonDocument.Parse(
                await overridden.Content.ReadAsStringAsync());
            var overrideRunId = overriddenJson.RootElement.GetProperty("runId").GetString();

            using var overrideRun = await GetJsonAsync(client, $"/api/runs/{overrideRunId}");
            Assert.Equal(
                "run-model",
                overrideRun.RootElement.GetProperty("model").GetString());
            Assert.Equal(
                "local",
                overrideRun.RootElement.GetProperty("provider").GetString());

            using var hinted = await client.PostAsJsonAsync(
                "/api/runs",
                new
                {
                    workflowId = "short-drama-episode",
                    version = "1.0.0",
                    projectId,
                    inputs = new { brief = new { title = "Two" }, context = new { } },
                });
            using var hintedJson = JsonDocument.Parse(
                await hinted.Content.ReadAsStringAsync());
            var hintedRunId = hintedJson.RootElement.GetProperty("runId").GetString();
            using var hintedRun = await GetJsonAsync(client, $"/api/runs/{hintedRunId}");
            Assert.Equal(
                "project-model",
                hintedRun.RootElement.GetProperty("model").GetString());

            using var project = await GetJsonAsync(client, $"/api/projects/{projectId}");
            Assert.Equal(
                "project-model",
                project.RootElement
                    .GetProperty("settings")
                    .GetProperty("defaultModel")
                    .GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    private static async Task WaitForTerminalAsync(HttpClient client, string runId)
    {
        var deadline = DateTimeOffset.UtcNow.AddSeconds(30);
        while (DateTimeOffset.UtcNow < deadline)
        {
            using var run = await GetJsonAsync(client, $"/api/runs/{runId}");
            var status = run.RootElement.GetProperty("status").GetString();
            if (status is "succeeded" or "failed" or "cancelled")
            {
                return;
            }

            await Task.Delay(100);
        }

        throw new TimeoutException($"Run '{runId}' did not reach a terminal state.");
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static string WorkflowsDirectory() =>
        Path.Combine(RepositoryRoot(), "workflows");

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "openapi.app.json")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static string TemporaryDirectory() =>
        Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "storyforge-projectapi", Guid.NewGuid().ToString("N")))
            .FullName;

    private static void Delete(string directory)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A pooled handle can outlive the test on Windows; the temp folder is disposable.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
