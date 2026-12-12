using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class CanonFactTests
{
    [Fact]
    public void Creates_a_proposed_fact_with_its_provenance()
    {
        var fact = CanonFact.Create(
            "mara-night-desk",
            "Mara worked eleven years on the night desk.",
            "Mara Vance",
            "episode-1:draft@2",
            SampleData.Now);

        Assert.Equal("mara-night-desk", fact.Id);
        Assert.Equal(
            "Mara worked eleven years on the night desk.",
            fact.Statement);
        Assert.Equal("Mara Vance", fact.Subject);
        Assert.Equal("episode-1:draft@2", fact.Source);
        Assert.Equal(CanonFactStatus.Proposed, fact.Status);
        Assert.False(fact.IsApproved);
        Assert.Null(fact.SupersedesId);
        Assert.Null(fact.DecidedAt);
        Assert.Null(fact.DecisionNote);
    }

    [Fact]
    public void Approve_records_the_time_and_note()
    {
        var fact = CanonFact.Create(
            "mara-night-desk",
            "Mara worked the night desk.",
            "Mara",
            "episode-1:draft",
            SampleData.Now);

        var approved = fact.Decide(
            CanonFactStatus.Approved,
            SampleData.Now.AddHours(1),
            "Matches the outline.");

        Assert.Equal(CanonFactStatus.Approved, approved.Status);
        Assert.True(approved.IsApproved);
        Assert.Equal(SampleData.Now.AddHours(1), approved.DecidedAt);
        Assert.Equal("Matches the outline.", approved.DecisionNote);
        Assert.Equal(CanonFactStatus.Proposed, fact.Status);
        Assert.Null(fact.DecidedAt);
    }

    [Fact]
    public void Reject_records_a_closed_fact()
    {
        var fact = CanonFact.Create(
            "mara-night-desk",
            "Mara worked the night desk.",
            "Mara",
            "episode-1:draft",
            SampleData.Now);

        var rejected = fact.Decide(CanonFactStatus.Rejected, SampleData.Now.AddHours(1));

        Assert.Equal(CanonFactStatus.Rejected, rejected.Status);
        Assert.False(rejected.IsApproved);
        Assert.Null(rejected.DecisionNote);
    }

    [Fact]
    public void Decide_cannot_set_the_fact_back_to_proposed()
    {
        var fact = CanonFact.Create(
            "mara-night-desk",
            "Mara worked the night desk.",
            "Mara",
            "episode-1:draft",
            SampleData.Now);

        Assert.Throws<ArgumentException>(
            () => fact.Decide(CanonFactStatus.Proposed, SampleData.Now.AddHours(1)));
    }

    [Fact]
    public void Decide_rejects_a_second_decision()
    {
        var approved = CanonFact
            .Create(
                "mara-night-desk",
                "Mara worked the night desk.",
                "Mara",
                "episode-1:draft",
                SampleData.Now)
            .Decide(CanonFactStatus.Approved, SampleData.Now.AddHours(1));

        Assert.Throws<InvalidOperationException>(
            () => approved.Decide(CanonFactStatus.Rejected, SampleData.Now.AddHours(2)));
    }

    [Fact]
    public void Decide_rejects_a_decision_that_predates_the_fact()
    {
        var fact = CanonFact.Create(
            "mara-night-desk",
            "Mara worked the night desk.",
            "Mara",
            "episode-1:draft",
            SampleData.Now);

        Assert.Throws<ArgumentException>(
            () => fact.Decide(CanonFactStatus.Approved, SampleData.Now.AddMinutes(-1)));
    }

    [Fact]
    public void Requires_a_statement_subject_and_source()
    {
        Assert.Throws<ArgumentException>(
            () => CanonFact.Create("fact", " ", "Mara", "draft", SampleData.Now));
        Assert.Throws<ArgumentException>(
            () => CanonFact.Create("fact", "Mara worked.", " ", "draft", SampleData.Now));
        Assert.Throws<ArgumentException>(
            () => CanonFact.Create("fact", "Mara worked.", "Mara", " ", SampleData.Now));
    }

    [Fact]
    public void Requires_a_slug_id_and_supersede_link()
    {
        Assert.Throws<ArgumentException>(
            () => CanonFact.Create("Not A Slug", "Mara worked.", "Mara", "draft", SampleData.Now));
        Assert.Throws<ArgumentException>(
            () => CanonFact.Create(
                "fact",
                "Mara worked.",
                "Mara",
                "draft",
                SampleData.Now,
                supersedesId: "Not A Slug"));
    }
}
