using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Projects;
using StoryForge.App.Workflows;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Artifact review and QA routes: decisions, ratings, reports and gates.</summary>
public sealed class QaApiTests
{
    [Fact]
    public async Task Host_records_decisions_ratings_and_qa_state()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("QA project", null);
            var other = projects.Create("Other project", null);
            var outline = WorkflowRunStore.FamilyId("artifact-test", "outline");
            var script = WorkflowRunStore.FamilyId("artifact-test", "script");

            Seed(store, project.ProjectId, "run_outline", "outline", "{\"title\":\"A\"}");
            Seed(store, project.ProjectId, "run_script", "script", "{\"title\":\"B\"}");

            await using var server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = WorkflowsDirectory(),
                    DataDirectory = data,
                });
            using var client = server.CreateClient();

            using var approved = await client.PostAsJsonAsync(
                $"/api/artifacts/{outline}/versions/1/decision?projectId={project.ProjectId}",
                new { decision = "approved", comment = "Good.", actor = "tester" });
            Assert.Equal(HttpStatusCode.OK, approved.StatusCode);
            using var decision = JsonDocument.Parse(
                await approved.Content.ReadAsStringAsync());
            Assert.Equal("approved", decision.RootElement.GetProperty("decision").GetString());

            using var repeated = await client.PostAsJsonAsync(
                $"/api/artifacts/{outline}/versions/1/decision?projectId={project.ProjectId}",
                new { decision = "approved", actor = "tester" });
            Assert.Equal(HttpStatusCode.OK, repeated.StatusCode);

            using var conflicting = await client.PostAsJsonAsync(
                $"/api/artifacts/{outline}/versions/1/decision?projectId={project.ProjectId}",
                new { decision = "rejected", actor = "tester" });
            Assert.Equal(HttpStatusCode.Conflict, conflicting.StatusCode);

            using var invalidDecision = await client.PostAsJsonAsync(
                $"/api/artifacts/{outline}/versions/1/decision?projectId={project.ProjectId}",
                new { decision = "maybe", actor = "tester" });
            Assert.Equal(HttpStatusCode.BadRequest, invalidDecision.StatusCode);

            using var rated = await client.PostAsJsonAsync(
                $"/api/artifacts/{outline}/versions/1/ratings?projectId={project.ProjectId}",
                new { score = 4, note = "Strong.", actor = "tester" });
            Assert.Equal(HttpStatusCode.Created, rated.StatusCode);

            using var ratings = await GetJsonAsync(
                client,
                $"/api/artifacts/{outline}/versions/1/ratings?projectId={project.ProjectId}");
            Assert.Equal(1, ratings.RootElement.GetProperty("count").GetInt32());
            Assert.Equal(4, ratings.RootElement.GetProperty("average").GetDouble());
            Assert.True(
                ratings.RootElement
                    .GetProperty("ratings")[0]
                    .GetProperty("ratingId")
                    .GetInt64() > 0);

            using var badScore = await client.PostAsJsonAsync(
                $"/api/artifacts/{outline}/versions/1/ratings?projectId={project.ProjectId}",
                new { score = 0, actor = "tester" });
            Assert.Equal(HttpStatusCode.BadRequest, badScore.StatusCode);

            using var detail = await GetJsonAsync(
                client,
                $"/api/artifacts/{outline}/versions/1?projectId={project.ProjectId}");
            Assert.Equal(
                "approved",
                detail.RootElement.GetProperty("decision").GetProperty("decision").GetString());

            using var report = await client.PostAsync(
                $"/api/projects/{project.ProjectId}/qa/reports",
                content: null);
            Assert.Equal(HttpStatusCode.Created, report.StatusCode);
            using var stored = JsonDocument.Parse(await report.Content.ReadAsStringAsync());
            var summary = stored.RootElement.GetProperty("summary");
            Assert.Equal(2, summary.GetProperty("artifactFamilies").GetInt32());
            Assert.Equal(1, summary.GetProperty("approved").GetInt32());
            Assert.Equal(1, summary.GetProperty("pending").GetInt32());
            Assert.Equal(1, summary.GetProperty("blockers").GetArrayLength());

            using var secondReport = await client.PostAsync(
                $"/api/projects/{project.ProjectId}/qa/reports",
                content: null);
            using var second = JsonDocument.Parse(
                await secondReport.Content.ReadAsStringAsync());
            Assert.Equal(
                summary.GetRawText(),
                second.RootElement.GetProperty("summary").GetRawText());

            using var status = await GetJsonAsync(
                client,
                $"/api/projects/{project.ProjectId}/qa/status");
            Assert.False(status.RootElement.GetProperty("gate").GetProperty("ready").GetBoolean());
            Assert.Equal(
                1,
                status.RootElement
                    .GetProperty("gate")
                    .GetProperty("blockers")
                    .GetArrayLength());

            using var scriptApproved = await client.PostAsJsonAsync(
                $"/api/artifacts/{script}/versions/1/decision?projectId={project.ProjectId}",
                new { decision = "approved", actor = "tester" });
            Assert.Equal(HttpStatusCode.OK, scriptApproved.StatusCode);

            using var gate = await client.PostAsync(
                $"/api/projects/{project.ProjectId}/qa/gate",
                content: null);
            Assert.Equal(HttpStatusCode.OK, gate.StatusCode);
            using var ready = JsonDocument.Parse(await gate.Content.ReadAsStringAsync());
            Assert.True(ready.RootElement.GetProperty("ready").GetBoolean());
            Assert.Equal(0, ready.RootElement.GetProperty("blockers").GetArrayLength());

            using var calibration = await client.PostAsJsonAsync(
                $"/api/projects/{project.ProjectId}/qa/calibration",
                new { value = 0.8, actor = "tester" });
            Assert.Equal(HttpStatusCode.Created, calibration.StatusCode);
            using var badCalibration = await client.PostAsJsonAsync(
                $"/api/projects/{project.ProjectId}/qa/calibration",
                new { value = 2.0, actor = "tester" });
            Assert.Equal(HttpStatusCode.BadRequest, badCalibration.StatusCode);

            using var review = await client.PostAsJsonAsync(
                $"/api/projects/{project.ProjectId}/qa/reviews",
                new { decision = "changes_requested", note = "Tighten the ending.", actor = "tester" });
            Assert.Equal(HttpStatusCode.Created, review.StatusCode);
            using var badReview = await client.PostAsJsonAsync(
                $"/api/projects/{project.ProjectId}/qa/reviews",
                new { decision = "maybe", actor = "tester" });
            Assert.Equal(HttpStatusCode.BadRequest, badReview.StatusCode);

            using var finalStatus = await GetJsonAsync(
                client,
                $"/api/projects/{project.ProjectId}/qa/status");
            Assert.Equal(
                0.8,
                finalStatus.RootElement
                    .GetProperty("latestCalibration")
                    .GetProperty("value")
                    .GetDouble());
            Assert.Equal(
                "changes_requested",
                finalStatus.RootElement
                    .GetProperty("latestReview")
                    .GetProperty("decision")
                    .GetString());

            Seed(store, other.ProjectId, "run_other", "outline", "{\"title\":\"C\"}");
            using var ambiguous = await client.PostAsJsonAsync(
                $"/api/artifacts/{outline}/versions/1/decision",
                new { decision = "approved", actor = "tester" });
            Assert.Equal(HttpStatusCode.Conflict, ambiguous.StatusCode);

            using var unknown = await client.GetAsync(
                "/api/artifacts/missing/versions/1/ratings");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

            using var unknownProject = await client.GetAsync(
                "/api/projects/project_missing/qa/status");
            Assert.Equal(HttpStatusCode.NotFound, unknownProject.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Judgment_stores_success_and_stores_nothing_on_timeout()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Judge project", null);

            var success = new QaApi(
                store,
                projects,
                new FakeJudge(_ => Task.FromResult(new QaJudgeResult("test-model", "{\"score\":4}"))),
                TimeSpan.FromSeconds(5));
            var stored = await success.JudgeAsync(
                project.ProjectId,
                new QaJudgmentRequestDto(null),
                CancellationToken.None);
            Assert.NotNull(stored);
            Assert.Equal("test-model", stored!.Model);
            Assert.NotNull(store.LatestQaJudgment(project.ProjectId));

            var timeout = new QaApi(
                store,
                projects,
                new FakeJudge(async token =>
                {
                    await Task.Delay(TimeSpan.FromSeconds(5), token);
                    return new QaJudgeResult("slow", "late");
                }),
                TimeSpan.FromMilliseconds(30));
            await Assert.ThrowsAsync<QaJudgeTimeoutException>(
                () => timeout.JudgeAsync(
                    project.ProjectId,
                    new QaJudgmentRequestDto(null),
                    CancellationToken.None));

            Assert.Equal(
                "test-model",
                store.LatestQaJudgment(project.ProjectId)!.Model);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Judge_sends_a_valid_text_review_and_maps_timeout()
    {
        var data = TemporaryDirectory();
        try
        {
            var database = Path.Combine(data, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Judge shape", null);
            var runtime = new CapturingRuntime();
            var api = new QaApi(
                store,
                projects,
                new RuntimeQaJudge(runtime),
                TimeSpan.FromSeconds(5));

            var judgment = await api.JudgeAsync(
                project.ProjectId,
                new QaJudgmentRequestDto("model-x"),
                CancellationToken.None);

            Assert.NotNull(judgment);
            Assert.Equal("model-x", judgment!.Model);
            var request = runtime.Request!;
            Assert.Equal("text.review", request.TypeId);
            Assert.Equal("1.0.0", request.TypeVersion);
            Assert.Equal("result", request.OutputName);
            Assert.Equal("json", request.Configuration["format"]);
            Assert.Contains("{{text}}", request.Configuration["template"], StringComparison.Ordinal);
            Assert.False(string.IsNullOrWhiteSpace(request.Configuration["rubric"]));
            Assert.True(request.Inputs.ContainsKey("text"));
            Assert.Equal("model-x", request.Model);

            var timeout = new QaApi(
                store,
                projects,
                new RuntimeQaJudge(new HangingRuntime()),
                TimeSpan.FromMilliseconds(30));
            await Assert.ThrowsAsync<QaJudgeTimeoutException>(
                () => timeout.JudgeAsync(
                    project.ProjectId,
                    new QaJudgmentRequestDto(null),
                    CancellationToken.None));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Runtime_client_rethrows_caller_cancellation()
    {
        using var client = new WorkflowStepRuntimeClient(
            new Uri("http://localhost:9/"),
            httpClient: new HttpClient(new HangingHandler()));
        using var stop = new CancellationTokenSource(TimeSpan.FromMilliseconds(30));
        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.ExecuteAsync(
                new WorkflowStepRequest(
                    "run",
                    "qa",
                    "1.0.0",
                    "judgment",
                    "text.review",
                    "1.0.0",
                    new Dictionary<string, string>(),
                    new Dictionary<string, JsonNode?>(),
                    "result"),
                stop.Token));
    }

    private sealed class FakeJudge : IQaJudge
    {
        private readonly Func<CancellationToken, Task<QaJudgeResult>> _run;

        public FakeJudge(Func<CancellationToken, Task<QaJudgeResult>> run)
        {
            _run = run;
        }

        public Task<QaJudgeResult> JudgeAsync(
            string projectId,
            QaSummaryDto summary,
            string? model,
            CancellationToken cancellationToken) => _run(cancellationToken);
    }

    private sealed class CapturingRuntime : IWorkflowStepRuntime
    {
        public WorkflowStepRequest? Request { get; private set; }

        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            Request = request;
            return Task.FromResult(new WorkflowStepResponse(
                "succeeded",
                new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                {
                    ["result"] = JsonNode.Parse("{\"score\":4}"),
                },
                [],
                Model: request.Model));
        }
    }

    private sealed class HangingRuntime : IWorkflowStepRuntime
    {
        public async Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            throw new InvalidOperationException("The delay should have been cancelled.");
        }
    }

    private sealed class HangingHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(TimeSpan.FromSeconds(30), cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private static void Seed(
        WorkflowRunStore store,
        string projectId,
        string runId,
        string stepId,
        string json)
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
            $"storyforge-qa-api-{Guid.NewGuid():N}");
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
}
