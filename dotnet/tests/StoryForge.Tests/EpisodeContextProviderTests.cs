using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class EpisodeContextProviderTests
{
    [Fact]
    public async Task Loads_the_project_hierarchy_and_bible_before_assembling()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-context-provider-{Guid.NewGuid():N}");
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root },
                clock);
            await store.CreateAsync("demo", "Demo");
            var hierarchy = new ProjectHierarchyCommand(store, clock);
            await hierarchy.CreateEpisodeAsync(
                "demo", "episode-one", "Episode One", null, null, TextWriter.Null);
            var workspace = await new ProjectWorkspaceResolver(store)
                .ResolveAsync("demo", "episode-one", forWriting: false);
            Assert.NotNull(workspace.Episode);
            await store.SaveStoryBibleAsync(
                "demo",
                StoryBible.Create(
                    new[]
                    {
                        Character.Create(
                            "mara",
                            "Mara Vance",
                            SampleData.Now,
                            background: "Eleven years on the night desk."),
                    },
                    Array.Empty<Location>(),
                    Array.Empty<CanonFact>()));

            var provider = new EpisodeContextProvider(
                store, new EpisodeContextAssembler());
            var bundle = await provider.LoadAsync(
                ContextSample.Brief, "demo", workspace.Episode);

            Assert.Contains("Mara Vance (mara)", bundle.Text, StringComparison.Ordinal);
            Assert.Contains(
                "Eleven years on the night desk.",
                bundle.Text,
                StringComparison.Ordinal);
            Assert.Contains("Keep the ending quiet.", bundle.Text, StringComparison.Ordinal);
            Assert.DoesNotContain(
                "Keep the ending quiet.", bundle.ProjectText, StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
