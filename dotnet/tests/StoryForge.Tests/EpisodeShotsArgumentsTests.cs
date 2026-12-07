using StoryForge.App;

namespace StoryForge.Tests;

public sealed class EpisodeShotsArgumentsTests
{
    [Fact]
    public void Parses_shots_plan()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "shots", "plan", "--project", "demo", "--outline", "record-1",
        });

        Assert.Equal(EpisodeAction.Shots, parsed.Action);
        Assert.Equal(EpisodeShotsAction.Plan, parsed.ShotsAction);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("record-1", parsed.Id);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_one_shot_with_an_engine()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "shots", "generate", "--project", "demo", "--outline", "record-1",
            "--shot", "shot-scene-01-02", "--engine", "fake-image",
        });

        Assert.Equal(EpisodeShotsAction.Generate, parsed.ShotsAction);
        Assert.Equal("shot-scene-01-02", parsed.ShotId);
        Assert.Equal("fake-image", parsed.ShotsEngineId);
    }

    [Fact]
    public void Parses_style_fields_and_references()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "shots", "style", "--project", "demo",
            "--style", "film noir", "--palette", "amber", "--era", "1970s",
            "--aspect", "16:9", "--reference", "mara=refs/mara.png",
        });

        Assert.Equal(EpisodeShotsAction.Style, parsed.ShotsAction);
        Assert.Equal("film noir", parsed.VisualStyle);
        Assert.Equal("16:9", parsed.AspectRatio);
        Assert.Equal(new[] { "mara=refs/mara.png" }, parsed.CharacterReferences);
    }

    [Fact]
    public void Generate_requires_exactly_one_shot_selector()
    {
        var missing = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "shots", "generate", "--project", "demo", "--outline", "record-1",
        });
        Assert.Equal(EpisodeAction.Help, missing.Action);
        Assert.Contains("--shot", missing.Error);
        Assert.Contains("--all", missing.Error);

        var all = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "shots", "generate", "--project", "demo", "--outline", "record-1",
            "--all",
        });
        Assert.Equal(EpisodeAction.Shots, all.Action);
        Assert.True(all.AllShots);
        Assert.Null(all.ShotId);
        Assert.Null(all.Error);
    }

    [Fact]
    public void Rejects_a_missing_project_or_both_shot_selectors()
    {
        var noProject = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "shots", "plan", "--outline", "record-1",
        });
        Assert.Equal(EpisodeAction.Help, noProject.Action);
        Assert.Contains("--project", noProject.Error);

        var both = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "shots", "generate", "--project", "demo", "--outline", "record-1",
            "--shot", "shot-scene-01-01", "--all",
        });
        Assert.Equal(EpisodeAction.Help, both.Action);
        Assert.Contains("--all", both.Error);
    }
}
