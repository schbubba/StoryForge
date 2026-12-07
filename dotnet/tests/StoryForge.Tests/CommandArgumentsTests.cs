using StoryForge.App;

namespace StoryForge.Tests;

public sealed class CommandArgumentsTests
{
    [Fact]
    public void Parses_the_draft_command_and_its_brief_path()
    {
        var parsed = CommandArguments.Parse(new[] { "draft", "--brief", "briefs/example.json" });

        Assert.Equal(CommandKind.Draft, parsed.Kind);
        Assert.Equal("briefs/example.json", parsed.BriefPath);
        Assert.Null(parsed.DraftsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_an_optional_drafts_directory_in_either_order()
    {
        var parsed = CommandArguments.Parse(
            new[] { "draft", "--drafts", "out", "--brief", "briefs/example.json" });

        Assert.Equal(CommandKind.Draft, parsed.Kind);
        Assert.Equal("briefs/example.json", parsed.BriefPath);
        Assert.Equal("out", parsed.DraftsPath);
    }

    [Fact]
    public void Parses_doctor_with_and_without_a_brief()
    {
        var plain = CommandArguments.Parse(new[] { "doctor" });
        var withBrief = CommandArguments.Parse(new[] { "doctor", "--brief", "b.json" });

        Assert.Equal(CommandKind.Doctor, plain.Kind);
        Assert.Null(plain.BriefPath);
        Assert.Equal("b.json", withBrief.BriefPath);
        Assert.Null(withBrief.Error);
    }

    [Fact]
    public void Parses_validate_with_its_brief_path()
    {
        var parsed = CommandArguments.Parse(
            new[] { "validate", "--brief", "briefs/example.json" });

        Assert.Equal(CommandKind.Validate, parsed.Kind);
        Assert.Equal("briefs/example.json", parsed.BriefPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_validate_with_only_a_project()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "validate", "--project", "demo", "--projects", "workspace",
        });

        Assert.Equal(CommandKind.Validate, parsed.Kind);
        Assert.Null(parsed.BriefPath);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("workspace", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Rejects_a_validate_episode_without_a_brief()
    {
        var parsed = CommandArguments.Parse(
            new[] { "validate", "--project", "demo", "--episode", "episode-1" });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.NotNull(parsed.Error);
        Assert.Contains("'--episode' requires '--brief'", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parses_project_context_with_a_budget()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "context", "--project", "demo", "--episode", "episode-one",
            "--brief", "b.json", "--max-characters", "500", "--projects", "workspace",
        });

        Assert.Equal(CommandKind.ProjectContext, parsed.Kind);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("episode-one", parsed.EpisodeId);
        Assert.Equal("b.json", parsed.BriefPath);
        Assert.Equal(500, parsed.MaxCharacters);
        Assert.Equal("workspace", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Theory]
    [InlineData("project", "context", "--project", "demo", "--episode", "episode-one")]
    [InlineData("project", "context", "--project", "demo", "--brief", "b.json")]
    public void Rejects_project_context_without_required_options(params string[] args)
    {
        var parsed = CommandArguments.Parse(args);

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.NotNull(parsed.Error);
    }

    [Fact]
    public void Rejects_a_non_positive_context_budget()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "project", "context", "--project", "demo", "--episode", "episode-one",
            "--brief", "b.json", "--max-characters", "0",
        });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("--max-characters", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parses_project_and_episode_selection_for_draft_and_validate()
    {
        var draft = CommandArguments.Parse(new[]
        {
            "draft", "--brief", "b.json", "--project", "demo", "--episode", "episode-1",
            "--projects", "workspace",
        });
        var validate = CommandArguments.Parse(new[]
        {
            "validate", "--project", "demo", "--episode", "episode-1", "--brief", "b.json",
        });

        Assert.Equal(CommandKind.Draft, draft.Kind);
        Assert.Equal("demo", draft.ProjectId);
        Assert.Equal("episode-1", draft.EpisodeId);
        Assert.Equal("workspace", draft.ProjectsPath);
        Assert.Equal(CommandKind.Validate, validate.Kind);
        Assert.Equal("demo", validate.ProjectId);
        Assert.Equal("episode-1", validate.EpisodeId);
        Assert.Null(draft.Error);
        Assert.Null(validate.Error);
    }

    [Fact]
    public void Rejects_project_and_drafts_together()
    {
        var parsed = CommandArguments.Parse(
            new[] { "draft", "--brief", "b.json", "--project", "demo", "--drafts", "out" });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("cannot be used together", parsed.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("draft", "--brief", "b.json", "--episode", "episode-1")]
    [InlineData("validate", "--brief", "b.json", "--episode", "episode-1")]
    public void Rejects_an_episode_without_a_project(params string[] args)
    {
        var parsed = CommandArguments.Parse(args);

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("requires '--project'", parsed.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("draft", "--brief", "b.json", "--projects", "workspace")]
    [InlineData("validate", "--brief", "b.json", "--projects", "workspace")]
    public void Rejects_a_projects_root_without_a_project(params string[] args)
    {
        var parsed = CommandArguments.Parse(args);

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("requires '--project'", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parses_doctor_smoke_with_and_without_a_brief()
    {
        var plain = CommandArguments.Parse(new[] { "doctor", "--smoke" });
        var withBrief = CommandArguments.Parse(
            new[] { "doctor", "--smoke", "--brief", "briefs/smoke.json" });

        Assert.Equal(CommandKind.Doctor, plain.Kind);
        Assert.True(plain.Smoke);
        Assert.Null(plain.BriefPath);
        Assert.True(withBrief.Smoke);
        Assert.Equal("briefs/smoke.json", withBrief.BriefPath);
        Assert.Null(withBrief.Error);
    }

    [Fact]
    public void Parses_provider_and_model_selection_for_draft_and_doctor()
    {
        var draft = CommandArguments.Parse(new[]
        {
            "draft", "--brief", "b.json", "--provider", "colibri", "--model", "inkling",
        });
        var doctor = CommandArguments.Parse(new[]
        {
            "doctor", "--model", "inkling", "--provider", "colibri",
        });

        Assert.Equal(CommandKind.Draft, draft.Kind);
        Assert.Equal("colibri", draft.ProviderId);
        Assert.Equal("inkling", draft.ModelId);
        Assert.Equal(CommandKind.Doctor, doctor.Kind);
        Assert.Equal("colibri", doctor.ProviderId);
        Assert.Equal("inkling", doctor.ModelId);
        Assert.Null(draft.Error);
        Assert.Null(doctor.Error);
    }

    [Fact]
    public void Parses_compare_with_an_optional_drafts_directory()
    {
        var plain = CommandArguments.Parse(new[] { "compare" });
        var withDirectory = CommandArguments.Parse(new[] { "compare", "--drafts", "out" });

        Assert.Equal(CommandKind.Compare, plain.Kind);
        Assert.Null(plain.DraftsPath);
        Assert.Equal("out", withDirectory.DraftsPath);
        Assert.Null(withDirectory.Error);
    }

    [Fact]
    public void Parses_rate_with_a_score_notes_and_directory()
    {
        var parsed = CommandArguments.Parse(new[]
        {
            "rate", "--id", "20261206T093000Z-req9", "--score", "4",
            "--notes", "Tight middle, weak ending.", "--drafts", "out",
        });

        Assert.Equal(CommandKind.Rate, parsed.Kind);
        Assert.Equal("20261206T093000Z-req9", parsed.RecordId);
        Assert.Equal(4, parsed.Score);
        Assert.Equal("Tight middle, weak ending.", parsed.Notes);
        Assert.Equal("out", parsed.DraftsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_rate_without_notes()
    {
        var parsed = CommandArguments.Parse(
            new[] { "rate", "--id", "rec", "--score", "1" });

        Assert.Equal(CommandKind.Rate, parsed.Kind);
        Assert.Equal(1, parsed.Score);
        Assert.Null(parsed.Notes);
    }

    [Theory]
    [InlineData("0")]
    [InlineData("6")]
    [InlineData("-1")]
    [InlineData("abc")]
    [InlineData("4.5")]
    public void Rejects_a_score_outside_the_scale(string score)
    {
        var parsed = CommandArguments.Parse(
            new[] { "rate", "--id", "rec", "--score", score });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("1 to 5", parsed.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("rate")]
    [InlineData("rate", "--id", "rec")]
    [InlineData("rate", "--score", "3")]
    public void Requires_an_id_and_a_score_for_rate(params string[] args)
    {
        var parsed = CommandArguments.Parse(args);

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.NotNull(parsed.Error);
        Assert.Contains("required", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Prints_usage_for_help_without_an_error()
    {
        var parsed = CommandArguments.Parse(new[] { "--help" });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Requires_a_command()
    {
        var parsed = CommandArguments.Parse(Array.Empty<string>());

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("A command is required", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_unknown_command()
    {
        var parsed = CommandArguments.Parse(new[] { "render" });

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("Unknown command 'render'", parsed.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("draft", "--stream")]
    [InlineData("draft", "--smoke")]
    [InlineData("doctor", "--drafts", "out")]
    [InlineData("validate", "--model", "m")]
    [InlineData("compare", "--brief", "b.json")]
    [InlineData("compare", "--provider", "colibri")]
    [InlineData("rate", "--id", "rec", "--score", "3", "--model", "m")]
    [InlineData("rate", "--id", "rec", "--score", "3", "--brief", "b.json")]
    public void Rejects_an_argument_the_command_does_not_take(params string[] args)
    {
        var parsed = CommandArguments.Parse(args);

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("Unknown argument", parsed.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("draft")]
    [InlineData("draft", "--brief")]
    [InlineData("draft", "--drafts", "out")]
    [InlineData("validate")]
    public void Requires_a_brief_path_for_draft_and_validate(params string[] args)
    {
        var parsed = CommandArguments.Parse(args);

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.NotNull(parsed.Error);
        Assert.Contains("--brief", parsed.Error, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("draft", "--brief", "b.json", "--drafts")]
    [InlineData("draft", "--brief", "b.json", "--provider")]
    [InlineData("doctor", "--brief")]
    [InlineData("doctor", "--model")]
    [InlineData("rate", "--id", "rec", "--score")]
    [InlineData("rate", "--id", "rec", "--score", "3", "--notes")]
    public void Rejects_an_option_without_a_value(params string[] args)
    {
        var parsed = CommandArguments.Parse(args);

        Assert.Equal(CommandKind.Help, parsed.Kind);
        Assert.Contains("needs a value", parsed.Error, StringComparison.Ordinal);
    }
}
