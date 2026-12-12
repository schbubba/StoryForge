using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class LocationTests
{
    [Fact]
    public void Keeps_every_field_and_list_in_order()
    {
        var mill = Location.Create(
            "mill",
            "The Mill",
            SampleData.Now,
            description: "A stone mill on the river.",
            layout: "Two floors and a loft.",
            atmosphere: "Damp and quiet.",
            props: new[] { "rope", "Rope", "lantern" },
            conditions: new[] { "Flooded cellar" },
            characterIds: new[] { "mara" },
            changes: new[] { LocationChange.Create(SampleData.Now, "Window broken") });

        Assert.Equal("mill", mill.Id);
        Assert.Equal("The Mill", mill.Name);
        Assert.Equal("A stone mill on the river.", mill.Description);
        Assert.Equal("Two floors and a loft.", mill.Layout);
        Assert.Equal("Damp and quiet.", mill.Atmosphere);
        Assert.Equal(new[] { "rope", "lantern" }, mill.Props);
        Assert.Equal(new[] { "Flooded cellar" }, mill.Conditions);
        Assert.Equal(new[] { "mara" }, mill.CharacterIds);
        Assert.Equal("Window broken", Assert.Single(mill.Changes).Summary);
    }

    [Fact]
    public void Trims_and_clears_blank_details()
    {
        var mill = Location.Create(
            "mill",
            "The Mill",
            SampleData.Now,
            description: "  ",
            layout: string.Empty);

        Assert.Null(mill.Description);
        Assert.Null(mill.Layout);
        Assert.Null(mill.Atmosphere);
    }

    [Fact]
    public void Requires_a_name()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => Location.Create("mill", " ", SampleData.Now));

        Assert.Contains("Location name is required", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_character_id_that_appears_twice()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => Location.Create(
                "mill",
                "The Mill",
                SampleData.Now,
                characterIds: new[] { "mara", "mara" }));

        Assert.Contains("appears more than once", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_more_props_than_the_limit()
    {
        var props = Enumerable.Range(1, Location.MaxProps + 1).Select(index => $"prop {index}");

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Location.Create("mill", "The Mill", SampleData.Now, props: props));
    }

    [Fact]
    public void WithChange_appends_to_history_and_keeps_the_description()
    {
        var mill = Location.Create(
            "mill",
            "The Mill",
            SampleData.Now,
            description: "A stone mill on the river.",
            props: new[] { "rope" });

        var changed = mill.WithChange(
            LocationChange.Create(SampleData.Now.AddHours(1), "The roof collapsed"));

        Assert.Equal("A stone mill on the river.", changed.Description);
        Assert.Equal(new[] { "rope" }, changed.Props);
        Assert.Empty(mill.Changes);
        Assert.Equal("The roof collapsed", Assert.Single(changed.Changes).Summary);
    }

    [Fact]
    public void WithChange_rejects_a_full_history()
    {
        var changes = Enumerable
            .Range(1, Location.MaxChanges)
            .Select(index => LocationChange.Create(SampleData.Now, $"change {index}"));
        var mill = Location.Create("mill", "The Mill", SampleData.Now, changes: changes);

        Assert.Throws<ArgumentOutOfRangeException>(
            () => mill.WithChange(LocationChange.Create(SampleData.Now, "one more")));
    }

    [Fact]
    public void WithCharacters_replaces_the_tied_ids()
    {
        var mill = Location.Create(
            "mill",
            "The Mill",
            SampleData.Now,
            characterIds: new[] { "mara", "ellis" });

        var reduced = mill.WithCharacters(new[] { "ellis" });

        Assert.Equal(new[] { "ellis" }, reduced.CharacterIds);
        Assert.Equal(2, mill.CharacterIds.Count);
    }

    [Fact]
    public void Requires_a_change_summary()
    {
        Assert.Throws<ArgumentException>(() => LocationChange.Create(SampleData.Now, " "));
    }
}
