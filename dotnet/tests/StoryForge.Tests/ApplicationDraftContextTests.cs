using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ApplicationDraftContextTests
{
    [Fact]
    public async Task Project_episode_draft_assembles_context_before_calling_inference()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-draft-context-{Guid.NewGuid():N}");
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-draft-context-{Guid.NewGuid():N}.json");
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
            await store.SaveStoryBibleAsync(
                "demo",
                StoryBible.Create(
                    new[]
                    {
                        Character.Create(
                            "mara",
                            "Mara Vance",
                            SampleData.Now,
                            appearance: new string('a', 2_000),
                            voice: new string('v', 2_000),
                            personality: new string('p', 2_000),
                            background: new string('b', 2_000)),
                    },
                    Array.Empty<Location>(),
                    Array.Empty<CanonFact>()));
            await File.WriteAllTextAsync(
                briefPath,
                """{ "title": "Episode One", "premise": "Mara waits.", "cast": [{ "name": "Mara Vance" }] }""");

            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "draft", "--brief", briefPath, "--project", "demo",
                    "--episode", "episode-one", "--projects", root,
                },
                output,
                error);

            Assert.Equal(3, code);
            Assert.Contains("Required episode context", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("budget", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }

            File.Delete(briefPath);
        }
    }
}
