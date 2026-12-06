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
    [InlineData("project", "create", "--id", "demo", "--title", "Demo", "--dry-run")]
    public void Rejects_invalid_project_commands(params string[] args)
    {
        var parsed = CommandArguments.Parse(args);

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.NotNull(parsed.Error);
    }
}
