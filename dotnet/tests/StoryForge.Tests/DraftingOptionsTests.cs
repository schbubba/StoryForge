using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftingOptionsTests
{
    [Fact]
    public void Derives_a_budget_from_the_runtime_target()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetMinutes: 8));

        Assert.Equal(2240, new DraftingOptions().EstimateMaxTokens(brief));
    }

    [Fact]
    public void Derives_a_budget_from_the_word_target()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 1000));

        Assert.Equal(2000, new DraftingOptions().EstimateMaxTokens(brief));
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
    public void Default_scene_budget_covers_prose_above_one_and_a_half_tokens_per_word()
    {
        var targetWords = 200;
        var observedTokens = (int)Math.Ceiling(targetWords * 1.6);
        var budget = new DraftingOptions().EstimateSceneMaxTokens(targetWords);

        Assert.Equal(400, budget);
        Assert.True(budget > observedTokens);
    }

    [Fact]
    public void Adds_an_outline_allowance_to_the_planning_budget()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetMinutes: 8));

        Assert.Equal(
            2240 + DraftingOptions.PlanOutlineTokens,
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

    [Fact]
    public void Draft_character_limit_tracks_the_requested_word_count()
    {
        var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 1000));

        Assert.Equal(
            1000 * 8 + DraftingOptions.DraftCharacterMargin,
            new DraftingOptions().MaximumDraftCharactersFor(brief));
    }

    [Fact]
    public void Draft_character_limit_has_a_default_and_an_absolute_cap()
    {
        var noLength = EpisodeBrief.Create("Solo", "One room.");

        Assert.Equal(
            DraftingOptions.DefaultDraftCharacters,
            new DraftingOptions().MaximumDraftCharactersFor(noLength));
        Assert.Equal(
            DraftingOptions.MaximumDraftCharacters,
            new DraftingOptions().MaximumSceneDraftCharacters(int.MaxValue));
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
