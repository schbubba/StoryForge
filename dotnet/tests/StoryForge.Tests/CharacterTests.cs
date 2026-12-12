using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class CharacterTests
{
    [Fact]
    public void Keeps_permanent_traits_separate_from_temporary_state()
    {
        var character = Character.Create(
            "mara",
            "Mara Vance",
            SampleData.Now,
            appearance: "Tall, tired eyes.",
            voice: "Low and measured.",
            personality: "Patient with strangers.",
            background: "Eleven years on the night desk.",
            motivations: new[] { "Find the caller", "Keep the tape" },
            knowledge: new[] { "The switchboard routing table" },
            states: new[]
            {
                CharacterState.Create(
                    "episode-1",
                    sceneNumber: 2,
                    clothing: new[] { "Rain-soaked coat" },
                    injuries: new[] { "Bandaged left hand" },
                    temporaryKnowledge: new[] { "The caller knows her old address" }),
            });

        Assert.Equal("mara", character.Id);
        Assert.Equal("Mara Vance", character.Name);
        Assert.Equal(
            new[] { "Find the caller", "Keep the tape" },
            character.Motivations);
        Assert.Equal(
            new[] { "The switchboard routing table" },
            character.Knowledge);
        var state = Assert.Single(character.States);
        Assert.Equal("episode-1", state.EpisodeId);
        Assert.Equal(2, state.SceneNumber);
        Assert.Equal(new[] { "Rain-soaked coat" }, state.Clothing);
        Assert.Equal(new[] { "Bandaged left hand" }, state.Injuries);
        Assert.Equal(
            new[] { "The caller knows her old address" },
            state.TemporaryKnowledge);
    }

    [Fact]
    public void Rejects_a_blank_or_oversized_name()
    {
        Assert.Throws<ArgumentException>(
            () => Character.Create("mara", " ", SampleData.Now));
        Assert.Throws<ArgumentException>(
            () => Character.Create(
                "mara",
                new string('x', Character.NameMaxLength + 1),
                SampleData.Now));
    }

    [Fact]
    public void Rejects_an_oversized_permanent_trait()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => Character.Create(
                "mara",
                "Mara",
                SampleData.Now,
                appearance: new string('x', Character.DescriptionMaxLength + 1)));

        Assert.Contains("Character appearance", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_too_many_motivations()
    {
        var motivations = Enumerable
            .Range(1, Character.MaxMotivations + 1)
            .Select(index => $"Motivation {index}")
            .ToArray();

        Assert.Throws<ArgumentOutOfRangeException>(
            () => Character.Create(
                "mara",
                "Mara",
                SampleData.Now,
                motivations: motivations));
    }

    [Fact]
    public void Rejects_a_self_relationship()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => Character.Create(
                "mara",
                "Mara",
                SampleData.Now,
                relationships: new[] { CharacterRelationship.Create("mara", "self") }));

        Assert.Contains("relate to itself", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_duplicate_relationship()
    {
        Assert.Throws<ArgumentException>(
            () => Character.Create(
                "mara",
                "Mara",
                SampleData.Now,
                relationships: new[]
                {
                    CharacterRelationship.Create("ellis", "sister"),
                    CharacterRelationship.Create("ellis", "sister"),
                }));
    }

    [Fact]
    public void Rejects_a_duplicate_state_scope()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => Character.Create(
                "mara",
                "Mara",
                SampleData.Now,
                states: new[]
                {
                    CharacterState.Create("episode-1", 1),
                    CharacterState.Create("episode-1", 1),
                }));

        Assert.Contains("appears more than once", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_scene_number_below_one()
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => CharacterState.Create("episode-1", sceneNumber: 0));
    }

    [Fact]
    public void Rejects_an_oversized_temporary_entry()
    {
        Assert.Throws<ArgumentException>(
            () => CharacterState.Create(
                "episode-1",
                clothing: new[] { new string('x', CharacterState.EntryMaxLength + 1) }));
    }

    [Fact]
    public void WithRelationships_replaces_relationships_and_keeps_everything_else()
    {
        var character = Character.Create(
            "mara",
            "Mara Vance",
            SampleData.Now,
            appearance: "Tall, tired eyes.",
            motivations: new[] { "Find the caller" },
            relationships: new[] { CharacterRelationship.Create("ellis", "sister") },
            states: new[] { CharacterState.Create("episode-1") });

        var updated = character.WithRelationships(
            new[] { CharacterRelationship.Create("gil", "rival") });

        Assert.Equal("mara", updated.Id);
        Assert.Equal(character.CreatedAt, updated.CreatedAt);
        Assert.Equal("Mara Vance", updated.Name);
        Assert.Equal("Tall, tired eyes.", updated.Appearance);
        Assert.Equal(new[] { "Find the caller" }, updated.Motivations);
        Assert.Single(updated.States);
        Assert.Equal("gil", Assert.Single(updated.Relationships).TargetCharacterId);
        Assert.Equal("ellis", Assert.Single(character.Relationships).TargetCharacterId);
    }

    [Fact]
    public void WithRelationship_replaces_the_same_target_and_kind_in_place()
    {
        var character = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            relationships: new[]
            {
                CharacterRelationship.Create("ellis", "sister", "Older sister."),
                CharacterRelationship.Create("gil", "rival"),
            });

        var updated = character.WithRelationship(
            CharacterRelationship.Create("ellis", "sister", "They drifted apart."));

        Assert.Equal(2, updated.Relationships.Count);
        Assert.Equal("They drifted apart.", updated.Relationships[0].Description);
        Assert.Equal("gil", updated.Relationships[1].TargetCharacterId);
        Assert.Equal("Older sister.", character.Relationships[0].Description);
    }

    [Fact]
    public void WithoutRelationship_removes_only_the_addressed_relationship()
    {
        var character = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            relationships: new[]
            {
                CharacterRelationship.Create("ellis", "sister"),
                CharacterRelationship.Create("gil", "rival"),
            });

        var reduced = character.WithoutRelationship("ellis", "sister");

        Assert.Equal("gil", Assert.Single(reduced.Relationships).TargetCharacterId);
        Assert.Throws<KeyNotFoundException>(
            () => reduced.WithoutRelationship("ellis", "sister"));
    }

    [Fact]
    public void WithState_replaces_the_same_scope_and_WithoutState_removes_it()
    {
        var character = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            states: new[]
            {
                CharacterState.Create("episode-1", clothing: new[] { "Night-desk uniform" }),
                CharacterState.Create("episode-1", 2, clothing: new[] { "Rain-soaked coat" }),
            });

        var updated = character.WithState(
            CharacterState.Create("episode-1", 2, injuries: new[] { "Bandaged left hand" }));

        Assert.Equal(2, updated.States.Count);
        Assert.Empty(updated.FindState("episode-1", 2)!.Clothing);
        Assert.Equal(
            new[] { "Bandaged left hand" },
            updated.FindState("episode-1", 2)!.Injuries);
        Assert.Equal(
            "Night-desk uniform",
            Assert.Single(character.FindState("episode-1", null)!.Clothing));

        var cleared = updated.WithoutState("episode-1", 2);

        Assert.Single(cleared.States);
        Assert.Null(cleared.FindState("episode-1", 2));
        Assert.Throws<KeyNotFoundException>(() => cleared.WithoutState("episode-1", 2));
    }

    [Fact]
    public void FindState_rejects_an_invalid_episode_id()
    {
        var character = Character.Create("mara", "Mara", SampleData.Now);

        Assert.Throws<ArgumentException>(() => character.FindState("Episode 1", null));
    }

    [Fact]
    public void Finds_a_relationship_ignoring_kind_case()
    {
        var character = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            relationships: new[] { CharacterRelationship.Create("ellis", "Former Partner") });

        var found = character.FindRelationship("ellis", "former partner");

        Assert.NotNull(found);
        Assert.Equal("Former Partner", found!.Kind);
        Assert.Null(character.FindRelationship("ellis", "sister"));
    }

    [Fact]
    public void WithRelationship_keeps_the_first_written_kind_spelling()
    {
        var character = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            relationships: new[] { CharacterRelationship.Create("ellis", "former partner") });

        var updated = character.WithRelationship(
            CharacterRelationship.Create("ellis", "Former Partner", "They spoke once."));

        var relationship = Assert.Single(updated.Relationships);
        Assert.Equal("former partner", relationship.Kind);
        Assert.Equal("They spoke once.", relationship.Description);
    }

    [Fact]
    public void WithoutRelationship_matches_kind_case_insensitively()
    {
        var character = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            relationships: new[] { CharacterRelationship.Create("ellis", "former partner") });

        var reduced = character.WithoutRelationship("ellis", "FORMER PARTNER");

        Assert.Empty(reduced.Relationships);
        Assert.Single(character.Relationships);
    }

    [Fact]
    public void Create_rejects_kinds_that_differ_only_in_case()
    {
        var error = Assert.Throws<ArgumentException>(() => Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            relationships: new[]
            {
                CharacterRelationship.Create("ellis", "former partner"),
                CharacterRelationship.Create("ellis", "Former Partner"),
            }));

        Assert.Contains("ignoring case", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void ResolveState_prefers_the_exact_scene()
    {
        var character = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            states: new[]
            {
                CharacterState.Create("episode-1", clothing: new[] { "Uniform" }),
                CharacterState.Create("episode-1", 2, clothing: new[] { "Coat" }),
            });

        var resolved = character.ResolveState("episode-1", 2);

        Assert.NotNull(resolved);
        Assert.Equal(CharacterStateOrigin.Exact, resolved!.Origin);
        Assert.Equal("Coat", Assert.Single(resolved.State.Clothing));
    }

    [Fact]
    public void ResolveState_inherits_from_the_nearest_earlier_scene()
    {
        var character = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            states: new[]
            {
                CharacterState.Create("episode-1", 1, injuries: new[] { "Sprained wrist" }),
                CharacterState.Create("episode-1", 3, injuries: new[] { "Bandaged hand" }),
                CharacterState.Create("episode-1", 5, injuries: new[] { "Healed" }),
            });

        var resolved = character.ResolveState("episode-1", 4)!;

        Assert.Equal(CharacterStateOrigin.EarlierScene, resolved.Origin);
        Assert.Equal(3, resolved.State.SceneNumber);
        Assert.Equal("Bandaged hand", Assert.Single(resolved.State.Injuries));
        Assert.Equal(5, character.ResolveState("episode-1", 9)!.State.SceneNumber);
        Assert.Equal(1, character.ResolveState("episode-1", 2)!.State.SceneNumber);
    }

    [Fact]
    public void ResolveState_falls_back_to_the_whole_episode()
    {
        var character = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            states: new[] { CharacterState.Create("episode-1", clothing: new[] { "Uniform" }) });

        var resolved = character.ResolveState("episode-1", 3)!;

        Assert.Equal(CharacterStateOrigin.WholeEpisode, resolved.Origin);
        Assert.Null(resolved.State.SceneNumber);
        Assert.Equal("Uniform", Assert.Single(resolved.State.Clothing));
        Assert.Equal(CharacterStateOrigin.Exact, character.ResolveState("episode-1")!.Origin);
    }

    [Fact]
    public void ResolveState_returns_null_when_no_state_applies()
    {
        var character = Character.Create(
            "mara",
            "Mara",
            SampleData.Now,
            states: new[] { CharacterState.Create("episode-1", 2) });

        Assert.Null(character.ResolveState("episode-2", 1));
        Assert.Null(character.ResolveState("episode-1", 1));
        Assert.NotNull(character.ResolveState("episode-1", 2));
    }

    [Fact]
    public void ResolveState_rejects_a_non_positive_scene()
    {
        var character = Character.Create("mara", "Mara", SampleData.Now);

        Assert.Throws<ArgumentOutOfRangeException>(() => character.ResolveState("episode-1", 0));
    }
}
