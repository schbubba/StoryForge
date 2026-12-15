using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;

namespace StoryForge.Tests;

/// <summary>Batch-one routes: run steps, settings and project locations.</summary>
public sealed class BatchOneApiTests
{
    [Fact]
    public async Task Host_serves_settings_and_project_locations_without_paths()
    {
        var data = TemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(data, "host-settings.json"),
                """
                {
                  "version": 1,
                  "securityMode": "local",
                  "host": "127.0.0.1",
                  "port": 0,
                  "maxJsonBodyBytes": 1048576,
                  "maxUploadBytes": 1048576,
                  "apiKey": "sk-batch-one-secret"
                }
                """);

            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var settings = await GetJsonAsync(client, "/api/settings");
            Assert.Equal("local", settings.RootElement.GetProperty("securityMode").GetString());
            Assert.Equal(
                server.BaseAddress.Port,
                settings.RootElement.GetProperty("port").GetInt32());
            Assert.NotEqual(0, settings.RootElement.GetProperty("port").GetInt32());
            Assert.True(
                settings.RootElement
                    .GetProperty("featureFlags")
                    .GetProperty("runs")
                    .GetBoolean());
            Assert.False(settings.RootElement.GetProperty("restartRequired").GetBoolean());
            Assert.DoesNotContain(data, settings.RootElement.ToString(), StringComparison.Ordinal);
            Assert.DoesNotContain(
                "sk-batch-one-secret",
                settings.RootElement.ToString(),
                StringComparison.Ordinal);

            using var updated = await client.PatchAsJsonAsync(
                "/api/settings",
                new { port = 5199 });
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
            using var changed = JsonDocument.Parse(
                await updated.Content.ReadAsStringAsync());
            Assert.Equal(5199, changed.RootElement.GetProperty("port").GetInt32());
            Assert.True(changed.RootElement.GetProperty("restartRequired").GetBoolean());

            using var unknown = await client.PatchAsJsonAsync(
                "/api/settings",
                new { apiKey = "secret" });
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

            using var network = await client.PatchAsJsonAsync(
                "/api/settings",
                new { securityMode = "network" });
            Assert.Equal(HttpStatusCode.Conflict, network.StatusCode);

            using var createdProject = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Locations" });
            Assert.Equal(HttpStatusCode.Created, createdProject.StatusCode);
            using var project = JsonDocument.Parse(
                await createdProject.Content.ReadAsStringAsync());
            var projectId = project.RootElement.GetProperty("projectId").GetString()!;

            using var empty = await GetJsonAsync(
                client,
                $"/api/projects/{projectId}/locations");
            Assert.Equal(0, empty.RootElement.GetArrayLength());

            using var created = await client.PostAsJsonAsync(
                $"/api/projects/{projectId}/locations",
                new { name = "  Radio room  ", description = "The tower." });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            Assert.Equal(
                $"/api/projects/{projectId}/locations",
                created.Headers.Location?.OriginalString);
            using var location = JsonDocument.Parse(
                await created.Content.ReadAsStringAsync());
            var locationId = location.RootElement.GetProperty("locationId").GetString()!;
            Assert.Equal("Radio room", location.RootElement.GetProperty("name").GetString());

            using var listed = await GetJsonAsync(
                client,
                $"/api/projects/{projectId}/locations");
            Assert.Single(listed.RootElement.EnumerateArray());

            using var patched = await client.PatchAsJsonAsync(
                $"/api/projects/{projectId}/locations/{locationId}",
                new { description = "The relay tower." });
            Assert.Equal(HttpStatusCode.OK, patched.StatusCode);
            using var changedLocation = JsonDocument.Parse(
                await patched.Content.ReadAsStringAsync());
            Assert.Equal(
                "The relay tower.",
                changedLocation.RootElement.GetProperty("description").GetString());

