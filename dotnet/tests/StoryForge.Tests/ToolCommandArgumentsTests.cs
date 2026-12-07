using StoryForge.App;

namespace StoryForge.Tests;

public sealed class ToolCommandArgumentsTests
{
    [Fact]
    public void Lists_tools()
    {
        var parsed = ToolCommandArguments.Parse(new[] { "tool", "list" });

        Assert.Equal(ToolAction.List, parsed.Action);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_a_run_with_the_default_tool()
    {
        var parsed = ToolCommandArguments.Parse(new[]
        {
            "tool", "run", "--project", "demo", "--artifact", "episode-1:episodeDraft",
            "--version", "2", "--projects", "work",
        });

        Assert.Equal(ToolAction.Run, parsed.Action);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("episode-1:episodeDraft", parsed.ArtifactId);
        Assert.Equal(2, parsed.Version);
        Assert.Equal(ToolCommandArguments.DefaultToolId, parsed.ToolId);
        Assert.Equal("work", parsed.ProjectsPath);
    }

    [Fact]
    public void Requires_project_artifact_and_version()
    {
        Assert.Equal(
            "'tool run' needs --project.",
            ToolCommandArguments.Parse(new[] { "tool", "run" }).Error);
        Assert.Equal(
            "'tool run' needs --artifact.",
            ToolCommandArguments.Parse(new[] { "tool", "run", "--project", "demo" }).Error);
        Assert.Equal(
            "'tool run' needs --version.",
            ToolCommandArguments.Parse(new[]
            {
                "tool", "run", "--project", "demo", "--artifact", "a",
            }).Error);
    }

    [Fact]
    public void Rejects_an_unknown_option_and_a_non_positive_version()
    {
        Assert.Equal(
            "Unknown option '--scene'.",
            ToolCommandArguments.Parse(new[]
            {
                "tool", "run", "--project", "demo", "--artifact", "a", "--version", "1",
                "--scene", "1",
            }).Error);
        Assert.Equal(
            "--version must be a positive integer.",
            ToolCommandArguments.Parse(new[]
            {
                "tool", "run", "--project", "demo", "--artifact", "a", "--version", "0",
            }).Error);
    }
}
