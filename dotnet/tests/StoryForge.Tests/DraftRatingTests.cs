using StoryForge.ShortDrama.Drafts;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftRatingTests
{
    [Theory]
    [InlineData(0)]
    [InlineData(6)]
    public void Rejects_a_score_outside_the_scale(int score)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new DraftRating(score, null, SampleData.Now));
    }

    [Fact]
    public void Trims_notes_and_treats_blank_notes_as_absent()
    {
        var trimmed = new DraftRating(3, "  Tight middle.  ", SampleData.Now);
        var blank = new DraftRating(3, "   ", SampleData.Now);

        Assert.Equal("Tight middle.", trimmed.Notes);
        Assert.Null(blank.Notes);
    }

    [Fact]
    public void Rejects_notes_beyond_the_limit()
    {
        Assert.Throws<ArgumentException>(() => new DraftRating(
            3,
            new string('n', DraftRating.NotesMaxLength + 1),
            SampleData.Now));
    }

    [Fact]
    public void Keeps_the_score_time_and_notes()
    {
        var rating = new DraftRating(5, "Ending lands.", SampleData.Now);

        Assert.Equal(5, rating.Score);
        Assert.Equal("Ending lands.", rating.Notes);
        Assert.Equal(SampleData.Now, rating.RatedAt);
    }
}
