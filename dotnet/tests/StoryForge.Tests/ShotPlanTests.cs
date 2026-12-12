using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Shots;

namespace StoryForge.Tests;

public sealed class ShotPlanTests
{
    [Fact]
    public void Builds_a_golden_shot_list_in_scene_order()
    {
        var plan = ShotPlanBuilder.Create(ScenePlan(), Style());

        Assert.Equal(new[]
        {
            "shot-scene-01-01",
            "shot-scene-01-02",
            "shot-scene-01-03",
            "shot-scene-02-01",
        }, plan.Shots.Select(shot => shot.Id));
        Assert.Equal(new[] { 1, 2, 3, 1 }, plan.Shots.Select(shot => shot.Number));
        Assert.Equal(
            new[] { "wide", "medium", "close-up", "wide" },
            plan.Shots.Select(shot => shot.Framing));
        Assert.Equal(
            new[] { "slow push in", "static", "pan left", "slow push in" },
            plan.Shots.Select(shot => shot.CameraMove));
        Assert.All(plan.Shots, shot => Assert.True(shot.Seed >= 0));
        Assert.Equal(4, plan.Shots.Count);
    }

    [Fact]
    public void Same_inputs_produce_identical_plans()
    {
        var first = ShotPlanBuilder.Create(ScenePlan(), Style());
        var second = ShotPlanBuilder.Create(ScenePlan(), Style());

        Assert.Equal(first.CanonicalText(), second.CanonicalText());
        Assert.Equal(first.Hash(), second.Hash());
        Assert.Equal(
            first.Shots.Select(shot => shot.Seed),
            second.Shots.Select(shot => shot.Seed));
    }

    [Fact]
    public void Prompt_records_the_style_bible_and_present_character_references()
    {
        var plan = ShotPlanBuilder.Create(ScenePlan(), Style());

        var establishing = plan.Shots[0];
        Assert.Contains("film noir", establishing.Prompt);
        Assert.Contains("amber and slate", establishing.Prompt);
        Assert.Contains("1970s", establishing.Prompt);
        Assert.Contains("16:9", establishing.Prompt);
        Assert.Contains("scene-01", establishing.Prompt);
        Assert.Contains("Mara takes the night call.", establishing.Prompt);
        Assert.Contains("the switchboard hums", plan.Shots[1].Prompt);
        Assert.Contains("mara", establishing.Prompt);
        Assert.Contains(
            "Character reference (mara): face and wardrobe.", establishing.Prompt);
        Assert.DoesNotContain("lucas", establishing.Prompt);
        Assert.DoesNotContain("refs/lucas.png", establishing.Prompt);
        Assert.Equal(new[] { "refs/mara.png" }, establishing.ReferenceImagePaths);
        Assert.DoesNotContain("refs/lucas.png", establishing.ReferenceImagePaths);

        var secondScene = plan.Shots[^1];
        Assert.Empty(secondScene.ReferenceImagePaths);
        Assert.Equal("scene-02", secondScene.SceneId);
    }

    [Fact]
    public void Style_bible_rejects_a_bad_aspect_ratio_and_missing_fields()
    {
        var badRatio = Style() with { AspectRatio = "wide" };
        Assert.Throws<InvalidDataException>(() => badRatio.Validate());

        var noPalette = Style() with { Palette = " " };
        Assert.Throws<InvalidDataException>(() => noPalette.Validate());

        var duplicate = Style() with
        {
            CharacterReferences = new[]
            {
                new CharacterReference { CharacterId = "mara", ImagePath = "a.png" },
                new CharacterReference { CharacterId = "mara", ImagePath = "b.png" },
            },
        };
        Assert.Throws<InvalidDataException>(() => duplicate.Validate());
    }

    [Fact]
    public void Empty_scene_plans_are_refused()
    {
        var empty = new EpisodeScenePlan(
            Array.Empty<EpisodeScenePlanEntry>(),
            "outline-hash",
            Array.Empty<string>(),
            null);

        Assert.Throws<InvalidDataException>(() => ShotPlanBuilder.Create(empty, Style()));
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
                Description = "face and wardrobe",
            },
            new CharacterReference
            {
                CharacterId = "lucas",
                ImagePath = "refs/lucas.png",
            },
        },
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
                new[] { "the switchboard hums", "a voice asks for her by name" },
                Array.Empty<string>(),
                400),
            new EpisodeScenePlanEntry(
                "scene-02",
                2,
                "office",
                Array.Empty<string>(),
                Array.Empty<string>(),
                "Mara chooses what to say.",
                Array.Empty<string>(),
                Array.Empty<string>(),
                400),
        },
        "outline-hash",
        Array.Empty<string>(),
        800);
}
