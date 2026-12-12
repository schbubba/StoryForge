using System.Globalization;
using System.Text.Json;
using InferencePlatform.Contracts;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Qa;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ArtifactDiffCommandTests
{
    [Fact]
    public async Task Prose_diff_shows_length_and_qa_deltas()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            const string oldText = "One\nTwo";
            const string newText = "One\nTwo\nThree";
            var oldHash = ArtifactContentHash.OfText(oldText);
            var newHash = ArtifactContentHash.OfText(newText);
            var oldDirectory = await WriteRecordAsync(
                project.Directory, "rec-1", "episodeDraft", "draft.md", oldText);
            var newDirectory = await WriteRecordAsync(
                project.Directory, "rec-2", "episodeDraft", "draft.md", newText);
            var graph = new ArtifactGraph("demo");
            graph.AddNode(Node("ep-1:episodeDraft", 1, "episodeDraft", "rec-1", oldHash));
            graph.AddNode(Node("ep-1:episodeDraft", 2, "episodeDraft", "rec-2", newHash));
            await new ArtifactGraphRepository(new ProjectDatabase(project.Directory))
                .SaveAsync(graph);
            var qa = new QaReportStore(clock);
            await WriteQaAsync(qa, oldDirectory, oldHash, words: 2, target: 100, score: 3);
            await WriteQaAsync(
                qa, newDirectory, newHash, words: 3, target: 100, score: 4, errors: 1);
            var command = new ArtifactDiffCommand(store, clock);
            var output = new StringWriter();

            var code = await command.ExecuteAsync(
                "demo", "ep-1:episodeDraft", fromVersion: 1, toVersion: 2, output);

            Assert.Equal(0, code);
            var text = output.ToString();
            Assert.Contains("format: text", text, StringComparison.Ordinal);
            Assert.Contains("length: words=2->3 (words +1)", text, StringComparison.Ordinal);
            Assert.Contains("target: 100->100 (words 0)", text, StringComparison.Ordinal);
            Assert.Contains(
                "qa: pass 0e/0w score=3.0 -> fail 1e/0w score=4.0",
                text,
                StringComparison.Ordinal);
            Assert.Contains("lines: +1 -0", text, StringComparison.Ordinal);
            Assert.Contains("+ Three", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Brief_diff_uses_the_brief_recorded_with_the_draft()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", episodeId: null, forWriting: true);
            var drafts = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
            var artifacts = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var recorder = new DraftArtifactRecorder(artifacts);
            var firstBrief = SampleData.Brief(title: "First title");
            var secondBrief = SampleData.Brief(title: "Second title");
            var lint = new LintReport { Passed = true, WordCount = 2 };
            var first = await drafts.SaveAsync(
                firstBrief,
                SampleData.Draft(firstBrief) with { Text = "First draft." },
                lint,
                "episode-v1",
                attempts: null,
                scope: workspace.DraftScope(),
                artifacts: SampleData.Plan());
            var second = await drafts.SaveAsync(
                secondBrief,
                SampleData.Draft(secondBrief) with { Text = "Second draft." },
                lint,
                "episode-v1",
                attempts: null,
                scope: workspace.DraftScope(),
                artifacts: SampleData.Plan());
            await recorder.RecordWithRetryAsync(
                workspace.DraftScope(),
                firstBrief,
                "First draft.",
                SampleData.Plan(),
                first.Record.Id,
                SampleData.Now);
            await recorder.RecordWithRetryAsync(
                workspace.DraftScope(),
                secondBrief,
                "Second draft.",
                SampleData.Plan(),
                second.Record.Id,
                SampleData.Now);
            var diff = new ArtifactDiffCommand(store, clock);
            var output = new StringWriter();

            var code = await diff.ExecuteAsync(
                "demo", "project:brief", fromVersion: 1, toVersion: 2, output);

            Assert.Equal(0, code);
            var text = output.ToString();
            Assert.Contains("format: structured", text, StringComparison.Ordinal);
            Assert.Contains(
                "change: title: \"First title\" -> \"Second title\"",
                text,
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Episode_scoped_scene_plan_diff_links_to_its_outline()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectWithEpisodeAsync(root, clock);
            await store.SaveStoryBibleAsync(
                "demo",
                StoryBible.Create(
                    Array.Empty<Character>(),
                    Array.Empty<Location>(),
                    Array.Empty<CanonFact>()));
            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", "episode-1", forWriting: true);
            var drafts = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
            var artifacts = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var command = new EpisodeCommand(
                new StubOutlineService(),
                clock,
                new ProjectWorkspaceResolver(store),
                new EpisodeContextProvider(store, new EpisodeContextAssembler()));
            var first = await SaveOutlineAsync(
                drafts,
                workspace.DraftScope(),
                Outline("Old objective", Array.Empty<string>(), Array.Empty<string>()),
                characters: Array.Empty<string>(),
                locations: Array.Empty<string>());
            await drafts.ApproveOutlineAsync(Path.GetFileName(first.Directory), "reviewer", null);
            Assert.Equal(0, await command.PlanAsync(
                Path.GetFileName(first.Directory), drafts, TextWriter.Null, artifacts: artifacts));
            var second = await SaveOutlineAsync(
                drafts,
                workspace.DraftScope(),
                Outline("New objective", Array.Empty<string>(), Array.Empty<string>()),
                characters: Array.Empty<string>(),
                locations: Array.Empty<string>());
            await drafts.ApproveOutlineAsync(Path.GetFileName(second.Directory), "reviewer", null);
            Assert.Equal(0, await command.PlanAsync(
                Path.GetFileName(second.Directory), drafts, TextWriter.Null, artifacts: artifacts));
            var diff = new ArtifactDiffCommand(store, clock);
            var output = new StringWriter();

            var code = await diff.ExecuteAsync(
                "demo", "episode-1:scenePlan", fromVersion: 1, toVersion: 2, output);

            Assert.Equal(0, code);
            var text = output.ToString();
            Assert.Contains("format: structured", text, StringComparison.Ordinal);
            Assert.Contains(
                "change: scenes[0].objective: \"Old objective\" -> \"New objective\"",
                text,
                StringComparison.Ordinal);
            var graph = await artifacts.LoadAsync();
            var plan = new ArtifactRef("episode-1:scenePlan", 2);
            Assert.Contains(
                graph.Inputs(plan),
                edge => edge.Parent.Equals(new ArtifactRef("episode-1:outline", 2)));
            Assert.Equal(
                ArtifactStatus.Approved,
                graph.GetNode(new ArtifactRef("episode-1:outline", 2)).Status);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Draft_planned_outline_versions_use_the_prose_diff()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", episodeId: null, forWriting: true);
            var drafts = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
            var artifacts = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var recorder = new DraftArtifactRecorder(artifacts);
            var brief = SampleData.Brief();
            var lint = new LintReport { Passed = true, WordCount = 2 };
            var firstArtifacts = new EpisodeArtifacts
            {
                Outline = "First planner outline.",
                Scenes = SampleData.Plan().Scenes,
            };
            var secondArtifacts = new EpisodeArtifacts
            {
                Outline = "Second planner outline.",
                Scenes = SampleData.Plan().Scenes,
            };
            var first = await drafts.SaveAsync(
                brief,
                SampleData.Draft(brief) with { Text = "First draft." },
                lint,
                "episode-v1",
                attempts: null,
                scope: workspace.DraftScope(),
                artifacts: firstArtifacts);
            var second = await drafts.SaveAsync(
                brief,
                SampleData.Draft(brief) with { Text = "Second draft." },
                lint,
                "episode-v1",
                attempts: null,
                scope: workspace.DraftScope(),
                artifacts: secondArtifacts);
            await recorder.RecordWithRetryAsync(
                workspace.DraftScope(),
                brief,
                "First draft.",
                firstArtifacts,
                first.Record.Id,
                SampleData.Now);
            await recorder.RecordWithRetryAsync(
                workspace.DraftScope(),
                brief,
                "Second draft.",
                secondArtifacts,
                second.Record.Id,
                SampleData.Now);
            var diff = new ArtifactDiffCommand(store, clock);
            var output = new StringWriter();

            var code = await diff.ExecuteAsync(
                "demo", "project:outline", fromVersion: 1, toVersion: 2, output);

            Assert.Equal(0, code);
            var text = output.ToString();
            Assert.Contains("format: text", text, StringComparison.Ordinal);
            Assert.Contains("- First planner outline.", text, StringComparison.Ordinal);
            Assert.Contains("+ Second planner outline.", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Approving_an_episode_outline_updates_its_graph_status()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectWithEpisodeAsync(root, clock);
            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", "episode-1", forWriting: true);
            var drafts = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
            var artifacts = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var command = new EpisodeCommand(
                new StubOutlineService(Outline("Old objective")), clock);
            Assert.Equal(0, await command.OutlineAsync(
                SampleData.Brief(),
                new InferenceTarget(),
                drafts,
                workspace.DraftScope(),
                context: null,
                TextWriter.Null,
                artifacts: artifacts));
            var outline = Assert.Single(
                Directory.GetDirectories(workspace.DraftsDirectory));
            Assert.Equal(0, await command.ApproveAsync(
                Path.GetFileName(outline),
                "reviewer",
                null,
                drafts,
                TextWriter.Null,
                artifacts: artifacts));

            var graph = await artifacts.LoadAsync();
            var node = graph.GetNode(new ArtifactRef("episode-1:outline", 1));
            Assert.Equal(ArtifactStatus.Approved, node.Status);
            Assert.Equal("episode-1", node.EpisodeId);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejecting_an_episode_outline_updates_its_graph_status()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectWithEpisodeAsync(root, clock);
            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", "episode-1", forWriting: true);
            var drafts = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
            var artifacts = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var command = new EpisodeCommand(
                new StubOutlineService(Outline("Old objective")), clock);
            Assert.Equal(0, await command.OutlineAsync(
                SampleData.Brief(),
                new InferenceTarget(),
                drafts,
                workspace.DraftScope(),
                context: null,
                TextWriter.Null,
                artifacts: artifacts));
            var outline = Assert.Single(
                Directory.GetDirectories(workspace.DraftsDirectory));
            Assert.Equal(0, await command.RejectAsync(
                Path.GetFileName(outline),
                "reviewer",
                "Not this version.",
                drafts,
                TextWriter.Null,
                artifacts: artifacts));

            var graph = await artifacts.LoadAsync();
            var node = graph.GetNode(new ArtifactRef("episode-1:outline", 1));
            Assert.Equal(ArtifactStatus.Rejected, node.Status);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Scene_plan_diff_uses_versions_recorded_by_episode_plan()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", episodeId: null, forWriting: true);
            var drafts = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
            var command = new EpisodeCommand(new StubOutlineService(), clock);
            var artifacts = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var first = await SaveOutlineAsync(
                drafts, workspace.DraftScope(), Outline("Old objective"));
            await drafts.ApproveOutlineAsync(Path.GetFileName(first.Directory), "reviewer", null);
            Assert.Equal(0, await command.PlanAsync(
                Path.GetFileName(first.Directory), drafts, TextWriter.Null, artifacts: artifacts));
            var second = await SaveOutlineAsync(
                drafts, workspace.DraftScope(), Outline("New objective"));
            await drafts.ApproveOutlineAsync(Path.GetFileName(second.Directory), "reviewer", null);
            Assert.Equal(0, await command.PlanAsync(
                Path.GetFileName(second.Directory), drafts, TextWriter.Null, artifacts: artifacts));
            var diff = new ArtifactDiffCommand(store, clock);
            var output = new StringWriter();

            var code = await diff.ExecuteAsync(
                "demo", "project:scenePlan", fromVersion: 1, toVersion: 2, output);

            Assert.Equal(0, code);
            var text = output.ToString();
            Assert.Contains("format: structured", text, StringComparison.Ordinal);
            Assert.Contains(
                "change: scenes[0].objective: \"Old objective\" -> \"New objective\"",
                text,
                StringComparison.Ordinal);
            var graph = await artifacts.LoadAsync();
            var plan = new ArtifactRef("project:scenePlan", 2);
            Assert.Contains(
                graph.Inputs(plan),
                edge => edge.Parent.ArtifactId == "project:outline"
                    && edge.Parent.Version == 2);
            Assert.Equal(
                ArtifactStatus.Approved,
                graph.GetNode(new ArtifactRef("project:outline", 2)).Status);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Outline_diff_uses_versions_recorded_by_episode_outline()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", episodeId: null, forWriting: true);
            var drafts = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
            var artifacts = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var first = new EpisodeCommand(
                new StubOutlineService(Outline("Old objective")), clock);
            var second = new EpisodeCommand(
                new StubOutlineService(Outline("New objective")), clock);
            Assert.Equal(0, await first.OutlineAsync(
                SampleData.Brief(),
                new InferenceTarget(),
                drafts,
                workspace.DraftScope(),
                context: null,
                TextWriter.Null,
                artifacts: artifacts));
            Assert.Equal(0, await second.OutlineAsync(
                SampleData.Brief(),
                new InferenceTarget(),
                drafts,
                workspace.DraftScope(),
                context: null,
                TextWriter.Null,
                artifacts: artifacts));
            var diff = new ArtifactDiffCommand(store, clock);
            var output = new StringWriter();

            var code = await diff.ExecuteAsync(
                "demo", "project:outline", fromVersion: 1, toVersion: 2, output);

            Assert.Equal(0, code);
            var text = output.ToString();
            Assert.Contains("format: structured", text, StringComparison.Ordinal);
            Assert.Contains(
                "change: acts[0].scenes[0].objective: \"Old objective\" -> \"New objective\"",
                text,
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Outline_diff_uses_the_structured_sidecar_for_field_changes()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            var oldOutline = Outline("Old objective");
            var newOutline = Outline("New objective");
            var oldHash = ArtifactContentHash.OfText(oldOutline.RenderMarkdown());
            var newHash = ArtifactContentHash.OfText(newOutline.RenderMarkdown());
            await WriteOutlineRecordAsync(
                project.Directory, "outline-old", oldOutline, oldHash);
            await WriteOutlineRecordAsync(
                project.Directory, "outline-new", newOutline, newHash);
            var graph = new ArtifactGraph("demo");
            graph.AddNode(Node(
                "ep-1:outline", 1, ArtifactTypes.Outline, "outline-old", oldHash));
            graph.AddNode(Node(
                "ep-1:outline", 2, ArtifactTypes.Outline, "outline-new", newHash));
            await new ArtifactGraphRepository(new ProjectDatabase(project.Directory))
                .SaveAsync(graph);
            var command = new ArtifactDiffCommand(store, clock);
            var output = new StringWriter();

            var code = await command.ExecuteAsync(
                "demo", "ep-1:outline", fromVersion: 1, toVersion: 2, output);

            Assert.Equal(0, code);
            var text = output.ToString();
            Assert.Contains("format: structured", text, StringComparison.Ordinal);
            Assert.Contains(
                "change: acts[0].scenes[0].objective: \"Old objective\" -> \"New objective\"",
                text,
                StringComparison.Ordinal);
            Assert.Contains("qa: none -> none", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Refuses_a_media_artifact_before_reading_it()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            var graph = new ArtifactGraph("demo");
            graph.AddNode(Node(
                "ep-1:still", 1, ArtifactTypes.Media, "rec-1", new string('a', 64)));
            graph.AddNode(Node(
                "ep-1:still", 2, ArtifactTypes.Media, "rec-2", new string('b', 64)));
            await new ArtifactGraphRepository(new ProjectDatabase(project.Directory))
                .SaveAsync(graph);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => new ArtifactDiffCommand(store, clock).ExecuteAsync(
                    "demo",
                    "ep-1:still",
                    fromVersion: 1,
                    toVersion: 2,
                    new StringWriter()));

            Assert.Contains("media", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("cannot be diffed", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Refuses_artifact_text_above_the_read_limit()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            var big = new string('a', (int)ArtifactTextLimit.MaxBytes + 1);
            var oldHash = ArtifactContentHash.OfText("one");
            var newHash = ArtifactContentHash.OfText(big);
            await WriteRecordAsync(
                project.Directory, "rec-1", "episodeDraft", "draft.md", "one");
            await WriteRecordAsync(
                project.Directory, "rec-2", "episodeDraft", "draft.md", big);
            var graph = new ArtifactGraph("demo");
            graph.AddNode(Node("ep-1:episodeDraft", 1, "episodeDraft", "rec-1", oldHash));
            graph.AddNode(Node("ep-1:episodeDraft", 2, "episodeDraft", "rec-2", newHash));
            await new ArtifactGraphRepository(new ProjectDatabase(project.Directory))
                .SaveAsync(graph);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => new ArtifactDiffCommand(store, clock).ExecuteAsync(
                    "demo",
                    "ep-1:episodeDraft",
                    fromVersion: 1,
                    toVersion: 2,
                    new StringWriter()));

            Assert.Contains("too large", exception.Message, StringComparison.OrdinalIgnoreCase);
            Assert.Contains("bytes", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_prints_the_too_large_message_and_returns_three()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            var many = string.Join(
                '\n', Enumerable.Repeat("line", ArtifactDiff.MaxLines + 1));
            var oldHash = ArtifactContentHash.OfText("one");
            var newHash = ArtifactContentHash.OfText(many);
            await WriteRecordAsync(
                project.Directory, "rec-1", "episodeDraft", "draft.md", "one");
            await WriteRecordAsync(
                project.Directory, "rec-2", "episodeDraft", "draft.md", many);
            var graph = new ArtifactGraph("demo");
            graph.AddNode(Node("ep-1:episodeDraft", 1, "episodeDraft", "rec-1", oldHash));
            graph.AddNode(Node("ep-1:episodeDraft", 2, "episodeDraft", "rec-2", newHash));
            await new ArtifactGraphRepository(new ProjectDatabase(project.Directory))
                .SaveAsync(graph);
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "diff", "--project", "demo",
                    "--artifact", "ep-1:episodeDraft",
                    "--from", "1", "--to", "2",
                    "--projects", root,
                },
                new StringWriter(),
                error);

            Assert.Equal(3, code);
            Assert.Contains(
                "Diff is too large",
                error.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_diff_above_the_line_limit()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            var many = string.Join(
                '\n', Enumerable.Repeat("line", ArtifactDiff.MaxLines + 1));
            var oldHash = ArtifactContentHash.OfText("one");
            var newHash = ArtifactContentHash.OfText(many);
            await WriteRecordAsync(
                project.Directory, "rec-1", "episodeDraft", "draft.md", "one");
            await WriteRecordAsync(
                project.Directory, "rec-2", "episodeDraft", "draft.md", many);
            var graph = new ArtifactGraph("demo");
            graph.AddNode(Node("ep-1:episodeDraft", 1, "episodeDraft", "rec-1", oldHash));
            graph.AddNode(Node("ep-1:episodeDraft", 2, "episodeDraft", "rec-2", newHash));
            await new ArtifactGraphRepository(new ProjectDatabase(project.Directory))
                .SaveAsync(graph);
            var command = new ArtifactDiffCommand(store, clock);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ExecuteAsync(
                    "demo",
                    "ep-1:episodeDraft",
                    fromVersion: 1,
                    toVersion: 2,
                    new StringWriter()));

            Assert.Contains("too large", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static ArtifactNode Node(
        string artifactId,
        int version,
        string artifactType,
        string recordId,
        string contentHash) =>
        ArtifactNode.Create(
            "demo",
            new ArtifactRef(artifactId, version),
            artifactType,
            ArtifactStatus.Draft,
            SampleData.Now,
            episodeId: "ep-1",
            recordId: recordId,
            contentHash: contentHash);

    private static async Task<SqliteProjectStore> CreateProjectAsync(
        string root,
        TimeProvider clock)
    {
        var store = new SqliteProjectStore(
            new ProjectStoreOptions { Directory = root },
            clock);
        await store.CreateAsync("demo", "Demo");
        return store;
    }

    private static async Task<SqliteProjectStore> CreateProjectWithEpisodeAsync(
        string root,
        TimeProvider clock)
    {
        var store = new SqliteProjectStore(
            new ProjectStoreOptions { Directory = root },
            clock);
        var stored = await store.CreateAsync("demo", "Demo");
        var series = Series.Create("series-1", "Series One", SampleData.Now);
        var season = Season.Create("season-1", "series-1", "Season One", SampleData.Now);
        var episode = Episode.Create(
            "episode-1", "Episode One", "series-1", "season-1", SampleData.Now);
        await store.SaveHierarchyAsync(
            "demo",
            new ProjectHierarchy(
                stored.Project,
                new[] { series },
                new[] { season },
                new[] { episode }));
        return store;
    }

    private static async Task<string> WriteRecordAsync(
        string projectDirectory,
        string recordId,
        string artifactType,
        string fileName,
        string text)
    {
        var directory = Path.Combine(projectDirectory, "drafts", recordId);
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, fileName), text);
        var record = new
        {
            schemaVersion = 9,
            id = recordId,
            projectId = "demo",
            episodeId = "ep-1",
            artifactType,
            files = new[] { new { artifactType, fileName } },
        };
        await File.WriteAllTextAsync(
            Path.Combine(directory, "record.json"),
            JsonSerializer.Serialize(record));
        return directory;
    }

    private static async Task WriteOutlineRecordAsync(
        string projectDirectory,
        string recordId,
        EpisodeOutline outline,
        string contentHash)
    {
        var directory = Path.Combine(projectDirectory, "drafts", recordId);
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(
            Path.Combine(directory, "outline.md"), outline.RenderMarkdown());
        var document = new
        {
            schemaVersion = 1,
            outlineHash = contentHash,
            outline,
        };
        await File.WriteAllTextAsync(
            Path.Combine(directory, "outline.json"),
            JsonSerializer.Serialize(document, new JsonSerializerOptions
            {
                PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
            }));
        var record = new
        {
            schemaVersion = 9,
            id = recordId,
            projectId = "demo",
            episodeId = "ep-1",
            artifactType = ArtifactTypes.Outline,
            files = new[]
            {
                new { artifactType = ArtifactTypes.Outline, fileName = "outline.md" },
            },
        };
        await File.WriteAllTextAsync(
            Path.Combine(directory, "record.json"),
            JsonSerializer.Serialize(record));
    }

    private static Task WriteQaAsync(
        QaReportStore store,
        string directory,
        string hash,
        int words,
        int target,
        int score,
        int errors = 0) =>
        store.WriteAsync(
            directory,
            QaArtifact.Create("ep-1:episodeDraft", "episodeDraft", hash),
            new QaDeterministicReport
            {
                WordCount = words,
                TargetWordCount = target,
                Findings = errors == 0
                    ? Array.Empty<QaFinding>()
                    : new[] { new QaFinding("too_short", QaSeverity.Error, "Short.") },
            },
            new QaJudgment
            {
                ProviderId = "mock",
                ModelId = "mock-1",
                RequestId = "req-qa",
                PromptVersion = "qa-v1",
                PromptHash = new string('a', 64),
                JudgedAt = SampleData.Now,
                Summary = "A judgment.",
                Dimensions = new[]
                {
                    QaJudgeDimension.Create(
                        "prose", score, "The evidence."),
                },
            });

    private static Task<StoredEpisodeOutline> SaveOutlineAsync(
        DraftStore store,
        DraftRecordScope scope,
        EpisodeOutline outline,
        EpisodeBrief? brief = null,
        IReadOnlyList<string>? characters = null,
        IReadOnlyList<string>? locations = null) =>
        store.SaveOutlineStageAsync(
            brief ?? SampleData.Brief(),
            outline,
            OutlineReview.Draft,
            GenerationStageProvenance.ForDeterministic(
                GenerationStageKind.Outline,
                EpisodePromptBuilder.OutlineVersion,
                new string('a', 64),
                SampleData.Now,
                new[] { ArtifactTypes.Outline }),
            scope,
            characters ?? new[] { "mara" },
            locations ?? new[] { "dispatch" },
            Array.Empty<string>());

    private sealed class StubOutlineService : IEpisodeOutlineService
    {
        private readonly EpisodeOutline _outline;

        public StubOutlineService(EpisodeOutline? outline = null)
        {
            _outline = outline ?? SampleData.Outline();
        }

        public Task<EpisodeOutlineStageResult> GenerateAsync(
            EpisodeBrief brief,
            InferenceTarget? target = null,
            EpisodeContextBundle? context = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new EpisodeOutlineStageResult(
                _outline,
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.Outline,
                    EpisodePromptBuilder.OutlineVersion,
                    new string('a', 64),
                    SampleData.Now,
                    new[] { ArtifactTypes.Outline }),
                new[] { "mara" },
                Array.Empty<string>(),
                Array.Empty<string>()));
    }

    private static EpisodeOutline Outline(
        string objective,
        IReadOnlyList<string>? characters = null,
        IReadOnlyList<string>? locations = null) =>
        new()
        {
            Title = "The Quiet Part",
            Logline = "A dispatcher waits.",
            Acts = new[]
            {
                new EpisodeOutlineAct(
                    "act-1",
                    "The call arrives.",
                    new[]
                    {
                        new EpisodeOutlineScene(
                            "scene-1",
                            objective,
                            new[] { "The call arrives." },
                            characters ?? new[] { "mara" },
                            locations ?? new[] { "dispatch" },
                            Array.Empty<string>(),
                            Array.Empty<string>()),
                    }),
            },
        };

    private static string NewRoot() =>
        Path.Combine(
            Path.GetTempPath(),
            $"storyforge-diff-{Guid.NewGuid().ToString("N", CultureInfo.InvariantCulture)}");

    private static void DeleteRoot(string root)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
