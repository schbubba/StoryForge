using System.Text;
using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Music;
using StoryForge.ShortDrama.Projects;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class CueSheetTests
{
    [Fact]
    public void Builds_a_golden_cue_sheet_in_scene_order()
    {
        var sheet = CueSheetBuilder.Create(ScenePlan());

        var cue = Assert.Single(sheet.Cues);
        Assert.Equal("cue-scene-01", cue.Id);
        Assert.Equal("scene-01", cue.SceneId);
        Assert.Equal("tense", cue.Mood);
        Assert.Equal(0.0, cue.StartSeconds);
        Assert.Equal(60.0, cue.DurationSeconds);
        Assert.Equal(-18.0, cue.TargetLevelDbfs);
        Assert.Equal(-12.0, cue.DuckingDb);
        Assert.True(cue.Seed >= 0);
        Assert.Equal(new[] { "scene-02" }, sheet.SilentSceneIds);
    }

    [Fact]
    public void Same_plan_produces_an_identical_cue_sheet()
    {
        var first = CueSheetBuilder.Create(ScenePlan());
        var second = CueSheetBuilder.Create(ScenePlan());

        Assert.Equal(first.CanonicalText(), second.CanonicalText());
        Assert.Equal(first.Hash(), second.Hash());
    }

    [Fact]
    public void Every_cue_stays_inside_its_scene()
    {
        var sheet = CueSheetBuilder.Create(ScenePlan());
        var plan = ScenePlan();
        var start = 0.0;
        foreach (var scene in plan.Scenes)
        {
            var seconds = scene.TargetWords is int words
                ? Math.Max(1.0, words / 150.0 * 60.0)
                : 25.0;
            var cue = sheet.Cues.FirstOrDefault(item => item.SceneId == scene.Id);
            if (cue is not null)
            {
                Assert.True(cue.StartSeconds >= start);
                Assert.True(cue.StartSeconds + cue.DurationSeconds <= start + seconds + 1e-9);
                Assert.InRange(cue.DurationSeconds, 10.0, 60.0);
            }

            start += seconds;
        }
    }

    [Fact]
    public void A_scene_with_no_beats_is_silence_not_a_guessed_track()
    {
        var sheet = CueSheetBuilder.Create(ScenePlan());

        Assert.DoesNotContain(sheet.Cues, cue => cue.SceneId == "scene-02");
        Assert.Contains("scene-02", sheet.SilentSceneIds);
    }

    [Fact]
    public void Mood_comes_from_the_scene_words()
    {
        var action = ScenePlan() with
        {
            Scenes = new[]
            {
                ScenePlan().Scenes[0] with
                {
                    Objective = "They run from the explosion.",
                    Beats = new[] { "escape" },
                },
            },
        };

        Assert.Equal("action", Assert.Single(CueSheetBuilder.Create(action).Cues).Mood);
    }

    [Fact]
    public void Mood_matching_uses_whole_tokens_not_substrings()
    {
        var brunch = ScenePlan() with
        {
            Scenes = new[]
            {
                ScenePlan().Scenes[0] with
                {
                    Objective = "Brunch plans and pastries.",
                    Beats = new[] { "talk" },
                },
            },
        };

        Assert.NotEqual("action", Assert.Single(CueSheetBuilder.Create(brunch).Cues).Mood);
    }

    [Fact]
    public void Invalid_options_are_rejected()
    {
        Assert.Throws<InvalidDataException>(() => CueSheetBuilder.Create(
            ScenePlan(), new MusicOptions { WordsPerMinute = 10 }));
        Assert.Throws<InvalidDataException>(() => CueSheetBuilder.Create(
            ScenePlan(), new MusicOptions { MaxCueSeconds = 5, MinCueSeconds = 10 }));
    }

    private static EpisodeScenePlan ScenePlan() => new(
        new[]
        {
            new EpisodeScenePlanEntry(
                "scene-01",
                1,
                "switchboard",
                new[] { "mara" },
                Array.Empty<string>(),
                "A tense warning at the switchboard.",
                new[] { "first beat", "second beat" },
                Array.Empty<string>(),
                300),
            new EpisodeScenePlanEntry(
                "scene-02",
                2,
                "street",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "They walk home.",
                Array.Empty<string>(),
                Array.Empty<string>(),
                50),
        },
        "outline-hash",
        Array.Empty<string>(),
        350);
}

public sealed class ProjectMusicRunnerTests
{
    [Fact]
    public async Task Renders_each_cue_and_links_audio_to_its_scene()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var graphStore = GraphStore(workspace);
            await RecordScenesAsync(graphStore, ScenePlan());
            var sheet = CueSheetBuilder.Create(ScenePlan());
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
                .RunAsync(sheet, SceneInputs(), "episode-1", null, true, "fake-music");

