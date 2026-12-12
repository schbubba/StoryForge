using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Story;
using StoryForge.ShortDrama.Tools;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ToolCommandTests
{
    [Fact]
    public async Task Runs_a_tool_from_a_stored_artifact_and_records_its_result()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = new SqliteProjectStore(new ProjectStoreOptions { Directory = root }, clock);
            var stored = await store.CreateAsync("demo", "Demo");
            await store.SaveStoryBibleAsync("demo", StoryBible.Create(new[]
            {
                Character.Create("mara", "Mara", SampleData.Now),
            }));
            var directory = stored.Directory;
            Directory.CreateDirectory(Path.Combine(directory, ToolResultStore.DirectoryName));
            var text = "{\"text\":\"Mara waits.\"}";
            var path = Path.Combine(
                directory, ToolResultStore.DirectoryName, "record-1.json");
            await File.WriteAllTextAsync(path, text);
            var repository = new ArtifactGraphRepository(new ProjectDatabase(directory));
            var graph = new ArtifactGraph("demo");
            graph.AddNode(ArtifactNode.Create(
                "demo",
                new ArtifactRef("demo:input", 1),
                ArtifactTypes.ToolResult,
                ArtifactStatus.Draft,
                SampleData.Now,
                recordId: "record-1",
                contentHash: ArtifactContentHash.OfText(text)));
            await repository.SaveAsync(graph);

            var catalog = new StoryToolCatalog(new IStoryTool[]
            {
                new CharacterExtractionTool(),
                new MediaGenerationTool(),
            });
            var command = new ToolCommand(
                catalog,
                new StoryToolRunner(clock),
                new ProjectWorkspaceResolver(store),
                new ProjectArtifactContentReader(new RevisionStore(), clock),
                clock);
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(
                ToolCommandArguments.Parse(new[]
                {
                    "tool", "run", "--project", "demo", "--artifact", "demo:input",
                    "--version", "1", "--tool", "media-generation",
                }),
                output,
                error);

            Assert.Equal(0, exitCode);
            Assert.Contains("status=succeeded", output.ToString());
            Assert.Contains("media=2", output.ToString());
            Assert.Equal(string.Empty, error.ToString());
            var recorded = await repository.LoadAsync();
            Assert.Single(recorded.Versions("project:toolResult"));
            Assert.Equal(2, recorded.Versions("project:media").Count);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Lists_both_registered_tools()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = new SqliteProjectStore(new ProjectStoreOptions { Directory = root }, clock);
            var command = new ToolCommand(
                new StoryToolCatalog(new IStoryTool[]
                {
                    new CharacterExtractionTool(),
                    new MediaGenerationTool(),
                }),
                new StoryToolRunner(clock),
                new ProjectWorkspaceResolver(store),
                new ProjectArtifactContentReader(new RevisionStore(), clock),
                clock);
            var output = new StringWriter();

            var exitCode = await command.ExecuteAsync(
                ToolCommandArguments.Parse(new[] { "tool", "list" }),
                output,
                TextWriter.Null);

            Assert.Equal(0, exitCode);
            Assert.Contains("character-extraction", output.ToString());
            Assert.Contains("media-generation", output.ToString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-tool-command-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
