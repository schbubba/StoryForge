using StoryForge.App;

namespace StoryForge.Tests;

public sealed class EpisodeArgumentsTests
{
    [Fact]
    public void Parses_outline_with_project_context()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "outline", "--brief", "b.json", "--project", "demo",
            "--episode", "episode-1", "--projects", "workspace",
            "--provider", "colibri", "--model", "inkling",
        });

        Assert.Equal(EpisodeAction.Outline, parsed.Action);
        Assert.Equal("b.json", parsed.BriefPath);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("episode-1", parsed.EpisodeId);
        Assert.Equal("workspace", parsed.ProjectsPath);
        Assert.Equal("colibri", parsed.ProviderId);
        Assert.Equal("inkling", parsed.ModelId);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_approval_and_rejection()
    {
        var approve = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "approve", "--id", "outline-1", "--approver", "reviewer",
            "--notes", "Good.", "--drafts", "out",
        });
        var reject = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "reject", "--id", "outline-1", "--drafts", "out",
        });

        Assert.Equal(EpisodeAction.Approve, approve.Action);
        Assert.Equal("outline-1", approve.Id);
        Assert.Equal("reviewer", approve.Approver);
        Assert.Equal("Good.", approve.Notes);
        Assert.Equal(EpisodeAction.Reject, reject.Action);
        Assert.Null(reject.Error);
        Assert.Null(approve.Error);
    }

    [Fact]
    public void Requires_a_brief_for_outline_and_an_id_for_the_rest()
    {
        var noBrief = EpisodeCommandArguments.Parse(new[] { "episode", "outline" });
        var noId = EpisodeCommandArguments.Parse(new[] { "episode", "plan" });

        Assert.Equal(EpisodeAction.Help, noBrief.Action);
        Assert.Contains("--brief", noBrief.Error, StringComparison.Ordinal);
        Assert.Equal(EpisodeAction.Help, noId.Action);
        Assert.Contains("--id", noId.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Parses_scene_generation_and_assembly()
    {
        var generate = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "generate", "--id", "outline-1", "--scene", "scene-02",
            "--provider", "colibri", "--model", "inkling",
        });
        var assemble = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "assemble", "--id", "outline-1",
        });

        Assert.Equal(EpisodeAction.Generate, generate.Action);
        Assert.Equal("scene-02", generate.SceneId);
        Assert.Equal("colibri", generate.ProviderId);
        Assert.Equal(EpisodeAction.Assemble, assemble.Action);
        Assert.Null(assemble.Error);
    }

    [Fact]
    public void Rejects_scene_option_for_assembly()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "assemble", "--id", "outline-1", "--scene", "scene-01",
        });

        Assert.Equal(EpisodeAction.Help, parsed.Action);
        Assert.Contains("Unknown argument", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Help_has_no_error()
    {
        var parsed = EpisodeCommandArguments.Parse(new[] { "episode", "--help" });

        Assert.Equal(EpisodeAction.Help, parsed.Action);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Rejects_project_and_drafts_together()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "show", "--id", "outline-1", "--project", "demo", "--drafts", "out",
        });

        Assert.Equal(EpisodeAction.Help, parsed.Action);
        Assert.Contains("cannot be used together", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_provider_for_review_actions()
    {
        var parsed = EpisodeCommandArguments.Parse(new[]
        {
            "episode", "show", "--id", "outline-1", "--provider", "colibri",
        });

        Assert.Equal(EpisodeAction.Help, parsed.Action);
        Assert.Contains("Unknown argument", parsed.Error, StringComparison.Ordinal);
    }
}
