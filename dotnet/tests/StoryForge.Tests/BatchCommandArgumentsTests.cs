using StoryForge.App;

namespace StoryForge.Tests;

public sealed class BatchCommandArgumentsTests
{
    [Fact]
    public void Parses_start_options_and_defaults_concurrency()
    {
        var parsed = BatchCommandArguments.Parse(new[]
        {
            "batch", "start", "--project", "demo", "--manifest", "batch.json",
            "--provider", "local", "--model", "small", "--projects", "projects",
        });

        Assert.Equal(BatchAction.Start, parsed.Action);
        Assert.Equal("demo", parsed.ProjectId);
        Assert.Equal("batch.json", parsed.ManifestPath);
        Assert.Equal(2, parsed.Concurrency);
        Assert.Equal("local", parsed.ProviderId);
        Assert.Equal("small", parsed.ModelId);
    }

    [Fact]
    public void Status_requires_a_batch_id()
    {
        var parsed = BatchCommandArguments.Parse(new[]
        {
            "batch", "status", "--project", "demo",
        });

        Assert.Equal(BatchAction.Help, parsed.Action);
        Assert.Contains("--id", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_non_positive_concurrency()
    {
        var parsed = BatchCommandArguments.Parse(new[]
        {
            "batch", "start", "--project", "demo", "--manifest", "batch.json",
            "--concurrency", "0",
        });

        Assert.Equal(BatchAction.Help, parsed.Action);
        Assert.Contains("positive integer", parsed.Error, StringComparison.Ordinal);
    }

    [Fact]
    public void Start_requires_a_manifest()
    {
        var parsed = BatchCommandArguments.Parse(new[]
        {
            "batch", "start", "--project", "demo",
        });

        Assert.Equal(BatchAction.Help, parsed.Action);
        Assert.Contains("--manifest", parsed.Error, StringComparison.Ordinal);
    }
}
