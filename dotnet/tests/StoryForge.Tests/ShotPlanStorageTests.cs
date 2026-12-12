using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Shots;

namespace StoryForge.Tests;

public sealed class ShotPlanStorageTests
{
    [Fact]
    public async Task Style_bible_round_trips_with_its_hash()
    {
        var directory = NewDirectory();
        try
        {
            var store = new StyleBibleStore(directory);
            var saved = await store.SaveAsync(Style());
            var loaded = await store.LoadAsync();

            Assert.Equal(saved.Hash, loaded.Hash);
            Assert.Equal("film noir", loaded.Bible.VisualStyle);
            Assert.Equal("16:9", loaded.Bible.AspectRatio);
            Assert.Single(loaded.Bible.CharacterReferences);
            Assert.True(File.Exists(Path.Combine(directory, StyleBibleStore.FileName)));
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task A_hand_edited_style_bible_fails_hash_validation()
    {
        var directory = NewDirectory();
        try
        {
            var store = new StyleBibleStore(directory);
            await store.SaveAsync(Style());
            var path = Path.Combine(directory, StyleBibleStore.FileName);
            var json = await File.ReadAllTextAsync(path);
            await File.WriteAllTextAsync(path, json.Replace("film noir", "bright sitcom"));

            var error = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadAsync());
            Assert.Contains("stored hash", error.Message);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Shot_plan_round_trips_and_refuses_another_scene_plan()
    {
        var directory = NewDirectory();
        try
        {
            var store = new ShotPlanStore();
            var plan = BuildPlan("scene-01");
            var saved = await store.SaveAsync(directory, plan);
            var loaded = await store.LoadAsync(directory);

            Assert.Equal(plan.Hash(), loaded.Plan.Hash());
            Assert.True(File.Exists(saved.Path));
            Assert.True(File.Exists(saved.MarkdownPath));
            Assert.Contains("shot-scene-01-01", await File.ReadAllTextAsync(saved.MarkdownPath));

            var other = BuildPlan("scene-99");
            var error = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.SaveAsync(directory, other));
            Assert.Contains("another scene plan", error.Message);
        }
        finally
        {
            Delete(directory);
        }
    }

    [Fact]
    public async Task Loading_a_missing_shot_plan_is_actionable()
    {
        var directory = NewDirectory();
        try
        {
            var error = await Assert.ThrowsAsync<InvalidDataException>(
                () => new ShotPlanStore().LoadAsync(directory));
            Assert.Contains("episode shots plan", error.Message);
        }
        finally
        {
            Delete(directory);
        }
    }

    private static ShotPlan BuildPlan(string sceneId)
    {
        var scenePlan = new EpisodeScenePlan(
            new[]
            {
                new EpisodeScenePlanEntry(
                    sceneId,
                    1,
                    "switchboard",
                    new[] { "mara" },
                    Array.Empty<string>(),
                    "Mara takes the call.",
                    new[] { "the switchboard hums" },
                    Array.Empty<string>(),
                    400),
            },
            "outline-hash",
            Array.Empty<string>(),
            400);
        return ShotPlanBuilder.Create(scenePlan, Style());
    }

    private static ProjectStyleBible Style() => new()
    {
        VisualStyle = "film noir",
        Palette = "amber and slate",
        Era = "1970s",
        AspectRatio = "16:9",
        CharacterReferences = new[]
        {
            new CharacterReference
            {
                CharacterId = "mara",
                ImagePath = "refs/mara.png",
            },
        },
    };

    private static string NewDirectory() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-shots-{Guid.NewGuid():N}");

    private static void Delete(string directory)
    {
        if (Directory.Exists(directory))
        {
            Directory.Delete(directory, recursive: true);
        }
    }
}
