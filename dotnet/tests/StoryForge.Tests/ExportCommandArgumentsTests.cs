using StoryForge.App;
using StoryForge.ShortDrama.Exports;

namespace StoryForge.Tests;

public sealed class ExportCommandArgumentsTests
{
    [Fact]
    public void Parses_an_episode_export_with_a_profile()
    {
        var parsed = ExportCommandArguments.Parse(new[]
        {
            "episode", "--project", "demo", "--episode", "episode-1",
            "--out", "episode.md", "--profile", "fountain", "--projects", "projects",
        });

        Assert.Equal(ExportAction.Episode, parsed.Action);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("episode-1", parsed.EpisodeId);
        Assert.Equal("fountain", parsed.ProfileName);
        Assert.Equal("episode.md", parsed.OutputPath);
        Assert.Equal("projects", parsed.ProjectsPath);
        Assert.Null(parsed.Error);
    }

    [Fact]
    public void Parses_credits_and_rolling_flag()
    {
        var parsed = ExportCommandArguments.Parse(new[]
        {
            "credits", "--project", "demo",
            "--credit", "Written by=J. Hollon",
            "--credit", "Produced by=Example Studio",
            "--rolling",
        });

        Assert.Equal(ExportAction.Credits, parsed.Action);
        Assert.True(parsed.RollingCredits);
        Assert.Collection(
            parsed.Credits,
            credit =>
            {
                Assert.Equal("Written by", credit.Role);
                Assert.Equal("J. Hollon", credit.Name);
            },
            credit =>
            {
                Assert.Equal("Produced by", credit.Role);
                Assert.Equal("Example Studio", credit.Name);
            });
    }

    [Fact]
    public void Parses_a_custom_profile()
    {
        var parsed = ExportCommandArguments.Parse(new[]
        {
            "profile", "--project", "demo", "--name", "youtube-cut",
            "--format", "fountain", "--platform", "youtube",
            "--marker", "[AD BREAK]", "--no-credits",
        });

        Assert.Equal(ExportAction.Profile, parsed.Action);
        Assert.NotNull(parsed.Profile);
        Assert.Equal("youtube-cut", parsed.Profile!.Name);
        Assert.Equal(ExportFormat.Fountain, parsed.Profile.Format);
        Assert.Equal("youtube", parsed.Profile.Platform);
        Assert.Equal("[AD BREAK]", parsed.Profile.InsertionMarker);
        Assert.False(parsed.Profile.IncludeCredits);
    }

    [Fact]
    public void Rejects_a_missing_required_output()
    {
        var parsed = ExportCommandArguments.Parse(new[]
        {
            "episode", "--project", "demo", "--episode", "episode-1",
        });

        Assert.Equal(ExportAction.Help, parsed.Action);
        Assert.Contains("--out is required", parsed.Error, StringComparison.Ordinal);
    }
}
