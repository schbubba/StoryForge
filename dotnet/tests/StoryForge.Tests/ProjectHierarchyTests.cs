using StoryForge.Core.Projects;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectHierarchyTests
{
    [Fact]
    public void Accepts_an_empty_project_hierarchy()
    {
        var project = NewProject();

        var hierarchy = new ProjectHierarchy(
            project,
            Array.Empty<Series>(),
            Array.Empty<Season>(),
            Array.Empty<Episode>());

        Assert.Empty(hierarchy.Series);
        Assert.Empty(hierarchy.Seasons);
        Assert.Empty(hierarchy.Episodes);
    }

    [Fact]
    public void Accepts_project_series_and_season_level_episodes()
    {
        var project = NewProject();
        var series = Series.Create("s1", "Series One", SampleData.Now);
        var season = Season.Create("season-1", "s1", "Season One", SampleData.Now);
        var projectEpisode = Episode.Create(
            "e-project", "Standalone", null, null, SampleData.Now);
        var seriesEpisode = Episode.Create(
            "e-series", "Series episode", "s1", null, SampleData.Now);
        var seasonEpisode = Episode.Create(
            "e-season", "Season episode", "s1", "season-1", SampleData.Now);

        var hierarchy = new ProjectHierarchy(
            project,
            new[] { series },
            new[] { season },
            new[] { projectEpisode, seriesEpisode, seasonEpisode });

        Assert.Equal(series, Assert.Single(hierarchy.Series));
        Assert.Equal(season, Assert.Single(hierarchy.Seasons));
        Assert.Equal(3, hierarchy.Episodes.Count);
    }

    [Fact]
    public void Rejects_duplicate_series_ids()
    {
        var project = NewProject();
        var first = Series.Create("s1", "First", SampleData.Now);
        var second = Series.Create("s1", "Second", SampleData.Now);

        var exception = Assert.Throws<ArgumentException>(
            () => new ProjectHierarchy(project, new[] { first, second }, [], []));

        Assert.Contains("appears more than once", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_season_with_a_missing_series()
    {
        var project = NewProject();
        var season = Season.Create("season-1", "missing", "Season One", SampleData.Now);

        var exception = Assert.Throws<ArgumentException>(
            () => new ProjectHierarchy(project, [], new[] { season }, []));

        Assert.Contains("missing series", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_episode_with_a_missing_series()
    {
        var project = NewProject();
        var episode = Episode.Create(
            "episode-1", "Episode", "missing", null, SampleData.Now);

        var exception = Assert.Throws<ArgumentException>(
            () => new ProjectHierarchy(project, [], [], new[] { episode }));

        Assert.Contains("missing series", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_season_from_a_different_series()
    {
        var project = NewProject();
        var first = Series.Create("s1", "First", SampleData.Now);
        var second = Series.Create("s2", "Second", SampleData.Now);
        var season = Season.Create("season-1", "s1", "Season One", SampleData.Now);
        var episode = Episode.Create(
            "episode-1", "Episode", "s2", "season-1", SampleData.Now);

        var exception = Assert.Throws<ArgumentException>(
            () => new ProjectHierarchy(
                project,
                new[] { first, second },
                new[] { season },
                new[] { episode }));

        Assert.Contains("does not belong", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_episode_with_a_season_but_no_series()
    {
        Assert.Throws<ArgumentException>(
            () => Episode.Create("episode-1", "Episode", null, "season-1", SampleData.Now));
    }

    [Fact]
    public void Rejects_blank_titles()
    {
        Assert.Throws<ArgumentException>(
            () => Series.Create("s1", "  ", SampleData.Now));
        Assert.Throws<ArgumentException>(
            () => Season.Create("season-1", "s1", "  ", SampleData.Now));
        Assert.Throws<ArgumentException>(
            () => Episode.Create("episode-1", "  ", null, null, SampleData.Now));
    }

    [Fact]
    public void Rejects_invalid_hierarchy_ids()
    {
        Assert.Throws<ArgumentException>(
            () => Series.Create("Series-1", "Title", SampleData.Now));
        Assert.Throws<ArgumentException>(
            () => Season.Create("season-1", "Series-1", "Title", SampleData.Now));
        Assert.Throws<ArgumentException>(
            () => Episode.Create("Episode-1", "Title", null, null, SampleData.Now));
    }

    private static Project NewProject() =>
        Project.Create("demo", "Demo", SampleData.Now);
}
