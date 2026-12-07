using StoryForge.App;

namespace StoryForge.Tests;

public sealed class JobCommandArgumentsTests
{
    [Fact]
    public void Parses_start_options()
    {
        var parsed = JobCommandArguments.Parse(new[]
        {
            "job", "start", "--project", "demo", "--episode", "episode-1",
            "--brief", "brief.json", "--provider", "mock", "--model", "small",
            "--projects", "projects",
        });

        Assert.Equal(JobAction.Start, parsed.Action);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("episode-1", parsed.EpisodeId);
        Assert.Equal("brief.json", parsed.BriefPath);
        Assert.Equal("mock", parsed.ProviderId);
        Assert.Equal("small", parsed.ModelId);
        Assert.Equal("projects", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Start_requires_a_brief()
    {
        var parsed = JobCommandArguments.Parse(new[]
        {
            "job", "start", "--project", "demo",
        });

        Assert.Equal(JobAction.Help, parsed.Action);
        Assert.Contains("--brief", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Status_requires_a_job_id()
    {
        var parsed = JobCommandArguments.Parse(new[]
        {
            "job", "status", "--project", "demo",
        });

        Assert.Equal(JobAction.Help, parsed.Action);
        Assert.Contains("--id", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_unknown_options()
    {
        var parsed = JobCommandArguments.Parse(new[]
        {
            "job", "list", "--project", "demo", "--brief", "brief.json",
        });

        Assert.Equal(JobAction.Help, parsed.Action);
        Assert.Contains("Unknown argument", parsed.Error, StringComparison.Ordinal);
    }
}
