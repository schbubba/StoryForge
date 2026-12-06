using StoryForge.App;

namespace StoryForge.Tests;

public sealed class DraftArgumentsTests
{
    [Fact]
    public void Parses_the_draft_command_and_its_brief_path()
    {
        var parsed = DraftArguments.Parse(new[] { "draft", "--brief", "briefs/example.json" });

        Assert.Equal(DraftInvocationKind.Draft, parsed.Kind);
        Assert.Equal("briefs/example.json", parsed.BriefPath);
        Assert.Null(parsed.DraftsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_an_optional_drafts_directory_in_either_order()
    {
        var parsed = DraftArguments.Parse(
            new[] { "draft", "--drafts", "out", "--brief", "briefs/example.json" });

        Assert.Equal(DraftInvocationKind.Draft, parsed.Kind);
        Assert.Equal("briefs/example.json", parsed.BriefPath);
        Assert.Equal("out", parsed.DraftsPath);
    }

    [Fact]
    public void Prints_usage_for_help_without_an_error()
    {
        var parsed = DraftArguments.Parse(new[] { "--help" });

        Assert.Equal(DraftInvocationKind.Help, parsed.Kind);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Requires_a_command()
    {
        var parsed = DraftArguments.Parse(Array.Empty<string>());

        Assert.Equal(DraftInvocationKind.Help, parsed.Kind);
        Assert.Contains("A command is required", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_unknown_command()
    {
        var parsed = DraftArguments.Parse(new[] { "render" });

        Assert.Equal(DraftInvocationKind.Help, parsed.Kind);
        Assert.Contains("Unknown command 'render'", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_unknown_argument()
    {
        var parsed = DraftArguments.Parse(new[] { "draft", "--stream" });

        Assert.Equal(DraftInvocationKind.Help, parsed.Kind);
        Assert.Contains("Unknown argument '--stream'", parsed.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("draft", "--brief")]
    [InlineData("draft", "--drafts", "out")]
    public void Requires_a_brief_path(params string[] args)
    {
        var parsed = DraftArguments.Parse(args);

        Assert.Equal(DraftInvocationKind.Help, parsed.Kind);
        Assert.NotNull(parsed.Error);
        Assert.Contains("--brief", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_drafts_option_without_a_value()
    {
        var parsed = DraftArguments.Parse(new[] { "draft", "--brief", "b.json", "--drafts" });

        Assert.Equal(DraftInvocationKind.Help, parsed.Kind);
        Assert.Contains("'--drafts' needs a value", parsed.Error, StringComparison.Ordinal);
    }
}
