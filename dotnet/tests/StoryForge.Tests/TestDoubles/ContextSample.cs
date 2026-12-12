using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Story;

namespace StoryForge.Tests.TestDoubles;

/// <summary>A small assembled episode context shared by prompt and service tests.</summary>
internal static class ContextSample
{
    public static EpisodeBrief Brief { get; } = EpisodeBrief.Create(
        "The Quiet Part",
        "A dispatcher waits at the mill.",
        constraints: new[] { "Keep the ending quiet." },
        cast: new[] { CastMember.Create("Mara Vance", "Lead") });

    public static EpisodeContextBundle CreateWithSupportingCharacter()
    {
        var project = Project.Create("demo", "Demo", SampleData.Now);
        var episode = Episode.Create(
            "episode-one", "Episode One", null, null, SampleData.Now, 1);
        var hierarchy = new ProjectHierarchy(
            project,
            Array.Empty<Series>(),
            Array.Empty<Season>(),
            new[] { episode });
        var mara = Character.Create(
            "mara",
            "Mara Vance",
            SampleData.Now,
            background: "Eleven years on the night desk.",
            relationships: new[]
            {
                CharacterRelationship.Create("jonas", "colleague", "Shares the night shift."),
            });
        var jonas = Character.Create(
            "jonas",
            "Jonas Reed",
            SampleData.Now,
            background: "The station engineer.");
        var bible = StoryBible.Create(
            new[] { mara, jonas },
            Array.Empty<Location>(),
            Array.Empty<CanonFact>());

        return new EpisodeContextAssembler().Assemble(
            Brief, episode, hierarchy, bible);
    }

    public static EpisodeContextBundle Create()
    {
        var project = Project.Create("demo", "Demo", SampleData.Now);
        var episode = Episode.Create(
            "episode-one", "Episode One", null, null, SampleData.Now, 1);
        var hierarchy = new ProjectHierarchy(
            project,
            Array.Empty<Series>(),
            Array.Empty<Season>(),
            new[] { episode });
        var mara = Character.Create(
            "mara",
            "Mara Vance",
            SampleData.Now,
            background: "Eleven years on the night desk.");
        var bible = StoryBible.Create(
            new[] { mara },
            Array.Empty<Location>(),
            Array.Empty<CanonFact>());

        return new EpisodeContextAssembler().Assemble(
            Brief, episode, hierarchy, bible);
    }
}
