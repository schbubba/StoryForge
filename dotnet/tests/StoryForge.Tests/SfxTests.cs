using System.Text;
using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Sfx;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class SfxPlanTests
{
    [Fact]
    public void Golden_placements_are_ordered_and_deterministic()
    {
        var manifest = SfxManifestStore.Hash(Array.Empty<SoundEffectAsset>());
        var plan = SfxPlanBuilder.Create(ScenePlan(), manifest);

        Assert.Equal(2, plan.Placements.Count);
        Assert.Equal("sfx-scene-01-01", plan.Placements[0].Id);
        Assert.Equal("door", plan.Placements[0].EffectId);
        Assert.Equal(1.5, plan.Placements[0].TimeSeconds);
        Assert.Equal(-6.0, plan.Placements[0].GainDb);
        Assert.Equal(0.2, plan.Placements[0].Pan);
        Assert.Equal("sfx-scene-01-02", plan.Placements[1].Id);
        Assert.Equal("wind", plan.Placements[1].EffectId);
        Assert.Equal(3.0, plan.Placements[1].TimeSeconds);
        Assert.Equal(new[] { "scene-02" }, plan.ScenesWithoutEffects);

        var again = SfxPlanBuilder.Create(ScenePlan(), manifest);
        Assert.Equal(plan.CanonicalText(), again.CanonicalText());
        Assert.Equal(plan.Hash(), again.Hash());
    }

    [Fact]
    public void A_marker_outside_its_scene_is_rejected()
    {
        var plan = ScenePlan() with
        {
            Scenes = new[]
            {
                ScenePlan().Scenes[1] with
                {
                    Beats = new[] { "{sfx:door at 30}" },
                    TargetWords = 50,
                },
            },
        };

        var error = Assert.Throws<InvalidDataException>(() =>
            SfxPlanBuilder.Create(plan, new string('a', 64)));
        Assert.Contains("outside", error.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("{sfx:door gain=abc}")]
    [InlineData("{sfx:door at 1 extra}")]
    [InlineData("{sfx:door at}")]
    [InlineData("{sfx:door")]
    [InlineData("{sfx:}")]
    public void A_malformed_marker_fails_closed(string marker)
    {
        var plan = ScenePlan() with
        {
            Scenes = new[]
            {
                ScenePlan().Scenes[0] with
                {
                    Objective = marker,
                    Beats = Array.Empty<string>(),
                },
            },
        };

        var error = Assert.Throws<InvalidDataException>(() =>
            SfxPlanBuilder.Create(plan, new string('a', 64)));
        Assert.Contains("scene-01", error.Message, StringComparison.Ordinal);
        Assert.Contains("malformed", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_negative_marker_time_is_rejected_naming_its_scene()
    {
        var plan = ScenePlan() with
        {
            Scenes = new[]
            {
                ScenePlan().Scenes[0] with
                {
                    Objective = "{sfx:door at -1}",
                    Beats = Array.Empty<string>(),
                },
            },
        };

        var error = Assert.Throws<InvalidDataException>(() =>
            SfxPlanBuilder.Create(plan, new string('a', 64)));
        Assert.Contains("scene-01", error.Message, StringComparison.Ordinal);
        Assert.Contains("outside", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void A_scene_without_a_marker_gets_no_effect()
    {
        var plan = SfxPlanBuilder.Create(ScenePlan(), new string('a', 64));

        Assert.DoesNotContain(plan.Placements, placement => placement.SceneId == "scene-02");
        Assert.Contains("scene-02", plan.ScenesWithoutEffects);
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
                "A tense warning. {sfx:door at 1.5 gain=-6 pan=0.2}",
                new[] { "{sfx:wind at 3}" },
                Array.Empty<string>(),
                300),
            new EpisodeScenePlanEntry(
                "scene-02",
                2,
                "street",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "They walk home.",
                new[] { "the street is quiet" },
                Array.Empty<string>(),
                50),
        },
        "outline-hash",
        Array.Empty<string>(),
        350);
}

public sealed class SfxLicenceTests
{
    [Fact]
    public void A_commercial_profile_rejects_a_non_commercial_asset_and_names_it()
    {
        var asset = Asset("door", "CC-BY-NC-4.0");

        var error = Assert.Throws<InvalidDataException>(() =>
            LicencePolicy.EnsureAllowed(asset, DistributionProfile.Commercial));
        Assert.Contains("door", error.Message, StringComparison.Ordinal);
        Assert.Contains("CC-BY-NC-4.0", error.Message, StringComparison.Ordinal);
        LicencePolicy.EnsureAllowed(asset, DistributionProfile.Personal);
    }

    [Theory]
    [InlineData("CC0-1.0")]
    [InlineData("CC0 1.0")]
    [InlineData("public domain")]
    [InlineData("CC-BY-1.0")]
    [InlineData("CC-BY-4.0")]
    [InlineData("CC BY 4.0")]
    [InlineData("CC-BY-SA-1.0")]
    [InlineData("CC-BY-SA-4.0")]
    [InlineData("unlicense")]
    [InlineData("royalty-free")]
    [InlineData("commercial")]
    public void A_known_commercial_licence_is_allowed(string licence)
    {
        LicencePolicy.EnsureAllowed(Asset("door", licence), DistributionProfile.Commercial);
    }

    [Theory]
    [InlineData("All rights reserved")]
    [InlineData("proprietary")]
    [InlineData("evaluation-only")]
    [InlineData("CC-BY-4.O")]
    [InlineData("CC BY")]
    [InlineData("CC BY-SA")]
    public void An_unrecognised_licence_is_refused_for_commercial_use(string licence)
    {
        var asset = Asset("door", licence);

        var error = Assert.Throws<InvalidDataException>(() =>
            LicencePolicy.EnsureAllowed(asset, DistributionProfile.Commercial));

        Assert.Contains("door", error.Message, StringComparison.Ordinal);
        Assert.Contains(licence, error.Message, StringComparison.Ordinal);
        Assert.Contains(
            "does not permit commercial distribution",
            error.Message,
            StringComparison.Ordinal);
        LicencePolicy.EnsureAllowed(asset, DistributionProfile.Personal);
    }

    [Fact]
    public async Task Manifest_entries_need_a_source_and_a_licence()
    {
        var root = NewRoot();
        try
        {
            var store = new SfxManifestStore(root);
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(new[]
            {
                Asset("door", "CC-BY-4.0") with { Source = " " },
            }));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(new[]
            {
                Asset("door", "CC-BY-4.0") with { Licence = string.Empty },
            }));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_licence_that_requires_credit_needs_attribution()
    {
        var root = NewRoot();
        try
        {
            var store = new SfxManifestStore(root);
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                store.SaveAsync(new[]
                {
                    Asset("door", "CC-BY-4.0") with { Attribution = " " },
                }));
            Assert.Contains("door", error.Message, StringComparison.Ordinal);
            Assert.Contains("CC-BY-4.0", error.Message, StringComparison.Ordinal);

            // A public-domain dedication needs no credit at all.
            await store.SaveAsync(new[]
            {
                Asset("wind", "CC0-1.0") with { Attribution = string.Empty },
            });
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static SoundEffectAsset Asset(string id, string licence) => new()
    {
        Id = id,
        Source = "Test library",
        Licence = licence,
        Attribution = "Test library",
        Path = $"{id}.wav",
        DurationSeconds = 1.0,
    };

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-sfx-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class SfxRunnerTests
{
    [Fact]
    public async Task A_library_effect_is_copied_and_linked_to_its_scene()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var graphStore = GraphStore(workspace);
            await RecordScenesAsync(graphStore, ScenePlan());
            var manifest = await ManifestAsync(
                workspace,
                Asset("door", "CC-BY-4.0"),
                Asset("wind", "CC0-1.0"));
            var plan = SfxPlanBuilder.Create(ScenePlan(), manifest.Hash);
            await new SfxPlacementStore(workspace.Project.Directory, "record-1")
                .SavePlanAsync(plan);

            var result = await Runner(workspace, Client())
                .RunAsync(
                    plan,
                    manifest,
                    DistributionProfile.Commercial,
                    SceneInputs(),
                    "episode-1",
                    null,
                    true,
                    null);

            Assert.All(result.Outcomes, outcome => Assert.Equal("placed", outcome.Status));
            var placed = result.Outcomes.Single(item => item.EffectId == "door").Record!;
            Assert.StartsWith("media/", placed.Path);
            Assert.True(File.Exists(MediaArtifactStore.ResolvePath(
                workspace.Project.Directory, placed.Path!)));
            Assert.Equal("CC-BY-4.0", placed.Licence);
            Assert.Equal("library", placed.Engine);

            var snapshot = await graphStore.LoadSnapshotAsync();
            var node = Assert.Single(
                snapshot.Graph.Nodes,
                candidate => candidate.RecordId == "sfx-scene-01-01");
            var input = Assert.Single(snapshot.Graph.Inputs(node.Ref));
            Assert.Equal("episode-1:scene-1", input.Parent.ArtifactId);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_missing_effect_is_reported_with_its_cue_and_does_not_block_others()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            await RecordScenesAsync(GraphStore(workspace), ScenePlan());
            var manifest = await ManifestAsync(workspace, Asset("door", "CC-BY-4.0"));
            var plan = SfxPlanBuilder.Create(ScenePlan(), manifest.Hash);

            var result = await Runner(workspace, Client())
                .RunAsync(
                    plan,
                    manifest,
                    DistributionProfile.Personal,
                    SceneInputs(),
                    "episode-1",
                    null,
                    true,
                    null);

            var missing = result.Outcomes.Single(item => item.EffectId == "wind");
            Assert.Equal("invalid", missing.Status);
            Assert.Contains("sfx-scene-01-02", missing.Error, StringComparison.Ordinal);
            Assert.Equal("placed", result.Outcomes.Single(item => item.EffectId == "door").Status);
            Assert.Equal(3, result.ExitCode);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_non_commercial_effect_fails_a_commercial_render_without_copying()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            await RecordScenesAsync(GraphStore(workspace), ScenePlan());
            var manifest = await ManifestAsync(workspace, Asset("door", "CC-BY-NC-4.0"));
            var plan = SfxPlanBuilder.Create(ScenePlan(), manifest.Hash);

            var result = await Runner(workspace, Client())
                .RunAsync(
                    plan,
                    manifest,
                    DistributionProfile.Commercial,
                    SceneInputs(),
                    "episode-1",
                    null,
                    true,
                    null);

            var rejected = result.Outcomes.Single(item => item.EffectId == "door");
            Assert.Equal("invalid", rejected.Status);
            Assert.Contains("CC-BY-NC-4.0", rejected.Error, StringComparison.Ordinal);
            Assert.Contains("door", rejected.Error, StringComparison.Ordinal);
            Assert.False(Directory.Exists(Path.Combine(workspace.Project.Directory, "media")));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_generative_fallback_runs_only_when_explicitly_requested()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            await RecordScenesAsync(GraphStore(workspace), ScenePlan());
            var manifest = await ManifestAsync(workspace, Array.Empty<SoundEffectAsset>());
            var plan = SfxPlanBuilder.Create(ScenePlan(), manifest.Hash);
            var calls = 0;
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) =>
                {
                    calls++;
                    return Task.FromResult(Success(request));
                },
            };

            var implicitRun = await Runner(workspace, client)
                .RunAsync(
                    plan,
                    manifest,
                    DistributionProfile.Personal,
                    SceneInputs(),
                    "episode-1",
                    null,
                    true,
                    null);
            Assert.Equal(0, calls);
            Assert.All(implicitRun.Outcomes, outcome => Assert.Equal("invalid", outcome.Status));

            var explicitRun = await Runner(workspace, client)
                .RunAsync(
                    plan,
                    manifest,
                    DistributionProfile.Personal,
                    SceneInputs(),
                    "episode-1",
                    null,
                    true,
                    "fake-sound-effect");
            Assert.Equal(2, calls);
            Assert.All(explicitRun.Outcomes, outcome => Assert.Equal("placed", outcome.Status));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_generated_effect_uses_the_marker_duration()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            await RecordScenesAsync(GraphStore(workspace), ScenePlan());
            var manifest = await ManifestAsync(workspace, Array.Empty<SoundEffectAsset>());
            var plan = SfxPlanBuilder.Create(
                ScenePlan() with
                {
                    Scenes = new[]
                    {
                        ScenePlan().Scenes[0] with
                        {
                            Objective = "{sfx:rumble at 1 duration=3.5}",
                            Beats = Array.Empty<string>(),
                        },
                        ScenePlan().Scenes[1],
                    },
                },
                manifest.Hash);
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(Success(request)),
            };

            var result = await Runner(workspace, client)
                .RunAsync(
                    plan,
                    manifest,
                    DistributionProfile.Personal,
                    SceneInputs(),
                    "episode-1",
                    null,
                    true,
                    "fake-sound-effect");

            Assert.Equal("placed", Assert.Single(result.Outcomes).Status);
            Assert.Equal(3.5, client.LastMediaRequest!.DurationSeconds);
            Assert.Equal(
                "3.5", client.LastMediaRequest.Parameters["duration_seconds"]);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Credits_list_only_attributed_effects_actually_used()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            var graphStore = GraphStore(workspace);
            await RecordScenesAsync(graphStore, ScenePlan());
            var manifest = await ManifestAsync(
                workspace,
                Asset("door", "CC-BY-4.0"),
                Asset("wind", "CC0-1.0"));
            var plan = SfxPlanBuilder.Create(ScenePlan(), manifest.Hash);
            await new SfxPlacementStore(workspace.Project.Directory, "record-1")
                .SavePlanAsync(plan);

            var result = await Runner(workspace, Client())
                .RunAsync(
                    plan,
                    manifest,
                    DistributionProfile.Commercial,
                    SceneInputs(),
                    "episode-1",
                    null,
                    true,
                    null);
            Assert.Equal(0, result.ExitCode);

            var credits = await new SfxPlacementStore(
                    workspace.Project.Directory, "record-1")
                .LoadResultsAsync(plan.Hash());
            var text = SfxCredits.Render(credits.Results);
            Assert.Contains("door", text, StringComparison.Ordinal);
            Assert.Contains("CC-BY-4.0", text, StringComparison.Ordinal);
            Assert.DoesNotContain("wind", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_generated_effect_with_attribution_is_listed_in_credits()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            await RecordScenesAsync(GraphStore(workspace), ScenePlan());
            var manifest = await ManifestAsync(workspace, Array.Empty<SoundEffectAsset>());
            var plan = SfxPlanBuilder.Create(
                ScenePlan() with
                {
                    Scenes = new[]
                    {
                        ScenePlan().Scenes[0] with
                        {
                            Objective = "{sfx:rumble at 1 duration=3.5}",
                            Beats = Array.Empty<string>(),
                        },
                    },
                },
                manifest.Hash);
            var client = new FakeInferenceClient
            {
                MediaHandler = (request, _) => Task.FromResult(Success(
                    request,
                    licence: "CC-BY-4.0",
                    attribution: "Rumble by Fake Engine")),
            };

            var result = await Runner(workspace, client)
                .RunAsync(
                    plan,
                    manifest,
                    DistributionProfile.Commercial,
                    SceneInputs(),
                    "episode-1",
                    null,
                    true,
                    "fake-sound-effect");

            Assert.Equal("placed", Assert.Single(result.Outcomes).Status);
            Assert.Null(result.CreditError);
            var credits = await File.ReadAllTextAsync(Path.Combine(
                workspace.Project.Directory, "sfx", "record-1", "credits.md"));
            Assert.Contains("rumble", credits, StringComparison.Ordinal);
            Assert.Contains("Rumble by Fake Engine", credits, StringComparison.Ordinal);
            Assert.Contains("CC-BY-4.0", credits, StringComparison.Ordinal);
            Assert.DoesNotContain(
                "credits.md.tmp-",
                string.Join("\n", Directory.GetFiles(
                    Path.Combine(workspace.Project.Directory, "sfx", "record-1"))),
                StringComparison.Ordinal);
            var stored = await new SfxPlacementStore(
                    workspace.Project.Directory, "record-1")
                .LoadResultsAsync(plan.Hash());
            var fromResults = SfxCredits.Render(stored.Results);
            Assert.Contains("rumble", fromResults, StringComparison.Ordinal);
            Assert.Contains("Rumble by Fake Engine", fromResults, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void Credits_never_drop_a_placed_effect_that_needs_attribution()
    {
        var placed = new SfxResultRecord
        {
            PlacementId = "sfx-scene-01-01",
            EffectId = "rumble",
            SceneId = "scene-01",
            Status = "placed",
            PlanHash = "plan-hash",
            Licence = "CC-BY-4.0",
            Attribution = string.Empty,
        };

        var error = Assert.Throws<InvalidDataException>(
            () => SfxCredits.Render(new[] { placed }));

        Assert.Contains("rumble", error.Message, StringComparison.Ordinal);
        Assert.Contains("CC-BY-4.0", error.Message, StringComparison.Ordinal);
        Assert.Contains("attribution", error.Message, StringComparison.Ordinal);

        var unlicensed = Assert.Throws<InvalidDataException>(() => SfxCredits.Render(
            new[] { placed with { Licence = null } }));
        Assert.Contains("no recorded licence", unlicensed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task A_failed_credits_write_keeps_placed_results_and_reports_it()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            await RecordScenesAsync(GraphStore(workspace), ScenePlan());
            var manifest = await ManifestAsync(
                workspace,
                Asset("door", "CC-BY-4.0"),
                Asset("wind", "CC0-1.0"));
            var plan = SfxPlanBuilder.Create(ScenePlan(), manifest.Hash);
            var directory = Path.Combine(
                workspace.Project.Directory, "sfx", "record-1");
            Directory.CreateDirectory(Path.Combine(directory, "credits.md"));

            var result = await Runner(workspace, Client())
                .RunAsync(
                    plan,
                    manifest,
                    DistributionProfile.Commercial,
                    SceneInputs(),
                    "episode-1",
                    null,
                    true,
                    null);

            Assert.All(
                result.Outcomes,
                outcome => Assert.Equal("placed", outcome.Status));
            Assert.Equal(0, result.ExitCode);
            Assert.False(string.IsNullOrWhiteSpace(result.CreditError));
            var stored = await new SfxPlacementStore(directory, "record-1")
                .LoadResultsAsync(plan.Hash());
            Assert.All(stored.Results, record => Assert.Equal("placed", record.Status));
            Assert.DoesNotContain(
                "credits.md.tmp-",
                string.Join("\n", Directory.GetFiles(directory)),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Two_episodes_keep_separate_placements_and_results()
    {
        var root = NewRoot();
        try
        {
            var workspace = await CreateProjectAsync(root);
            await RecordScenesAsync(GraphStore(workspace), ScenePlan());
            var manifest = await ManifestAsync(workspace, Asset("door", "CC-BY-4.0"));
            var plan = SfxPlanBuilder.Create(ScenePlan(), manifest.Hash);
            var directory = workspace.Project.Directory;

            await Runner(workspace, Client(), "record-1")
                .RunAsync(
                    plan, manifest, DistributionProfile.Personal, SceneInputs(),
                    "episode-1", null, true, null);
            await Runner(workspace, Client(), "record-2")
                .RunAsync(
                    plan, manifest, DistributionProfile.Personal, SceneInputs(),
                    "episode-2", null, true, null);

            var first = await new SfxPlacementStore(directory, "record-1")
                .LoadResultsAsync(plan.Hash());
            var second = await new SfxPlacementStore(directory, "record-2")
                .LoadResultsAsync(plan.Hash());
            Assert.NotEmpty(first.Results);
            Assert.NotEmpty(second.Results);
            Assert.NotEqual(first.Results[0].Path, second.Results[0].Path);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task The_manifest_round_trips_and_rejects_a_tampered_hash()
    {
        var root = NewRoot();
        try
        {
            var store = new SfxManifestStore(root);
            var saved = await store.SaveAsync(new[] { Asset("door", "CC-BY-4.0") });
            Assert.Equal(saved.Hash, (await store.LoadAsync()).Hash);

            var json = await File.ReadAllTextAsync(store.ManifestPath);
            await File.WriteAllTextAsync(
                store.ManifestPath, json.Replace(saved.Hash, new string('0', 64)));
            await Assert.ThrowsAsync<InvalidDataException>(() => store.LoadAsync());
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
            SfxAction.Help,
            SfxCommandArguments.Parse(new[]
            {
                "sfx", "render", "--project", "demo", "--outline", "record-1",
            }).Action);
        Assert.Equal(
            SfxAction.Help,
            SfxCommandArguments.Parse(new[]
            {
                "sfx", "render", "--project", "demo", "--outline", "record-1",
                "--all", "--cue", "sfx-scene-01-01",
            }).Action);
        var parsed = SfxCommandArguments.Parse(new[]
        {
            "sfx", "render", "--project", "demo", "--outline", "record-1",
            "--all", "--profile", "commercial",
        });
        Assert.Equal(SfxAction.Render, parsed.Action);
        Assert.Equal(DistributionProfile.Commercial, parsed.Profile);
    }

    [Fact]
    public void Add_requires_the_manifest_fields()
    {
        Assert.Equal(
            SfxAction.Help,
            SfxCommandArguments.Parse(new[]
            {
                "sfx", "add", "--project", "demo", "--id", "door",
            }).Action);
        var parsed = SfxCommandArguments.Parse(new[]
        {
            "sfx", "add", "--project", "demo", "--id", "door", "--source", "library",
            "--licence", "CC-BY-4.0", "--path", "door.wav", "--tags", "impact,door",
            "--duration", "1.25",
        });
        Assert.Equal(SfxAction.Add, parsed.Action);
        Assert.Equal(new[] { "impact", "door" }, parsed.Tags);
        Assert.Equal(1.25, parsed.DurationSeconds);
    }

    private static ProjectSfxRunner Runner(
        ProjectWorkspace workspace,
        FakeInferenceClient client,
        string scopeId = "record-1") =>
        new(
            new ProjectMediaRunner(client, workspace.Project.Directory, Clock()),
            workspace.Project.Directory,
            workspace.Project.Project.Id,
            scopeId,
            Clock());

    private static FakeInferenceClient Client() => new()
    {
        MediaHandler = (request, _) => Task.FromResult(Success(request)),
    };

    private static MediaGenerationResult Success(
        MediaGenerationRequest request,
        string licence = "CC0-1.0",
        string attribution = "") => new()
    {
        RequestId = $"req_{Guid.NewGuid():N}",
        Status = MediaGenerationStatus.Succeeded,
        Modality = MediaModality.SoundEffect,
        Artifacts = new[]
        {
            new GeneratedMediaAsset
            {
                ArtifactType = ArtifactTypes.Audio,
                MediaType = "audio/wav",
                FileName = "effect.wav",
                Content = Encoding.UTF8.GetBytes(
                    $"RIFF {request.Parameters.GetValueOrDefault("effect_id")}"),
                DurationSeconds = 1.0,
            },
        },
        Provenance = new MediaGenerationProvenance
        {
            EngineId = "fake-sound-effect",
            EngineVersion = "1.0.0",
            ModelId = "storyforge-fake-sfx-v1",
            Licence = licence,
            Attribution = attribution,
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

    private static async Task<StoredSfxManifest> ManifestAsync(
        ProjectWorkspace workspace,
        params SoundEffectAsset[] assets)
    {
        var store = new SfxManifestStore(workspace.Project.Directory);
        foreach (var asset in assets)
        {
            var path = store.ResolveLibraryPath(asset);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes($"RIFF {asset.Id}"));
        }

        return await store.SaveAsync(assets);
    }

    private static SoundEffectAsset Asset(string id, string licence) => new()
    {
        Id = id,
        Source = "Test library",
        Licence = licence,
        Attribution = "Test library",
        Path = $"{id}.wav",
        DurationSeconds = 1.0,
    };

    private static IReadOnlyDictionary<string, SfxSceneInput> SceneInputs()
    {
        var inputs = new Dictionary<string, SfxSceneInput>(StringComparer.Ordinal);
        foreach (var scene in ScenePlan().Scenes)
        {
            inputs[scene.Id] = new SfxSceneInput(
                scene.Id,
                new ArtifactRef(
                    DraftArtifactFamily.For("episode-1", $"scene-{scene.Number}"), 1),
                ArtifactContentHash.OfText(scene.Objective));
        }

        return inputs;
    }

    private static async Task RecordScenesAsync(
        ArtifactGraphRepository store,
        EpisodeScenePlan plan)
    {
        var graph = new ArtifactGraph("demo");
        foreach (var scene in plan.Scenes)
        {
            graph.AddNode(ArtifactNode.Create(
                "demo",
                new ArtifactRef(
                    DraftArtifactFamily.For("episode-1", $"scene-{scene.Number}"), 1),
                ArtifactTypes.Scene,
                ArtifactStatus.Draft,
                SampleData.Now,
                episodeId: "episode-1",
                recordId: "record-1",
                contentHash: ArtifactContentHash.OfText(scene.Objective)));
        }

        await store.SaveAsync(graph);
    }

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
                "A tense warning. {sfx:door at 1.5 gain=-6 pan=0.2}",
                new[] { "{sfx:wind at 3}" },
                Array.Empty<string>(),
                300),
            new EpisodeScenePlanEntry(
                "scene-02",
                2,
                "street",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "They walk home.",
                new[] { "the street is quiet" },
                Array.Empty<string>(),
                50),
        },
        "outline-hash",
        Array.Empty<string>(),
        350);

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-sfx-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}

public sealed class SfxEndToEndTests
{
    [Fact]
    public async Task Plan_render_and_credits_write_the_episode_credits_file()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            var stored = await projects.CreateAsync("demo", "Demo");
            var episode = Episode.Create(
                "episode-1", "Episode One", seriesId: null, seasonId: null, SampleData.Now);
            await projects.SaveHierarchyAsync("demo", new ProjectHierarchy(
                stored.Project,
                Array.Empty<Series>(),
                Array.Empty<Season>(),
                new[] { episode }));
            var workspaces = new ProjectWorkspaceResolver(projects);
            var workspace = await workspaces.ResolveAsync(
                "demo", "episode-1", forWriting: true);
            var drafts = new DraftStore(
                new DraftStoreOptions { Directory = workspace.DraftsDirectory }, clock);
            var outline = Outline();
            var saved = await drafts.SaveOutlineStageAsync(
                SampleData.Brief(),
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
            var approved = await drafts.ApproveOutlineAsync(
                Path.GetFileName(saved.Directory), "reviewer", null);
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
            foreach (var scene in plan.Scenes)
            {
                await recorder.RecordSceneAsync(
                    "demo",
                    workspace.DraftScope(),
                    approved,
                    plan,
                    scene,
                    $"Scene {scene.Number} text.");
            }

            await WriteManifestAsync(
                workspace,
                Asset("door", "CC-BY-4.0", "Door slam by Test Library"),
                Asset("wind", "CC0-1.0", string.Empty));
            var command = new SfxCommand(new FakeInferenceClient(), workspaces, clock);
            var output = new StringWriter();

            Assert.Equal(0, await command.PlanAsync("demo", Path.GetFileName(approved.Directory), output));
            Assert.Equal(
                0,
                await command.RenderAsync(
                    "demo",
                    "episode-1",
                    Path.GetFileName(approved.Directory),
                    null,
                    true,
                    DistributionProfile.Commercial,
                    null,
                    output));
            Assert.Equal(0, await command.CreditsAsync("demo", Path.GetFileName(approved.Directory), output));

            var creditsPath = Path.Combine(
                workspace.Project.Directory,
                "sfx",
                Path.GetFileName(approved.Directory),
                "credits.md");
            Assert.True(File.Exists(creditsPath));
            var credits = await File.ReadAllTextAsync(creditsPath);
            Assert.Contains("door", credits, StringComparison.Ordinal);
            Assert.Contains("Door slam by Test Library", credits, StringComparison.Ordinal);
            Assert.Contains("CC-BY-4.0", credits, StringComparison.Ordinal);
            Assert.DoesNotContain("wind", credits, StringComparison.Ordinal);

            File.Delete(creditsPath);
            Directory.CreateDirectory(creditsPath);
            var warning = new StringWriter();
            Assert.Equal(
                0,
                await command.RenderAsync(
                    "demo",
                    "episode-1",
                    Path.GetFileName(approved.Directory),
                    null,
                    true,
                    DistributionProfile.Commercial,
                    null,
                    warning));
            Assert.Contains("credits=warning error=", warning.ToString(), StringComparison.Ordinal);
            var afterWarning = await new SfxPlacementStore(
                    workspace.Project.Directory, Path.GetFileName(approved.Directory))
                .LoadResultsAsync();
            Assert.NotEmpty(afterWarning.Results);
            Assert.All(
                afterWarning.Results,
                record => Assert.Equal("placed", record.Status));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static EpisodeOutline Outline() => new()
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
                        "Mara takes the call. {sfx:door at 0.5 gain=-6} {sfx:wind at 2}",
                        new[] { "The switchboard hums." },
                        new[] { "mara" },
                        new[] { "dispatch" },
                        Array.Empty<string>(),
                        Array.Empty<string>()),
                }),
        },
    };

    private static async Task<StoredSfxManifest> WriteManifestAsync(
        ProjectWorkspace workspace,
        params SoundEffectAsset[] assets)
    {
        var store = new SfxManifestStore(workspace.Project.Directory);
        foreach (var asset in assets)
        {
            var path = store.ResolveLibraryPath(asset);
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            await File.WriteAllBytesAsync(path, Encoding.UTF8.GetBytes($"RIFF {asset.Id}"));
        }

        return await store.SaveAsync(assets);
    }

    [Fact]
    public async Task Validate_refuses_an_unknown_licence_for_commercial_only()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var projects = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, clock);
            var stored = await projects.CreateAsync("demo", "Demo");
            await projects.SaveHierarchyAsync("demo", new ProjectHierarchy(
                stored.Project,
                Array.Empty<Series>(),
                Array.Empty<Season>(),
                Array.Empty<Episode>()));
            var workspaces = new ProjectWorkspaceResolver(projects);
            var workspace = await workspaces.ResolveAsync(
                "demo", episodeId: null, forWriting: true);
            await WriteManifestAsync(
                workspace, Asset("door", "All rights reserved", "Test library"));
            var command = new SfxCommand(new FakeInferenceClient(), workspaces, clock);

            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                command.ValidateAsync(
                    "demo", DistributionProfile.Commercial, new StringWriter()));

            Assert.Contains("door", error.Message, StringComparison.Ordinal);
            Assert.Contains("All rights reserved", error.Message, StringComparison.Ordinal);
            Assert.Equal(
                0,
                await command.ValidateAsync(
                    "demo", DistributionProfile.Personal, new StringWriter()));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static SoundEffectAsset Asset(string id, string licence, string attribution) => new()
    {
        Id = id,
        Source = "Test library",
        Licence = licence,
        Attribution = attribution,
        Path = $"{id}.wav",
        DurationSeconds = 1.0,
    };

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-sfx-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
