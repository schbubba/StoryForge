using System.Text.Json.Nodes;
using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Projects;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class EpisodeCommandTests
{
    [Fact]
    public async Task Outline_writes_a_draft_outline_and_prints_its_directory()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var command = new EpisodeCommand(new FakeOutlineService(), TimeProvider.System);
            var output = new StringWriter();

            var code = await command.OutlineAsync(
                SampleData.Brief(),
                new InferenceTarget(),
                store,
                DraftRecordScope.Flat,
                context: null,
                output);

            Assert.Equal(0, code);
            Assert.Contains("status=draft", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("outline=", output.ToString(), StringComparison.Ordinal);
            Assert.Single(Directory.GetDirectories(root));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Plan_refuses_a_draft_outline()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            var command = new EpisodeCommand(new FakeOutlineService(), TimeProvider.System);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.PlanAsync(Path.GetFileName(stored.Directory), store, TextWriter.Null));

            Assert.Contains("approve it", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Approve_then_plan_writes_the_scene_plan()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            var command = new EpisodeCommand(new FakeOutlineService(), TimeProvider.System);
            var approvalOutput = new StringWriter();
            var planOutput = new StringWriter();

            await command.ApproveAsync(
                Path.GetFileName(stored.Directory), "reviewer", "Approved.", store, approvalOutput);
            var code = await command.PlanAsync(Path.GetFileName(stored.Directory), store, planOutput);

            Assert.Equal(0, code);
            Assert.Contains("status=approved", approvalOutput.ToString(), StringComparison.Ordinal);
            Assert.Contains("scenes=2", planOutput.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(stored.Directory, "scene-plan.json")));
            Assert.True(File.Exists(Path.Combine(stored.Directory, "scene-plan.md")));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Generate_refuses_an_unapproved_outline()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            var command = new EpisodeCommand(
                new FakeOutlineService(),
                TimeProvider.System,
                drafting: new FakeDraftingService(Array.Empty<EpisodeDraftEvent>()));

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.GenerateAsync(
                    Path.GetFileName(stored.Directory), null, new InferenceTarget(), store, TextWriter.Null));

            Assert.Contains("approve it", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Generate_then_assemble_writes_scene_artifacts_and_one_draft()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store, SampleData.BriefWithoutLength());
            await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var drafting = new FakeDraftingService(
                Array.Empty<EpisodeDraftEvent>(),
                sceneText: scene => scene.Number == 1
                    ? "Mara Vance speaks in scene 1"
                    : $"Mara Vance speaks in scene {scene.Number}.");
            var command = new EpisodeCommand(
                new FakeOutlineService(), TimeProvider.System, drafting: drafting);
            var generateOutput = new StringWriter();
            var assembleOutput = new StringWriter();

            await command.PlanAsync(Path.GetFileName(stored.Directory), store, TextWriter.Null);
            var generated = await command.GenerateAsync(
                Path.GetFileName(stored.Directory), sceneId: null, new InferenceTarget(), store, generateOutput);
            var assembled = await command.AssembleAsync(
                Path.GetFileName(stored.Directory), store, assembleOutput);

            Assert.Equal(0, generated);
            Assert.Equal(0, assembled);
            Assert.Equal(2, drafting.SceneDraftCallCount);
            Assert.True(File.Exists(Path.Combine(stored.Directory, "scene-scene-01.md")));
            Assert.True(File.Exists(Path.Combine(stored.Directory, "scene-scene-02.md")));
            var draft = await File.ReadAllTextAsync(
                Path.Combine(stored.Directory, "draft.md"));
            Assert.Equal(
                "Mara Vance speaks in scene 1\n\nMara Vance speaks in scene 2.", draft);
            Assert.Contains("findings=1", assembleOutput.ToString(), StringComparison.Ordinal);

            using var scene = System.Text.Json.JsonDocument.Parse(
                await File.ReadAllTextAsync(
                    Path.Combine(stored.Directory, "scene-scene-01.json")));
            Assert.Equal(
                "SceneGeneration",
                scene.RootElement.GetProperty("provenance").GetProperty("stage").GetString());
            Assert.Equal(
                EpisodePromptBuilder.SceneVersion,
                scene.RootElement.GetProperty("provenance")
                    .GetProperty("promptVersion").GetString());

            using var assemblyRecord = System.Text.Json.JsonDocument.Parse(
                await File.ReadAllTextAsync(
                    Path.Combine(stored.Directory, "assembly.json")));
            Assert.Equal(
                EpisodePromptBuilder.AssemblyVersion,
                assemblyRecord.RootElement.GetProperty("provenance")
                    .GetProperty("promptVersion").GetString());

            var loaded = await store.LoadAssemblyAsync(Path.GetFileName(stored.Directory));
            Assert.Equal(assemblyRecord.RootElement.GetProperty("wordCount").GetInt32(),
                loaded.Assembly.WordCount);

            var plan = await store.LoadScenePlanAsync(Path.GetFileName(stored.Directory));
            var tamperedText = loaded.Assembly.Text + " Extra.";
            var tampered = loaded.Assembly with
            {
                Text = tamperedText,
                WordCount = tamperedText.Split(' ').Length,
                ContentHash = ArtifactContentHash.OfText(tamperedText),
            };
            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.SaveAssemblyAsync(
                    stored, plan.Plan, tampered, loaded.Provenance));

            var assemblyPath = Path.Combine(stored.Directory, "assembly.json");
            var originalAssembly = await File.ReadAllTextAsync(assemblyPath);
            var node = JsonNode.Parse(originalAssembly)!;
            node["findings"] = new JsonArray();
            node["passed"] = true;
            await File.WriteAllTextAsync(assemblyPath, node.ToJsonString());
            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadAssemblyAsync(Path.GetFileName(stored.Directory)));

            node = JsonNode.Parse(originalAssembly)!;
            node["sceneHashes"]![0] = new string('b', 64);
            await File.WriteAllTextAsync(assemblyPath, node.ToJsonString());
            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadAssemblyAsync(Path.GetFileName(stored.Directory)));

            node = JsonNode.Parse(originalAssembly)!;
            node["provenance"]!["promptVersion"] = "retired-v0";
            await File.WriteAllTextAsync(assemblyPath, node.ToJsonString());
            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadAssemblyAsync(Path.GetFileName(stored.Directory)));
            Assert.Contains("retired-v0", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Generate_records_the_scene_node_linked_to_the_plan()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            var storedProject = await projects.CreateAsync("demo", "Demo");
            await projects.SaveHierarchyAsync("demo", new ProjectHierarchy(
                storedProject.Project,
                Array.Empty<Series>(),
                Array.Empty<Season>(),
                Array.Empty<Episode>()));
            var workspace = await new ProjectWorkspaceResolver(projects)
                .ResolveAsync("demo", null, forWriting: true);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
            var stored = await store.SaveOutlineStageAsync(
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
            await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var artifacts = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var command = new EpisodeCommand(
                new FakeOutlineService(),
                clock,
                drafting: new FakeDraftingService(
                    Array.Empty<EpisodeDraftEvent>(),
                    sceneText: scene => $"Mara Vance speaks in scene {scene.Number}."));

            await command.PlanAsync(
                Path.GetFileName(stored.Directory), store, TextWriter.Null, artifacts: artifacts);
            await command.GenerateAsync(
                Path.GetFileName(stored.Directory),
                "scene-01",
                new InferenceTarget(),
                store,
                TextWriter.Null,
                artifacts: artifacts);

            var graph = await artifacts.LoadAsync();
            var sceneNode = Assert.Single(
                graph.Nodes, node => node.ArtifactType == ArtifactTypes.Scene);
            Assert.Equal(
                DraftArtifactFamily.For(null, "scene-1"), sceneNode.Ref.ArtifactId);
            Assert.Equal(Path.GetFileName(stored.Directory), sceneNode.RecordId);
            var planNode = Assert.Single(
                graph.Nodes, node => node.ArtifactType == ArtifactTypes.ScenePlan);
            Assert.Contains(
                planNode.Ref.ToString(),
                graph.Inputs(sceneNode.Ref).Select(edge => edge.Parent.ToString()));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_scene_from_another_outline_is_rejected()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store, SampleData.BriefWithoutLength());
            await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var command = new EpisodeCommand(
                new FakeOutlineService(),
                TimeProvider.System,
                drafting: new FakeDraftingService(
                    Array.Empty<EpisodeDraftEvent>(),
                    sceneText: scene => $"Mara Vance speaks in scene {scene.Number}."));
            await command.PlanAsync(Path.GetFileName(stored.Directory), store, TextWriter.Null);
            await command.GenerateAsync(
                Path.GetFileName(stored.Directory), "scene-01", new InferenceTarget(), store, TextWriter.Null);

            var scenePath = Path.Combine(stored.Directory, "scene-scene-01.json");
            var node = JsonNode.Parse(await File.ReadAllTextAsync(scenePath))!;
            node["outlineHash"] = new string('c', 64);
            await File.WriteAllTextAsync(scenePath, node.ToJsonString());

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadScenesAsync(Path.GetFileName(stored.Directory)));
            Assert.Contains("stale", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_scene_that_finished_at_the_token_limit_is_rejected()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store, SampleData.BriefWithoutLength());
            await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var command = new EpisodeCommand(
                new FakeOutlineService(),
                TimeProvider.System,
                drafting: new FakeDraftingService(
                    Array.Empty<EpisodeDraftEvent>(),
                    sceneText: scene => $"Mara Vance speaks in scene {scene.Number}."));
            await command.PlanAsync(Path.GetFileName(stored.Directory), store, TextWriter.Null);
            await command.GenerateAsync(
                Path.GetFileName(stored.Directory), "scene-01", new InferenceTarget(), store, TextWriter.Null);

            var scenePath = Path.Combine(stored.Directory, "scene-scene-01.json");
            var node = JsonNode.Parse(await File.ReadAllTextAsync(scenePath))!;
            node["provenance"]!["finishReason"] = "Length";
            await File.WriteAllTextAsync(scenePath, node.ToJsonString());

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadScenesAsync(Path.GetFileName(stored.Directory)));
            Assert.Contains("incomplete", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_scene_that_differs_from_the_plan_is_rejected()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store, SampleData.BriefWithoutLength());
            await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var command = new EpisodeCommand(new FakeOutlineService(), TimeProvider.System);
            await command.PlanAsync(Path.GetFileName(stored.Directory), store, TextWriter.Null);
            var approved = await store.LoadOutlineAsync(Path.GetFileName(stored.Directory));

            var plan = await store.LoadScenePlanAsync(Path.GetFileName(stored.Directory));
            var altered = plan.Plan.Scenes[0] with { LocationId = "elsewhere" };
            var draft = new EpisodeDraft
            {
                Brief = SampleData.BriefWithoutLength(),
                Text = "Mara Vance listens.",
                ProviderId = "fake",
                ModelId = "fake",
                RequestId = "scene-request",
                FinishReason = FinishReason.Stop,
                PromptHash = new string('d', 64),
                CreatedAt = SampleData.Now,
            };

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.SaveSceneAsync(
                    approved,
                    altered,
                    draft,
                    GenerationStageProvenance.ForCompletedStage(
                        GenerationStageKind.SceneGeneration,
                        draft,
                        EpisodePromptBuilder.SceneVersion,
                        new[] { ArtifactTypes.EpisodeDraft })));
            Assert.Contains("plan", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Regenerating_one_scene_does_not_rerun_completed_scenes()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store, SampleData.BriefWithoutLength());
            await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var drafting = new FakeDraftingService(
                Array.Empty<EpisodeDraftEvent>(),
                sceneText: scene => $"Mara Vance speaks in scene {scene.Number}.");
            var command = new EpisodeCommand(
                new FakeOutlineService(), TimeProvider.System, drafting: drafting);

            await command.PlanAsync(Path.GetFileName(stored.Directory), store, TextWriter.Null);
            await command.GenerateAsync(
                Path.GetFileName(stored.Directory), sceneId: null, new InferenceTarget(), store, TextWriter.Null);
            await command.GenerateAsync(
                Path.GetFileName(stored.Directory), "scene-02", new InferenceTarget(), store, TextWriter.Null);

            Assert.Equal(3, drafting.SceneDraftCallCount);
            Assert.Equal(new[] { "scene-02" }, drafting.GeneratedScenes.TakeLast(1)
                .Select(scene => scene.Id));
            Assert.Contains(
                "Mara Vance speaks in scene 1.",
                drafting.ScenePreviousTexts[^1]);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_failed_scene_keeps_earlier_scenes_and_blocks_assembly()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store, SampleData.BriefWithoutLength());
            await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var drafting = new FakeDraftingService(
                Array.Empty<EpisodeDraftEvent>(),
                sceneText: scene => $"Mara Vance speaks in scene {scene.Number}.");
            var command = new EpisodeCommand(
                new FakeOutlineService(), TimeProvider.System, drafting: drafting);

            await command.PlanAsync(Path.GetFileName(stored.Directory), store, TextWriter.Null);
            await command.GenerateAsync(
                Path.GetFileName(stored.Directory), "scene-01", new InferenceTarget(), store, TextWriter.Null);
            drafting.SceneFailure = new InvalidOperationException("scene failed");
            await Assert.ThrowsAsync<InvalidOperationException>(
                () => command.GenerateAsync(
                    Path.GetFileName(stored.Directory), "scene-02", new InferenceTarget(), store, TextWriter.Null));

            Assert.True(File.Exists(Path.Combine(stored.Directory, "scene-scene-01.md")));
            Assert.False(File.Exists(Path.Combine(stored.Directory, "scene-scene-02.md")));

            drafting.SceneFailure = null;
            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.AssembleAsync(Path.GetFileName(stored.Directory), store, TextWriter.Null));
            Assert.Contains("scene-02", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static DraftStore NewStore(string root) =>
        new(
            new DraftStoreOptions { Directory = root },
            new FixedTimeProvider(SampleData.Now));

    private static async Task<StoredEpisodeOutline> SaveOutlineAsync(
        DraftStore store,
        EpisodeBrief? brief = null) =>
        await store.SaveOutlineStageAsync(
            brief ?? SampleData.Brief(),
            SampleData.Outline(),
            OutlineReview.Draft,
            GenerationStageProvenance.ForDeterministic(
                GenerationStageKind.Outline,
                EpisodePromptBuilder.OutlineVersion,
                new string('a', 64),
                SampleData.Now,
                new[] { ArtifactTypes.Outline }),
            DraftRecordScope.Flat,
            new[] { "mara" },
            Array.Empty<string>(),
            Array.Empty<string>());

    private sealed class FakeOutlineService : IEpisodeOutlineService
    {
        public Task<EpisodeOutlineStageResult> GenerateAsync(
            EpisodeBrief brief,
            InferenceTarget? target = null,
            EpisodeContextBundle? context = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new EpisodeOutlineStageResult(
                SampleData.Outline(),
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

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-episode-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
