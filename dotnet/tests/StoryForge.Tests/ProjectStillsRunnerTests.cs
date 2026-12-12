using System.Text;
using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Shots;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ProjectStillsRunnerTests
{
    [Fact]
    public async Task Generates_one_still_per_shot_and_links_it_to_the_shot()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var scenePlan = ScenePlan();
            var graphStore = GraphStore(workspace);
            var scenePlanRef = await RecordScenePlanAsync(graphStore, scenePlan);
            var style = Style();
            var plan = ShotPlanBuilder.Create(scenePlan, style);
            var recorded = await new ShotPlanRecorder(graphStore, Clock())
                .RecordAsync(
                    "demo", "episode-1", "record-1", plan, scenePlan, scenePlanRef);
            var requests = new List<MediaGenerationRequest>();
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    requests.Add(request);
                    return Task.FromResult(Success(request));
                },
            };

            var result = await Runner(workspace, client)
                .RunAsync(plan, style, recorded, "episode-1", null, true, "fake-image");

            Assert.Equal(3, result.Shots.Count);
            Assert.All(result.Shots, shot => Assert.Equal("generated", shot.Status));
            Assert.Equal(0, result.FailedCount);
            Assert.Equal(3, requests.Count);
            Assert.All(requests, request => Assert.Equal(MediaModality.Image, request.Modality));
            Assert.Equal("fake-image", requests[0].Engine);
            Assert.Equal(
                plan.Shots[0].Id,
                requests[0].Parameters["shot_id"]);
            Assert.Equal(
                plan.Shots[0].SceneId,
                requests[0].Parameters["scene_id"]);
            Assert.Equal((int)(plan.Shots[0].Seed % int.MaxValue), requests[0].Seed);
            Assert.Equal(1024, requests[0].Width);
            Assert.Equal(576, requests[0].Height);

            var graph = await graphStore.LoadAsync();
            var planNode = graph.GetNode(recorded.PlanRef);
            Assert.Equal(ArtifactTypes.ShotPlan, planNode.ArtifactType);
            Assert.Contains(
                scenePlanRef.ToString(),
                graph.Inputs(planNode.Ref).Select(edge => edge.Parent.ToString()));

            foreach (var shot in result.Shots)
            {
                var imageRef = Assert.Single(shot.Run!.AssetRefs!);
                var imageNode = graph.GetNode(imageRef);
                Assert.Equal(ArtifactTypes.Image, imageNode.ArtifactType);
                Assert.Contains(
                    recorded.Shots[shot.ShotId].ToString(),
                    graph.Inputs(imageNode.Ref).Select(edge => edge.Parent.ToString()));

                var shotNode = graph.GetNode(recorded.Shots[shot.ShotId]);
                Assert.Equal(ArtifactTypes.Shot, shotNode.ArtifactType);
                Assert.Contains(
                    recorded.PlanRef.ToString(),
                    graph.Inputs(shotNode.Ref).Select(edge => edge.Parent.ToString()));
                Assert.True(File.Exists(shot.Run.ResultPath));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_recorded_shot_reference_is_not_sent_as_a_request_parameter()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var scenePlan = ScenePlan();
            var graphStore = GraphStore(workspace);
            var scenePlanRef = await RecordScenePlanAsync(graphStore, scenePlan);
            var style = Style() with
            {
                CharacterReferences = new[]
                {
                    new CharacterReference
                    {
                        CharacterId = "mara",
                        ImagePath = "refs/mara.png",
                        Description = "face and wardrobe",
                    },
                },
            };
            var plan = ShotPlanBuilder.Create(scenePlan, style);
            var recorded = await new ShotPlanRecorder(graphStore, Clock())
                .RecordAsync(
                    "demo", "episode-1", "record-1", plan, scenePlan, scenePlanRef);
            var requests = new List<MediaGenerationRequest>();
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    requests.Add(request);
                    return Task.FromResult(Success(request));
                },
            };

            var result = await Runner(workspace, client)
                .RunAsync(plan, style, recorded, "episode-1", null, true, "fake-image");

            Assert.Equal(plan.Shots.Count, result.Shots.Count);
            Assert.All(result.Shots, shot => Assert.Equal("generated", shot.Status));
            Assert.Equal(new[] { "refs/mara.png" }, plan.Shots[0].ReferenceImagePaths);
            Assert.Contains(
                "references\trefs/mara.png",
                plan.Shots[0].CanonicalText(),
                StringComparison.Ordinal);
            Assert.Equal(plan.Shots.Count, requests.Count);
            Assert.All(
                requests,
                request => Assert.DoesNotContain(
                    request.Parameters.Keys,
                    key => key.StartsWith("reference_", StringComparison.Ordinal)));
            Assert.All(
                requests,
                request => Assert.DoesNotContain(
                    request.Parameters.Values,
                    value => string.Equals(
                        value, "refs/mara.png", StringComparison.Ordinal)));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_shot_links_to_the_scene_artifact_recorded_for_its_outline()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var scenePlan = ScenePlan();
            var graphStore = GraphStore(workspace);
            var scenePlanRef = await RecordScenePlanAsync(graphStore, scenePlan);
            var sceneRef = new ArtifactRef(
                DraftArtifactFamily.For("episode-1", "scene-1"), 1);
            var graph = await graphStore.LoadAsync();
            graph.AddNode(ArtifactNode.Create(
                "demo",
                sceneRef,
                ArtifactTypes.Scene,
                ArtifactStatus.Draft,
                SampleData.Now,
                episodeId: "episode-1",
                recordId: "record-1",
                contentHash: ArtifactContentHash.OfText("Mara takes the night call.")));
            graph.AddEdge(ArtifactEdge.Create(
                "demo", sceneRef, scenePlanRef, ArtifactEdgeRole.Primary));
            await graphStore.SaveAsync(graph);

            var plan = ShotPlanBuilder.Create(scenePlan, Style());
            var recorded = await new ShotPlanRecorder(graphStore, Clock())
                .RecordAsync(
                    "demo", "episode-1", "record-1", plan, scenePlan, scenePlanRef);

            var saved = await graphStore.LoadAsync();
            foreach (var shotRef in recorded.Shots.Values)
            {
                Assert.Contains(
                    sceneRef.ToString(),
                    saved.Inputs(shotRef).Select(edge => edge.Parent.ToString()));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_failed_shot_is_reported_and_does_not_block_the_rest()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var scenePlan = ScenePlan();
            var graphStore = GraphStore(workspace);
            var scenePlanRef = await RecordScenePlanAsync(graphStore, scenePlan);
            var style = Style();
            var plan = ShotPlanBuilder.Create(scenePlan, style);
            var recorded = await new ShotPlanRecorder(graphStore, Clock())
                .RecordAsync("demo", "episode-1", "record-1", plan, scenePlan, scenePlanRef);
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(
                    request.Prompt.Contains("second beat", StringComparison.Ordinal)
                        ? Failed(request)
                        : Success(request)),
            };

            var result = await Runner(workspace, client)
                .RunAsync(plan, style, recorded, "episode-1", null, true, "fake-image");

            Assert.Equal(3, result.Shots.Count);
            Assert.Equal(1, result.FailedCount);
            var failed = Assert.Single(result.Shots, shot => shot.Status == "failed");
            Assert.Equal("shot-scene-01-03", failed.ShotId);
            Assert.False(string.IsNullOrWhiteSpace(failed.Error));
            Assert.Equal(2, result.Shots.Count(shot => shot.Status == "generated"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Regenerating_one_shot_leaves_the_other_stills_untouched()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var scenePlan = ScenePlan();
            var graphStore = GraphStore(workspace);
            var scenePlanRef = await RecordScenePlanAsync(graphStore, scenePlan);
            var style = Style();
            var plan = ShotPlanBuilder.Create(scenePlan, style);
            var recorded = await new ShotPlanRecorder(graphStore, Clock())
                .RecordAsync("demo", "episode-1", "record-1", plan, scenePlan, scenePlanRef);
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(Success(request)),
            };
            var runner = Runner(workspace, client);

            var first = await runner.RunAsync(
                plan, style, recorded, "episode-1", null, true, "fake-image");
            var untouched = first.Shots[0].Run!.AssetRefs![0];
            var before = Directory
                .EnumerateDirectories(Path.Combine(workspace.Project.Directory, "media"))
                .Count(path => Path.GetFileName(path).StartsWith("media-", StringComparison.Ordinal));

            var second = await runner.RunAsync(
                plan, style, recorded, "episode-1", plan.Shots[1].Id, false, "fake-image");

            var regenerated = Assert.Single(second.Shots);
            Assert.Equal(plan.Shots[1].Id, regenerated.ShotId);
            var after = Directory
                .EnumerateDirectories(Path.Combine(workspace.Project.Directory, "media"))
                .Count(path => Path.GetFileName(path).StartsWith("media-", StringComparison.Ordinal));
            Assert.Equal(before + 1, after);

            var graph = await graphStore.LoadAsync();
            Assert.Equal(
                ArtifactTypes.Image,
                graph.GetNode(untouched).ArtifactType);
            Assert.NotEqual(untouched, regenerated.Run!.AssetRefs![0]);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_still_is_failed_when_graph_recording_fails()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var scenePlan = ScenePlan();
            var graphStore = GraphStore(workspace);
            var scenePlanRef = await RecordScenePlanAsync(graphStore, scenePlan);
            var style = Style();
            var plan = ShotPlanBuilder.Create(scenePlan, style);
            var recorded = await new ShotPlanRecorder(graphStore, Clock())
                .RecordAsync("demo", "episode-1", "record-1", plan, scenePlan, scenePlanRef);
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(Success(request)),
            };
            var mediaRunner = new ProjectMediaRunner(
                client,
                workspace.Project.Directory,
                Clock(),
                new FailingGraphStore());

            var result = await new ProjectStillsRunner(
                    client, workspace.Project.Directory, Clock(), mediaRunner)
                .RunAsync(
                    plan,
                    style,
                    recorded,
                    "episode-1",
                    plan.Shots[0].Id,
                    false,
                    "fake-image");

            var outcome = Assert.Single(result.Shots);
            Assert.Equal("failed", outcome.Status);
            Assert.Equal(1, result.FailedCount);
            Assert.Contains("graph write failed", outcome.Error, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Plan_states_that_a_reference_image_is_recorded_only()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, Clock());
            var outline = await store.SaveOutlineStageAsync(
                SampleData.BriefWithoutLength(),
                SampleData.Outline(),
                OutlineReview.Draft,
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.Outline,
                    EpisodePromptBuilder.OutlineVersion,
                    new string('a', 64),
                    SampleData.Now,
                    new[] { ArtifactTypes.Outline }),
                workspace.DraftScope(),
                new[] { "mara" },
                Array.Empty<string>(),
                Array.Empty<string>());
            await store.ApproveOutlineAsync(Path.GetFileName(outline.Directory), "reviewer", null);
            var approved = await store.LoadOutlineAsync(Path.GetFileName(outline.Directory));
            var scenePlan = EpisodeScenePlanBuilder.Create(
                SampleData.Outline(), SampleData.BriefWithoutLength());
            await store.SaveScenePlanAsync(
                approved,
                scenePlan,
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.ScenePlan,
                    EpisodePromptBuilder.ScenePlanVersion,
                    ArtifactContentHash.OfText(scenePlan.RenderMarkdown()),
                    SampleData.Now,
                    new[] { ArtifactTypes.ScenePlan }));
            var graph = new ArtifactGraph("demo");
            graph.AddNode(ArtifactNode.Create(
                "demo",
                new ArtifactRef(
                    DraftArtifactFamily.For("episode-1", ArtifactTypes.ScenePlan), 1),
                ArtifactTypes.ScenePlan,
                ArtifactStatus.Approved,
                SampleData.Now,
                episodeId: "episode-1",
                recordId: Path.GetFileName(outline.Directory),
                contentHash: ShotPlanBuilder.ScenePlanHash(scenePlan)));
            await GraphStore(workspace).SaveAsync(graph);
            var style = Style() with
            {
                CharacterReferences = new[]
                {
                    new CharacterReference
                    {
                        CharacterId = "mara",
                        ImagePath = "refs/mara.png",
                    },
                },
            };
            await new StyleBibleStore(workspace.Project.Directory).SaveAsync(style);
            var text = new StringWriter();
            var command = new EpisodeCommand(new NoOutlineService(), Clock());

            var exit = await command.PlanShotsAsync(
                Path.GetFileName(outline.Directory),
                workspace,
                store,
                GraphStore(workspace),
                text);

            var plan = ShotPlanBuilder.Create(scenePlan, style);
            Assert.Equal(0, exit);
            var lines = text.ToString().Split('\n')
                .Select(line => line.TrimEnd('\r'))
                .ToArray();
            Assert.Contains(
                $"references={plan.Shots.Sum(shot => shot.ReferenceImagePaths.Count)}",
                lines);
            Assert.Contains("referencesNote=recorded only; no engine reads them", lines);

            await new StyleBibleStore(workspace.Project.Directory).SaveAsync(Style());
            var withoutReferences = new StringWriter();
            Assert.Equal(
                0,
                await command.PlanShotsAsync(
                    Path.GetFileName(outline.Directory),
                    workspace,
                    store,
                    GraphStore(workspace),
                    withoutReferences));
            Assert.DoesNotContain(
                withoutReferences.ToString().Split('\n')
                    .Select(line => line.TrimEnd('\r')),
                line => line.StartsWith("references", StringComparison.Ordinal));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Plan_refuses_an_unrecorded_scene_plan_without_writing_shots()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, Clock());
            var outline = await store.SaveOutlineStageAsync(
                SampleData.BriefWithoutLength(),
                SampleData.Outline(),
                OutlineReview.Draft,
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.Outline,
                    EpisodePromptBuilder.OutlineVersion,
                    new string('a', 64),
                    SampleData.Now,
                    new[] { ArtifactTypes.Outline }),
                workspace.DraftScope(),
                new[] { "mara" },
                Array.Empty<string>(),
                Array.Empty<string>());
            await store.ApproveOutlineAsync(Path.GetFileName(outline.Directory), "reviewer", null);
            var approved = await store.LoadOutlineAsync(Path.GetFileName(outline.Directory));
            var scenePlan = EpisodeScenePlanBuilder.Create(
                SampleData.Outline(), SampleData.BriefWithoutLength());
            await store.SaveScenePlanAsync(
                approved,
                scenePlan,
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.ScenePlan,
                    EpisodePromptBuilder.ScenePlanVersion,
                    ArtifactContentHash.OfText(scenePlan.RenderMarkdown()),
                    SampleData.Now,
                    new[] { ArtifactTypes.ScenePlan }));
            await new StyleBibleStore(workspace.Project.Directory).SaveAsync(Style());
            var command = new EpisodeCommand(new NoOutlineService(), Clock());

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.PlanShotsAsync(
                    Path.GetFileName(outline.Directory),
                    workspace,
                    store,
                    GraphStore(workspace),
                    TextWriter.Null));

            Assert.Contains("not recorded", exception.Message, StringComparison.Ordinal);
            Assert.False(File.Exists(Path.Combine(outline.Directory, "shots.json")));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static ProjectStillsRunner Runner(
        ProjectWorkspace workspace,
        FakeInferenceClient client) =>
        new(client, workspace.Project.Directory, Clock());

    private sealed class NoOutlineService : IEpisodeOutlineService
    {
        public Task<EpisodeOutlineStageResult> GenerateAsync(
            EpisodeBrief brief,
            InferenceTarget? target = null,
            EpisodeContextBundle? context = null,
            CancellationToken cancellationToken = default) =>
            throw new NotSupportedException();
    }

    private sealed class FailingGraphStore : IArtifactGraphStore
    {
        public Task<ArtifactGraphSnapshot> LoadSnapshotAsync(
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new ArtifactGraphSnapshot(new ArtifactGraph("demo"), "1"));

        public Task SaveAsync(
            ArtifactGraph graph,
            string? expectedRevision,
            CancellationToken cancellationToken = default) =>
            Task.FromException(new IOException("graph write failed"));
    }

    private static ArtifactGraphRepository GraphStore(ProjectWorkspace workspace) =>
        new(new ProjectDatabase(workspace.Project.Directory));

    private static TimeProvider Clock() => new FixedTimeProvider(SampleData.Now);

    private static async Task<ArtifactRef> RecordScenePlanAsync(
        ArtifactGraphRepository store,
        EpisodeScenePlan scenePlan)
    {
        var reference = new ArtifactRef(
            DraftArtifactFamily.For("episode-1", ArtifactTypes.ScenePlan), 1);
        var graph = new ArtifactGraph("demo");
        graph.AddNode(ArtifactNode.Create(
            "demo",
            reference,
            ArtifactTypes.ScenePlan,
            ArtifactStatus.Approved,
            SampleData.Now,
            episodeId: "episode-1",
            recordId: "record-1",
            contentHash: ArtifactContentHash.OfText(scenePlan.RenderMarkdown())));
        await store.SaveAsync(graph);
        return reference;
    }

    private static MediaGenerationResult Success(MediaGenerationRequest request) => new()
    {
        RequestId = $"req_{Guid.NewGuid():N}",
        Status = MediaGenerationStatus.Succeeded,
        Modality = MediaModality.Image,
        Artifacts = new[]
        {
            new GeneratedMediaAsset
            {
                ArtifactType = ArtifactTypes.Image,
                MediaType = "image/svg+xml",
                FileName = "still.svg",
                Content = Encoding.UTF8.GetBytes(
                    $"<svg><desc>{request.Parameters["shot_id"]}</desc></svg>"),
                Width = request.Width,
                Height = request.Height,
            },
        },
        Provenance = Provenance(request),
        CreatedAt = SampleData.Now.AddSeconds(1),
        ContractVersion = "1.0.0",
    };

    private static MediaGenerationResult Failed(MediaGenerationRequest request) => new()
    {
        RequestId = $"req_{Guid.NewGuid():N}",
        Status = MediaGenerationStatus.Failed,
        Modality = MediaModality.Image,
        Artifacts = Array.Empty<GeneratedMediaAsset>(),
        Provenance = Provenance(request),
        CreatedAt = SampleData.Now.AddSeconds(1),
        ContractVersion = "1.0.0",
    };

    private static MediaGenerationProvenance Provenance(MediaGenerationRequest request) => new()
    {
        EngineId = "fake-image",
        EngineVersion = "1.0.0",
        ModelId = "storyforge-fake-image-v1",
        Licence = "CC0-1.0",
        Execution = MediaExecution.Local,
        Seed = request.Seed,
        Parameters = request.Parameters,
        Inputs = request.Inputs,
        StartedAt = SampleData.Now,
        CompletedAt = SampleData.Now.AddSeconds(1),
    };

    private static ProjectStyleBible Style() => new()
    {
        VisualStyle = "film noir",
        Palette = "amber and slate",
        Era = "1970s",
        AspectRatio = "16:9",
    };

    private static EpisodeScenePlan ScenePlan() => new(
        new[]
        {
            new EpisodeScenePlanEntry(
                "scene-01",
                1,
                "switchboard",
                new[] { "mara" },
                Array.Empty<string>(),
                "Mara takes the night call.",
                new[] { "first beat", "second beat" },
                Array.Empty<string>(),
                400),
        },
        "outline-hash",
        Array.Empty<string>(),
        400);

    private static async Task<ProjectWorkspace> CreateProjectAsync(string root)
    {
        var clock = new FixedTimeProvider(SampleData.Now);
        var store = new SqliteProjectStore(new ProjectStoreOptions { Directory = root }, clock);
        var stored = await store.CreateAsync("demo", "Demo");
        var episode = Episode.Create(
            "episode-1", "Episode One", seriesId: null, seasonId: null, SampleData.Now);
        await store.SaveHierarchyAsync("demo", new ProjectHierarchy(
            stored.Project,
            Array.Empty<Series>(),
            Array.Empty<Season>(),
            new[] { episode }));
        return await new ProjectWorkspaceResolver(store).ResolveAsync(
            "demo", "episode-1", forWriting: true);
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-stills-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
