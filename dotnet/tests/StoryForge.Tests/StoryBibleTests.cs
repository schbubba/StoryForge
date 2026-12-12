using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class StoryBibleTests
{
    [Fact]
    public void Accepts_two_characters_with_a_relationship_and_addresses_them_by_id()
    {
        var mara = Character.Create(
            "mara",
            "Mara Vance",
            SampleData.Now,
            relationships: new[] { CharacterRelationship.Create("ellis", "former partner") });
        var ellis = Character.Create("ellis", "Ellis", SampleData.Now.AddMinutes(1));

        var bible = StoryBible.Create(new[] { mara, ellis });

        Assert.Equal(2, bible.Characters.Count);
        Assert.Same(mara, bible.GetCharacter("mara"));
        Assert.Same(ellis, bible.FindCharacter("ellis"));
        Assert.Null(bible.FindCharacter("missing"));
        Assert.Equal(
            "ellis",
            Assert.Single(bible.GetCharacter("mara").Relationships).TargetCharacterId);
    }

    [Fact]
    public void Rejects_duplicate_character_ids()
    {
        var first = Character.Create("mara", "Mara", SampleData.Now);
        var second = Character.Create("mara", "Mara Two", SampleData.Now.AddMinutes(1));

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(new[] { first, second }));

        Assert.Contains("appears more than once", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_duplicate_character_names_case_insensitively()
    {
        var first = Character.Create("mara", "Mara Vance", SampleData.Now);
        var second = Character.Create(
            "mara-two",
            "mara vance",
            SampleData.Now.AddMinutes(1));

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(new[] { first, second }));

        Assert.Contains("Character name", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_relationship_to_a_missing_character()
    {
        var mara = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            relationships: new[] { CharacterRelationship.Create("missing", "sister") });

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(new[] { mara }));

        Assert.Contains("missing character", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Throws_when_a_character_id_is_not_in_the_bible()
    {
        Assert.Throws<KeyNotFoundException>(() => StoryBible.Empty.GetCharacter("mara"));
    }

    [Fact]
    public void WithCharacter_appends_a_new_character_and_replaces_one_in_place()
    {
        var mara = Character.Create("mara", "Mara", SampleData.Now);
        var ellis = Character.Create("ellis", "Ellis", SampleData.Now);
        var bible = StoryBible.Create(new[] { mara, ellis });

        var added = bible.WithCharacter(Character.Create("gil", "Gil", SampleData.Now));
        var replaced = bible.WithCharacter(Character.Create("mara", "Mara Two", SampleData.Now));

        Assert.Equal(new[] { "mara", "ellis", "gil" }, added.Characters.Select(item => item.Id));
        Assert.Equal(
            new[] { "mara", "ellis" },
            replaced.Characters.Select(item => item.Id));
        Assert.Equal("Mara Two", replaced.GetCharacter("mara").Name);
        Assert.Equal("Mara", bible.GetCharacter("mara").Name);
    }

    [Fact]
    public void WithCharacter_rejects_a_name_that_is_already_taken()
    {
        var mara = Character.Create("mara", "Mara Vance", SampleData.Now);
        var bible = StoryBible.Create(new[] { mara });

        Assert.Throws<ArgumentException>(
            () => bible.WithCharacter(Character.Create("gil", "mara vance", SampleData.Now)));
    }

    [Fact]
    public void WithoutCharacter_drops_relationships_that_target_it()
    {
        var mara = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            relationships: new[] { CharacterRelationship.Create("ellis", "sister") });
        var ellis = Character.Create(
            "ellis",
            "Ellis",
            SampleData.Now,
            relationships: new[] { CharacterRelationship.Create("mara", "sister") },
            states: new[] { CharacterState.Create("episode-1") });
        var bible = StoryBible.Create(
            new[] { mara, ellis },
            new[]
            {
                Location.Create(
                    "mill",
                    "The Mill",
                    SampleData.Now,
                    characterIds: new[] { "mara", "ellis" }),
            });

        var reduced = bible.WithoutCharacter("mara");

        Assert.Equal("ellis", Assert.Single(reduced.Characters).Id);
        Assert.Empty(reduced.GetCharacter("ellis").Relationships);
        Assert.Single(reduced.GetCharacter("ellis").States);
        Assert.Equal(
            new[] { "ellis" },
            Assert.Single(reduced.Locations).CharacterIds);
        Assert.Single(bible.GetCharacter("ellis").Relationships);
        Assert.Throws<KeyNotFoundException>(() => bible.WithoutCharacter("missing"));
    }

    [Fact]
    public void Accepts_locations_and_addresses_them_by_id()
    {
        var mara = Character.Create("mara", "Mara", SampleData.Now);
        var mill = Location.Create(
            "mill",
            "The Mill",
            SampleData.Now,
            characterIds: new[] { "mara" },
            changes: new[] { LocationChange.Create(SampleData.Now, "Window broken") });

        var bible = StoryBible.Create(new[] { mara }, new[] { mill });

        Assert.Same(mill, bible.GetLocation("mill"));
        Assert.Null(bible.FindLocation("missing"));
        Assert.Equal("mara", Assert.Single(bible.GetLocation("mill").CharacterIds));
        Assert.Equal("Window broken", Assert.Single(mill.Changes).Summary);
        Assert.Throws<KeyNotFoundException>(() => StoryBible.Empty.GetLocation("mill"));
    }

    [Fact]
    public void Rejects_duplicate_location_ids()
    {
        var first = Location.Create("mill", "The Mill", SampleData.Now);
        var second = Location.Create("mill", "The Other Mill", SampleData.Now);

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(locations: new[] { first, second }));

        Assert.Contains("Location id", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_duplicate_location_names_case_insensitively()
    {
        var first = Location.Create("mill", "The Mill", SampleData.Now);
        var second = Location.Create("chapel", "the mill", SampleData.Now);

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(locations: new[] { first, second }));

        Assert.Contains("Location name", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_location_that_names_a_missing_character()
    {
        var mill = Location.Create(
            "mill",
            "The Mill",
            SampleData.Now,
            characterIds: new[] { "missing" });

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(locations: new[] { mill }));

        Assert.Contains("missing character", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void WithLocation_appends_and_replaces_in_place()
    {
        var bible = StoryBible.Create(
            locations: new[] { Location.Create("mill", "The Mill", SampleData.Now) });

        var added = bible.WithLocation(
            Location.Create("chapel", "The Chapel", SampleData.Now));
        var replaced = bible.WithLocation(
            Location.Create("mill", "The Old Mill", SampleData.Now));

        Assert.Equal(new[] { "mill", "chapel" }, added.Locations.Select(item => item.Id));
        Assert.Equal("The Old Mill", replaced.GetLocation("mill").Name);
        Assert.Single(replaced.Locations);
        Assert.Equal("The Mill", bible.GetLocation("mill").Name);
    }

    [Fact]
    public void WithLocation_rejects_a_name_that_is_already_taken()
    {
        var bible = StoryBible.Create(
            locations: new[] { Location.Create("mill", "The Mill", SampleData.Now) });

        Assert.Throws<ArgumentException>(
            () => bible.WithLocation(
                Location.Create("chapel", "the mill", SampleData.Now)));
    }

    [Fact]
    public void WithoutLocation_removes_it()
    {
        var bible = StoryBible.Create(
            locations: new[] { Location.Create("mill", "The Mill", SampleData.Now) });

        Assert.Empty(bible.WithoutLocation("mill").Locations);
        Assert.Single(bible.Locations);
        Assert.Throws<KeyNotFoundException>(() => bible.WithoutLocation("missing"));
    }

    [Fact]
    public void Accepts_canon_facts_and_addresses_them_by_id()
    {
        var fact = CanonFact.Create(
            "mara-desk",
            "Mara worked the night desk.",
            "Mara",
            "outline",
            SampleData.Now);

        var bible = StoryBible.Create(canonFacts: new[] { fact });

        Assert.Same(fact, bible.GetCanonFact("mara-desk"));
        Assert.Null(bible.FindCanonFact("missing"));
        Assert.Throws<KeyNotFoundException>(() => StoryBible.Empty.GetCanonFact("mara-desk"));
    }

    [Fact]
    public void Rejects_duplicate_canon_fact_ids()
    {
        var first = CanonFact.Create(
            "mara-desk", "Mara worked the night desk.", "Mara", "outline", SampleData.Now);
        var second = CanonFact.Create(
            "mara-desk", "Mara worked the day desk.", "Mara", "outline", SampleData.Now);

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(canonFacts: new[] { first, second }));

        Assert.Contains("Canon fact id", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_supersede_link_to_a_missing_fact()
    {
        var fact = CanonFact.Create(
            "mara-desk-v2",
            "Mara worked eleven years.",
            "Mara",
            "draft",
            SampleData.Now,
            supersedesId: "missing");

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(canonFacts: new[] { fact }));

        Assert.Contains("missing fact", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_fact_that_supersedes_itself()
    {
        var fact = CanonFact.Create(
            "mara-desk",
            "Mara worked the night desk.",
            "Mara",
            "outline",
            SampleData.Now,
            supersedesId: "mara-desk");

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(canonFacts: new[] { fact }));

        Assert.Contains("cannot supersede itself", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_supersede_cycle()
    {
        var first = CanonFact.Create(
            "fact-a", "Mara worked nights.", "Mara", "draft", SampleData.Now, "fact-b");
        var second = CanonFact.Create(
            "fact-b", "Mara worked days.", "Mara", "draft", SampleData.Now, "fact-a");

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(canonFacts: new[] { first, second }));

        Assert.Contains("cycle", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_two_approved_facts_that_supersede_the_same_fact()
    {
        var baseFact = CanonFact.Create(
                "fact-a", "Mara worked nights.", "Mara", "draft", SampleData.Now)
            .Decide(CanonFactStatus.Approved, SampleData.Now);
        var first = CanonFact.Create(
                "fact-b", "Mara worked nights for a year.", "Mara", "draft",
                SampleData.Now, "fact-a")
            .Decide(CanonFactStatus.Approved, SampleData.Now);
        var second = CanonFact.Create(
                "fact-c", "Mara worked nights for two years.", "Mara", "draft",
                SampleData.Now, "fact-a")
            .Decide(CanonFactStatus.Approved, SampleData.Now);

        var exception = Assert.Throws<ArgumentException>(
            () => StoryBible.Create(canonFacts: new[] { baseFact, first, second }));

        Assert.Contains("'fact-b'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'fact-c'", exception.Message, StringComparison.Ordinal);
        Assert.Contains("'fact-a'", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Allows_a_proposed_second_superseder()
    {
        var baseFact = CanonFact.Create(
                "fact-a", "Mara worked nights.", "Mara", "draft", SampleData.Now)
            .Decide(CanonFactStatus.Approved, SampleData.Now);
        var first = CanonFact.Create(
                "fact-b", "Mara worked nights for a year.", "Mara", "draft",
                SampleData.Now, "fact-a")
            .Decide(CanonFactStatus.Approved, SampleData.Now);
        var second = CanonFact.Create(
            "fact-c", "Mara worked nights for two years.", "Mara", "draft",
            SampleData.Now, "fact-a");

        var bible = StoryBible.Create(canonFacts: new[] { baseFact, first, second });

        Assert.Same(first, bible.FindSuperseding("fact-a"));
    }

    [Fact]
    public void WithCanonFact_appends_and_replaces_in_place()
    {
        var bible = StoryBible.Create(
            canonFacts: new[]
            {
                CanonFact.Create(
                    "mara-desk", "Mara worked nights.", "Mara", "draft", SampleData.Now),
            });
        var addedFact = CanonFact.Create(
            "mara-knew", "Mara knew the caller.", "Mara", "draft", SampleData.Now);
        var decided = bible.GetCanonFact("mara-desk").Decide(
            CanonFactStatus.Approved, SampleData.Now.AddHours(1));

        var added = bible.WithCanonFact(addedFact);
        var replaced = bible.WithCanonFact(decided);

        Assert.Equal(new[] { "mara-desk", "mara-knew" }, added.CanonFacts.Select(f => f.Id));
        Assert.Equal(CanonFactStatus.Approved, replaced.GetCanonFact("mara-desk").Status);
        Assert.Single(replaced.CanonFacts);
        Assert.Equal(CanonFactStatus.Proposed, bible.GetCanonFact("mara-desk").Status);
    }

    [Fact]
    public void Only_an_approved_successor_supersedes_an_earlier_fact()
    {
        var earlier = CanonFact
            .Create(
                "mara-desk",
                "Mara worked the night desk.",
                "Mara",
                "outline",
                SampleData.Now)
            .Decide(CanonFactStatus.Approved, SampleData.Now.AddHours(1));
        var successor = CanonFact.Create(
            "mara-desk-v2",
            "Mara worked eleven years on the night desk.",
            "Mara",
            "draft",
            SampleData.Now.AddHours(2),
            "mara-desk");

        var proposed = StoryBible.Create(canonFacts: new[] { earlier, successor });
        var rejected = StoryBible.Create(
            canonFacts: new[]
            {
                earlier,
                successor.Decide(CanonFactStatus.Rejected, SampleData.Now.AddHours(3)),
            });
        var approvedSuccessor = successor.Decide(
            CanonFactStatus.Approved,
            SampleData.Now.AddHours(4));
        var approved = StoryBible.Create(canonFacts: new[] { earlier, approvedSuccessor });

        Assert.Null(proposed.FindSuperseding("mara-desk"));
        Assert.Null(rejected.FindSuperseding("mara-desk"));
        Assert.Same(approvedSuccessor, approved.FindSuperseding("mara-desk"));
        Assert.Null(approved.FindSuperseding("mara-desk-v2"));
        Assert.Equal(CanonFactStatus.Approved, approved.GetCanonFact("mara-desk").Status);
    }

    [Fact]
    public void Canon_facts_survive_removing_a_character_and_a_location()
    {
        var mara = Character.Create("mara", "Mara", SampleData.Now);
        var mill = Location.Create(
            "mill", "The Mill", SampleData.Now, characterIds: new[] { "mara" });
        var fact = CanonFact.Create(
            "mara-mill", "Mara avoided the mill.", "Mara", "draft", SampleData.Now);
        var bible = StoryBible.Create(new[] { mara }, new[] { mill }, new[] { fact });

        var withoutCharacter = bible.WithoutCharacter("mara");
        var withoutLocation = bible.WithoutLocation("mill");

        Assert.Same(fact, Assert.Single(withoutCharacter.CanonFacts));
        Assert.Same(fact, Assert.Single(withoutLocation.CanonFacts));
    }
}
