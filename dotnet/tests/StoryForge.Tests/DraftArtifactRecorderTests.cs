using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Projects;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class DraftArtifactRecorderTests
{
    [Fact]
    public async Task Records_a_brief_outline_scenes_and_draft_with_their_edges()
    {
        var project = await CreateProjectAsync(withEpisode: true);
        try
        {
            var brief = SampleData.Brief();
            var artifacts = Artifacts("The switchboard hums.");
            var plan = await project.Recorder.PlanAsync(
                project.Workspace.DraftScope(), brief, "The switchboard hums.", artifacts);

            Assert.Equal("episode-1:episodeDraft@1", plan.Ref.ToString());

            await project.Recorder.RecordAsync(plan, "record-1", SampleData.Now);
            var graph = await project.Repository.LoadAsync();

            var briefNode = graph.GetNode(new ArtifactRef("episode-1:brief", 1));
            Assert.Equal(ArtifactTypes.Brief, briefNode.ArtifactType);
            Assert.Equal(ArtifactStatus.Draft, briefNode.Status);
            Assert.Equal("episode-1", briefNode.EpisodeId);
            Assert.Equal("record-1", briefNode.RecordId);
            Assert.Equal(BriefCanonicalizer.ComputeHash(brief), briefNode.ContentHash);

            var outlineNode = graph.GetNode(new ArtifactRef("episode-1:outline", 1));
            Assert.Equal(ArtifactTypes.Outline, outlineNode.ArtifactType);
            Assert.Equal(ArtifactStatus.Draft, outlineNode.Status);
            Assert.Equal("episode-1", outlineNode.EpisodeId);
            Assert.Equal("record-1", outlineNode.RecordId);
            Assert.Equal(ArtifactContentHash.OfText(artifacts.Outline), outlineNode.ContentHash);

            var sceneNode = graph.GetNode(new ArtifactRef("episode-1:scene-1", 1));
            Assert.Equal(ArtifactTypes.Scene, sceneNode.ArtifactType);
            Assert.Equal(ArtifactStatus.Draft, sceneNode.Status);
            Assert.Equal("episode-1", sceneNode.EpisodeId);
            Assert.Equal("record-1", sceneNode.RecordId);
            Assert.Equal(ArtifactContentHash.OfText("The switchboard hums."), sceneNode.ContentHash);

            var draftNode = graph.GetNode(plan.Ref);
            Assert.Equal(ArtifactTypes.EpisodeDraft, draftNode.ArtifactType);
            Assert.Equal(ArtifactStatus.Draft, draftNode.Status);
            Assert.Equal("episode-1", draftNode.EpisodeId);
            Assert.Equal("record-1", draftNode.RecordId);
            Assert.Equal(ArtifactContentHash.OfText("The switchboard hums."), draftNode.ContentHash);

            Assert.Equal(
                new[] { "episode-1:brief@1" },
                graph.Inputs(outlineNode.Ref).Select(edge => edge.Parent.ToString()));
            Assert.Equal(
                new[] { "episode-1:outline@1" },
                graph.Inputs(sceneNode.Ref).Select(edge => edge.Parent.ToString()));
            Assert.Equal(
                new[] { "episode-1:brief@1", "episode-1:scene-1@1" },
                graph.Inputs(plan.Ref).Select(edge => edge.Parent.ToString()));
            Assert.Equal(
                new[]
                {
                    "episode-1:brief@1",
                    "episode-1:outline@1",
                    "episode-1:scene-1@1",
                    "episode-1:episodeDraft@1",
                },
                graph.Trace(plan.Ref).Select(node => node.Ref.ToString()));
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    [Fact]
    public async Task Records_a_project_level_draft_under_the_project_family()
    {
        var project = await CreateProjectAsync(withEpisode: false);
        try
        {
            var plan = await project.Recorder.PlanAsync(
                project.Workspace.DraftScope(), SampleData.Brief(), "Project draft.",
                Artifacts("Project draft."));

            Assert.Equal("project:episodeDraft@1", plan.Ref.ToString());
            await project.Recorder.RecordAsync(plan, "record-1", SampleData.Now);

            var graph = await project.Repository.LoadAsync();
            Assert.Null(graph.GetNode(new ArtifactRef("project:brief", 1)).EpisodeId);
            Assert.Null(graph.GetNode(plan.Ref).EpisodeId);
            Assert.Equal(
                new[]
                {
                    "project:brief@1",
                    "project:outline@1",
                    "project:scene-1@1",
                    "project:episodeDraft@1",
                },
                graph.Trace(plan.Ref).Select(node => node.Ref.ToString()));
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    [Fact]
    public async Task Reuses_an_unchanged_brief_and_links_a_regenerated_draft()
    {
        var project = await CreateProjectAsync(withEpisode: true);
        try
        {
            var brief = SampleData.Brief();
            var scope = project.Workspace.DraftScope();

            var first = await project.Recorder.PlanAsync(
                scope, brief, "First draft.", Artifacts("First draft."));
            await project.Recorder.RecordAsync(first, "record-1", SampleData.Now);

            var second = await project.Recorder.PlanAsync(
                scope, brief, "Second draft.", Artifacts("Second draft."));

            Assert.Equal("episode-1:episodeDraft@2", second.Ref.ToString());
            await project.Recorder.RecordAsync(second, "record-2", SampleData.Now);

            var graph = await project.Repository.LoadAsync();
            Assert.Single(graph.Versions("episode-1:brief"));
            Assert.Equal(2, graph.Versions("episode-1:episodeDraft").Count);

            var inputs = graph.Inputs(second.Ref)
                .Select(edge => edge.Parent.ToString())
                .ToArray();
            Assert.Equal(
                new[]
                {
                    "episode-1:brief@1",
                    "episode-1:episodeDraft@1",
                    "episode-1:scene-1@2",
                },
                inputs);
            Assert.Equal(
                new[]
                {
                    "episode-1:brief@1",
                    "episode-1:outline@1",
                    "episode-1:scene-1@1",
                    "episode-1:episodeDraft@1",
                    "episode-1:outline@2",
                    "episode-1:scene-1@2",
                    "episode-1:episodeDraft@2",
                },
                graph.Trace(second.Ref).Select(node => node.Ref.ToString()));
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    [Fact]
    public async Task Appends_a_brief_version_when_its_content_changes()
    {
        var project = await CreateProjectAsync(withEpisode: true);
        try
        {
            var scope = project.Workspace.DraftScope();
            var first = await project.Recorder.PlanAsync(
                scope,
                SampleData.Brief(title: "First"),
                "First draft.",
                Artifacts("First draft."));
            await project.Recorder.RecordAsync(first, "record-1", SampleData.Now);

            var second = await project.Recorder.PlanAsync(
                scope,
                SampleData.Brief(title: "Second"),
                "Second draft.",
                Artifacts("Second draft."));

            await project.Recorder.RecordAsync(second, "record-2", SampleData.Now);

            var graph = await project.Repository.LoadAsync();
            Assert.Equal(2, graph.Versions("episode-1:brief").Count);
            var secondBrief = new ArtifactRef("episode-1:brief", 2);
            Assert.Equal(
                secondBrief,
                Assert.Single(
                    graph.Inputs(second.Ref)
                        .Where(edge => edge.Parent.ArtifactId == "episode-1:brief"))
                    .Parent);
            Assert.Equal(
                new ArtifactRef("episode-1:brief", 1),
                Assert.Single(graph.Inputs(secondBrief)).Parent);
            Assert.Equal(
                new ArtifactRef("episode-1:brief", 1),
                Assert.Single(
                    graph.Inputs(first.Ref)
                        .Where(edge => edge.Parent.ArtifactId == "episode-1:brief"))
                    .Parent);
            Assert.Equal(
                new[]
                {
                    "episode-1:brief@1",
                    "episode-1:brief@2",
                    "episode-1:outline@1",
                    "episode-1:scene-1@1",
                    "episode-1:episodeDraft@1",
                    "episode-1:outline@2",
                    "episode-1:scene-1@2",
                    "episode-1:episodeDraft@2",
                },
                graph.Trace(second.Ref).Select(node => node.Ref.ToString()));
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    [Fact]
    public async Task Rejects_a_stale_plan_and_retries_with_a_fresh_version()
    {
        var project = await CreateProjectAsync(withEpisode: true);
        try
        {
            var scope = project.Workspace.DraftScope();
            var brief = SampleData.Brief();
            var artifacts = Artifacts("Draft.");
            var stale = await project.Recorder.PlanAsync(
                scope, brief, "Draft.", artifacts);
            var winner = await project.Recorder.PlanAsync(
                scope, brief, "Draft.", artifacts);

            await project.Recorder.RecordAsync(winner, "record-1", SampleData.Now);

            await Assert.ThrowsAsync<ArtifactGraphConflictException>(
                () => project.Recorder.RecordAsync(stale, "record-stale", SampleData.Now));

            var retried = await project.Recorder.RecordWithRetryAsync(
                scope,
                brief,
                "Draft.",
                artifacts,
                "record-2",
                SampleData.Now);

            Assert.Equal("episode-1:episodeDraft@2", retried.Ref.ToString());
            var graph = await project.Repository.LoadAsync();
            Assert.Equal(2, graph.Versions("episode-1:episodeDraft").Count);
            Assert.Equal(
                new[] { "record-1", "record-2" },
                graph.Versions("episode-1:episodeDraft")
                    .Select(node => node.RecordId)
                    .ToArray());
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    [Fact]
    public async Task Retries_and_replans_after_a_graph_conflict()
    {
        var project = await CreateProjectAsync(withEpisode: true);
        try
        {
            var scope = project.Workspace.DraftScope();
            var brief = SampleData.Brief();
            var artifacts = Artifacts("Draft.");
            var flaky = new ConflictGraphStore(project.Repository, failures: 1);
            var recorder = new DraftArtifactRecorder(flaky);

            var plan = await recorder.RecordWithRetryAsync(
                scope,
                brief,
                "Draft.",
                artifacts,
                "record-1",
                SampleData.Now);

            Assert.Equal(2, flaky.SaveAttempts);
            Assert.Equal("episode-1:episodeDraft@1", plan.Ref.ToString());
            var graph = await project.Repository.LoadAsync();
            Assert.Single(graph.Versions("episode-1:episodeDraft"));
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    [Fact]
    public async Task Stops_after_the_graph_conflict_attempt_limit()
    {
        var project = await CreateProjectAsync(withEpisode: true);
        try
        {
            var flaky = new ConflictGraphStore(project.Repository, failures: 10);
            var recorder = new DraftArtifactRecorder(flaky);

            var exception = await Assert.ThrowsAsync<ArtifactGraphConflictException>(
                () => recorder.RecordWithRetryAsync(
                    project.Workspace.DraftScope(),
                    SampleData.Brief(),
                    "Draft.",
                    Artifacts("Draft."),
                    "record-1",
                    SampleData.Now,
                    maxAttempts: 2));

            Assert.Equal(2, flaky.SaveAttempts);
            Assert.IsAssignableFrom<IOException>(exception);
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    [Fact]
    public async Task Concurrent_recorders_append_both_versions_without_loss()
    {
        var project = await CreateProjectAsync(withEpisode: true);
        try
        {
            var secondRepository = new ArtifactGraphRepository(
                new ProjectDatabase(project.Workspace.Project.Directory));
            var second = new DraftArtifactRecorder(secondRepository);
            var scope = project.Workspace.DraftScope();
            var brief = SampleData.Brief();
            var artifacts = Artifacts("Draft.");

            var plans = await Task.WhenAll(
                project.Recorder.RecordWithRetryAsync(
                    scope, brief, "First draft.", artifacts, "record-1", SampleData.Now),
                second.RecordWithRetryAsync(
                    scope, brief, "Second draft.", artifacts, "record-2", SampleData.Now));

            Assert.Equal(2, plans.Select(plan => plan.Ref.Version).Distinct().Count());
            var graph = await project.Repository.LoadAsync();
            Assert.Equal(
                new[] { "episode-1:episodeDraft@1", "episode-1:episodeDraft@2" },
                graph.Versions("episode-1:episodeDraft")
                    .Select(node => node.Ref.ToString())
                    .ToArray());
            Assert.Equal(
                new[] { "record-1", "record-2" },
                graph.Versions("episode-1:episodeDraft")
                    .Select(node => node.RecordId)
                    .OrderBy(id => id, StringComparer.Ordinal)
                    .ToArray());
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    [Fact]
    public async Task Links_a_resolvable_explicit_parent()
    {
        var project = await CreateProjectAsync(withEpisode: true);
        try
        {
            var seeded = await project.Repository.LoadAsync();
            seeded.AddNode(ArtifactNode.Create(
                "demo",
                new ArtifactRef("outline", 1),
                ArtifactTypes.Outline,
                ArtifactStatus.Draft,
                SampleData.Now,
                episodeId: "episode-1"));
            await project.Repository.SaveAsync(seeded);

            var scope = project.Workspace.DraftScope(
                parentArtifactId: "outline",
                parentArtifactVersion: 1);
            var plan = await project.Recorder.PlanAsync(
                scope, SampleData.Brief(), "Draft.", Artifacts("Draft."));
            await project.Recorder.RecordAsync(plan, "record-1", SampleData.Now);

            var graph = await project.Repository.LoadAsync();
            var parents = graph.Inputs(plan.Ref)
                .Select(edge => edge.Parent.ToString())
                .ToArray();
            Assert.Contains("outline@1", parents);
            Assert.Contains("episode-1:brief@1", parents);
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    [Fact]
    public async Task Skips_an_unresolvable_explicit_parent()
    {
        var project = await CreateProjectAsync(withEpisode: true);
        try
        {
            var scope = project.Workspace.DraftScope(
                parentArtifactId: "missing",
                parentArtifactVersion: 1);
            var plan = await project.Recorder.PlanAsync(
                scope, SampleData.Brief(), "Draft.", Artifacts("Draft."));

            await project.Recorder.RecordAsync(plan, "record-1", SampleData.Now);

            var graph = await project.Repository.LoadAsync();
            Assert.Equal(
                new[] { "episode-1:brief@1", "episode-1:scene-1@1" },
                graph.Inputs(plan.Ref).Select(edge => edge.Parent.ToString()));
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    [Fact]
    public async Task Rejects_a_flat_scope()
    {
        var project = await CreateProjectAsync(withEpisode: false);
        try
        {
            var exception = await Assert.ThrowsAsync<ArgumentException>(
                () => project.Recorder.PlanAsync(
                    DraftRecordScope.Flat,
                    SampleData.Brief(),
                    "Draft.",
                    Artifacts("Draft.")));

            Assert.Contains("project scope", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(project.Root);
        }
    }

    private static async Task<(
        DraftArtifactRecorder Recorder,
        ArtifactGraphRepository Repository,
        ProjectWorkspace Workspace,
        string Root)> CreateProjectAsync(bool withEpisode)
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-recorder-{Guid.NewGuid():N}");
        var clock = new FixedTimeProvider(SampleData.Now);
        var store = new SqliteProjectStore(new ProjectStoreOptions { Directory = root }, clock);
        var stored = await store.CreateAsync("demo", "Demo");

        if (withEpisode)
        {
            var series = Series.Create("series-1", "Series One", SampleData.Now);
            var season = Season.Create(
                "season-1", "series-1", "Season One", SampleData.Now);
            var episode = Episode.Create(
                "episode-1", "Episode One", "series-1", "season-1", SampleData.Now);
            await store.SaveHierarchyAsync("demo", new ProjectHierarchy(
                stored.Project,
                new[] { series },
                new[] { season },
                new[] { episode }));
        }

        var workspace = await new ProjectWorkspaceResolver(store).ResolveAsync(
            "demo", withEpisode ? "episode-1" : null, forWriting: true);
        var repository = new ArtifactGraphRepository(
            new ProjectDatabase(workspace.Project.Directory));

        return (new DraftArtifactRecorder(repository), repository, workspace, root);
    }

    private sealed class ConflictGraphStore : IArtifactGraphStore
    {
        private readonly IArtifactGraphStore _inner;
        private int _failures;

        public ConflictGraphStore(IArtifactGraphStore inner, int failures)
        {
            _inner = inner;
            _failures = failures;
        }

        public int SaveAttempts { get; private set; }

        public Task<ArtifactGraphSnapshot> LoadSnapshotAsync(
            CancellationToken cancellationToken = default) =>
            _inner.LoadSnapshotAsync(cancellationToken);

        public async Task SaveAsync(
            ArtifactGraph graph,
            string? expectedRevision,
            CancellationToken cancellationToken = default)
        {
            SaveAttempts++;
            if (_failures-- > 0)
            {
                throw new ArtifactGraphConflictException("demo", "stale", "fresh");
            }

            await _inner.SaveAsync(graph, expectedRevision, cancellationToken);
        }
    }

    private static EpisodeArtifacts Artifacts(string text) => new()
    {
        Outline = $"Outline for {text}",
        Scenes = new[] { text },
    };

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
