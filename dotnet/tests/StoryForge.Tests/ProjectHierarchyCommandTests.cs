using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectHierarchyCommandTests
{
    [Fact]
    public async Task Creates_series_season_and_episode_and_prints_the_tree()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);

            var output = new StringWriter();
            Assert.Equal(
                0,
                await command.CreateSeriesAsync("demo", "series-one", "Series One", output));
            Assert.Equal(
                0,
                await command.CreateSeasonAsync(
                    "demo", "series-one", "season-one", "Season One", output));
            Assert.Equal(
                0,
                await command.CreateEpisodeAsync(
                    "demo", "e-season", "Season Episode", "series-one", "season-one", output));
            Assert.Equal(
                0,
                await command.CreateEpisodeAsync(
                    "demo", "e-series", "Series Episode", "series-one", null, output));
            Assert.Equal(
                0,
                await command.CreateEpisodeAsync(
                    "demo", "e-project", "Project Episode", null, null, output));

            var tree = new StringWriter();
            Assert.Equal(0, await command.TreeAsync("demo", tree));

            var text = tree.ToString();
            Assert.Contains("project: demo", text, StringComparison.Ordinal);
            Assert.Contains("title: Demo", text, StringComparison.Ordinal);
            Assert.Contains("series: series-one\tSeries One", text, StringComparison.Ordinal);
            Assert.Contains("  season: season-one\tSeason One", text, StringComparison.Ordinal);
            Assert.Contains(
                "    episode: e-season\tSeason Episode",
                text,
                StringComparison.Ordinal);
            Assert.Contains(
                "  episode: e-series\tSeries Episode",
                text,
                StringComparison.Ordinal);
            Assert.Contains(
                "episode: e-project\tProject Episode",
                text,
                StringComparison.Ordinal);

            Assert.True(
                text.IndexOf("episode: e-project", StringComparison.Ordinal)
                < text.IndexOf("series: series-one", StringComparison.Ordinal));
            Assert.True(
                text.IndexOf("series: series-one", StringComparison.Ordinal)
                < text.IndexOf("episode: e-series", StringComparison.Ordinal));
            Assert.True(
                text.IndexOf("episode: e-series", StringComparison.Ordinal)
                < text.IndexOf("season: season-one", StringComparison.Ordinal));
            Assert.True(
                text.IndexOf("season: season-one", StringComparison.Ordinal)
                < text.IndexOf("episode: e-season", StringComparison.Ordinal));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Tree_orders_series_by_creation_time_then_id()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateSeriesAsync(
                "demo", "z-series", "Z Series", TextWriter.Null);
            await command.CreateSeriesAsync(
                "demo", "a-series", "A Series", TextWriter.Null);

            var tree = new StringWriter();
            Assert.Equal(0, await command.TreeAsync("demo", tree));

            var text = tree.ToString();
            Assert.True(
                text.IndexOf("series: a-series", StringComparison.Ordinal)
                < text.IndexOf("series: z-series", StringComparison.Ordinal));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_duplicate_series_and_leaves_one_node()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateSeriesAsync(
                "demo", "series-one", "Series One", TextWriter.Null);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.CreateSeriesAsync(
                    "demo", "series-one", "Duplicate", TextWriter.Null));

            Assert.Contains("already exists", exception.Message, StringComparison.Ordinal);
            var hierarchy = await NewStore(root).LoadHierarchyAsync("demo");
            Assert.Single(hierarchy.Series);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_duplicate_season_and_episode_ids()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateSeriesAsync(
                "demo", "series-one", "Series One", TextWriter.Null);
            await command.CreateSeasonAsync(
                "demo", "series-one", "season-one", "Season One", TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "episode-one", "Episode One", "series-one", "season-one",
                TextWriter.Null);

            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.CreateSeasonAsync(
                    "demo", "series-one", "season-one", "Duplicate", TextWriter.Null));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.CreateEpisodeAsync(
                    "demo", "episode-one", "Duplicate", "series-one", null,
                    TextWriter.Null));

            var hierarchy = await NewStore(root).LoadHierarchyAsync("demo");
            Assert.Single(hierarchy.Seasons);
            Assert.Single(hierarchy.Episodes);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_missing_and_mismatched_parents()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateSeriesAsync(
                "demo", "series-one", "Series One", TextWriter.Null);
            await command.CreateSeriesAsync(
                "demo", "series-two", "Series Two", TextWriter.Null);
            await command.CreateSeasonAsync(
                "demo", "series-one", "season-one", "Season One", TextWriter.Null);

            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.CreateSeasonAsync(
                    "demo", "missing-series", "season-two", "Season Two", TextWriter.Null));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.CreateEpisodeAsync(
                    "demo", "episode-one", "Episode One", "missing-series", null,
                    TextWriter.Null));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.CreateEpisodeAsync(
                    "demo", "episode-two", "Episode Two", "series-two", "season-one",
                    TextWriter.Null));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.CreateEpisodeAsync(
                    "demo", "episode-three", "Episode Three", null, "season-one",
                    TextWriter.Null));

            var hierarchy = await NewStore(root).LoadHierarchyAsync("demo");
            Assert.Equal(2, hierarchy.Series.Count);
            Assert.Single(hierarchy.Seasons);
            Assert.Empty(hierarchy.Episodes);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_creates_hierarchy_and_prints_the_tree_end_to_end()
    {
        var root = NewRoot();
        try
        {
            await NewProjectAsync(root);

            var createSeries = await RunAsync(
                root,
                "project", "series", "create", "--project", "demo", "--id", "series-one",
                "--title", "Series One");
            var createSeason = await RunAsync(
                root,
                "project", "season", "create", "--project", "demo", "--series", "series-one",
                "--id", "season-one", "--title", "Season One");
            var createEpisode = await RunAsync(
                root,
                "project", "episode", "create", "--project", "demo", "--series", "series-one",
                "--season", "season-one", "--id", "episode-one", "--title", "Episode One");
            var tree = new StringWriter();
            var treeError = new StringWriter();

            var treeCode = await Application.RunAsync(
                new[] { "project", "tree", "--project", "demo", "--projects", root },
                tree,
                treeError);

            Assert.Equal(0, createSeries);
            Assert.Equal(0, createSeason);
            Assert.Equal(0, createEpisode);
            Assert.Equal(0, treeCode);
            Assert.Contains("season: season-one", tree.ToString(), StringComparison.Ordinal);
            Assert.Contains("episode: episode-one", tree.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, treeError.ToString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static async Task<int> RunAsync(string root, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var fullArgs = args.Concat(new[] { "--projects", root }).ToArray();
        var code = await Application.RunAsync(fullArgs, output, error);
        Assert.Equal(string.Empty, error.ToString());
        return code;
    }

    private static async Task NewProjectAsync(string root)
    {
        var store = NewStore(root);
        await store.CreateAsync("demo", "Demo");
    }

    private static ProjectHierarchyCommand NewCommand(string root) =>
        new(NewStore(root), new FixedTimeProvider(SampleData.Now));

    private static SqliteProjectStore NewStore(string root) =>
        new(new ProjectStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-hierarchy-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
