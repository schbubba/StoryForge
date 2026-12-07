using StoryForge.App;

namespace StoryForge.Tests;

public sealed class ArtifactDiffArgumentsTests
{
    [Fact]
    public void Parses_two_versions_of_one_artifact()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "diff", "--project", "demo", "--artifact", "ep-1:episodeDraft",
            "--from", "1", "--to", "2", "--projects", "out",
        });

        Assert.Equal(CommandKind.Diff, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("ep-1:episodeDraft", parsed.ArtifactId);
        Assert.Equal(1, parsed.FromArtifactVersion);
        Assert.Equal(2, parsed.ToArtifactVersion);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Theory]
    [InlineData("--project", "demo", "Option '--artifact' is required.")]
    [InlineData("--artifact", "ep-1:episodeDraft", "Option '--project' is required.")]
    public void Requires_a_project_and_artifact(string option, string value, string expected)
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "diff", option, value, "--from", "1", "--to", "2",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Equal(expected, parsed.Error);
    }

    [Fact]
    public void Requires_both_versions()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "diff", "--project", "demo", "--artifact", "ep-1:episodeDraft",
            "--from", "1",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Equal("Option '--to' is required.", parsed.Error);
    }

    [Theory]
    [InlineData("--from", "0", "Option '--from' must be a positive integer.")]
    [InlineData("--to", "abc", "Option '--to' must be a positive integer.")]
    public void Rejects_an_invalid_version(string option, string value, string expected)
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "diff", "--project", "demo", "--artifact", "ep-1:episodeDraft",
            "--from", "1", "--to", "2", option, value,
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Equal(expected, parsed.Error);
    }
}
