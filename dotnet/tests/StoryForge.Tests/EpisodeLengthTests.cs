using StoryForge.Core.Episodes;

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
}
