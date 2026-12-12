using StoryForge.ShortDrama.Jobs;

namespace StoryForge.Tests;

public sealed class QaSamplingPlanTests
{
    private static readonly string[] Items =
    {
        "episode-1", "episode-2", "episode-3", "episode-4", "episode-5",
    };

    [Fact]
    public void First_selects_the_requested_prefix_and_records_the_policy()
    {
        var decisions = QaSamplingPlan.First(2).Select(Items);

        Assert.Equal(5, decisions.Count);
        Assert.True(decisions[0].Sampled);
        Assert.True(decisions[1].Sampled);
        Assert.False(decisions[2].Sampled);
        Assert.Equal("first:2", decisions[0].Reason);
        Assert.Equal("first:2:not-selected", decisions[2].Reason);
    }

    [Fact]
    public void Quarter_points_select_distinct_positions()
    {
        var decisions = QaSamplingPlan.QuarterPoints.Select(Items);

        Assert.Equal(
            new[] { true, true, true, true, false },
            decisions.Select(decision => decision.Sampled).ToArray());
    }

    [Fact]
    public void Rate_is_reproducible_for_the_same_seed_and_items()
    {
        var first = QaSamplingPlan.RateOf(0.4, seed: 7).Select(Items);
        var second = QaSamplingPlan.RateOf(0.4, seed: 7).Select(Items);
        var all = QaSamplingPlan.RateOf(1.0, seed: 7).Select(Items);

        Assert.Equal(
            first.Select(decision => decision.Sampled),
            second.Select(decision => decision.Sampled));
        Assert.All(all, decision => Assert.True(decision.Sampled));
        Assert.Contains("seed:7", first[0].Reason, StringComparison.Ordinal);
    }

    [Fact]
    public void None_selects_nothing()
    {
        var decisions = QaSamplingPlan.None.Select(Items);

        Assert.All(decisions, decision => Assert.False(decision.Sampled));
        Assert.Equal("policy:none", decisions[0].Reason);
    }

    [Theory]
    [InlineData("first:0")]
    [InlineData("first:many")]
    [InlineData("rate:0")]
    [InlineData("rate:1.5")]
    [InlineData("sometimes")]
    public void Rejects_invalid_plans(string text)
    {
        Assert.Throws<FormatException>(() => QaSamplingPlan.Parse(text));
    }

    [Theory]
    [InlineData("none", QaSamplingMode.None)]
    [InlineData("first:3", QaSamplingMode.First)]
    [InlineData("quarters", QaSamplingMode.QuarterPoints)]
    [InlineData("rate:0.25", QaSamplingMode.Rate)]
    public void Parses_supported_plans(string text, QaSamplingMode mode)
    {
        Assert.Equal(mode, QaSamplingPlan.Parse(text).Mode);
    }
}
