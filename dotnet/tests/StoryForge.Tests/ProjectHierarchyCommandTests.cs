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
            Assert.Contains(
                "series: series-one\tSeries One\t#1",
                text,
                StringComparison.Ordinal);
            Assert.Contains(
                "  season: season-one\tSeason One\t#1",
                text,
                StringComparison.Ordinal);
            Assert.Contains(
                "    episode: e-season\tSeason Episode\t#1",
                text,
                StringComparison.Ordinal);
            Assert.Contains(
                "  episode: e-series\tSeries Episode\t#1",
                text,
                StringComparison.Ordinal);
            Assert.Contains(
                "episode: e-project\tProject Episode\t#1",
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
    public async Task Creates_append_positions_within_each_scope()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateSeriesAsync("demo", "s1", "S1", TextWriter.Null);
            await command.CreateSeriesAsync("demo", "s2", "S2", TextWriter.Null);
            await command.CreateSeasonAsync("demo", "s1", "season-1", "Season 1", TextWriter.Null);
            await command.CreateSeasonAsync("demo", "s1", "season-2", "Season 2", TextWriter.Null);
            await command.CreateSeasonAsync("demo", "s2", "season-3", "Season 3", TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "project-1", "Project 1", null, null, TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "project-2", "Project 2", null, null, TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "direct-1", "Direct 1", "s1", null, TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "direct-2", "Direct 2", "s1", null, TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "season-ep-1", "Season 1", "s1", "season-1", TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "season-ep-2", "Season 2", "s1", "season-1", TextWriter.Null);

            var hierarchy = await NewStore(root).LoadHierarchyAsync("demo");

            Assert.Equal(new[] { 1, 2 }, hierarchy.Series.Select(item => item.Position));
            Assert.Equal(new[] { 1, 2, 1 },
                hierarchy.Seasons.Select(item => item.Position));
            Assert.Equal(new[] { 1, 2 },
                hierarchy.Episodes
                    .Where(item => item.SeriesId is null)
                    .Select(item => item.Position));
            Assert.Equal(new[] { 1, 2 },
                hierarchy.Episodes
                    .Where(item => item.SeasonId is null && item.SeriesId == "s1")
                    .Select(item => item.Position));
            Assert.Equal(new[] { 1, 2 },
                hierarchy.Episodes
                    .Where(item => item.SeasonId == "season-1")
                    .Select(item => item.Position));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Tree_orders_series_by_position()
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
                text.IndexOf("series: z-series", StringComparison.Ordinal)
                < text.IndexOf("series: a-series", StringComparison.Ordinal));
            Assert.Contains("series: z-series\tZ Series\t#1", text, StringComparison.Ordinal);
            Assert.Contains("series: a-series\tA Series\t#2", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Moves_series_before_and_after_its_siblings()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateSeriesAsync("demo", "s1", "S1", TextWriter.Null);
            await command.CreateSeriesAsync("demo", "s2", "S2", TextWriter.Null);
            await command.CreateSeriesAsync("demo", "s3", "S3", TextWriter.Null);

            var output = new StringWriter();
            Assert.Equal(
                0,
                await command.MoveSeriesAsync("demo", "s3", "s2", null, output));
            Assert.Contains("position: 2", output.ToString(), StringComparison.Ordinal);

            var hierarchy = await NewStore(root).LoadHierarchyAsync("demo");
            Assert.Equal(new[] { "s1", "s3", "s2" },
                hierarchy.Series.Select(item => item.Id));
            Assert.Equal(new[] { 1, 2, 3 },
                hierarchy.Series.Select(item => item.Position));

            Assert.Equal(
                0,
                await command.MoveSeriesAsync("demo", "s1", null, "s2", TextWriter.Null));
            hierarchy = await NewStore(root).LoadHierarchyAsync("demo");
            Assert.Equal(new[] { "s3", "s2", "s1" },
                hierarchy.Series.Select(item => item.Id));
            Assert.Equal(new[] { 1, 2, 3 },
                hierarchy.Series.Select(item => item.Position));

            await command.CreateSeriesAsync("demo", "s4", "S4", TextWriter.Null);
            hierarchy = await NewStore(root).LoadHierarchyAsync("demo");
            Assert.Equal(new[] { "s3", "s2", "s1", "s4" },
                hierarchy.Series.Select(item => item.Id));
            Assert.Equal(new[] { 1, 2, 3, 4 },
                hierarchy.Series.Select(item => item.Position));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Moves_seasons_and_episodes_within_their_scope()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateSeriesAsync("demo", "s1", "S1", TextWriter.Null);
            await command.CreateSeriesAsync("demo", "s2", "S2", TextWriter.Null);
            await command.CreateSeasonAsync("demo", "s1", "season-1", "Season 1", TextWriter.Null);
            await command.CreateSeasonAsync("demo", "s1", "season-2", "Season 2", TextWriter.Null);
            await command.CreateSeasonAsync("demo", "s2", "season-3", "Season 3", TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "episode-1", "Episode 1", "s1", "season-1", TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "episode-2", "Episode 2", "s1", "season-1", TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "episode-3", "Episode 3", "s2", "season-3", TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "project-1", "Project 1", null, null, TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "project-2", "Project 2", null, null, TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "direct-1", "Direct 1", "s1", null, TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "direct-2", "Direct 2", "s1", null, TextWriter.Null);

            Assert.Equal(
                0,
                await command.MoveSeasonAsync(
                    "demo", "s1", "season-2", "season-1", null, TextWriter.Null));
            Assert.Equal(
                0,
                await command.MoveEpisodeAsync(
                    "demo", "episode-2", "episode-1", null, TextWriter.Null));
            Assert.Equal(
                0,
                await command.MoveEpisodeAsync(
                    "demo", "project-2", "project-1", null, TextWriter.Null));
            Assert.Equal(
                0,
                await command.MoveEpisodeAsync(
                    "demo", "direct-2", "direct-1", null, TextWriter.Null));

            var hierarchy = await NewStore(root).LoadHierarchyAsync("demo");
            Assert.Equal(new[] { "season-2", "season-1" },
                hierarchy.Seasons
                    .Where(item => item.SeriesId == "s1")
                    .Select(item => item.Id));
            Assert.Equal(new[] { 1, 2 },
                hierarchy.Seasons
                    .Where(item => item.SeriesId == "s1")
                    .Select(item => item.Position));
            Assert.Equal(new[] { "episode-2", "episode-1" },
                hierarchy.Episodes
                    .Where(item => item.SeasonId == "season-1")
                    .Select(item => item.Id));
            Assert.Equal(new[] { 1, 2 },
                hierarchy.Episodes
                    .Where(item => item.SeasonId == "season-1")
                    .Select(item => item.Position));
            Assert.Contains(
                hierarchy.Seasons,
                item => item.Id == "season-3" && item.SeriesId == "s2");
            Assert.Contains(
                hierarchy.Episodes,
                item => item.Id == "episode-3" && item.SeasonId == "season-3");
            Assert.Equal(
                new[] { "project-2", "project-1" },
                hierarchy.Episodes
                    .Where(item => item.SeriesId is null)
                    .Select(item => item.Id));
            Assert.Equal(
                new[] { "direct-2", "direct-1" },
                hierarchy.Episodes
                    .Where(item => item.SeasonId is null && item.SeriesId == "s1")
                    .Select(item => item.Id));

            var tree = new StringWriter();
            Assert.Equal(0, await command.TreeAsync("demo", tree));
            var text = tree.ToString();
            Assert.True(
                text.IndexOf("season: season-2", StringComparison.Ordinal)
                < text.IndexOf("season: season-1", StringComparison.Ordinal));
            Assert.True(
                text.IndexOf("episode: episode-2", StringComparison.Ordinal)
                < text.IndexOf("episode: episode-1", StringComparison.Ordinal));
            Assert.Contains("season: season-2\tSeason 2\t#1", text, StringComparison.Ordinal);
            Assert.Contains("episode: episode-2\tEpisode 2\t#1", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_cross_parent_moves_without_writing()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.CreateSeriesAsync("demo", "s1", "S1", TextWriter.Null);
            await command.CreateSeriesAsync("demo", "s2", "S2", TextWriter.Null);
            await command.CreateSeasonAsync("demo", "s1", "season-1", "Season 1", TextWriter.Null);
            await command.CreateSeasonAsync("demo", "s2", "season-2", "Season 2", TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "episode-1", "Episode 1", "s1", "season-1", TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "episode-2", "Episode 2", "s2", "season-2", TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "episode-project", "Project", null, null, TextWriter.Null);
            await command.CreateEpisodeAsync(
                "demo", "episode-direct", "Direct", "s1", null, TextWriter.Null);

            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.MoveSeasonAsync(
                    "demo", "s1", "season-2", "season-1", null, TextWriter.Null));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.MoveEpisodeAsync(
                    "demo", "episode-2", "episode-1", null, TextWriter.Null));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.MoveEpisodeAsync(
                    "demo", "episode-project", "episode-direct", null, TextWriter.Null));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.MoveEpisodeAsync(
                    "demo", "episode-direct", "episode-1", null, TextWriter.Null));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.MoveSeriesAsync(
                    "demo", "s1", "season-1", null, TextWriter.Null));

            var hierarchy = await NewStore(root).LoadHierarchyAsync("demo");
            Assert.Equal(new[] { "s1", "s2" }, hierarchy.Series.Select(item => item.Id));
            Assert.Equal(new[] { "season-1", "season-2" },
                hierarchy.Seasons.Select(item => item.Id));
            Assert.Equal(new[] { "episode-1", "episode-2" },
                hierarchy.Episodes
                    .Where(item => item.SeasonId is not null)
                    .Select(item => item.Id));
            Assert.Contains(hierarchy.Episodes, item => item.Id == "episode-project");
            Assert.Contains(hierarchy.Episodes, item => item.Id == "episode-direct");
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
    public async Task Application_moves_seasons_and_episodes_and_prints_numbered_tree()
    {
        var root = NewRoot();
        try
        {
            await NewProjectAsync(root);
            await RunAsync(
                root,
                "project", "series", "create", "--project", "demo", "--id", "s1",
                "--title", "S1");
            await RunAsync(
                root,
                "project", "season", "create", "--project", "demo", "--series", "s1",
                "--id", "season-1", "--title", "Season 1");
            await RunAsync(
                root,
                "project", "season", "create", "--project", "demo", "--series", "s1",
                "--id", "season-2", "--title", "Season 2");
            await RunAsync(
                root,
                "project", "episode", "create", "--project", "demo", "--series", "s1",
                "--season", "season-1", "--id", "episode-1", "--title", "Episode 1");
            await RunAsync(
                root,
                "project", "episode", "create", "--project", "demo", "--series", "s1",
                "--season", "season-1", "--id", "episode-2", "--title", "Episode 2");

            Assert.Equal(
                0,
                await RunAsync(
                    root,
                    "project", "season", "move", "--project", "demo", "--series", "s1",
                    "--id", "season-2", "--before", "season-1"));
            Assert.Equal(
                0,
                await RunAsync(
                    root,
                    "project", "episode", "move", "--project", "demo",
                    "--id", "episode-2", "--before", "episode-1"));

            var tree = new StringWriter();
            var error = new StringWriter();
            var treeCode = await Application.RunAsync(
                new[] { "project", "tree", "--project", "demo", "--projects", root },
                tree,
                error);
            var text = tree.ToString();

            Assert.Equal(0, treeCode);
            Assert.True(
                text.IndexOf("season: season-2", StringComparison.Ordinal)
                < text.IndexOf("season: season-1", StringComparison.Ordinal));
            Assert.True(
                text.IndexOf("episode: episode-2", StringComparison.Ordinal)
                < text.IndexOf("episode: episode-1", StringComparison.Ordinal));
            Assert.Contains("season: season-2\tSeason 2\t#1", text, StringComparison.Ordinal);
            Assert.Contains("episode: episode-2\tEpisode 2\t#1", text, StringComparison.Ordinal);
            Assert.Equal(string.Empty, error.ToString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_moves_a_series_and_prints_numbered_tree()
    {
        var root = NewRoot();
        try
        {
            await NewProjectAsync(root);
            await RunAsync(
                root,
                "project", "series", "create", "--project", "demo", "--id", "s1",
                "--title", "S1");
            await RunAsync(
                root,
                "project", "series", "create", "--project", "demo", "--id", "s2",
                "--title", "S2");

            var move = await RunAsync(
                root,
                "project", "series", "move", "--project", "demo", "--id", "s2",
                "--before", "s1");
            var tree = new StringWriter();
            var error = new StringWriter();
            var treeCode = await Application.RunAsync(
                new[] { "project", "tree", "--project", "demo", "--projects", root },
                tree,
                error);

            Assert.Equal(0, move);
            Assert.Equal(0, treeCode);
            Assert.True(
                tree.ToString().IndexOf("series: s2", StringComparison.Ordinal)
                < tree.ToString().IndexOf("series: s1", StringComparison.Ordinal));
            Assert.Contains("series: s2\tS2\t#1", tree.ToString(), StringComparison.Ordinal);
            Assert.Contains("series: s1\tS1\t#2", tree.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, error.ToString());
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
