using StoryForge.ShortDrama.Episodes;

namespace StoryForge.Tests;

public sealed class EpisodeBriefTests
{
    [Fact]
    public void Trims_every_supplied_text_field()
    {
        var brief = EpisodeBrief.Create(
            "  The Quiet Part  ",
            "  A dispatcher answers.  ",
            "  Wry.  ",
            constraints: new[] { "  No ghosts.  " });

        Assert.Equal("The Quiet Part", brief.Title);
        Assert.Equal("A dispatcher answers.", brief.Premise);
        Assert.Equal("Wry.", brief.Tone);
        Assert.Equal("No ghosts.", Assert.Single(brief.Constraints.ToArray()));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Rejects_a_blank_title(string title)
    {
        var exception = Assert.Throws<ArgumentException>(() => EpisodeBrief.Create(title, "A premise."));
        Assert.Contains("Title is required", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    public void Rejects_a_blank_premise(string premise)
    {
        var exception = Assert.Throws<ArgumentException>(() => EpisodeBrief.Create("Title", premise));
        Assert.Contains("Premise is required", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_title_beyond_the_limit()
    {
        var title = new string('t', EpisodeBrief.TitleMaxLength + 1);
        var exception = Assert.Throws<ArgumentException>(() => EpisodeBrief.Create(title, "A premise."));
        Assert.Contains(EpisodeBrief.TitleMaxLength.ToString(), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Accepts_a_title_exactly_at_the_limit()
    {
        var title = new string('t', EpisodeBrief.TitleMaxLength);
        Assert.Equal(title, EpisodeBrief.Create(title, "A premise.").Title);
    }

    [Fact]
    public void Rejects_a_premise_beyond_the_limit()
    {
        var premise = new string('p', EpisodeBrief.PremiseMaxLength + 1);
        Assert.Throws<ArgumentException>(() => EpisodeBrief.Create("Title", premise));
    }

    [Fact]
    public void Treats_a_whitespace_tone_as_absent()
    {
        Assert.Null(EpisodeBrief.Create("Title", "Premise", tone: "   ").Tone);
    }

    [Fact]
    public void Rejects_a_tone_beyond_the_limit()
    {
        var tone = new string('o', EpisodeBrief.ToneMaxLength + 1);
        Assert.Throws<ArgumentException>(() => EpisodeBrief.Create("Title", "Premise", tone));
    }

    [Fact]
    public void Keeps_constraints_in_author_order_and_copies_them()
    {
        var source = new List<string> { "First", "Second" };

        var brief = EpisodeBrief.Create("Title", "Premise", constraints: source);

        source.Add("Third");
        source[0] = "Changed";

        Assert.Equal(new[] { "First", "Second" }, brief.Constraints.ToArray());
    }

    [Fact]
    public void Rejects_an_empty_constraint()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => EpisodeBrief.Create("Title", "Premise", constraints: new[] { "Fine", "  " }));
        Assert.Contains("Constraint 2", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_more_constraints_than_the_limit()
    {
        var constraints = Enumerable
            .Range(0, EpisodeBrief.MaxConstraints + 1)
            .Select(index => $"Constraint {index}");

        Assert.Throws<ArgumentOutOfRangeException>(
            () => EpisodeBrief.Create("Title", "Premise", constraints: constraints));
    }

    [Fact]
    public void Rejects_a_constraint_beyond_the_limit()
    {
        var constraint = new string('c', EpisodeBrief.ConstraintMaxLength + 1);
        Assert.Throws<ArgumentException>(
            () => EpisodeBrief.Create("Title", "Premise", constraints: new[] { constraint }));
    }

    [Fact]
    public void Normalises_and_deduplicates_typed_constraints()
    {
        var brief = EpisodeBrief.Create(
            "Title",
            "Premise",
            bannedTerms: new[] { "  ghost  ", "GHOST", "cell   phone" },
            requiredMentions: new[] { "Sea  Salt" },
            maxScenes: 6);

        Assert.Equal(new[] { "ghost", "cell phone" }, brief.BannedTerms.ToArray());
        Assert.Equal(new[] { "Sea Salt" }, brief.RequiredMentions.ToArray());
        Assert.Equal(6, brief.MaxScenes);
    }

    [Fact]
    public void Rejects_a_term_that_is_both_banned_and_required()
    {
        var exception = Assert.Throws<ArgumentException>(() => EpisodeBrief.Create(
            "Title",
            "Premise",
            bannedTerms: new[] { "ghost" },
            requiredMentions: new[] { "GHOST" }));

        Assert.Contains("both banned and required", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    [InlineData(EpisodeBrief.MaxScenesLimit + 1)]
    public void Rejects_a_scene_limit_outside_the_range(int maxScenes)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => EpisodeBrief.Create("Title", "Premise", maxScenes: maxScenes));
    }

    [Fact]
    public void Rejects_more_typed_terms_than_the_limit()
    {
        var terms = Enumerable
            .Range(0, EpisodeBrief.MaxBannedTerms + 1)
            .Select(index => $"term {index}");

        Assert.Throws<ArgumentOutOfRangeException>(() => EpisodeBrief.Create(
            "Title", "Premise", bannedTerms: terms));
    }

    [Fact]
    public void Has_no_typed_constraints_by_default()
    {
        var brief = EpisodeBrief.Create("Title", "Premise");

        Assert.Empty(brief.BannedTerms);
        Assert.Empty(brief.RequiredMentions);
        Assert.Null(brief.MaxScenes);
    }

    [Fact]
    public void Has_no_constraints_or_length_by_default()
    {
        var brief = EpisodeBrief.Create("Title", "Premise");

        Assert.Empty(brief.Constraints);
        Assert.Null(brief.Length);
    }

    [Theory]
    [InlineData(0, null)]
    [InlineData(-4, null)]
    [InlineData(null, 0)]
    [InlineData(null, -1)]
    public void Rejects_a_non_positive_length(int? minutes, int? words)
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => new EpisodeLength(minutes, words));
    }

    [Fact]
    public void Has_no_cast_by_default()
    {
        Assert.Empty(EpisodeBrief.Create("Title", "Premise").Cast);
    }

    [Fact]
    public void Keeps_cast_in_billing_order_and_copies_it()
    {
        var cast = new List<CastMember>
        {
            CastMember.Create("Mara Vance"),
            CastMember.Create("Ellis"),
        };

        var brief = EpisodeBrief.Create("Title", "Premise", cast: cast);

        cast.Add(CastMember.Create("Third"));
        cast[0] = CastMember.Create("Changed");

        Assert.Equal(new[] { "Mara Vance", "Ellis" }, brief.Cast.Select(member => member.Name).ToArray());
    }

    [Fact]
    public void Rejects_more_cast_members_than_the_limit()
    {
        var cast = Enumerable
            .Range(0, EpisodeBrief.MaxCastMembers + 1)
            .Select(index => CastMember.Create($"Member {index}"));

        Assert.Throws<ArgumentOutOfRangeException>(
            () => EpisodeBrief.Create("Title", "Premise", cast: cast));
    }

    [Fact]
    public void Accepts_cast_at_the_limit()
    {
        var cast = Enumerable
            .Range(0, EpisodeBrief.MaxCastMembers)
            .Select(index => CastMember.Create($"Member {index}"))
            .ToArray();

        Assert.Equal(
            EpisodeBrief.MaxCastMembers,
            EpisodeBrief.Create("Title", "Premise", cast: cast).Cast.ToArray().Length);
    }

    [Fact]
    public void Rejects_a_null_cast_member()
    {
        Assert.Throws<ArgumentException>(
            () => EpisodeBrief.Create("Title", "Premise", cast: new CastMember[] { null! }));
    }
}
