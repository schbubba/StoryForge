using System.Globalization;

using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Shots;
using StoryForge.ShortDrama.Timeline;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class EpisodeAssemblyTests
{
    [Fact]
    public async Task Runner_stores_the_timeline_renders_and_records_the_export()
    {
        var root = TempRoot();
        try
        {
            var project = await CreateProjectAsync(root);
            var repository = new ArtifactGraphRepository(new ProjectDatabase(project));
            var renderer = new FakeRenderer();
            var runner = new EpisodeAssemblyRunner(
                renderer, project, new FixedTimeProvider(SampleData.Now));
            var output = Path.Combine(root, "episode.mp4");

            var result = await runner.RunAsync(
                Timeline(),
                "record-1",
                "demo",
                episodeId: null,
                output,
                scenePlan: null,
                repository);

            Assert.True(File.Exists(result.Stored.Path));
            Assert.True(File.Exists(result.Stored.HashPath));
            Assert.Equal(output, renderer.OutputPath);
            Assert.Equal(180, result.Receipt.Frames);
            var loaded = await new TimelineStore(project, "record-1").LoadAsync();
            Assert.Equal(result.Stored.Hash, loaded.Hash);
            Assert.Equal(2, loaded.Timeline.Video.Count);

            var snapshot = await repository.LoadSnapshotAsync();
            var node = Assert.Single(
                snapshot.Graph.Nodes,
                candidate => candidate.ArtifactType == ArtifactTypes.EpisodeExport);
            Assert.Equal("record-1", node.RecordId);
            Assert.Equal(result.Stored.Hash, node.ContentHash);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Runner_rejects_a_receipt_that_disagrees_with_the_timeline()
    {
        var root = TempRoot();
        try
        {
            var project = await CreateProjectAsync(root);
            var runner = new EpisodeAssemblyRunner(
                new FakeRenderer(frames: 179),
                project,
                new FixedTimeProvider(SampleData.Now));

            var exception = await Assert.ThrowsAsync<EpisodeRenderException>(() =>
                runner.RunAsync(
                    Timeline(),
                    "record-1",
                    "demo",
                    episodeId: null,
                    Path.Combine(root, "episode.mp4"),
                    scenePlan: null,
                    artifacts: null));

            Assert.Contains("179", exception.Message, StringComparison.Ordinal);
            Assert.Contains("180", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Store_rejects_a_timeline_edited_after_it_was_written()
    {
        var root = TempRoot();
        try
        {
            var store = new TimelineStore(root, "record-1");
            var stored = await store.SaveAsync(Timeline());
            await File.WriteAllTextAsync(stored.Path, stored.Timeline.ToJson() + " ");

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => new TimelineStore(root, "record-1").LoadAsync());
            Assert.Contains("canonical", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Parser_accepts_media_assembly_options()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "assemble", "--id", "record-1", "--project", "demo",
            "--episode", "ep-1", "--out", "episode.mp4", "--fps", "24",
            "--loudness", "-18",
        });

        Assert.Equal(EpisodeAction.Assemble, parsed.Action);
        Assert.Equal("record-1", parsed.Id);
        Assert.Equal("episode.mp4", parsed.OutPath);
        Assert.Equal(24, parsed.Fps);
        Assert.Equal(-18, parsed.LoudnessLufs);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parser_reads_fps_with_the_invariant_culture()
    {
        var original = CultureInfo.CurrentCulture;
        // A culture whose positive sign is not '+': a current-culture parse of
        // "+24" fails here, while the invariant parse must still accept it.
        var culture = (CultureInfo)CultureInfo.InvariantCulture.Clone();
        culture.NumberFormat.PositiveSign = "++";
        try
        {
            CultureInfo.CurrentCulture = culture;
            var parsed = EpisodeCommandArguments.Parse(new[]
            {
                "episode", "assemble", "--id", "record-1", "--project", "demo",
                "--episode", "ep-1", "--out", "episode.mp4", "--fps", "+24",
            });

            Assert.Equal(24, parsed.Fps);
            Assert.Null(parsed.Error);
        }
        finally
        {
            CultureInfo.CurrentCulture = original;
        }
    }

    [Fact]
    public void Parser_requires_a_project_for_media_assembly()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "assemble", "--id", "record-1", "--out", "episode.mp4",
        });

        Assert.Equal(EpisodeAction.Help, parsed.Action);
        Assert.Contains("--out", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parser_rejects_media_options_on_text_assembly()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "show", "--id", "record-1", "--fps", "24",
        });

        Assert.Equal(EpisodeAction.Help, parsed.Action);
        Assert.Contains("--fps", parsed.Error, StringComparison.Ordinal);
    }

    private static EpisodeTimeline Timeline()
    {
        var plan = new EpisodeScenePlan(
            new[]
            {
                new EpisodeScenePlanEntry(
                    "scene-01", 1, "switchboard", new[] { "mara" },
                    Array.Empty<string>(), "Mara takes the call.",
                    new[] { "The switchboard hums." }, Array.Empty<string>(), 15),
            },
            new string('b', 64),
            Array.Empty<string>(),
            150);
        var style = new ProjectStyleBible
        {
            VisualStyle = "grounded drama",
            Palette = "amber and teal",
            Era = "1990s",
            AspectRatio = "16:9",
        };
        var shots = ShotPlanBuilder.Create(plan, style);
        return TimelineBuilder.Create(
            plan,
            shots,
            shots.Shots
                .Select(shot => new TimelineStill(
                    shot.Id, $"asset-{shot.Id}", $"stills/{shot.Id}.png"))
                .ToArray(),
            new[]
            {
                new TimelineDialogue(
                    "scene-01:line-01", "scene-01", "mara", "We should go.",
                    "asset-line", "audio/line.wav", 1, 2.0),
            },
            Array.Empty<MusicClip>(),
            Array.Empty<EffectClip>());
    }

    private static async Task<string> CreateProjectAsync(string root)
    {
        var store = new SqliteProjectStore(
            new ProjectStoreOptions { Directory = root },
            TimeProvider.System);
        var stored = await store.CreateAsync("demo", "Demo");
        return stored.Directory;
    }

    private static string TempRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-assembly-{Guid.NewGuid():N}");

    private static void Delete(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }

    private sealed class FakeRenderer(int? frames = null, double? seconds = null)
        : IEpisodeRenderer
    {
        public string? OutputPath { get; private set; }

        public Task<EpisodeRenderReceipt> RenderAsync(
            string timelinePath,
            string projectDirectory,
            string outputPath,
            CancellationToken cancellationToken = default)
        {
            OutputPath = outputPath;
            Directory.CreateDirectory(Path.GetDirectoryName(outputPath)!);
            File.WriteAllBytes(outputPath, new byte[] { 1, 2, 3 });
            return Task.FromResult(new EpisodeRenderReceipt(
                outputPath, seconds ?? 6.0, frames ?? 180, 1, 1, 0));
        }
    }
}
