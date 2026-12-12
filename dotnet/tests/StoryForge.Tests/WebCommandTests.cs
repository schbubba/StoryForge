using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.App.Web;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Qa;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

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
    public async Task Rejects_a_foreign_host_header()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();
            using var request = new HttpRequestMessage(HttpMethod.Get, "/api/projects");
            request.Headers.Host = "attacker.example";

            var response = await client.SendAsync(request);

            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains(
                "Host",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            using var ipv6 = new HttpRequestMessage(HttpMethod.Get, "/api/projects");
            ipv6.Headers.Host = $"[::1]:{server.BaseAddress.Port}";
            Assert.Equal(
                HttpStatusCode.OK,
                (await client.SendAsync(ipv6)).StatusCode);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Rejects_a_cross_origin_review_and_allows_the_page_origin()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();
            const string review =
                "/api/projects/demo/artifacts/episode-draft/1/review";

            using var foreign = new HttpRequestMessage(HttpMethod.Post, review)
            {
                Content = JsonContent.Create(
                    new { decision = "approved", reviewer = "reviewer" }),
            };
            foreign.Headers.Add("Origin", "http://attacker.example");
            var rejected = await client.SendAsync(foreign);

            Assert.Equal(HttpStatusCode.Forbidden, rejected.StatusCode);
            var unchanged = await GetGraphAsync(fixture);
            Assert.NotEqual(
                ArtifactStatus.Approved,
                unchanged.GetNode(new ArtifactRef("episode-draft", 1)).Status);

            using var same = new HttpRequestMessage(HttpMethod.Post, review)
            {
                Content = JsonContent.Create(
                    new { decision = "approved", reviewer = "reviewer" }),
            };
            same.Headers.Add(
                "Origin", server.BaseAddress.ToString().TrimEnd('/'));
            var allowed = await client.SendAsync(same);

            Assert.Equal(HttpStatusCode.OK, allowed.StatusCode);
            var approved = await GetGraphAsync(fixture);
            Assert.Equal(
                ArtifactStatus.Approved,
                approved.GetNode(new ArtifactRef("episode-draft", 1)).Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Rejects_other_origin_forms_without_touching_the_project()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();
            const string review =
                "/api/projects/demo/artifacts/episode-draft/1/review";
            var origins = new[]
            {
                server.BaseAddress.ToString().Replace("http://", "https://", StringComparison.Ordinal),
                $"http://127.0.0.1:{server.BaseAddress.Port + 1}",
                "null",
            };

            foreach (var origin in origins)
            {
                using var request = new HttpRequestMessage(HttpMethod.Post, review)
                {
                    Content = JsonContent.Create(
                        new { decision = "approved", reviewer = "reviewer" }),
                };
                request.Headers.Add("Origin", origin);
                var response = await client.SendAsync(request);

                Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            }

            var unchanged = await GetGraphAsync(fixture);
            Assert.NotEqual(
                ArtifactStatus.Approved,
                unchanged.GetNode(new ArtifactRef("episode-draft", 1)).Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task An_unknown_project_diff_is_not_found()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();

            var response = await client.GetAsync(
                "/api/projects/missing/diff?artifact=episode-draft&from=1&to=2");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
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
    public async Task Approving_an_outline_through_the_page_updates_its_durable_record()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            var draftsRoot = Path.Combine(fixture.Stored.Directory, "drafts");
            var seeded = await SeedOutlineAsync(fixture, draftsRoot);

            // The CLI the review page is meant to unblock refuses a draft outline.
            Assert.Equal(3, await PlanAsync(draftsRoot, seeded.Outline.Directory));

            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();
            var response = await client.PostAsJsonAsync(
                $"/api/projects/demo/artifacts/{seeded.Reference.ArtifactId}"
                    + $"/{seeded.Reference.Version}/review",
                new
                {
                    decision = "approved",
                    reviewer = "  reviewer  ",
                    notes = "  strong opening  ",
                });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            Assert.Equal("reviewer", body.RootElement.GetProperty("reviewer").GetString());
            Assert.Equal("strong opening", body.RootElement.GetProperty("notes").GetString());
            Assert.Equal(
                ArtifactStatus.Approved,
                body.RootElement.GetProperty("artifact").GetProperty("status").GetString());

            // Durable: a fresh store, as after a restart, still sees the decision.
            var reloaded = await new DraftStore(
                    new DraftStoreOptions { Directory = draftsRoot }, fixture.Clock)
                .LoadOutlineAsync(Path.GetFileName(seeded.Outline.Directory));
            Assert.Equal(OutlineReviewStatus.Approved, reloaded.Review.Status);
            Assert.Equal("reviewer", reloaded.Review.Approver);
            Assert.Equal("strong opening", reloaded.Review.Notes);
            Assert.Equal(Now, reloaded.Review.DecidedAt);
            Assert.Equal(seeded.Outline.OutlineHash, reloaded.OutlineHash);

            // The graph the page lists mirrors the record.
            var graph = await GetGraphAsync(fixture);
            Assert.Equal(
                ArtifactStatus.Approved, graph.GetNode(seeded.Reference).Status);

            // And the command that was blocked now drafts from that outline.
            Assert.Equal(0, await PlanAsync(draftsRoot, seeded.Outline.Directory));
            Assert.True(File.Exists(
                (await new DraftStore(
                        new DraftStoreOptions { Directory = draftsRoot }, fixture.Clock)
                    .LoadScenePlanAsync(Path.GetFileName(seeded.Outline.Directory)))
                .PlanPath));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Rejecting_an_outline_through_the_page_is_durable_and_blocks_planning()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            var draftsRoot = Path.Combine(fixture.Stored.Directory, "drafts");
            var seeded = await SeedOutlineAsync(fixture, draftsRoot);

            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();
            var response = await client.PostAsJsonAsync(
                $"/api/projects/demo/artifacts/{seeded.Reference.ArtifactId}"
                    + $"/{seeded.Reference.Version}/review",
                new { decision = "rejected", reviewer = "reviewer", notes = "the second act drags" });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var reloaded = await new DraftStore(
                    new DraftStoreOptions { Directory = draftsRoot }, fixture.Clock)
                .LoadOutlineAsync(Path.GetFileName(seeded.Outline.Directory));
            Assert.Equal(OutlineReviewStatus.Rejected, reloaded.Review.Status);
            Assert.Equal("the second act drags", reloaded.Review.Notes);
            var graph = await GetGraphAsync(fixture);
            Assert.Equal(
                ArtifactStatus.Rejected, graph.GetNode(seeded.Reference).Status);

            Assert.Equal(3, await PlanAsync(draftsRoot, seeded.Outline.Directory));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Reviews_an_outline_inside_a_flat_draft_record_in_the_graph_only()
    {
        var root = NewRoot();
        try
        {
            // 'episode draft' records its outline as part of the draft record, which
            // has no review record of its own; that shape must keep working.
            var fixture = await CreateFixtureAsync(root);
            var stored = await fixture.Projects.LoadArtifactGraphAsync("demo");
            var graph = stored.Graph;
            var family = DraftArtifactFamily.For("episode-1", ArtifactTypes.Outline);
            var head = graph.Head(family);
            var reference = new ArtifactRef(family, (head?.Ref.Version ?? 0) + 1);
            graph.AddNode(ArtifactNode.Create(
                "demo",
                reference,
                ArtifactTypes.Outline,
                ArtifactStatus.Draft,
                Now,
                episodeId: "episode-1",
                recordId: "draft-record",
                contentHash: HashA));
            await new ArtifactGraphRepository(new ProjectDatabase(fixture.Stored.Directory))
                .SaveAsync(graph);

            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();
            var response = await client.PostAsJsonAsync(
                $"/api/projects/demo/artifacts/{reference.ArtifactId}/{reference.Version}/review",
                new { decision = "approved", reviewer = "reviewer" });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(
                ArtifactStatus.Approved,
                (await GetGraphAsync(fixture)).GetNode(reference).Status);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Mirrors_the_review_onto_the_version_that_was_reviewed()
    {
        var root = NewRoot();
        try
        {
            var fixture = await CreateFixtureAsync(root);
            var draftsRoot = Path.Combine(fixture.Stored.Directory, "drafts");
            var seeded = await SeedOutlineAsync(fixture, draftsRoot);

            // The record now names another episode, so a mirror that re-derived the
            // node from the record's scope would update nothing.
            var document = System.Text.Json.Nodes.JsonNode.Parse(
                await File.ReadAllTextAsync(seeded.Outline.OutlinePath))!;
            document["episodeId"] = "episode-2";
            await File.WriteAllTextAsync(
                seeded.Outline.OutlinePath, document.ToJsonString());

            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();
            var response = await client.PostAsJsonAsync(
                $"/api/projects/demo/artifacts/{seeded.Reference.ArtifactId}"
                    + $"/{seeded.Reference.Version}/review",
                new { decision = "approved", reviewer = "reviewer" });

            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            Assert.Equal(
                ArtifactStatus.Approved,
                (await GetGraphAsync(fixture)).GetNode(seeded.Reference).Status);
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

    [Fact]
    public async Task Rejects_a_diff_above_the_line_limit()
    {
        var root = NewRoot();
        try
        {
            var many = string.Join(
                '\n', Enumerable.Repeat("line", ArtifactDiff.MaxLines + 1));
            var fixture = await CreateFixtureAsync(root, many, many + "\nmore");
            await using var server = await StartAsync(fixture);
            using var client = server.CreateClient();

            var response = await client.GetAsync(
                "/api/projects/demo/diff?artifact=episode-draft&from=1&to=2");

            Assert.Equal(HttpStatusCode.UnprocessableEntity, response.StatusCode);
            Assert.Contains(
                "too large",
                await response.Content.ReadAsStringAsync(),
                StringComparison.OrdinalIgnoreCase);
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

    private static async Task<Fixture> CreateFixtureAsync(
        string root,
        string? versionOneText = null,
        string? versionTwoText = null)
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
                [("episode-draft", 1)] = versionOneText ?? "line one\nline two",
                [("episode-draft", 2)] = versionTwoText ?? "line one\nline three",
            },
            report);
        return new Fixture(projects, stored, content, clock);
    }

    private static async Task<(StoredEpisodeOutline Outline, ArtifactRef Reference)>
        SeedOutlineAsync(Fixture fixture, string draftsRoot)
    {
        var workspace = await new ProjectWorkspaceResolver(fixture.Projects)
            .ResolveAsync("demo", null, forWriting: true);
        var drafts = new DraftStore(
            new DraftStoreOptions { Directory = draftsRoot }, fixture.Clock);
        var outline = await drafts.SaveOutlineStageAsync(
            SampleData.Brief(),
            SampleData.Outline(),
            OutlineReview.Draft,
            GenerationStageProvenance.ForDeterministic(
                GenerationStageKind.Outline,
                EpisodePromptBuilder.OutlineVersion,
                new string('a', 64),
                Now,
                new[] { ArtifactTypes.Outline }),
            workspace.DraftScope(),
            new[] { "mara" },
            Array.Empty<string>(),
            Array.Empty<string>());
        var recorder = new EpisodeArtifactRecorder(
            new ArtifactGraphRepository(new ProjectDatabase(fixture.Stored.Directory)),
            fixture.Clock);
        var reference = await recorder.RecordOutlineAsync("demo", outline.Scope, outline);
        return (outline, reference);
    }

    private static Task<int> PlanAsync(string draftsRoot, string outlineDirectory) =>
        Application.RunAsync(
            new[]
            {
                "episode",
                "plan",
                "--id",
                Path.GetFileName(outlineDirectory),
                "--drafts",
                draftsRoot,
            },
            new StringWriter(),
            new StringWriter());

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
