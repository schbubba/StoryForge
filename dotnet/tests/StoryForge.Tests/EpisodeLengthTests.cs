using StoryForge.ShortDrama.Episodes;

namespace StoryForge.Tests;

public sealed class EpisodeLengthTests
{
    [Fact]
    public void Converts_minutes_at_the_given_rate()
    {
        var length = new EpisodeLength(targetMinutes: 8);

        Assert.Equal(1120, length.WordsAt(EpisodeLength.DefaultWordsPerMinute));
    }

    [Fact]
    public void Prefers_the_explicit_word_target()
    {
        var length = new EpisodeLength(targetMinutes: 8, targetWords: 600);

        Assert.Equal(600, length.WordsAt(EpisodeLength.DefaultWordsPerMinute));
    }

    [Fact]
    public void Returns_null_when_neither_form_is_set()
    {
        Assert.Null(new EpisodeLength().WordsAt(EpisodeLength.DefaultWordsPerMinute));
    }

    [Fact]
    public void Rejects_a_nonpositive_rate()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new EpisodeLength(targetMinutes: 8).WordsAt(0));
    }

    [Fact]
    public void Rejects_a_runtime_above_the_documented_maximum()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new EpisodeLength(targetMinutes: EpisodeLength.MaxMinutes + 1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new EpisodeLength(targetMinutes: int.MaxValue));
    }

    [Fact]
    public void Rejects_a_word_target_above_the_documented_maximum()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new EpisodeLength(targetWords: EpisodeLength.MaxWords + 1));
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new EpisodeLength(targetWords: int.MaxValue));
    }

    [Fact]
    public void Accepts_the_documented_maximums()
    {
        Assert.Equal(
            EpisodeLength.MaxWords,
            new EpisodeLength(targetMinutes: EpisodeLength.MaxMinutes)
                .WordsAt(EpisodeLength.DefaultWordsPerMinute));
        Assert.Equal(
            EpisodeLength.MaxWords,
            new EpisodeLength(targetWords: EpisodeLength.MaxWords)
                .WordsAt(EpisodeLength.DefaultWordsPerMinute));
    }

    [Fact]
    public void Every_accepted_runtime_converts_to_a_positive_target()
    {
        foreach (var minutes in new[] { 1, 2, 90, EpisodeLength.MaxMinutes })
        {
            var words = new EpisodeLength(targetMinutes: minutes)
                .WordsAt(EpisodeLength.DefaultWordsPerMinute);

            Assert.InRange(words!.Value, 1, EpisodeLength.MaxWords);
        }
    }

    [Fact]
    public void Rejects_a_rate_that_would_move_the_maximum_runtime_past_the_word_maximum()
    {
        var exception = Assert.Throws<ArgumentOutOfRangeException>(
            () => new EpisodeLength(targetMinutes: EpisodeLength.MaxMinutes)
                .WordsAt(int.MaxValue));

        Assert.Contains("maximum", exception.Message, StringComparison.OrdinalIgnoreCase);
    }
}
