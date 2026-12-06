using StoryForge.Core.Story;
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
}
