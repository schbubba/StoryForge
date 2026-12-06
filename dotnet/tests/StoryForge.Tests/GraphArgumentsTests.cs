using StoryForge.App;

namespace StoryForge.Tests;

public sealed class GraphArgumentsTests
{
    [Fact]
    public void Parses_a_version_listing_query()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "graph", "--project", "demo", "--artifact", "episode-1:episodeDraft",
            "--projects", "out",
        });

        Assert.Equal(CommandKind.Graph, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("episode-1:episodeDraft", parsed.ArtifactId);
        Assert.Null(parsed.ArtifactVersion);
        Assert.False(parsed.Trace);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_a_version_and_trace_query()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "graph", "--project", "demo", "--artifact", "episode-1:episodeDraft",
            "--version", "2", "--trace",
        });

        Assert.Equal(CommandKind.Graph, parsed.Kind);
        Assert.Equal(2, parsed.ArtifactVersion);
        Assert.True(parsed.Trace);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_a_head_trace_without_a_version()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "graph", "--project", "demo", "--artifact", "episode-1:episodeDraft",
            "--trace",
        });

        Assert.Equal(CommandKind.Graph, parsed.Kind);
        Assert.Null(parsed.ArtifactVersion);
        Assert.True(parsed.Trace);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("1.5")]
    public void Rejects_a_non_positive_version(string version)
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "graph", "--project", "demo", "--artifact", "episode-1:episodeDraft",
            "--version", version,
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Equal("Option '--version' must be a positive integer.", parsed.Error);
    }

    [Fact]
    public void Requires_a_project()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "graph", "--artifact", "episode-1:episodeDraft",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Equal("Option '--project' is required.", parsed.Error);
    }

    [Fact]
    public void Requires_an_artifact()
    {
        var parsed = CommandArguments.Parse(new[] { "graph", "--project", "demo" });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Equal("Option '--artifact' is required.", parsed.Error);
    }

    [Fact]
    public void Rejects_trace_for_another_command()
    {
        var parsed = CommandArguments.Parse(
            new[] { "draft", "--brief", "b.json", "--trace" });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Equal("Unknown argument '--trace' for 'draft'.", parsed.Error);
    }

    [Fact]
    public void Rejects_id_for_graph()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "graph", "--project", "demo", "--artifact", "x", "--id", "y",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Equal("Unknown argument '--id' for 'graph'.", parsed.Error);
    }
}
