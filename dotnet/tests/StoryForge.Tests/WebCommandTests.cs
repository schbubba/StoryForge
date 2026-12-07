using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.App.Web;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Qa;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class WebCommandTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 7, 12, 0, 0, TimeSpan.Zero);
    private static readonly string HashA = new('a', 64);
    private static readonly string HashB = new('b', 64);

    [Fact]
    public async Task Serves_the_review_page_and_lists_projects()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();

            var page = await client.GetStringAsync("/");
            Assert.Contains("StoryForge", page, StringComparison.Ordinal);
            Assert.Contains("Artifacts", page, StringComparison.Ordinal);

            var projects = await GetJsonAsync(client, "/api/projects");
            var project = Assert.Single(projects.RootElement.EnumerateArray());
            Assert.Equal("demo", project.GetProperty("id").GetString());
            Assert.Equal("Demo", project.GetProperty("title").GetString());

            var detail = await GetJsonAsync(client, "/api/projects/demo");
            Assert.Equal("demo", detail.RootElement.GetProperty("project").GetProperty("id").GetString());
            Assert.Equal(2, detail.RootElement.GetProperty("artifacts").GetArrayLength());
            Assert.Empty(detail.RootElement.GetProperty("jobs").EnumerateArray());
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Shows_version_content_qa_and_a_text_diff()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();

            var content = await GetJsonAsync(
                client, "/api/projects/demo/artifacts/episode-draft/2");
            Assert.Equal("line one\nline three", content.RootElement.GetProperty("text").GetString());
            var qa = content.RootElement.GetProperty("qa");
            Assert.True(qa.GetProperty("passed").GetBoolean());
            Assert.Equal("Looks coherent.", qa.GetProperty("judgment").GetProperty("summary").GetString());

            var diff = await GetJsonAsync(
                client, "/api/projects/demo/diff?artifact=episode-draft&from=1&to=2");
            Assert.Equal("text", diff.RootElement.GetProperty("format").GetString());
            Assert.Equal(1, diff.RootElement.GetProperty("added").GetInt32());
            Assert.Equal(1, diff.RootElement.GetProperty("removed").GetInt32());
            var lines = diff.RootElement.GetProperty("lines").EnumerateArray().ToArray();
            Assert.Contains(lines, line =>
                line.GetProperty("kind").GetString() == "removed"
                && line.GetProperty("text").GetString() == "line two");
            Assert.Contains(lines, line =>
                line.GetProperty("kind").GetString() == "added"
                && line.GetProperty("text").GetString() == "line three");
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Approve_and_reject_update_the_artifact_graph()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();

            var approve = await client.PostAsJsonAsync(
                "/api/projects/demo/artifacts/episode-draft/1/review",
                new { decision = "approved", reviewer = "reviewer", notes = "ship it" });
            Assert.Equal(HttpStatusCode.OK, approve.StatusCode);
            var approved = await GetGraphAsync(fixture);
            Assert.Equal(
                ArtifactStatus.Approved,
                approved.GetNode(new ArtifactRef("episode-draft", 1)).Status);

            var reject = await client.PostAsJsonAsync(
                "/api/projects/demo/artifacts/episode-draft/2/review",
                new { decision = "rejected", reviewer = "reviewer", notes = "needs work" });
            Assert.Equal(HttpStatusCode.OK, reject.StatusCode);
            var rejected = await GetGraphAsync(fixture);
            Assert.Equal(
                ArtifactStatus.Rejected,
                rejected.GetNode(new ArtifactRef("episode-draft", 2)).Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Rejects_unknown_projects_versions_and_decisions()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();

            Assert.Equal(
                HttpStatusCode.NotFound,
                (await client.GetAsync("/api/projects/missing")).StatusCode);
            Assert.Equal(
                HttpStatusCode.NotFound,
                (await client.GetAsync("/api/projects/demo/artifacts/episode-draft/9")).StatusCode);

            var bad = await client.PostAsJsonAsync(
                "/api/projects/demo/artifacts/episode-draft/1/review",
                new { decision = "maybe", reviewer = "reviewer" });
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
        }
        finally
        {
            Delete(root);
        }
    }

    [Theory]
    [InlineData("127.0.0.1", true)]
    [InlineData("localhost", true)]
    [InlineData("::1", true)]
    [InlineData("0.0.0.0", false)]
    [InlineData("192.168.1.10", false)]
    public void Only_loopback_hosts_are_accepted(string host, bool expected) =>
        Assert.Equal(expected, WebCommand.IsLoopback(host));

    private static async Task<Fixture> CreateFixtureAsync(string root)
    {
        var clock = new FixedTimeProvider(Now);
        var projects = new SqliteProjectStore(new ProjectStoreOptions { Directory = root }, clock);
        var stored = await projects.CreateAsync("demo", "Demo");
        var graph = new ArtifactGraph("demo");
        graph.AddNode(ArtifactNode.Create(
            "demo",
            new ArtifactRef("episode-draft", 1),
            ArtifactTypes.EpisodeDraft,
            ArtifactStatus.Draft,
            Now,
            episodeId: "episode-1",
            recordId: "record-1",
            contentHash: HashA));
        graph.AddNode(ArtifactNode.Create(
            "demo",
            new ArtifactRef("episode-draft", 2),
            ArtifactTypes.EpisodeDraft,
            ArtifactStatus.Draft,
            Now.AddMinutes(1),
            episodeId: "episode-1",
            recordId: "record-2",
            contentHash: HashB));
        await new ArtifactGraphRepository(new ProjectDatabase(stored.Directory))
            .SaveAsync(graph);

        var report = QaReport.Create(
            "report-1",
            Now,
            QaArtifact.Create(
                "episode-draft",
                ArtifactTypes.EpisodeDraft,
                HashB,
                version: "2",
                recordId: "record-2"),
            new QaDeterministicReport
            {
                WordCount = 4,
                Findings = Array.Empty<QaFinding>(),
            },
            new QaJudgment
            {
                ProviderId = "mock",
                ModelId = "judge",
                RequestId = "req-1",
                PromptVersion = "qa-judge-v1",
                PromptHash = new string('c', 64),
                JudgedAt = Now,
                Summary = "Looks coherent.",
                Dimensions = new[]
                {
                    QaJudgeDimension.Create("coherence", 4, "Clear."),
                },
            });

        var content = new FakeContent(
            new()
            {
                [("episode-draft", 1)] = "line one\nline two",
                [("episode-draft", 2)] = "line one\nline three",
            },
            report);
        return new Fixture(projects, stored, content, clock);
    }

    private static Task<WebServerHandle> StartAsync(Fixture fixture) =>
        new WebCommand(fixture.Projects, fixture.Clock, fixture.Content)
            .StartAsync(new WebCommandOptions { Port = 0 });

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string path)
    {
        var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static async Task<ArtifactGraph> GetGraphAsync(Fixture fixture)
    {
        var stored = await fixture.Projects.LoadArtifactGraphAsync("demo");
        return stored.Graph;
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-web-{Guid.NewGuid():N}");

    private static void Delete(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed record Fixture(
        SqliteProjectStore Projects,
        StoredProject Stored,
        FakeContent Content,
        TimeProvider Clock);

    private sealed class FakeContent : IWebArtifactContent
    {
        private readonly Dictionary<(string Id, int Version), string> _texts;
        private readonly QaReport _report;

        public FakeContent(Dictionary<(string, int), string> texts, QaReport report)
        {
            _texts = texts;
            _report = report;
        }

        public Task<ProjectArtifactContent> ReadAsync(
            string projectDirectory,
            ArtifactNode node,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ProjectArtifactContent(
                node,
                _texts[(node.Ref.ArtifactId, node.Ref.Version)],
                Revision: null));

        public Task<StoredQaReport?> ReadQaAsync(
            string projectDirectory,
            ArtifactNode node,
            CancellationToken cancellationToken = default) =>
            Task.FromResult<StoredQaReport?>(
                node.Ref.Version == 2
                    ? new StoredQaReport("qa", "qa/report-1.json", _report)
                    : null);
    }
}
