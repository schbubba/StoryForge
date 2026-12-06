using StoryForge.App;

namespace StoryForge.Tests;

public sealed class ProjectCharacterArgumentsTests
{
    [Fact]
    public void Parses_character_create_with_repeated_lists_and_an_empty_appearance()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "character", "create", "--project", "demo", "--id", "mara",
            "--name", "Mara Vance", "--appearance", "", "--motivation", "Find the caller",
            "--motivation", "Keep the tape", "--knowledge", "The routing table",
            "--projects", "out",
        });

        Assert.Equal(CommandKind.ProjectCharacterCreate, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("mara", parsed.ProjectNodeId);
        Assert.Equal("Mara Vance", parsed.CharacterName);
        Assert.Equal(string.Empty, parsed.CharacterAppearance);
        Assert.Equal(new[] { "Find the caller", "Keep the tape" }, parsed.Motivations);
        Assert.Equal(new[] { "The routing table" }, parsed.Knowledge);
        Assert.Equal("out", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_character_list_without_an_id()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "character", "list", "--project", "demo",
        });

        Assert.Equal(CommandKind.ProjectCharacterList, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Null(parsed.ProjectNodeId);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_character_show_and_delete()
    {
        var show = CommandArguments.Parse(new[]
        {
            "project", "character", "show", "--project", "demo", "--id", "mara",
        });
        var delete = CommandArguments.Parse(new[]
        {
            "project", "character", "delete", "--project", "demo", "--id", "mara",
        });

        Assert.Equal(CommandKind.ProjectCharacterShow, show.Kind);
        Assert.Equal("mara", show.ProjectNodeId);
        Assert.Null(show.Error);
        Assert.Equal(CommandKind.ProjectCharacterDelete, delete.Kind);
        Assert.Equal("mara", delete.ProjectNodeId);
        Assert.Null(delete.Error);
    }

    [Fact]
    public void Requires_a_name_for_character_create()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "character", "create", "--project", "demo", "--id", "mara",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("'--name' is required", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Requires_a_field_for_character_update()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "character", "update", "--project", "demo", "--id", "mara",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("'--motivation'", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_empty_character_name()
    {
        var created = CommandArguments.Parse(new[]
        {
            "project", "character", "create", "--project", "demo", "--id", "mara",
            "--name", " ",
        });
        var updated = CommandArguments.Parse(new[]
        {
            "project", "character", "update", "--project", "demo", "--id", "mara",
            "--name", "",
        });

        Assert.Equal(CommandKind.Help, created.Kind);
        Assert.Contains("cannot be empty", created.Error, StringComparison.Ordinal);
        Assert.Equal(CommandKind.Help, updated.Kind);
        Assert.Contains("cannot be empty", updated.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Requires_a_project_and_an_id()
    {
        var noProject = CommandArguments.Parse(new[]
        {
            "project", "character", "show", "--id", "mara",
        });
        var noId = CommandArguments.Parse(new[]
        {
            "project", "character", "delete", "--project", "demo",
        });

        Assert.Contains("'--project' is required", noProject.Error, StringComparison.Ordinal);
        Assert.Contains("'--id' is required", noId.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_detail_option_on_character_delete()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "character", "delete", "--project", "demo", "--id", "mara",
            "--name", "Mara",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("Unknown argument", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_unknown_character_subcommand()
    {
        var parsed = CommandArguments.Parse(new[] { "project", "character", "rename" });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("Unknown 'project character' subcommand", parsed.Error, StringComparison.Ordinal);
    }
}
