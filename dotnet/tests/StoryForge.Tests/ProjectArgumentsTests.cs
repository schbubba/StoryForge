using StoryForge.App;

namespace StoryForge.Tests;

public sealed class ProjectArgumentsTests
{
    [Fact]
    public void Parses_project_create()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "create", "--id", "demo", "--title", "Demo Project", "--projects", "out",
        });

        Assert.Equal(CommandKind.ProjectCreate, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("Demo Project", parsed.ProjectTitle);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_open()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "open", "--projects", "out", "--id", "demo",
        });

        Assert.Equal(CommandKind.ProjectOpen, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_list()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "list", "--projects", "out",
        });

        Assert.Equal(CommandKind.ProjectList, parsed.Kind);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.ProjectId);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_show_as_the_open_alias()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "show", "--id", "demo", "--projects", "out",
        });

        Assert.Equal(CommandKind.ProjectOpen, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_import_in_dry_run_mode()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "import", "--id", "demo", "--drafts", "drafts", "--dry-run",
        });

        Assert.Equal(CommandKind.ProjectImport, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("drafts", parsed.DraftsPath);
        Assert.True(parsed.DryRun);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_series_create()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "series", "create", "--project", "demo", "--id", "series-one",
            "--title", "Series One", "--projects", "out",
        });

        Assert.Equal(CommandKind.ProjectSeriesCreate, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("series-one", parsed.ProjectNodeId);
        Assert.Equal("Series One", parsed.ProjectTitle);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_season_create()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "season", "create", "--project", "demo", "--series", "series-one",
            "--id", "season-one", "--title", "Season One",
        });

        Assert.Equal(CommandKind.ProjectSeasonCreate, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("series-one", parsed.SeriesId);
        Assert.Equal("season-one", parsed.ProjectNodeId);
        Assert.Equal("Season One", parsed.ProjectTitle);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_episode_create_with_optional_parents()
    {
        var seasonEpisode = CommandArguments.Parse(new[]
        {
            "project", "episode", "create", "--project", "demo", "--series", "series-one",
            "--season", "season-one", "--id", "episode-one", "--title", "Episode One",
        });
        var projectEpisode = CommandArguments.Parse(new[]
        {
            "project", "episode", "create", "--project", "demo", "--id", "episode-zero",
            "--title", "Episode Zero",
        });

        Assert.Equal(CommandKind.ProjectEpisodeCreate, seasonEpisode.Kind);
        Assert.Equal("series-one", seasonEpisode.SeriesId);
        Assert.Equal("season-one", seasonEpisode.SeasonId);
        Assert.Equal("episode-one", seasonEpisode.ProjectNodeId);
        Assert.Null(projectEpisode.SeriesId);
        Assert.Null(projectEpisode.SeasonId);
        Assert.Null(seasonEpisode.Error);
        Assert.Null(projectEpisode.Error);
    }

    [Fact]
    public void Parses_project_series_move()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "series", "move", "--project", "demo", "--id", "series-one",
            "--before", "series-two", "--projects", "out",
        });

        Assert.Equal(CommandKind.ProjectSeriesMove, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("series-one", parsed.ProjectNodeId);
        Assert.Equal("series-two", parsed.BeforeId);
        Assert.Null(parsed.AfterId);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_season_move()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "season", "move", "--project", "demo", "--series", "series-one",
            "--id", "season-one", "--after", "season-two",
        });

        Assert.Equal(CommandKind.ProjectSeasonMove, parsed.Kind);
        Assert.Equal("series-one", parsed.SeriesId);
        Assert.Equal("season-one", parsed.ProjectNodeId);
        Assert.Null(parsed.BeforeId);
        Assert.Equal("season-two", parsed.AfterId);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_episode_move()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "episode", "move", "--project", "demo", "--id", "episode-one",
            "--before", "episode-two",
        });

        Assert.Equal(CommandKind.ProjectEpisodeMove, parsed.Kind);
        Assert.Equal("episode-one", parsed.ProjectNodeId);
        Assert.Equal("episode-two", parsed.BeforeId);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_tree()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "tree", "--project", "demo", "--projects", "out",
        });

        Assert.Equal(CommandKind.ProjectTree, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.ProjectNodeId);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_project_graph_backfill()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "graph", "backfill", "--project", "demo", "--dry-run",
            "--projects", "out",
        });

        Assert.Equal(CommandKind.ProjectGraphBackfill, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.True(parsed.DryRun);
        Assert.Null(parsed.Error);
    }

    [Theory]
    [InlineData("project")]
    [InlineData("project", "unknown")]
    [InlineData("project", "create", "--id", "demo")]
    [InlineData("project", "create", "--title", "Demo")]
    [InlineData("project", "open")]
    [InlineData("project", "list", "--id", "demo")]
    [InlineData("project", "show")]
    [InlineData("project", "import", "--id", "demo", "--drafts", "drafts")]
    [InlineData("project", "import", "--id", "demo", "--dry-run")]
    [InlineData("project", "graph")]
    [InlineData("project", "graph", "backfill")]
    [InlineData("project", "graph", "backfill", "--project", "demo", "--id", "demo")]
    [InlineData("project", "create", "--id", "demo", "--title", "Demo", "--dry-run")]
    [InlineData("project", "series", "create", "--project", "demo", "--id", "s1")]
    [InlineData("project", "series", "create", "--project", "demo", "--title", "Series")]
    [InlineData("project", "season", "create", "--project", "demo", "--id", "season-1", "--title", "Season")]
    [InlineData("project", "episode", "create", "--project", "demo", "--id", "e1", "--title", "Episode", "--season", "season-1")]
    [InlineData("project", "episode", "create", "--id", "e1", "--title", "Episode")]
    [InlineData("project", "tree")]
    [InlineData("project", "tree", "--project", "demo", "--id", "demo")]
    [InlineData("project", "series")]
    [InlineData("project", "series", "move", "--project", "demo", "--id", "s1")]
    [InlineData("project", "series", "move", "--project", "demo", "--id", "s1", "--before", "s2", "--after", "s3")]
    [InlineData("project", "series", "move", "--project", "demo", "--id", "s1", "--before", "s2", "--series", "s3")]
    [InlineData("project", "season", "move", "--project", "demo", "--id", "season-1", "--before", "season-2")]
    [InlineData("project", "episode", "move", "--project", "demo", "--id", "e1", "--before", "e2", "--season", "season-1")]
    [InlineData("project", "tree", "--project", "demo", "--before", "s2")]
    [InlineData("project", "series", "create", "--project", "demo", "--id", "s1", "--title", "S", "--before", "s2")]
    public void Rejects_invalid_project_commands(params string[] args)
    {
        var parsed = CommandArguments.Parse(args);

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.NotNull(parsed.Error);
    }
}