            using var blank = await client.PostAsJsonAsync(
                $"/api/projects/{projectId}/locations",
                new { name = " " });
            Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);

            using var deleted = await client.DeleteAsync(
                $"/api/projects/{projectId}/locations/{locationId}");
            Assert.Equal(HttpStatusCode.NoContent, deleted.StatusCode);

            using var patchDeleted = await client.PatchAsJsonAsync(
                $"/api/projects/{projectId}/locations/{locationId}",
                new { name = "Gone" });
            Assert.Equal(HttpStatusCode.NotFound, patchDeleted.StatusCode);

            using var missing = await client.DeleteAsync(
                $"/api/projects/{projectId}/locations/{locationId}");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

            using var unknownProject = await client.GetAsync(
                "/api/projects/project_missing/locations");
            Assert.Equal(HttpStatusCode.NotFound, unknownProject.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_lists_every_step_attempt_and_refuses_retry_for_a_finished_run()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            _ = new StoryForge.Conductor.Workflows.Runs.WorkflowRunStore(database);
            SeedRun(database);

            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var steps = await GetJsonAsync(
                client,
                "/api/runs/run_seed/steps");
            Assert.Equal("run_seed", steps.RootElement.GetProperty("runId").GetString());
            var attempts = steps.RootElement.GetProperty("steps").EnumerateArray().ToArray();
            Assert.Equal(2, attempts.Length);
            Assert.Equal(1, attempts[0].GetProperty("attempt").GetInt32());
            Assert.Equal("succeeded", attempts[0].GetProperty("status").GetString());
            Assert.Equal(2, attempts[1].GetProperty("attempt").GetInt32());
            Assert.Equal("failed", attempts[1].GetProperty("status").GetString());
            Assert.NotEqual(
                JsonValueKind.Undefined,
                attempts[1].GetProperty("startedAt").ValueKind);

            using var retry = await client.PostAsync(
                "/api/runs/run_seed/retry",
                content: null);
            Assert.Equal(HttpStatusCode.Conflict, retry.StatusCode);
            using var refused = JsonDocument.Parse(
                await retry.Content.ReadAsStringAsync());
            Assert.Equal("succeeded", refused.RootElement.GetProperty("status").GetString());

            using var retryStep = await client.PostAsync(
                "/api/runs/run_seed/steps/draft/retry",
                content: null);
            Assert.Equal(HttpStatusCode.Conflict, retryStep.StatusCode);

            using var retriedRun = await client.PostAsync(
                "/api/runs/run_retry/retry",
                content: null);
            Assert.Equal(HttpStatusCode.OK, retriedRun.StatusCode);

            using var retriedStep = await client.PostAsync(
                "/api/runs/run_step_retry/steps/draft/retry",
                content: null);
            Assert.Equal(HttpStatusCode.OK, retriedStep.StatusCode);

            using var missing = await client.GetAsync("/api/runs/run_missing/steps");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_applies_saved_settings_on_the_next_start()
    {
        var data = TemporaryDirectory();
        try
        {
            await using (var first = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                }))
            {
                using var client = first.CreateClient();
                using var updated = await client.PatchAsJsonAsync(
                    "/api/settings",
                    new { host = "127.0.0.2" });
                Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
                using var changed = JsonDocument.Parse(
                    await updated.Content.ReadAsStringAsync());
                Assert.True(
                    changed.RootElement.GetProperty("restartRequired").GetBoolean());
            }

            await using var second = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            Assert.Equal("127.0.0.2", second.BaseAddress.Host);
            using var restartedClient = second.CreateClient();
            using var settings = await GetJsonAsync(restartedClient, "/api/settings");
            Assert.Equal(
                "127.0.0.2",
                settings.RootElement.GetProperty("host").GetString());
            Assert.False(
                settings.RootElement.GetProperty("restartRequired").GetBoolean());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_applies_saved_limits_and_keeps_the_restart_flag_clear()
    {
        var data = TemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(data, "host-settings.json"),
                """
                {
                  "version": 1,
                  "securityMode": "local",
                  "host": "127.0.0.1",
                  "port": 0,
                  "maxJsonBodyBytes": 3145728,
                  "maxUploadBytes": 4194304
                }
                """);

            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();
            using var settings = await GetJsonAsync(client, "/api/settings");
            Assert.Equal(
                4194304,
                settings.RootElement.GetProperty("maxUploadBytes").GetInt32());
            Assert.False(
                settings.RootElement.GetProperty("restartRequired").GetBoolean());

            var body = JsonSerializer.Serialize(new
            {
                name = "Large body",
                description = new string('x', 1_500_000),
            });
            using var content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await client.PostAsync("/api/projects", content);
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_enforces_the_json_limit_for_a_chunked_body()
    {
        var data = TemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(data, "host-settings.json"),
                """
                {
                  "version": 1,
                  "securityMode": "local",
                  "host": "127.0.0.1",
                  "port": 0,
                  "maxJsonBodyBytes": 1024,
                  "maxUploadBytes": 4096
                }
                """);

            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var accepted = await client.SendAsync(
                new HttpRequestMessage(HttpMethod.Post, "/api/projects")
                {
                    Content = new ChunkedJsonContent(
                        JsonSerializer.Serialize(new { name = "Small" })),
                });
            Assert.Equal(HttpStatusCode.Created, accepted.StatusCode);

            var oversized = JsonSerializer.Serialize(new
            {
                name = "Large",
                description = new string('x', 2000),
            });
            using var refused = await client.SendAsync(
                new HttpRequestMessage(HttpMethod.Post, "/api/projects")
                {
                    Content = new ChunkedJsonContent(oversized),
                });
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, refused.StatusCode);
            Assert.Contains(
                "1024",
                await refused.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_enforces_the_default_json_limit_for_a_large_chunked_body()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();
            var oversized = JsonSerializer.Serialize(new
            {
                name = "Large",
                description = new string('x', 2 * 1024 * 1024),
            });

            using var response = await client.SendAsync(
                new HttpRequestMessage(HttpMethod.Post, "/api/projects")
                {
                    Content = new ChunkedJsonContent(oversized),
                });

            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, response.StatusCode);
            Assert.Contains(
                "1048576",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Concurrent_settings_updates_both_succeed_without_temp_files()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            var responses = await Task.WhenAll(
                client.PatchAsJsonAsync("/api/settings", new { port = 5197 }),
                client.PatchAsJsonAsync("/api/settings", new { port = 5198 }));
            using var first = responses[0];
            using var second = responses[1];
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);
            Assert.Equal(HttpStatusCode.OK, second.StatusCode);
            Assert.Empty(Directory.GetFiles(data, "*.tmp", SearchOption.AllDirectories));

            using var stored = JsonDocument.Parse(
                await File.ReadAllTextAsync(
                    Path.Combine(data, "host-settings.json")));
            var storedPort = stored.RootElement.GetProperty("port").GetInt32();
            Assert.Contains(storedPort, new[] { 5197, 5198 });
            using var settings = await GetJsonAsync(client, "/api/settings");
            Assert.Equal(
                storedPort,
                settings.RootElement.GetProperty("port").GetInt32());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_ignores_an_invalid_settings_file()
    {
        var data = TemporaryDirectory();
        try
        {
            File.WriteAllText(
                Path.Combine(data, "host-settings.json"),
                """
                {
                  "version": 1,
                  "securityMode": "network",
                  "host": "not-an-ip",
                  "port": 99999,
                  "maxJsonBodyBytes": 0,
                  "maxUploadBytes": -1
                }
                """);

            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();
            using var settings = await GetJsonAsync(client, "/api/settings");
            Assert.Equal(
                "local",
                settings.RootElement.GetProperty("securityMode").GetString());
            Assert.Equal(
                "127.0.0.1",
                settings.RootElement.GetProperty("host").GetString());

            using var updated = await client.PatchAsJsonAsync(
                "/api/settings",
                new { port = 5199 });
            Assert.Equal(HttpStatusCode.OK, updated.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    private static void SeedRun(string database)
    {
        using var connection = new SqliteConnection($"Data Source={database}");
        connection.Open();
        var now = DateTimeOffset.UtcNow.ToString("O");
        foreach (var (runId, status) in new[]
        {
            ("run_seed", "succeeded"),
            ("run_retry", "failed"),
            ("run_step_retry", "failed"),
        })
        {
            using var run = connection.CreateCommand();
            run.CommandText = """
                INSERT INTO runs (
                    run_id, workflow_id, workflow_version, package_path, status,
                    provider, model, inputs_json, error, created_at, updated_at)
                VALUES ($id, 'pkg', '1.0.0', '/missing', $status,
                    NULL, NULL, '{}', NULL, $now, $now);
                """;
            run.Parameters.AddWithValue("$id", runId);
            run.Parameters.AddWithValue("$status", status);
            run.Parameters.AddWithValue("$now", now);
            run.ExecuteNonQuery();
        }

        for (var attempt = 1; attempt <= 2; attempt++)
        {
            using var step = connection.CreateCommand();
            step.CommandText = """
                INSERT INTO run_steps (
                    run_id, step_id, attempt, status, outputs_json, diagnostics_json,
                    provider, model, request_id, started_at, finished_at)
                VALUES ('run_seed', 'draft', $attempt, $status, NULL, NULL,
                    NULL, NULL, NULL, $now, $now);
                """;
            step.Parameters.AddWithValue("$attempt", attempt);
            step.Parameters.AddWithValue(
                "$status",
                attempt == 1 ? "succeeded" : "failed");
            step.Parameters.AddWithValue("$now", now);
            step.ExecuteNonQuery();
        }

        using var failedStep = connection.CreateCommand();
        failedStep.CommandText = """
            INSERT INTO run_steps (
                run_id, step_id, attempt, status, outputs_json, diagnostics_json,
                provider, model, request_id, started_at, finished_at)
            VALUES ('run_step_retry', 'draft', 1, 'failed', NULL, NULL,
                NULL, NULL, NULL, $now, $now);
            """;
        failedStep.Parameters.AddWithValue("$now", now);
        failedStep.ExecuteNonQuery();
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static string WorkflowsDirectory() =>
        Path.Combine(RepositoryRoot(), "workflows");

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-batch-one-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed class ChunkedJsonContent : HttpContent
    {
        private readonly byte[] _bytes;

        public ChunkedJsonContent(string json)
        {
            _bytes = Encoding.UTF8.GetBytes(json);
            Headers.ContentType = new MediaTypeHeaderValue("application/json");
        }

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context) =>
            stream.WriteAsync(_bytes, 0, _bytes.Length);

        protected override Task SerializeToStreamAsync(
            Stream stream,
            TransportContext? context,
            CancellationToken cancellationToken) =>
            stream.WriteAsync(_bytes.AsMemory(), cancellationToken).AsTask();

        protected override bool TryComputeLength(out long length)
        {
            length = 0;
            return false;
        }
    }
}
