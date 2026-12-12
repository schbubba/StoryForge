using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class EpisodeScenePlanTests
{
    [Fact]
    public void Preserves_scene_order_ids_and_word_targets()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 840));

        var plan = EpisodeScenePlanBuilder.Create(
            SampleData.Outline(),
            brief,
            new HashSet<string>(StringComparer.Ordinal) { "mara" },
            new HashSet<string>(StringComparer.Ordinal));

        Assert.Equal(new[] { "scene-01", "scene-02" }, plan.Scenes.Select(scene => scene.Id));
        Assert.Equal(new[] { 1, 2 }, plan.Scenes.Select(scene => scene.Number));
        Assert.Equal(420, plan.Scenes[0].TargetWords);
        Assert.Equal(840, plan.TargetWords);
        Assert.Null(plan.Scenes[0].LocationId);
    }

    [Fact]
    public void Rejects_an_unknown_character_with_the_scene_id()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodeScenePlanBuilder.Create(
                SampleData.Outline(),
                SampleData.Brief(),
                new HashSet<string>(StringComparer.Ordinal),
                new HashSet<string>(StringComparer.Ordinal)));

        Assert.Contains("scene-01", exception.Message, StringComparison.Ordinal);
        Assert.Contains("mara", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_scene_with_more_than_one_location()
    {
        var outline = SampleData.Outline() with
        {
            Acts = new[]
            {
                SampleData.Outline().Acts[0] with
                {
                    Scenes = new[]
                    {
                        SampleData.Outline().Acts[0].Scenes[0] with
                        {
                            LocationIds = new[] { "mill", "switchboard" },
                        },
                    },
                },
            },
        };

        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodeScenePlanBuilder.Create(outline, SampleData.Brief()));

        Assert.Contains("scene-01", exception.Message, StringComparison.Ordinal);
        Assert.Contains("more than one location", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Renders_a_scene_plan_with_every_scene()
    {
        var plan = EpisodeScenePlanBuilder.Create(
            SampleData.Outline(),
            SampleData.Brief(length: new EpisodeLength(targetWords: 400)));

        var markdown = plan.RenderMarkdown();

        Assert.Contains("## scene-01", markdown, StringComparison.Ordinal);
        Assert.Contains("## scene-02", markdown, StringComparison.Ordinal);
        Assert.Contains("Target words: 200", markdown, StringComparison.Ordinal);
    }
}