            Assert.Equal(2, result.Cues.Count);
            Assert.Equal(0, result.FailedCount);
            Assert.Equal(2, requests.Count);
            Assert.All(requests, request => Assert.Equal(MediaModality.Music, request.Modality));
            Assert.Equal("fake-music", requests[0].Engine);
            Assert.Equal("tense", requests[0].Parameters["mood"]);
            Assert.Equal(60.0, requests[0].DurationSeconds);

            var stored = await new MusicCueStore(
                    workspace.Project.Directory, "record-1")
                .LoadResultsAsync();
            Assert.Equal(2, stored.Cues.Count);
            Assert.All(stored.Cues, cue =>
            {
                Assert.Equal("rendered", cue.Status);
                Assert.Equal("fake-music", cue.Engine);
                Assert.Equal("storyforge-fake-music-v1", cue.ModelId);
                Assert.Equal("CC0-1.0", cue.Licence);
                Assert.NotNull(cue.Path);
                Assert.StartsWith("media/", cue.Path);
                Assert.True(
                    File.Exists(MediaArtifactStore.ResolvePath(
                        workspace.Project.Directory, cue.Path)),
                    cue.Path);
            });

            var graph = await graphStore.LoadAsync();
            var audioNodes = graph.Nodes
                .Where(node => node.ArtifactType == ArtifactTypes.Audio)
                .ToArray();
            Assert.Equal(2, audioNodes.Length);
            var sceneRefs = SceneInputs()
                .ToDictionary(item => item.Value.Ref.ToString(), item => item.Value.Ref);
            Assert.All(audioNodes, node => Assert.Contains(
                graph.Inputs(node.Ref),
                edge => sceneRefs.ContainsKey(edge.Parent.ToString())));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Regenerating_one_cue_leaves_the_other_cue_record_unchanged()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var graphStore = GraphStore(workspace);
            await RecordScenesAsync(graphStore, ScenePlan());
            var sheet = CueSheetBuilder.Create(ScenePlan());
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(Success(request)),
            };
            var runner = Runner(workspace, client);
            await runner.RunAsync(sheet, SceneInputs(), "episode-1", null, true, null);

            var store = new MusicCueStore(workspace.Project.Directory, "record-1");
            var before = (await store.LoadResultsAsync()).Cues
                .ToDictionary(cue => cue.CueId, StringComparer.Ordinal);
            var second = sheet.Cues[1];

            await runner.RunAsync(
                sheet, SceneInputs(), "episode-1", second.Id, false, null);

            var after = (await store.LoadResultsAsync()).Cues
                .ToDictionary(cue => cue.CueId, StringComparer.Ordinal);
            Assert.Equal(before[sheet.Cues[0].Id], after[sheet.Cues[0].Id]);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_failed_cue_is_reported_and_does_not_block_the_rest()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var graphStore = GraphStore(workspace);
            await RecordScenesAsync(graphStore, ScenePlan());
            var sheet = CueSheetBuilder.Create(ScenePlan());
            var calls = 0;
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    calls++;
                    return Task.FromResult(calls == 1
                        ? Failed(request)
                        : Success(request));
                },
            };

            var result = await Runner(workspace, client)
                .RunAsync(sheet, SceneInputs(), "episode-1", null, true, null);

            Assert.Equal("failed", result.Cues[0].Status);
            Assert.Equal("rendered", result.Cues[1].Status);
            Assert.Equal(1, result.FailedCount);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task The_cue_sheet_round_trips_and_rejects_a_tampered_hash()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var store = new MusicCueStore(workspace.Project.Directory, "record-1");
            var sheet = CueSheetBuilder.Create(ScenePlan());
            await store.SaveSheetAsync(sheet);

            var loaded = await store.LoadSheetAsync();
            Assert.Equal(sheet.Hash(), loaded.Hash);

            var json = await File.ReadAllTextAsync(store.SheetPath);
            await File.WriteAllTextAsync(
                store.SheetPath, json.Replace(sheet.Hash(), new string('0', 64)));

            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadSheetAsync());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void Render_requires_exactly_one_selector()
    {
        Assert.Equal(
            MusicAction.Help,
            MusicCommandArguments.Parse(new[]
            {
                "music", "render", "--project", "demo", "--outline", "record-1",
            }).Action);
        Assert.Equal(
            MusicAction.Help,
            MusicCommandArguments.Parse(new[]
            {
                "music", "render", "--project", "demo", "--outline", "record-1",
                "--all", "--cue", "cue-scene-01",
            }).Action);
        Assert.Equal(
            MusicAction.Render,
            MusicCommandArguments.Parse(new[]
            {
                "music", "render", "--project", "demo", "--outline", "record-1", "--all",
            }).Action);
    }

    [Fact]
    public async Task Two_episodes_keep_their_own_sheets_and_results()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var graphStore = GraphStore(workspace);
            await RecordScenesAsync(graphStore, ScenePlan());
            var sheet = CueSheetBuilder.Create(ScenePlan());
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(Success(request)),
            };
            var directory = workspace.Project.Directory;

            await new ProjectMusicRunner(
                    new ProjectMediaRunner(client, directory, Clock()), directory, "record-1")
                .RunAsync(sheet, SceneInputs(), "episode-1", null, true, null);
            await new ProjectMusicRunner(
                    new ProjectMediaRunner(client, directory, Clock()), directory, "record-2")
                .RunAsync(sheet, SceneInputs(), "episode-2", null, true, null);

            var first = await new MusicCueStore(directory, "record-1")
                .LoadResultsAsync(sheet.Hash());
            var second = await new MusicCueStore(directory, "record-2")
                .LoadResultsAsync(sheet.Hash());

            Assert.Equal(2, first.Cues.Count);
            Assert.Equal(2, second.Cues.Count);
            Assert.False(first.Stale);
            Assert.False(second.Stale);
            Assert.NotEqual(first.Cues[0].Path, second.Cues[0].Path);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Results_from_another_sheet_are_stale_not_current()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var store = new MusicCueStore(workspace.Project.Directory, "record-1");
            var sheet = CueSheetBuilder.Create(ScenePlan());
            await store.SaveSheetAsync(sheet);
            await store.SaveResultsAsync(sheet.Hash(), new[]
            {
                new MusicCueRecord
                {
                    CueId = sheet.Cues[0].Id,
                    SceneId = sheet.Cues[0].SceneId,
                    Status = "rendered",
                    SheetHash = sheet.Hash(),
                },
            });

            var current = await store.LoadResultsAsync(sheet.Hash());
            Assert.False(current.Stale);
            Assert.Single(current.Cues);

            var stale = await store.LoadResultsAsync(new string('f', 64));
            Assert.True(stale.Stale);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task The_recorded_seed_is_the_seed_sent_to_the_engine()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var graphStore = GraphStore(workspace);
            await RecordScenesAsync(graphStore, ScenePlan());
            var sheet = CueSheetBuilder.Create(ScenePlan());
            var requests = new List<MediaGenerationRequest>();
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    requests.Add(request);
                    return Task.FromResult(Success(request));
                },
            };

            await Runner(workspace, client)
                .RunAsync(sheet, SceneInputs(), "episode-1", null, true, null);

            var stored = await new MusicCueStore(
                    workspace.Project.Directory, "record-1")
                .LoadResultsAsync();
            var expected = (int)(sheet.Cues[0].Seed % int.MaxValue);
            Assert.Equal(expected, requests[0].Seed);
            Assert.Equal(expected, stored.Cues.Single(cue => cue.CueId == sheet.Cues[0].Id).Seed);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_cue_without_a_scene_node_is_invalid_data_not_a_service_failure()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var sheet = CueSheetBuilder.Create(ScenePlan());
            var calls = 0;
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    calls++;
                    return Task.FromResult(Success(request));
                },
            };

            var result = await Runner(workspace, client).RunAsync(
                sheet,
                new Dictionary<string, MusicSceneInput>(StringComparer.Ordinal),
                "episode-1",
                null,
                true,
                null);

            Assert.Equal(sheet.Cues.Count, result.InvalidCount);
            Assert.Equal(3, result.ExitCode);
            Assert.Equal(0, calls);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static ProjectMusicRunner Runner(
        ProjectWorkspace workspace,
        FakeInferenceClient client) =>
        new(
            new ProjectMediaRunner(client, workspace.Project.Directory, Clock()),
            workspace.Project.Directory,
            "record-1");

    private static IReadOnlyDictionary<string, MusicSceneInput> SceneInputs()
    {
        var inputs = new Dictionary<string, MusicSceneInput>(StringComparer.Ordinal);
        var plan = ScenePlan();
        foreach (var scene in plan.Scenes)
        {
            var reference = new ArtifactRef(
                DraftArtifactFamily.For("episode-1", $"scene-{scene.Number}"), 1);
            inputs[scene.Id] = new MusicSceneInput(
                scene.Id,
                reference,
                ArtifactContentHash.OfText(scene.Objective));
        }

        return inputs;
    }

    [Fact]
    public async Task Stored_music_paths_resolve_inside_a_copied_project()
    {
        var root = NewRoot();
        var moved = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var graphStore = GraphStore(workspace);
            await RecordScenesAsync(graphStore, ScenePlan());
            var sheet = CueSheetBuilder.Create(ScenePlan());
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(Success(request)),
            };

            await Runner(workspace, client)
                .RunAsync(sheet, SceneInputs(), "episode-1", null, true, "fake-music");

            Copy(workspace.Project.Directory, moved);
            var stored = await new MusicCueStore(moved, "record-1").LoadResultsAsync();
            Assert.NotEmpty(stored.Cues);
            Assert.All(stored.Cues, cue =>
            {
                Assert.NotNull(cue.Path);
                // No absolute root is recorded, so a copy needs no path edits.
                Assert.False(Path.IsPathRooted(cue.Path), cue.Path);
                Assert.DoesNotContain("..", cue.Path, StringComparison.Ordinal);
                Assert.True(
                    File.Exists(MediaArtifactStore.ResolvePath(moved, cue.Path)),
                    cue.Path);
                // The exact string assembly hands to the renderer, from the copy.
                Assert.Equal(
                    cue.Path, MediaArtifactStore.StoredRelativePath(moved, cue.Path));
            });
        }
        finally
        {
            DeleteRoot(root);
            DeleteRoot(moved);
        }
    }

    private static void Copy(string source, string destination)
    {
        Directory.CreateDirectory(destination);
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var relative = Path.GetRelativePath(source, file);
            var target = Path.Combine(destination, relative);
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static async Task RecordScenesAsync(
        ArtifactGraphRepository store,
        EpisodeScenePlan plan)
    {
        var graph = new ArtifactGraph("demo");
        foreach (var scene in plan.Scenes)
        {
            var reference = new ArtifactRef(
                DraftArtifactFamily.For("episode-1", $"scene-{scene.Number}"), 1);
            graph.AddNode(ArtifactNode.Create(
                "demo",
                reference,
                ArtifactTypes.Scene,
                ArtifactStatus.Draft,
                SampleData.Now,
                episodeId: "episode-1",
                recordId: "record-1",
                contentHash: ArtifactContentHash.OfText(scene.Objective)));
        }

        await store.SaveAsync(graph);
    }

    private static MediaGenerationResult Success(MediaGenerationRequest request) => new()
    {
        RequestId = $"req_{Guid.NewGuid():N}",
        Status = MediaGenerationStatus.Succeeded,
        Modality = MediaModality.Music,
        Artifacts = new[]
        {
            new GeneratedMediaAsset
            {
                ArtifactType = ArtifactTypes.Audio,
                MediaType = "audio/wav",
                FileName = "music.wav",
                Content = Encoding.UTF8.GetBytes(
                    $"RIFF cue {request.Parameters.GetValueOrDefault("cue_id")}"),
                DurationSeconds = request.DurationSeconds,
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
        Modality = MediaModality.Music,
        Artifacts = Array.Empty<GeneratedMediaAsset>(),
        Provenance = Provenance(request),
        CreatedAt = SampleData.Now.AddSeconds(1),
        ContractVersion = "1.0.0",
    };

    private static MediaGenerationProvenance Provenance(MediaGenerationRequest request) => new()
    {
        EngineId = "fake-music",
        EngineVersion = "1.0.0",
        ModelId = "storyforge-fake-music-v1",
        Licence = "CC0-1.0",
        Execution = MediaExecution.Local,
        Seed = request.Seed,
        Parameters = request.Parameters,
        Inputs = request.Inputs,
        StartedAt = SampleData.Now,
        CompletedAt = SampleData.Now.AddSeconds(1),
    };

    private static TimeProvider Clock() => new FixedTimeProvider(SampleData.Now);

    private static ArtifactGraphRepository GraphStore(ProjectWorkspace workspace) =>
        new(new ProjectDatabase(workspace.Project.Directory));

    private static async Task<ProjectWorkspace> CreateProjectAsync(string root)
    {
        var clock = new FixedTimeProvider(SampleData.Now);
        var store = new SqliteProjectStore(
            new ProjectStoreOptions { Directory = root }, clock);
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

    private static EpisodeScenePlan ScenePlan() => new(
        new[]
        {
            new EpisodeScenePlanEntry(
                "scene-01",
                1,
                "switchboard",
                new[] { "mara" },
                Array.Empty<string>(),
                "A tense warning at the switchboard.",
                new[] { "first beat" },
                Array.Empty<string>(),
                300),
            new EpisodeScenePlanEntry(
                "scene-02",
                2,
                "street",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "They walk home.",
                new[] { "the door closes" },
                Array.Empty<string>(),
                50),
        },
        "outline-hash",
        Array.Empty<string>(),
        350);

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-music-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
