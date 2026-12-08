using StoryForge.App;

namespace StoryForge.Tests;

public sealed class ProjectLocationArgumentsTests
{
    [Fact]
    public void Parses_location_create_with_repeated_lists_and_character_links()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "location", "create", "--project", "demo", "--id", "mill",
            "--name", "The Mill", "--description", "A stone mill.", "--layout", "Two floors.",
            "--atmosphere", "Damp.", "--prop", "Rope", "--prop", "Lantern",
            "--condition", "Flooded cellar", "--character", "mara", "--character", "ellis",
            "--projects", "out",
        });

        Assert.Equal(CommandKind.ProjectLocationCreate, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("mill", parsed.ProjectNodeId);
        Assert.Equal("The Mill", parsed.LocationName);
        Assert.Equal("A stone mill.", parsed.LocationDescription);
        Assert.Equal("Two floors.", parsed.LocationLayout);
        Assert.Equal("Damp.", parsed.LocationAtmosphere);
        Assert.Equal(new[] { "Rope", "Lantern" }, parsed.Props);
        Assert.Equal(new[] { "Flooded cellar" }, parsed.Conditions);
        Assert.Equal(new[] { "mara", "ellis" }, parsed.LocationCharacterIds);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_location_list_without_an_id()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "location", "list", "--project", "demo",
        });

        Assert.Equal(CommandKind.ProjectLocationList, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Null(parsed.ProjectNodeId);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_location_change_with_a_summary()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "location", "change", "--project", "demo", "--id", "mill",
            "--summary", "The east window was broken",
        });

        Assert.Equal(CommandKind.ProjectLocationChange, parsed.Kind);
        Assert.Equal("mill", parsed.ProjectNodeId);
        Assert.Equal("The east window was broken", parsed.ChangeSummary);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_location_change_with_an_episode()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "location", "change", "--project", "demo", "--id", "mill",
            "--summary", "The east window was broken", "--episode", "episode-one",
        });

        Assert.Equal(CommandKind.ProjectLocationChange, parsed.Kind);
        Assert.Equal("episode-one", parsed.EpisodeId);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Requires_a_name_for_location_create()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "location", "create", "--project", "demo", "--id", "mill",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("'--name' is required", parsed.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Requires_a_summary_for_location_change()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "location", "change", "--project", "demo", "--id", "mill",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("'--summary' is required", parsed.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Requires_at_least_one_field_for_location_update()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "location", "update", "--project", "demo", "--id", "mill",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("is required", parsed.Error!, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_unknown_location_argument()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "location", "show", "--project", "demo", "--id", "mill",
            "--summary", "nope",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("Unknown argument '--summary'", parsed.Error!, StringComparison.Ordinal);
    }
}
