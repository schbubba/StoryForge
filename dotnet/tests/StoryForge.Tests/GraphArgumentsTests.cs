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
    public void Parses_a_family_inventory_query_without_an_artifact()
    {
        var parsed = CommandArguments.Parse(new[] { "graph", "--project", "demo" });

        Assert.Equal(CommandKind.Graph, parsed.Kind);
        Assert.Null(parsed.ArtifactId);
        Assert.False(parsed.Trace);
        Assert.False(parsed.Inputs);
        Assert.Null(parsed.Error);
    }

    [Theory]
    [InlineData("--version", "Option '--version' requires '--artifact'.")]
    [InlineData("--trace", "Option '--trace' requires '--artifact'.")]
    [InlineData("--inputs", "Option '--inputs' requires '--artifact'.")]
    public void Rejects_version_trace_or_inputs_without_an_artifact(
        string option,
        string expected)
    {
        var args = option == "--version"
            ? new[] { "graph", "--project", "demo", option, "2" }
            : new[] { "graph", "--project", "demo", option };

        var parsed = CommandArguments.Parse(args);

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Equal(expected, parsed.Error);
    }

    [Fact]
    public void Parses_direct_inputs_for_a_version()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "graph", "--project", "demo", "--artifact", "episode-1:episodeDraft",
            "--version", "1", "--inputs",
        });

        Assert.Equal(CommandKind.Graph, parsed.Kind);
        Assert.Equal(1, parsed.ArtifactVersion);
        Assert.True(parsed.Inputs);
        Assert.False(parsed.Trace);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_direct_inputs_for_the_head()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "graph", "--project", "demo", "--artifact", "episode-1:episodeDraft",
            "--inputs",
        });

        Assert.Equal(CommandKind.Graph, parsed.Kind);
        Assert.Null(parsed.ArtifactVersion);
        Assert.True(parsed.Inputs);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Rejects_trace_and_inputs_together()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "graph", "--project", "demo", "--artifact", "episode-1:episodeDraft",
            "--trace", "--inputs",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Equal(
            "Options '--trace' and '--inputs' cannot be used together.",
            parsed.Error);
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
