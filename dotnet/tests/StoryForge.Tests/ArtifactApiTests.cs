using System.Net;
using System.Net.Http.Headers;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.App.Web;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>The host serves project runs, artifact versions, content and diffs.</summary>
public sealed class ArtifactApiTests
{
    [Fact]
    public async Task Host_serves_project_runs_and_artifact_versions()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Artifacts", "Two versions.");
            var other = projects.Create("Other project", null);
            var familyId = WorkflowRunStore.FamilyId("artifact-test", "outline");

            Seed(store, project.ProjectId, "run_a", "{\"title\":\"A\",\"acts\":[]}");
            Seed(store, project.ProjectId, "run_b", "{\"title\":\"B\",\"acts\":[]}");
            Seed(store, other.ProjectId, "run_c", "{\"title\":\"C\"}");

            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var families = await GetJsonAsync(
                client,
                $"/api/projects/{project.ProjectId}/artifacts");
            var page = families.RootElement;
            Assert.Equal(2, page.GetProperty("total").GetInt32());
            Assert.False(page.GetProperty("hasMore").GetBoolean());
            var family = Assert.Single(page.GetProperty("families").EnumerateArray());
            Assert.Equal(familyId, family.GetProperty("artifactId").GetString());
            Assert.Equal(2, family.GetProperty("versions").GetArrayLength());
            Assert.Equal(
                1,
                family.GetProperty("versions")[0].GetProperty("version").GetInt32());

            using var firstPage = await GetJsonAsync(
                client,
                $"/api/projects/{project.ProjectId}/artifacts?limit=1&offset=0");
            Assert.True(firstPage.RootElement.GetProperty("hasMore").GetBoolean());
            Assert.Equal(0, firstPage.RootElement.GetProperty("offset").GetInt32());
            Assert.Single(firstPage.RootElement.GetProperty("families").EnumerateArray()
                .Single()
                .GetProperty("versions")
                .EnumerateArray());

            using var secondPage = await GetJsonAsync(
                client,
                $"/api/projects/{project.ProjectId}/artifacts?limit=1&offset=1");
            Assert.False(secondPage.RootElement.GetProperty("hasMore").GetBoolean());
            Assert.Equal(
                2,
                secondPage.RootElement.GetProperty("families")
                    .EnumerateArray()
                    .Single()
                    .GetProperty("versions")
                    .EnumerateArray()
                    .Single()
                    .GetProperty("version")
                    .GetInt32());

            using var detail = await GetJsonAsync(
                client,
                $"/api/artifacts/{familyId}/versions/2?projectId={project.ProjectId}");
            var parent = Assert.Single(
                detail.RootElement.GetProperty("parents").EnumerateArray());
            Assert.Equal(1, parent.GetProperty("version").GetInt32());

            Assert.Contains(
                "/versions/2/content?projectId=",
                detail.RootElement.GetProperty("contentLink").GetString(),
                StringComparison.Ordinal);

            using var diff = await GetJsonAsync(
                client,
                $"/api/artifacts/{familyId}/versions/2/diff?projectId={project.ProjectId}");
            var change = Assert.Single(
                diff.RootElement.GetProperty("changes").EnumerateArray());
            Assert.Equal("$.title", change.GetProperty("path").GetString());
            Assert.Equal("\"A\"", change.GetProperty("before").GetString());
            Assert.Equal("\"B\"", change.GetProperty("after").GetString());
            Assert.DoesNotContain(data, diff.RootElement.ToString(), StringComparison.Ordinal);

