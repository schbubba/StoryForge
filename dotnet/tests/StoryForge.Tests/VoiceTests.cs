using System.Text;
using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Voice;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class VoiceTests
{
    [Fact]
    public void Voice_arguments_require_a_project_and_a_line_selection()
    {
        var set = VoiceCommandArguments.Parse(new[]
        {
            "voice", "cast", "set", "--project", "demo", "--character", "mara",
            "--engine", "kokoro", "--voice", "af_heart",
        });
        Assert.Equal(VoiceAction.CastSet, set.Action);
        Assert.Equal("mara", set.CharacterId);

        var missing = VoiceCommandArguments.Parse(new[]
        {
            "voice", "render", "--project", "demo", "--outline", "record-1",
        });
        Assert.Equal(VoiceAction.Help, missing.Action);
        Assert.Contains("--line", missing.Error, StringComparison.Ordinal);

        var all = VoiceCommandArguments.Parse(new[]
        {
            "voice", "render", "--project", "demo", "--outline", "record-1", "--all",
        });
        Assert.Equal(VoiceAction.Render, all.Action);
        Assert.True(all.AllLines);
    }

    [Fact]
    public void Casting_requires_one_voice_per_character()
    {
        var map = VoiceCastingMap.Create(new[]
        {
            Cast("mara", "kokoro", "af_heart"),
            Cast("jonas", "kokoro", "am_michael", pitch: -2),
        });

        Assert.Equal("af_heart", map.For("mara")!.VoiceId);
        Assert.Null(map.For("nobody"));
        Assert.Throws<InvalidDataException>(() => VoiceCastingMap.Create(new[]
        {
            Cast("mara", "kokoro", "af_heart"),
            Cast("mara", "kokoro", "af_bella"),
        }));
        Assert.Throws<InvalidDataException>(() => VoiceCastingMap.Create(new[]
        {
            Cast("mara", "kokoro", "af_heart", rate: 3),
        }));
    }

    [Fact]
    public void Lexicon_replaces_the_longest_match_case_insensitively()
    {
        var lexicon = PronunciationLexicon.Create(new[]
        {
            new LexiconEntry { Term = "Holloway", Replacement = "Hollow-way" },
            new LexiconEntry { Term = "Judge Holloway", Replacement = "Judge Hollow-way" },
        });

        Assert.Equal(
            "Judge Hollow-way entered.",
            lexicon.Apply("JUDGE HOLLOWAY entered."));
        Assert.Equal("Hollow-way waited.", lexicon.Apply("Holloway waited."));
        Assert.Equal("Holloways waited.", lexicon.Apply("Holloways waited."));
    }

    [Fact]
    public void Dialogue_extraction_is_stable_and_reports_an_unknown_speaker_per_line()
    {
        var script = DialogueScriptParser.Extract(
            "scene-01",
            "Rain hits the glass.\nmara: We should not be here.\nJONAS: Too late now.",
            new[] { "mara", "jonas" });

        Assert.Equal(2, script.Lines.Count);
        Assert.Empty(script.Errors);
        Assert.Equal("scene-01:line-01", script.Lines[0].Id);
        Assert.Equal("mara", script.Lines[0].CharacterId);
        Assert.Equal("We should not be here.", script.Lines[0].Text);
        Assert.Equal("scene-01:line-02", script.Lines[1].Id);
        Assert.Equal("jonas", script.Lines[1].CharacterId);

        var mixed = DialogueScriptParser.Extract(
            "scene-01",
            "mara: Stay back.\nnobody: Who is there?\njonas: Too late now.",
            new[] { "mara", "jonas" });

        Assert.Equal(2, mixed.Lines.Count);
        Assert.Equal("scene-01:line-03", mixed.Lines[1].Id);
        var error = Assert.Single(mixed.Errors);
        Assert.Equal("scene-01:line-02", error.LineId);
        Assert.Equal("nobody", error.Speaker);
        Assert.Contains("scene-01:line-02", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Renders_lines_with_casting_and_links_audio_to_the_scene()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var sceneRef = new ArtifactRef("episode-1:scene-1", 1);
            await RecordSceneAsync(workspace, sceneRef);
            var requests = new List<MediaGenerationRequest>();
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    requests.Add(request);
                    return Task.FromResult(Success(request));
                },
            };

            var result = await Runner(workspace, client).RunAsync(
                Casting(),
                Lexicon(),
                new[] { Scene(sceneRef) },
                "episode-1",
                lineId: null,
                allLines: true);

            Assert.Equal(2, result.Lines.Count);
            Assert.All(result.Lines, line => Assert.Equal("rendered", line.Status));
            Assert.Equal(2, requests.Count);
            Assert.All(requests, request => Assert.Equal(MediaModality.Speech, request.Modality));
            Assert.Equal("kokoro", requests[0].Engine);
            Assert.Equal("af_heart", requests[0].VoiceId);
            Assert.Equal("We should not be here.", requests[0].Text);
            Assert.Equal("no one move!", requests[1].Text);
            Assert.Equal("mara", requests[0].Parameters["character_id"]);
            Assert.Equal("-18", requests[0].Parameters["loudness_dbfs"]);
            Assert.Equal("1", requests[0].Parameters["speed"]);
            Assert.DoesNotContain("rate", requests[0].Parameters.Keys);

            var manifest = await new VoiceManifestStore(workspace.Project.Directory).LoadAsync();
            Assert.Equal(2, manifest.Lines.Count);
            Assert.Equal(2, manifest.Assets.Count);
            Assert.All(manifest.Lines, line => Assert.True(File.Exists(
                Path.Combine(workspace.Project.Directory, line.Path))));

            var graph = await new ArtifactGraphRepository(
                    new ProjectDatabase(workspace.Project.Directory))
                .LoadSnapshotAsync();
            var audio = graph.Graph.Nodes
                .Where(node => node.ArtifactType == ArtifactTypes.Audio)
                .ToArray();
            Assert.Equal(2, audio.Length);
            Assert.All(audio, node => Assert.Contains(
                sceneRef.ToString(),
                graph.Graph.Inputs(node.Ref).Select(edge => edge.Parent.ToString())));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Identical_text_is_reused_from_cache_without_a_second_call()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var sceneRef = new ArtifactRef("episode-1:scene-1", 1);
            await RecordSceneAsync(workspace, sceneRef);
            var calls = 0;
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    calls++;
                    return Task.FromResult(Success(request));
                },
            };
            var runner = Runner(workspace, client);

            var first = await runner.RunAsync(
                Casting(), Lexicon(), new[] { Scene(sceneRef) }, "episode-1", null, true);
            var second = await runner.RunAsync(
                Casting(), Lexicon(), new[] { Scene(sceneRef) }, "episode-1", null, true);

            Assert.Equal(2, calls);
            Assert.Equal(2, first.Lines.Count(line => line.Status == "rendered"));
            Assert.Equal(2, second.CacheHits);
            Assert.All(second.Lines, line => Assert.Equal("cached", line.Status));
            Assert.Equal(
                first.Lines[0].Record!.Path,
                second.Lines[0].Record!.Path);
            Assert.All(second.Lines, line =>
                Assert.Equal(line.LineId, line.Record!.LineId));
            Assert.Equal(
                File.ReadAllBytes(Path.Combine(
                    workspace.Project.Directory, first.Lines[0].Record!.Path)),
                File.ReadAllBytes(Path.Combine(
                    workspace.Project.Directory, second.Lines[0].Record!.Path)));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Two_identical_lines_share_one_asset_but_keep_separate_manifest_entries()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var sceneRef = new ArtifactRef("episode-1:scene-1", 1);
            await RecordSceneAsync(workspace, sceneRef);
            var calls = 0;
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    calls++;
                    return Task.FromResult(Success(request, duration: 2.25));
                },
            };
            var scene = new VoiceSceneSource(
                "scene-01",
                1,
                "mara: We should not be here.\nmara: We should not be here.",
                new[] { "mara" },
                sceneRef);

            var result = await Runner(workspace, client).RunAsync(
                Casting(), Lexicon(), new[] { scene }, "episode-1", null, true);

            Assert.Equal(2, result.Lines.Count);
            Assert.Single(result.Lines, line => line.Status == "rendered");
            Assert.Single(result.Lines, line => line.Status == "cached");
            Assert.Equal(1, calls);

            var manifest = await new VoiceManifestStore(workspace.Project.Directory).LoadAsync();
            Assert.Equal(2, manifest.Lines.Count);
            var asset = Assert.Single(manifest.Assets);
            Assert.All(manifest.Lines, line =>
            {
                Assert.Equal(asset.CacheKey, line.CacheKey);
                Assert.Equal(asset.Path, line.Path);
                Assert.Equal(2.25, line.DurationSeconds);
            });
            Assert.Equal(
                new[] { "scene-01:line-01", "scene-01:line-02" },
                manifest.Lines.Select(line => line.LineId).Order(StringComparer.Ordinal));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_failed_line_is_reported_by_id_and_does_not_block_the_rest()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var sceneRef = new ArtifactRef("episode-1:scene-1", 1);
            await RecordSceneAsync(workspace, sceneRef);
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(
                    request.Text!.Contains("move!", StringComparison.Ordinal)
                        ? Failed(request)
                        : Success(request)),
            };

            var result = await Runner(workspace, client).RunAsync(
                Casting(), Lexicon(), new[] { Scene(sceneRef) }, "episode-1", null, true);

            Assert.Equal(1, result.FailedCount);
            var failed = Assert.Single(result.Lines, line => line.Status == "failed");
            Assert.Equal("scene-01:line-02", failed.LineId);
            Assert.False(string.IsNullOrWhiteSpace(failed.Error));
            Assert.Single(result.Lines, line => line.Status == "rendered");
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task An_uncast_character_is_reported_rather_than_guessed()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var sceneRef = new ArtifactRef("episode-1:scene-1", 1);
            await RecordSceneAsync(workspace, sceneRef);
            var partial = VoiceCastingMap.Create(new[] { Cast("mara", "kokoro", "af_heart") });

            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(Success(request)),
            };
            var result = await Runner(workspace, client).RunAsync(
                partial, Lexicon(), new[] { Scene(sceneRef) }, "episode-1", null, true);

            var failed = Assert.Single(result.Lines, line => line.Status == "failed");
            Assert.Equal("scene-01:line-02", failed.LineId);
            Assert.True(failed.InvalidData);
            Assert.Contains("jonas", failed.Error, StringComparison.Ordinal);
            Assert.Contains("scene-01:line-02", failed.Error, StringComparison.Ordinal);
            Assert.Equal(3, VoiceCommand.ExitCode(result));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Casting_rate_is_sent_as_speed_and_changes_duration_and_cache()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var sceneRef = new ArtifactRef("episode-1:scene-1", 1);
            await RecordSceneAsync(workspace, sceneRef);
            var requests = new List<MediaGenerationRequest>();
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    requests.Add(request);
                    var speed = double.Parse(
                        request.Parameters["speed"],
                        System.Globalization.CultureInfo.InvariantCulture);
                    return Task.FromResult(Success(request, duration: 10 / speed));
                },
            };
            var runner = Runner(workspace, client);

            var slow = await runner.RunAsync(
                Casting(), Lexicon(), new[] { Scene(sceneRef) }, "episode-1", null, true);
            var fastCast = VoiceCastingMap.Create(new[]
            {
                Cast("mara", "kokoro", "af_heart", rate: 2),
                Cast("jonas", "kokoro", "am_michael", pitch: -2),
            });
            var fast = await runner.RunAsync(
                fastCast, Lexicon(), new[] { Scene(sceneRef) }, "episode-1", null, true);

            Assert.Equal("1", requests[0].Parameters["speed"]);
            Assert.Equal("2", requests[2].Parameters["speed"]);
            Assert.DoesNotContain("rate", requests[0].Parameters.Keys);
            Assert.Equal(10, slow.Lines[0].Record!.DurationSeconds);
            Assert.Equal(5, fast.Lines[0].Record!.DurationSeconds);
            Assert.Equal("rendered", fast.Lines[0].Status);
            Assert.Equal("cached", fast.Lines[1].Status);
            Assert.Equal(3, requests.Count);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task One_unknown_speaker_does_not_block_the_valid_lines()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var sceneRef = new ArtifactRef("episode-1:scene-1", 1);
            await RecordSceneAsync(workspace, sceneRef);
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(Success(request)),
            };
            var scene = new VoiceSceneSource(
                "scene-01",
                1,
                "mara: Stay back.\nnobody: Who is there?\njonas: Too late.",
                new[] { "mara", "jonas" },
                sceneRef);

            var result = await Runner(workspace, client).RunAsync(
                Casting(), Lexicon(), new[] { scene }, "episode-1", null, true);

            Assert.Equal(2, result.Lines.Count(line => line.Status == "rendered"));
            var failed = Assert.Single(result.Lines, line => line.Status == "failed");
            Assert.Equal("scene-01:line-02", failed.LineId);
            Assert.True(failed.InvalidData);
            Assert.Contains("nobody", failed.Error, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_corrupted_cache_file_is_rerendered_instead_of_reused()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var sceneRef = new ArtifactRef("episode-1:scene-1", 1);
            await RecordSceneAsync(workspace, sceneRef);
            var calls = 0;
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    calls++;
                    return Task.FromResult(Success(request));
                },
            };
            var runner = Runner(workspace, client);
            var first = await runner.RunAsync(
                Casting(), Lexicon(), new[] { Scene(sceneRef) }, "episode-1", null, true);

            var path = Path.Combine(
                workspace.Project.Directory, first.Lines[0].Record!.Path);
            File.WriteAllBytes(path, new byte[new FileInfo(path).Length]);

            var second = await runner.RunAsync(
                Casting(), Lexicon(), new[] { Scene(sceneRef) }, "episode-1", null, true);

            Assert.Equal("rendered", second.Lines[0].Status);
            Assert.Equal("cached", second.Lines[1].Status);
            Assert.Equal(3, calls);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Two_episodes_keep_their_own_line_records_and_share_one_asset()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var firstRef = new ArtifactRef("episode-1:scene-1", 1);
            var secondRef = new ArtifactRef("episode-2:scene-1", 1);
            await RecordSceneAsync(workspace, firstRef);
            await RecordSceneAsync(workspace, secondRef, "episode-2");
            var calls = 0;
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    calls++;
                    return Task.FromResult(Success(request, duration: 1.75));
                },
            };
            var runner = Runner(workspace, client);

            var first = await runner.RunAsync(
                Casting(), Lexicon(), new[] { Scene(firstRef) }, "episode-1", null, true);
            var second = await runner.RunAsync(
                Casting(), Lexicon(), new[] { Scene(secondRef) }, "episode-2", null, true);

            Assert.Equal(2, calls);
            Assert.Equal(2, second.CacheHits);
            var manifest = await new VoiceManifestStore(workspace.Project.Directory).LoadAsync();
            Assert.Equal(4, manifest.Lines.Count);
            Assert.Equal(2, manifest.Assets.Count);
            Assert.Equal(2, manifest.Lines.Count(line => line.EpisodeId == "episode-1"));
            Assert.Equal(2, manifest.Lines.Count(line => line.EpisodeId == "episode-2"));
            Assert.All(manifest.Assets, asset => Assert.Equal(
                2, manifest.Lines.Count(line => line.CacheKey == asset.CacheKey)));
            Assert.All(manifest.Lines, line => Assert.Equal(1.75, line.DurationSeconds));
            Assert.All(first.Lines, line => Assert.Equal("rendered", line.Status));
            Assert.All(second.Lines, line => Assert.Equal("cached", line.Status));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_cache_hit_links_the_reused_audio_to_the_new_scene()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var firstRef = new ArtifactRef("episode-1:scene-1", 1);
            var secondRef = new ArtifactRef("episode-2:scene-1", 1);
            await RecordSceneAsync(workspace, firstRef);
            await RecordSceneAsync(workspace, secondRef, "episode-2");
            var calls = 0;
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    calls++;
                    return Task.FromResult(Success(request));
                },
            };
            var runner = Runner(workspace, client);
            await runner.RunAsync(
                Casting(), Lexicon(), new[] { Scene(firstRef) }, "episode-1", null, true);

            await runner.RunAsync(
                Casting(), Lexicon(), new[] { Scene(secondRef) }, "episode-2", null, true);

            Assert.Equal(2, calls);
            var manifest = await new VoiceManifestStore(workspace.Project.Directory).LoadAsync();
            var line = manifest.Lines.First(record => record.EpisodeId == "episode-2");
            var graph = await new ArtifactGraphRepository(
                    new ProjectDatabase(workspace.Project.Directory))
                .LoadSnapshotAsync();
            var audio = Assert.Single(graph.Graph.Nodes, node =>
                node.ArtifactType == ArtifactTypes.Audio
                && node.RecordId == line.MediaId);
            Assert.Contains(
                secondRef.ToString(),
                graph.Graph.Inputs(audio.Ref).Select(edge => edge.Parent.ToString()));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void Exit_codes_separate_invalid_input_from_service_failure()
    {
        Assert.Equal(0, VoiceCommand.ExitCode(
            new VoiceRunResult(Array.Empty<VoiceLineOutcome>(), 0)));
        Assert.Equal(3, VoiceCommand.ExitCode(new VoiceRunResult(
            new[] { new VoiceLineOutcome("line-01", "failed", InvalidData: true) }, 0)));
        Assert.Equal(4, VoiceCommand.ExitCode(new VoiceRunResult(
            new[] { new VoiceLineOutcome("line-01", "failed", Error: "engine down") }, 0)));
    }

    private static ProjectVoiceRunner Runner(
        ProjectWorkspace workspace,
        FakeInferenceClient client) =>
        new(
            new ProjectMediaRunner(client, workspace.Project.Directory, Clock()),
            new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory)),
            workspace.Project.Directory);

    private static VoiceCastEntry Cast(
        string character,
        string engine,
        string voice,
        double rate = 1.0,
        double pitch = 0.0) =>
        new()
        {
            CharacterId = character,
            Engine = engine,
            VoiceId = voice,
            Rate = rate,
            Pitch = pitch,
        };

    private static VoiceCastingMap Casting() => VoiceCastingMap.Create(new[]
    {
        Cast("mara", "kokoro", "af_heart"),
        Cast("jonas", "kokoro", "am_michael", pitch: -2),
    });

    private static PronunciationLexicon Lexicon() => PronunciationLexicon.Create(new[]
    {
        new LexiconEntry { Term = "nobody", Replacement = "no one" },
    });

    private static VoiceSceneSource Scene(ArtifactRef sceneRef) =>
        new(
            "scene-01",
            1,
            "Rain hits the glass.\nmara: We should not be here.\njonas: Nobody move!",
            new[] { "mara", "jonas" },
            sceneRef);

    private static MediaGenerationResult Success(
        MediaGenerationRequest request,
        double? duration = 1.5) => new()
    {
        RequestId = $"req_{Guid.NewGuid():N}",
        Status = MediaGenerationStatus.Succeeded,
        Modality = MediaModality.Speech,
        Artifacts = new[]
        {
            new GeneratedMediaAsset
            {
                ArtifactType = ArtifactTypes.Audio,
                MediaType = "audio/wav",
                FileName = "speech.wav",
                Content = Encoding.UTF8.GetBytes($"RIFF fake wav for {request.Text}"),
                DurationSeconds = duration,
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
        Modality = MediaModality.Speech,
        Artifacts = Array.Empty<GeneratedMediaAsset>(),
        Provenance = Provenance(request),
        CreatedAt = SampleData.Now.AddSeconds(1),
        ContractVersion = "1.0.0",
    };

    private static MediaGenerationProvenance Provenance(MediaGenerationRequest request) => new()
    {
        EngineId = request.Engine ?? "kokoro",
        EngineVersion = "1.0.0",
        ModelId = "kokoro-82m",
        Licence = "Apache-2.0",
        Execution = MediaExecution.Local,
        Seed = request.Seed,
        Parameters = request.Parameters,
        Inputs = request.Inputs,
        StartedAt = SampleData.Now,
        CompletedAt = SampleData.Now.AddSeconds(1),
    };

    private static TimeProvider Clock() => new FixedTimeProvider(SampleData.Now);

    private static async Task RecordSceneAsync(
        ProjectWorkspace workspace,
        ArtifactRef sceneRef,
        string episodeId = "episode-1")
    {
        var repository = new ArtifactGraphRepository(
            new ProjectDatabase(workspace.Project.Directory));
        var snapshot = await repository.LoadSnapshotAsync();
        var graph = snapshot.Graph;
        graph.AddNode(ArtifactNode.Create(
            "demo",
            sceneRef,
            ArtifactTypes.Scene,
            ArtifactStatus.Draft,
            SampleData.Now,
            episodeId: episodeId,
            recordId: "record-1",
            contentHash: ArtifactContentHash.OfText(
                "Rain hits the glass.\nmara: We should not be here.\njonas: Nobody move!")));
        await repository.SaveAsync(graph, snapshot.Revision);
    }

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
        Path.Combine(Path.GetTempPath(), $"storyforge-voice-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
