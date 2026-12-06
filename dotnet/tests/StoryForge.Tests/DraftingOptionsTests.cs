using StoryForge.Core.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftingOptionsTests
{
    [Fact]
    public void Derives_a_budget_from_the_runtime_target()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetMinutes: 8));

        Assert.Equal(1680, new DraftingOptions().EstimateMaxTokens(brief));
    }

    [Fact]
    public void Derives_a_budget_from_the_word_target()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 1000));

        Assert.Equal(1500, new DraftingOptions().EstimateMaxTokens(brief));
    }

    [Fact]
    public void Uses_the_configured_ratio()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetMinutes: 8));

        Assert.Equal(
            1344,
            new DraftingOptions { TokensPerWord = 1.2 }.EstimateMaxTokens(brief));
    }

    [Fact]
    public void Rounds_up()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 3));

        Assert.Equal(
            5,
            new DraftingOptions { TokensPerWord = 1.4 }.EstimateMaxTokens(brief));
    }

    [Fact]
    public void Adds_an_outline_allowance_to_the_planning_budget()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetMinutes: 8));

        Assert.Equal(
            1680 + DraftingOptions.PlanOutlineTokens,
            new DraftingOptions().EstimatePlanMaxTokens(brief));
    }

    [Fact]
    public void Returns_null_when_the_brief_has_no_length()
    {
        var brief = EpisodeBrief.Create("Solo", "One room.");

        Assert.Null(new DraftingOptions().EstimateMaxTokens(brief));
        Assert.Null(new DraftingOptions().EstimatePlanMaxTokens(brief));
    }

    [Fact]
    public void Returns_null_when_the_length_sets_no_target()
    {
        var brief = SampleData.Brief(length: new EpisodeLength());

        Assert.Null(new DraftingOptions().EstimateMaxTokens(brief));
        Assert.Null(new DraftingOptions().EstimatePlanMaxTokens(brief));
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(double.NaN)]
    [InlineData(double.PositiveInfinity)]
    public void Rejects_an_unusable_ratio(double tokensPerWord)
    {
        var options = new DraftingOptions { TokensPerWord = tokensPerWord };

        Assert.Throws<ArgumentOutOfRangeException>(() => options.Validate());
    }
}