                        using var content = await client.GetAsync(
                $"/api/artifacts/{familyId}/versions/2/content?projectId={project.ProjectId}");
            Assert.Equal(HttpStatusCode.OK, content.StatusCode);
            Assert.Equal(
                "application/json",
                content.Content.Headers.ContentType?.MediaType);
            Assert.Contains(
                "bytes",
                content.Headers.AcceptRanges,
                StringComparer.Ordinal);
            Assert.Contains(
                "\"B\"",
                await content.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            using var rangedRequest = new HttpRequestMessage(
                HttpMethod.Get,
                $"/api/artifacts/{familyId}/versions/2/content?projectId={project.ProjectId}");
            rangedRequest.Headers.Range = new RangeHeaderValue(0, 3);
            using var ranged = await client.SendAsync(rangedRequest);
            Assert.Equal(HttpStatusCode.PartialContent, ranged.StatusCode);
            Assert.StartsWith(
                "bytes 0-3/",
                ranged.Content.Headers.ContentRange?.ToString(),
                StringComparison.Ordinal);
            Assert.Equal(4, (await ranged.Content.ReadAsByteArrayAsync()).Length);

            using var suffixRequest = new HttpRequestMessage(
                HttpMethod.Get,
                $"/api/artifacts/{familyId}/versions/2/content?projectId={project.ProjectId}");
            suffixRequest.Headers.Range = new RangeHeaderValue(null, 2);
            using var suffix = await client.SendAsync(suffixRequest);
            Assert.Equal(HttpStatusCode.PartialContent, suffix.StatusCode);
            Assert.Equal(2, (await suffix.Content.ReadAsByteArrayAsync()).Length);

            var total = ranged.Content.Headers.ContentRange!.Length!.Value;
            using var openRequest = new HttpRequestMessage(
                HttpMethod.Get,
                $"/api/artifacts/{familyId}/versions/2/content?projectId={project.ProjectId}");
            openRequest.Headers.Range = new RangeHeaderValue(5, null);
            using var open = await client.SendAsync(openRequest);
            Assert.Equal(HttpStatusCode.PartialContent, open.StatusCode);
            Assert.Equal(
                total - 5,
                (await open.Content.ReadAsByteArrayAsync()).LongLength);

            using var invalidRequest = new HttpRequestMessage(
                HttpMethod.Get,
                $"/api/artifacts/{familyId}/versions/2/content?projectId={project.ProjectId}");
            invalidRequest.Headers.Range = new RangeHeaderValue(999, null);
            using var invalid = await client.SendAsync(invalidRequest);
            Assert.Equal(
                HttpStatusCode.RequestedRangeNotSatisfiable,
                invalid.StatusCode);
            Assert.StartsWith(
                "bytes */",
                invalid.Content.Headers.ContentRange?.ToString(),
                StringComparison.Ordinal);

            using var noParent = await client.GetAsync(
                $"/api/artifacts/{familyId}/versions/1/diff?projectId={project.ProjectId}");
            Assert.Equal(HttpStatusCode.Conflict, noParent.StatusCode);

            using var crossProject = await client.GetAsync(
                $"/api/artifacts/{familyId}/versions/2?projectId={other.ProjectId}");
            Assert.Equal(HttpStatusCode.NotFound, crossProject.StatusCode);

            using var missingQuery = await client.GetAsync(
                $"/api/artifacts/{familyId}/versions/1");
            Assert.Equal(HttpStatusCode.BadRequest, missingQuery.StatusCode);

            using var unknownProject = await client.GetAsync(
                $"/api/projects/project_missing/artifacts");
            Assert.Equal(HttpStatusCode.NotFound, unknownProject.StatusCode);

            using var projectRuns = await GetJsonAsync(
                client,
                $"/api/projects/{project.ProjectId}/runs");
            Assert.Equal(2, projectRuns.RootElement.GetArrayLength());

            using var filtered = await GetJsonAsync(
                client,
                $"/api/runs?projectId={project.ProjectId}&limit=1");
            Assert.Single(filtered.RootElement.EnumerateArray());

            using var byStatus = await GetJsonAsync(client, "/api/runs?status=succeeded");
            Assert.Equal(3, byStatus.RootElement.GetArrayLength());

            using var unknownRuns = await client.GetAsync("/api/projects/project_missing/runs");
            Assert.Equal(HttpStatusCode.NotFound, unknownRuns.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Qa_status_counts_the_latest_decision_in_one_query()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("QA gate", null);
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            var script = WorkflowRunStore.FamilyId("artifact-test", "script");

            Seed(store, project.ProjectId, "run_a", "{\"title\":\"A\"}");
            Seed(store, project.ProjectId, "run_b", "{\"title\":\"B\"}");
            Seed(store, project.ProjectId, "run_c", "{\"title\":\"C\"}", "script");

            // The approval is on outline version 1; the latest is version 2.
            var (_, staleConflict) = store.RecordArtifactDecision(
                project.ProjectId,
                outline,
                1,
                "approved",
                null,
                "tester");
            Assert.False(staleConflict);
            store.RecordArtifactDecision(
                project.ProjectId,
                script,
                1,
                "rejected",
                null,
                "tester");

            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var status = await GetJsonAsync(
                client,
                $"/api/projects/{project.ProjectId}/qa/status");
            var summary = status.RootElement.GetProperty("summary");
            Assert.Equal(2, summary.GetProperty("artifactFamilies").GetInt32());
            Assert.Equal(0, summary.GetProperty("approved").GetInt32());
            Assert.Equal(1, summary.GetProperty("rejected").GetInt32());
            Assert.Equal(1, summary.GetProperty("pending").GetInt32());
            var blockers = summary.GetProperty("blockers").EnumerateArray().ToArray();
            Assert.Equal(2, blockers.Length);
            var pendingBlocker = Assert.Single(
                blockers,
                blocker => blocker.GetProperty("code").GetString() == "artifact-not-approved");
            Assert.Equal(outline, pendingBlocker.GetProperty("artifactId").GetString());
            Assert.Equal(2, pendingBlocker.GetProperty("version").GetInt32());
            var rejectedBlocker = Assert.Single(
                blockers,
                blocker => blocker.GetProperty("code").GetString() == "artifact-rejected");
            Assert.Equal(script, rejectedBlocker.GetProperty("artifactId").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    private static string Seed(
        WorkflowRunStore store,
        string projectId,
        string runId,
        string json,
        string stepId = "outline")
    {
        var bytes = Encoding.UTF8.GetBytes(json);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        Directory.CreateDirectory(store.ArtifactsDirectory);
        File.WriteAllBytes(Path.Combine(store.ArtifactsDirectory, hash + ".json"), bytes);

        store.CreateRun(
            runId,
            Package(),
            "{}",
            null,
            null,
            projectId,
            new string('a', 64),
            "package");
        store.Transition(runId, WorkflowRunStatuses.Succeeded, null, "run.succeeded");
        store.AddArtifact(new WorkflowArtifactRecord(
            runId,
            stepId,
            1,
            hash,
            "application/json",
            $"artifacts/{hash}.json",
            bytes.LongLength,
            $"step:{stepId}#1",
            DateTimeOffset.UtcNow));
        return hash;
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static WorkflowPackage Package() => new(
        "package",
        "schema",
        "artifact-test",
        "Artifact test",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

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
            $"storyforge-artifact-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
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
}
