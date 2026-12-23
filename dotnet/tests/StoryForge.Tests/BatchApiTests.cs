using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Batches;
using StoryForge.App.Web.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Batch routes and the service behind them.</summary>
public sealed class BatchApiTests
{
    [Fact]
    public async Task Create_starts_one_child_per_item()
    {
        var root = TemporaryDirectory();
        try
        {
            var fixture = Setup(root);
            var created = await fixture.Batches.CreateAsync(Request(fixture.ProjectId, 2));

            Assert.StartsWith("batch-", created.BatchId, StringComparison.Ordinal);
            Assert.Equal("queued", created.Status);
            Assert.Equal(2, created.Runs.Count);
            Assert.All(created.Runs, child => Assert.Equal("queued", child.Status));
            Assert.Equal(created.BatchId, fixture.Batches.Get(created.BatchId)!.BatchId);

            var listed = fixture.Batches.List(projectId: fixture.ProjectId);
            Assert.Single(listed);
            Assert.Equal(2, listed[0].RunCount);
            Assert.Single(fixture.Batches.List(status: "queued"));
            Assert.Empty(fixture.Batches.List(status: "succeeded"));
            Assert.Empty(fixture.Batches.List(projectId: "project_other"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Cancel_changes_only_waiting_children()
    {
        var root = TemporaryDirectory();
        try
        {
            var fixture = Setup(root);
            var created = await fixture.Batches.CreateAsync(Request(fixture.ProjectId, 2));
            var running = created.Runs[0].RunId;
            fixture.SetStatus(running, WorkflowRunStatuses.Running);

            var cancelled = fixture.Batches.Cancel(created.BatchId);

            Assert.Equal("running", cancelled.Status);
            Assert.Equal(
                WorkflowRunStatuses.Running,
                cancelled.Runs.Single(child => child.RunId == running).Status);
            Assert.Equal(
                WorkflowRunStatuses.Cancelled,
                cancelled.Runs.Single(child => child.RunId != running).Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Cancel_refuses_a_finished_batch()
    {
        var root = TemporaryDirectory();
        try
        {
            var fixture = Setup(root);
            var created = await fixture.Batches.CreateAsync(Request(fixture.ProjectId, 1));

            var cancelled = fixture.Batches.Cancel(created.BatchId);
            Assert.Equal("cancelled", cancelled.Status);

            Assert.Throws<InvalidOperationException>(
                () => fixture.Batches.Cancel(created.BatchId));
            Assert.Throws<KeyNotFoundException>(
                () => fixture.Batches.Cancel("batch-missing"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Create_refuses_a_bad_request()
    {
        var root = TemporaryDirectory();
        try
        {
            var fixture = Setup(root);

            await Assert.ThrowsAsync<KeyNotFoundException>(
                () => fixture.Batches.CreateAsync(Request("project_missing", 1)));
            await Assert.ThrowsAsync<KeyNotFoundException>(
                () => fixture.Batches.CreateAsync(new BatchCreateRequestDto(
                    fixture.ProjectId,
                    "missing-workflow",
                    "9.9.9",
                    [new BatchItemDto(null)])));
            await Assert.ThrowsAsync<ArgumentException>(
                () => fixture.Batches.CreateAsync(new BatchCreateRequestDto(
                    fixture.ProjectId,
                    "example-story",
                    "1.0.0",
                    [])));
            await Assert.ThrowsAsync<ArgumentException>(
                () => fixture.Batches.CreateAsync(new BatchCreateRequestDto(
                    fixture.ProjectId,
                    "example-story",
                    "1.0.0",
                    [new BatchItemDto(JsonSerializer.SerializeToElement(new[] { 1 }))])));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Host_serves_the_batch_routes()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var projectResponse = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Batch project", description = (string?)null });
            Assert.Equal(HttpStatusCode.Created, projectResponse.StatusCode);
            using var project = JsonDocument.Parse(
                await projectResponse.Content.ReadAsStringAsync());
            var projectId = project.RootElement.GetProperty("projectId").GetString();

            using var created = await client.PostAsJsonAsync(
                "/api/batches",
                new
                {
                    projectId,
                    workflowId = "example-story",
                    version = "1.0.0",
                    items = new[] { new { inputs = new { } }, new { inputs = new { } } },
                });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var body = await created.Content.ReadAsStringAsync();
            Assert.DoesNotContain(data, body, StringComparison.Ordinal);
            using var batch = JsonDocument.Parse(body);
            var batchId = batch.RootElement.GetProperty("batchId").GetString();
            Assert.Equal(2, batch.RootElement.GetProperty("runs").GetArrayLength());

            using var detail = await client.GetAsync($"/api/batches/{batchId}");
            Assert.Equal(HttpStatusCode.OK, detail.StatusCode);

            using var list = await client.GetAsync($"/api/batches?projectId={projectId}");
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var listed = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Equal(1, listed.RootElement.GetArrayLength());

            using var missing = await client.GetAsync("/api/batches/batch-missing");
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);

            using var createdAudit = JsonDocument.Parse(
                await client.GetStringAsync(
                    "/api/audit/events?eventType=batch.created&limit=200"));
            Assert.True(createdAudit.RootElement.GetProperty("count").GetInt32() >= 1);
            var batchEvent = createdAudit.RootElement.GetProperty("items")
                .EnumerateArray()
                .Single(item => item.GetProperty("target").GetProperty("id").GetString() == batchId);
            Assert.Equal(
                2,
                batchEvent.GetProperty("metadata")
                    .GetProperty("runCount").GetInt32());
        }
        finally
        {
            Delete(data);
        }
    }

    private static BatchCreateRequestDto Request(string projectId, int items) =>
        new(
            projectId,
            "example-story",
            "1.0.0",
            Enumerable.Range(0, items)
                .Select(_ => new BatchItemDto(JsonSerializer.SerializeToElement(new { })))
                .ToArray());

    private static Fixture Setup(string root)
    {
        var database = Path.Combine(root, "runs.db");
        var store = new WorkflowRunStore(database);
        var projects = new ProjectStore(database);
        var project = projects.Create("Batch", null);
        var loader = new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform);
        var runs = new WorkflowRunService(store, loader, new FakeRuntime());
        var api = new WorkflowRunApi(runs, loader, projects, autoRun: false);
        var batches = new BatchService(
            new BatchStore(database),
            api,
            loader,
            projects,
            WorkflowsDirectory(),
            Path.Combine(root, "data"),
            autoRun: false);
        return new Fixture(project.ProjectId, batches, database);
    }

    private static async Task<WebServerHandle> StartAsync(string data)
    {
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        await File.WriteAllTextAsync(
            Path.Combine(ui, "index.html"),
            "<!doctype html><title>test</title>");
        return await new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = WorkflowsDirectory(),
            DataDirectory = data,
            UiDirectory = ui,
        });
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
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-batches-{Guid.NewGuid():N}");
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

    private sealed record Fixture(string ProjectId, BatchService Batches, string Database)
    {
        public void SetStatus(string runId, string status)
        {
            using var connection = new SqliteConnection($"Data Source={Database}");
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "UPDATE runs SET status = $status WHERE run_id = $id;";
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$id", runId);
            Assert.Equal(1, command.ExecuteNonQuery());
        }
    }

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The runtime must not run.");
    }
}
