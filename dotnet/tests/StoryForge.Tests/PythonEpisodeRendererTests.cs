using System.Diagnostics;
using System.Security.Cryptography;
using System.Text.Json;
using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Music;
using StoryForge.ShortDrama.Sfx;
using StoryForge.ShortDrama.Shots;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class PythonEpisodeRendererTests
{
    [Fact]
    public void Python_is_resolved_from_an_absolute_PATH_directory()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-python-path-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var executable = OperatingSystem.IsWindows() ? "python.exe" : "python3";
            var planted = Path.Combine(root, executable);
            File.WriteAllText(planted, string.Empty);

            var found = PythonEpisodeRenderer.ResolveOnPath(executable, root);

            Assert.Equal(Path.GetFullPath(planted), found);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public void A_relative_PATH_entry_is_not_searched()
    {
        var executable = OperatingSystem.IsWindows() ? "python.exe" : "python3";

        Assert.Null(PythonEpisodeRenderer.ResolveOnPath(executable, "."));
    }

    [Fact]
    public async Task Renderer_invokes_python_and_reports_a_missing_asset_id()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-python-renderer-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var timelinePath = Path.Combine(root, "timeline.json");
            await File.WriteAllTextAsync(timelinePath, JsonSerializer.Serialize(new
            {
                version = 1,
                scenePlanHash = new string('a', 64),
                shotPlanHash = new string('b', 64),
                fps = 10,
                width = 320,
                height = 180,
                durationSeconds = 1.0,
                frameCount = 10,
                loudnessLufs = -16.0,
                video = new[]
                {
                    new
                    {
                        shotId = "shot-scene-01-01",
                        sceneId = "scene-01",
                        assetId = "missing-asset",
                        path = "stills/missing.png",
                        startSeconds = 0.0,
                        durationSeconds = 1.0,
                        cameraMove = "static",
                        fadeIn = false,
                        fadeOut = false,
                    },
                },
                dialogue = Array.Empty<object>(),
                music = Array.Empty<object>(),
                effects = Array.Empty<object>(),
                subtitles = Array.Empty<object>(),
            }));

            var renderer = new PythonEpisodeRenderer();
            var exception = await Assert.ThrowsAsync<EpisodeRenderException>(
                () => renderer.RenderAsync(
                    timelinePath, root, Path.Combine(root, "episode.mp4")));

            Assert.Contains("missing-asset", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Renderer_assembles_a_timeline_end_to_end()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-python-assemble-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "stills"));
            Directory.CreateDirectory(Path.Combine(root, "audio"));
            await File.WriteAllBytesAsync(
                Path.Combine(root, "stills", "still.png"), OnePixelPng());
            WriteWav(Path.Combine(root, "audio", "line.wav"), 0.3);

            var timelinePath = Path.Combine(root, "timeline.json");
            await File.WriteAllTextAsync(timelinePath, JsonSerializer.Serialize(new
            {
                version = 1,
                scenePlanHash = new string('a', 64),
                shotPlanHash = new string('b', 64),
                fps = 10,
                width = 320,
                height = 180,
                durationSeconds = 1.0,
                frameCount = 10,
                loudnessLufs = -16.0,
                video = new[]
                {
                    new
                    {
                        shotId = "shot-scene-01-01",
                        sceneId = "scene-01",
                        assetId = "media-1",
                        path = "stills/still.png",
                        startSeconds = 0.0,
                        durationSeconds = 1.0,
                        cameraMove = "static",
                        fadeIn = false,
                        fadeOut = false,
                    },
                },
                dialogue = new[]
                {
                    new
                    {
                        lineId = "scene-01:line-01",
                        sceneId = "scene-01",
                        characterId = "mara",
                        text = "We should go.",
                        assetId = "media-2",
                        path = "audio/line.wav",
                        startSeconds = 0.2,
                        durationSeconds = 0.3,
                    },
                },
                music = Array.Empty<object>(),
                effects = Array.Empty<object>(),
                subtitles = new[]
                {
                    new
                    {
                        startSeconds = 0.2,
                        endSeconds = 0.5,
                        text = "We should go.",
                    },
                },
            }));

            var output = Path.Combine(root, "episode.mp4");
            var result = await new PythonEpisodeRenderer().RenderAsync(
                timelinePath, root, output);

            Assert.True(File.Exists(output));
            Assert.Equal(10, result.Frames);
            Assert.Equal(1, result.VideoStreams);
            Assert.Equal(1, result.AudioStreams);
            Assert.Equal(1, result.SubtitleStreams);
            Assert.InRange(result.DurationSeconds, 0.9, 1.15);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Renderer_ends_the_renderer_tree_when_cancelled()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-python-cancel-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var moduleRoot = Path.Combine(root, "modules");
            var package = Path.Combine(moduleRoot, "inference");
            Directory.CreateDirectory(Path.Combine(package, "media"));
            await File.WriteAllTextAsync(Path.Combine(package, "__init__.py"), string.Empty);
            await File.WriteAllTextAsync(
                Path.Combine(package, "media", "__init__.py"), string.Empty);
            var pidPath = Path.Combine(root, "renderer-pids.txt");
            var script = string.Join(
                "\n",
                "import os",
                "import subprocess",
                "import sys",
                "import time",
                string.Empty,
                "child = subprocess.Popen([sys.executable, \"-c\", \"import time; time.sleep(120)\"])",
                $"with open({JsonSerializer.Serialize(pidPath)}, \"w\", encoding=\"utf-8\") as handle:",
                "    handle.write(f\"{os.getpid()}\\n{child.pid}\\nready\\n\")",
                "    handle.flush()",
                string.Empty,
                "time.sleep(120)",
                string.Empty);
            await File.WriteAllTextAsync(
                Path.Combine(package, "media", "assembly.py"), script);

            var timelinePath = Path.Combine(root, "timeline.json");
            await File.WriteAllTextAsync(timelinePath, "{}");
            var renderer = new PythonEpisodeRenderer(
                PythonEpisodeRenderer.FindPython(), moduleRoot);
            using var cancellation = new CancellationTokenSource();
            var render = renderer.RenderAsync(
                timelinePath, root, Path.Combine(root, "episode.mp4"), cancellation.Token);

            var pidsTask = ReadProcessIdsAsync(pidPath);
            if (await Task.WhenAny(render, pidsTask) == render)
            {
                await render;
                throw new InvalidOperationException(
                    "The fake renderer finished before it could be cancelled.");
            }

            var pids = await pidsTask;
            cancellation.Cancel();
            await Assert.ThrowsAnyAsync<OperationCanceledException>(() => render);

            Assert.Equal(2, pids.Length);
            foreach (var pid in pids)
            {
                Assert.True(
                    await WaitUntilStoppedAsync(pid),
                    $"Process {pid} was still running after the render was cancelled.");
            }
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Assemble_command_renders_a_project_end_to_end()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-assemble-command-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var project = await BuildAssemblyProjectAsync(root);
            var workspace = project.Workspace;
            var approved = project.Approved;
            var directory = workspace.Project.Directory;
            await WriteVoiceManifestAsync(directory);

            var output = Path.Combine(root, "episode.mp4");
            var writer = new StringWriter();
            var command = new AssemblyCommand(
                new ProjectWorkspaceResolver(project.Projects),
                new PythonEpisodeRenderer(),
                new FixedTimeProvider(SampleData.Now));

            var code = await command.RenderAsync(
                "demo",
                null,
                Path.GetFileName(approved.Directory),
                output,
                fps: 10,
                loudness: -16.0,
                writer);

            Assert.Equal(0, code);
            Assert.True(File.Exists(output));
            Assert.Contains("streams=video:1,audio:1", writer.ToString(), StringComparison.Ordinal);
            Assert.True(
                File.Exists(Path.ChangeExtension(output, ".srt")),
                "The renderer should write a sidecar SRT.");
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    [Fact]
    public async Task Renderer_frame_count_matches_the_declared_total_for_two_clips()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-python-frames-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            Directory.CreateDirectory(Path.Combine(root, "stills"));
            await File.WriteAllBytesAsync(
                Path.Combine(root, "stills", "still.png"), OnePixelPng());
            var timelinePath = Path.Combine(root, "timeline.json");
            await File.WriteAllTextAsync(timelinePath, JsonSerializer.Serialize(new
            {
                version = 1,
                scenePlanHash = new string('a', 64),
                shotPlanHash = new string('b', 64),
                fps = 30,
                width = 320,
                height = 180,
                durationSeconds = 6.0,
                frameCount = 180,
                loudnessLufs = -16.0,
                video = new[]
                {
                    new
                    {
                        shotId = "shot-scene-01-01",
                        sceneId = "scene-01",
                        assetId = "media-1",
                        path = "stills/still.png",
                        startSeconds = 0.0,
                        durationSeconds = 3.433,
                        cameraMove = "static",
                        fadeIn = false,
                        fadeOut = false,
                    },
                    new
                    {
                        shotId = "shot-scene-01-02",
                        sceneId = "scene-01",
                        assetId = "media-2",
                        path = "stills/still.png",
                        startSeconds = 3.433,
                        durationSeconds = 2.567,
                        cameraMove = "static",
                        fadeIn = false,
                        fadeOut = false,
                    },
                },
                dialogue = Array.Empty<object>(),
                music = Array.Empty<object>(),
                effects = Array.Empty<object>(),
                subtitles = Array.Empty<object>(),
            }));

            var result = await new PythonEpisodeRenderer().RenderAsync(
                timelinePath, root, Path.Combine(root, "episode.mp4"));

            Assert.Equal(180, result.Frames);
            Assert.Equal(1, result.VideoStreams);
            Assert.Equal(1, result.AudioStreams);
            Assert.InRange(result.DurationSeconds, 5.9, 6.1);
        }
        finally
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private static async Task<int[]> ReadProcessIdsAsync(string path)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(30);
        while (DateTime.UtcNow < deadline)
        {
            if (File.Exists(path))
            {
                string[] lines;
                try
                {
                    lines = await File.ReadAllLinesAsync(path);
                }
                catch (IOException)
                {
                    lines = Array.Empty<string>();
                }

                if (lines.Length == 3
                    && lines[2] == "ready"
                    && lines[0..2].All(line => int.TryParse(line, out _)))
                {
                    return lines[0..2].Select(int.Parse).ToArray();
                }
            }

            await Task.Delay(50);
        }

        throw new TimeoutException("The fake renderer did not report its process ids.");
    }

    private static async Task<bool> WaitUntilStoppedAsync(int pid)
    {
        var deadline = DateTime.UtcNow + TimeSpan.FromSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            if (!IsRunning(pid))
            {
                return true;
            }

            await Task.Delay(50);
        }

        return false;
    }

    private static bool IsRunning(int pid)
    {
        try
        {
            using var process = Process.GetProcessById(pid);
            return !process.HasExited;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    private sealed record AssemblyScene(string SceneId, ArtifactRef Ref, string ContentHash);

    private sealed record AssemblyProject(
        SqliteProjectStore Projects,
        ProjectWorkspace Workspace,
        StoredEpisodeOutline Approved,
        EpisodeScenePlan Plan,
        IReadOnlyList<AssemblyScene> SceneRefs);

    /// <summary>Builds an approved, generated project with a shot plan and stills.</summary>
    private static async Task<AssemblyProject> BuildAssemblyProjectAsync(string root)
    {
        var clock = new FixedTimeProvider(SampleData.Now);
        var projects = new SqliteProjectStore(
            new ProjectStoreOptions { Directory = root }, clock);
        _ = await projects.CreateAsync("demo", "Demo");
        var workspace = await new ProjectWorkspaceResolver(projects)
            .ResolveAsync("demo", null, forWriting: true);
        var drafts = new DraftStore(
            new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
        var outline = new EpisodeOutline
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
                            "scene-01",
                            "Mara takes the call.",
                            new[] { "The switchboard hums." },
                            new[] { "mara" },
                            new[] { "dispatch" },
                            Array.Empty<string>(),
                            Array.Empty<string>()),
                    }),
            },
        };
        var saved = await drafts.SaveOutlineStageAsync(
            SampleData.BriefWithoutLength(),
            outline,
            OutlineReview.Draft,
            GenerationStageProvenance.ForDeterministic(
                GenerationStageKind.Outline,
                EpisodePromptBuilder.OutlineVersion,
                ArtifactContentHash.OfText(outline.RenderMarkdown()),
                SampleData.Now,
                new[] { ArtifactTypes.Outline }),
            workspace.DraftScope(),
            new[] { "mara" },
            new[] { "dispatch" },
            Array.Empty<string>());
        var approved = await drafts.ApproveOutlineAsync(Path.GetFileName(saved.Directory), "reviewer", null);
        var plan = EpisodeScenePlanBuilder.Create(
            approved.Outline,
            approved.Brief,
            new HashSet<string>(new[] { "mara" }, StringComparer.Ordinal),
            new HashSet<string>(new[] { "dispatch" }, StringComparer.Ordinal),
            new HashSet<string>(StringComparer.Ordinal));
        await drafts.SaveScenePlanAsync(
            approved,
            plan,
            GenerationStageProvenance.ForDeterministic(
                GenerationStageKind.ScenePlan,
                EpisodePromptBuilder.ScenePlanVersion,
                ArtifactContentHash.OfText(plan.RenderMarkdown()),
                SampleData.Now,
                new[] { ArtifactTypes.ScenePlan }));

        var artifacts = new ArtifactGraphRepository(
            new ProjectDatabase(workspace.Project.Directory));
        var recorder = new EpisodeArtifactRecorder(artifacts, clock);
        await recorder.RecordPlanAsync("demo", workspace.DraftScope(), approved, plan);
        var sceneRefs = new List<AssemblyScene>();
        foreach (var scene in plan.Scenes)
        {
            await drafts.SaveSceneAsync(
                approved,
                scene,
                SampleData.Draft(approved.Brief) with
                {
                    Text = "mara: We should go.",
                    PromptHash = ArtifactContentHash.OfText("mara: We should go."),
                },
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.SceneGeneration,
                    EpisodePromptBuilder.SceneVersion,
                    ArtifactContentHash.OfText("mara: We should go."),
                    SampleData.Now,
                    new[] { ArtifactTypes.Scene }));
            var sceneRef = await recorder.RecordSceneAsync(
                "demo",
                workspace.DraftScope(),
                approved,
                plan,
                scene,
                "mara: We should go.");
            sceneRefs.Add(new AssemblyScene(
                scene.Id,
                sceneRef,
                ArtifactContentHash.OfText("mara: We should go.")));
        }

        var style = new ProjectStyleBible
        {
            VisualStyle = "grounded drama",
            Palette = "amber and teal",
            Era = "1990s",
            AspectRatio = "16:9",
        };
        var shots = ShotPlanBuilder.Create(plan, style);
        await new ShotPlanStore().SaveAsync(approved.Directory, shots);

        var directory = workspace.Project.Directory;
        var media = new MediaArtifactStore(clock);
        foreach (var shot in shots.Shots)
        {
            var stored = await media.WriteAssetAsync(
                directory,
                new GeneratedMediaAsset
                {
                    ArtifactType = ArtifactTypes.Image,
                    MediaType = "image/png",
                    FileName = "still.png",
                    Content = OnePixelPng(),
                    Width = 1,
                    Height = 1,
                });
            await media.WriteResultAsync(
                directory,
                new MediaResultRecord
                {
                    Status = MediaResultStatus.Succeeded,
                    Modality = "image",
                    RequestId = $"media-{shot.Id}",
                    Assets = new[] { stored.Asset },
                    Provenance = new MediaProvenanceRecord
                    {
                        EngineId = "fake-image",
                        EngineVersion = "1.0.0",
                        ModelId = "storyforge-fake-image-v1",
                        Licence = "CC0-1.0",
                        Execution = "local",
                        Seed = 1,
                        Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
                        {
                            ["shot_id"] = shot.Id,
                        },
                        Inputs = Array.Empty<MediaInputRecord>(),
                        StartedAt = SampleData.Now,
                        CompletedAt = SampleData.Now,
                    },
                    CreatedAt = SampleData.Now,
                    ContractVersion = "1.0.0",
                });
        }

        return new AssemblyProject(projects, workspace, approved, plan, sceneRefs);
    }

    [Fact]
    public async Task Assemble_command_renders_a_copied_project_with_music_and_effects()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-assemble-copy-{Guid.NewGuid():N}");
        var moved = Path.Combine(
            Path.GetTempPath(), $"storyforge-assemble-copy-moved-{Guid.NewGuid():N}");
        Directory.CreateDirectory(root);
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var project = await BuildAssemblyProjectAsync(root);
            var approved = project.Approved;
            var directory = project.Workspace.Project.Directory;
            var scope = Path.GetFileName(approved.Directory);

            await WriteVoiceManifestAsync(directory);

            // Music: the real runner writes the WAV under media/ and stores the
            // project-relative path in the cue results.
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(AudioResult(request)),
            };
            var projectMedia = new ProjectMediaRunner(client, directory, clock);
            var sheet = CueSheetBuilder.Create(project.Plan);
            await new MusicCueStore(directory, scope).SaveSheetAsync(sheet);
            var musicResult = await new ProjectMusicRunner(projectMedia, directory, scope)
                .RunAsync(
                    sheet,
                    project.SceneRefs.ToDictionary(
                        scene => scene.SceneId,
                        scene => new MusicSceneInput(
                            scene.SceneId, scene.Ref, scene.ContentHash),
                        StringComparer.Ordinal),
                    null,
                    null,
                    true,
                    "fake-music");
            Assert.Empty(musicResult.Cues.Where(cue => cue.Status != "rendered"));

            // Sound effects: the real runner generates one effect and copies one
            // library effect, writing both under media/ with project-relative paths.
            var manifestStore = new SfxManifestStore(directory);
            var library = new SoundEffectAsset
            {
                Id = "wind",
                Source = "Test library",
                Licence = "CC0-1.0",
                Attribution = "Test library",
                Path = "wind.wav",
                DurationSeconds = 1.0,
            };
            var libraryPath = manifestStore.ResolveLibraryPath(library);
            Directory.CreateDirectory(Path.GetDirectoryName(libraryPath)!);
            await File.WriteAllBytesAsync(libraryPath, WavBytes(1.0));
            var manifest = await manifestStore.SaveAsync(new[] { library });
            var sfxPlan = new SfxPlan
            {
                ScenePlanHash = CueSheetBuilder.ScenePlanHash(project.Plan),
                ManifestHash = manifest.Hash,
                Placements = new[]
                {
                    new SfxPlacement
                    {
                        Id = "sfx-scene-01-01",
                        SceneId = "scene-01",
                        EffectId = "door",
                        TimeSeconds = 0.0,
                        GainDb = -6.0,
                        Pan = 0.0,
                        DurationSeconds = 1.0,
                    },
                    new SfxPlacement
                    {
                        Id = "sfx-scene-01-02",
                        SceneId = "scene-01",
                        EffectId = "wind",
                        TimeSeconds = 0.5,
                        GainDb = -12.0,
                        Pan = 0.2,
                    },
                },
                ScenesWithoutEffects = Array.Empty<string>(),
            };
            await new SfxPlacementStore(directory, scope).SavePlanAsync(sfxPlan);
            var sfxResult = await new ProjectSfxRunner(
                    projectMedia, directory, "demo", scope, clock)
                .RunAsync(
                    sfxPlan,
                    manifest,
                    DistributionProfile.Personal,
                    project.SceneRefs.ToDictionary(
                        scene => scene.SceneId,
                        scene => new SfxSceneInput(
                            scene.SceneId, scene.Ref, scene.ContentHash),
                        StringComparer.Ordinal),
                    null,
                    null,
                    true,
                    "fake-sfx");
            Assert.Equal(0, sfxResult.ExitCode);
            Assert.All(sfxResult.Outcomes, outcome => Assert.Equal("placed", outcome.Status));

            // The moved copy must assemble with no edit to the stored paths. The old
            // root is deleted first, so only a relative path can still resolve.
            CopyDirectory(root, moved);
            Directory.Delete(root, recursive: true);
            var movedProjects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = moved }, clock);
            var movedWorkspace = await new ProjectWorkspaceResolver(movedProjects)
                .ResolveAsync("demo", null, forWriting: true);
            var movedDirectory = movedWorkspace.Project.Directory;
            Assert.NotEqual(directory, movedDirectory);
            var music = await new MusicCueStore(movedDirectory, scope)
                .LoadResultsAsync(sheet.Hash());
            Assert.StartsWith("media/", Assert.Single(music.Cues).Path);
            var effects = await new SfxPlacementStore(movedDirectory, scope)
                .LoadResultsAsync(sfxPlan.Hash());
            Assert.Equal(2, effects.Results.Count);
            Assert.All(effects.Results, item => Assert.StartsWith("media/", item.Path));
            var output = Path.Combine(moved, "episode.mp4");
            var writer = new StringWriter();
            var command = new AssemblyCommand(
                new ProjectWorkspaceResolver(movedProjects),
                new PythonEpisodeRenderer(),
                clock);

            var code = await command.RenderAsync(
                "demo",
                null,
                scope,
                output,
                fps: 10,
                loudness: -16.0,
                writer);

            Assert.Equal(0, code);
            Assert.True(File.Exists(output));
            var summary = writer.ToString();
            Assert.Contains("streams=video:1,audio:1", summary, StringComparison.Ordinal);
            Assert.Contains("music:1", summary, StringComparison.Ordinal);
            Assert.Contains("effects:2", summary, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }

            if (Directory.Exists(moved))
            {
                Directory.Delete(moved, recursive: true);
            }
        }
    }

    private static async Task WriteVoiceManifestAsync(string directory)
    {
        var voicePath = Path.Combine(directory, "voice", "line.wav");
        Directory.CreateDirectory(Path.GetDirectoryName(voicePath)!);
        WriteWav(voicePath, 1.0);
        var bytes = await File.ReadAllBytesAsync(voicePath);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        await new VoiceManifestStore(directory).SaveAsync(
            new[]
            {
                new VoiceAssetRecord
                {
                    CacheKey = "cache-line",
                    Engine = "fake-speech",
                    VoiceId = "fake-voice",
                    Rate = 1.0,
                    Pitch = 1.0,
                    LoudnessDbfs = -16.0,
                    MediaId = "voice-media",
                    Path = "voice/line.wav",
                    ContentHash = hash,
                    ByteLength = bytes.Length,
                    DurationSeconds = 1.0,
                },
            },
            new[]
            {
                new VoiceLineRecord
                {
                    EpisodeId = string.Empty,
                    LineId = "scene-01:line-01",
                    SceneId = "scene-01",
                    CharacterId = "mara",
                    Text = "We should go.",
                    Engine = "fake-speech",
                    VoiceId = "fake-voice",
                    Rate = 1.0,
                    Pitch = 1.0,
                    LoudnessDbfs = -16.0,
                    CacheKey = "cache-line",
                    MediaId = "voice-media",
                    Path = "voice/line.wav",
                    ContentHash = hash,
                    ByteLength = bytes.Length,
                    DurationSeconds = 1.0,
                },
            });
    }

    private static MediaGenerationResult AudioResult(MediaGenerationRequest request)
    {
        var seconds = request.DurationSeconds ?? 1.0;
        return new MediaGenerationResult
        {
            RequestId = $"req_{Guid.NewGuid():N}",
            Status = MediaGenerationStatus.Succeeded,
            Modality = request.Modality,
            Artifacts = new[]
            {
                new GeneratedMediaAsset
                {
                    ArtifactType = ArtifactTypes.Audio,
                    MediaType = "audio/wav",
                    FileName = "audio.wav",
                    Content = WavBytes(seconds),
                    DurationSeconds = seconds,
                },
            },
            Provenance = new MediaGenerationProvenance
            {
                EngineId = "fake-audio",
                EngineVersion = "1.0.0",
                ModelId = "storyforge-fake-audio-v1",
                Licence = "CC0-1.0",
                Execution = MediaExecution.Local,
                Seed = request.Seed,
                Parameters = request.Parameters,
                Inputs = request.Inputs,
                StartedAt = SampleData.Now,
                CompletedAt = SampleData.Now.AddSeconds(1),
            },
            CreatedAt = SampleData.Now.AddSeconds(1),
            ContractVersion = "1.0.0",
        };
    }

    private static void CopyDirectory(string source, string destination)
    {
        foreach (var file in Directory.GetFiles(source, "*", SearchOption.AllDirectories))
        {
            var target = Path.Combine(destination, Path.GetRelativePath(source, file));
            Directory.CreateDirectory(Path.GetDirectoryName(target)!);
            File.Copy(file, target);
        }
    }

    private static byte[] WavBytes(double seconds)
    {
        const int rate = 48_000;
        var frames = (int)(rate * seconds);
        using var stream = new MemoryStream();
        using (var writer = new BinaryWriter(stream, System.Text.Encoding.UTF8, leaveOpen: true))
        {
            writer.Write("RIFF"u8.ToArray());
            writer.Write(36 + frames * 2);
            writer.Write("WAVEfmt "u8.ToArray());
            writer.Write(16);
            writer.Write((short)1);
            writer.Write((short)1);
            writer.Write(rate);
            writer.Write(rate * 2);
            writer.Write((short)2);
            writer.Write((short)16);
            writer.Write("data"u8.ToArray());
            writer.Write(frames * 2);
            for (var index = 0; index < frames; index++)
            {
                var sample = (short)(0.2 * short.MaxValue * Math.Sin(2 * Math.PI * 300 * index / rate));
                writer.Write(sample);
            }
        }

        return stream.ToArray();
    }

    private static byte[] OnePixelPng() => Convert.FromBase64String(
        "iVBORw0KGgoAAAANSUhEUgAAAAEAAAABCAYAAAAfFcSJAAAADUlEQVR42mP8z8BQDwAEhQGAhKmMIQAAAABJRU5ErkJggg==");

    private static void WriteWav(string path, double seconds) =>
        File.WriteAllBytes(path, WavBytes(seconds));
}
