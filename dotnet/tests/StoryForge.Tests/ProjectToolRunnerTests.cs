using System.Text.Json;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Story;
using StoryForge.ShortDrama.Tools;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ProjectToolRunnerTests
{
    [Fact]
    public async Task Records_a_result_and_links_it_to_the_input_artifact()
    {
        var root = NewRoot();
        try
        {
            var (store, workspace) = await CreateProjectAsync(root);
            await store.SaveStoryBibleAsync(
                "demo",
                StoryBible.Create(new[]
                {
                    Character.Create("mara", "Mara", SampleData.Now),
                }));
            var text = "Mara waits at the switchboard. Mara listens.";
            var input = new ArtifactRef("episode-1:episodeDraft", 1);
            var repository = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var graph = new ArtifactGraph("demo");
            graph.AddNode(ArtifactNode.Create(
                "demo",
                input,
                ArtifactTypes.EpisodeDraft,
                ArtifactStatus.Draft,
                SampleData.Now,
                episodeId: "episode-1",
                recordId: "record-1",
                contentHash: ArtifactContentHash.OfText(text)));
            await repository.SaveAsync(graph);

            var outcome = await Runner(root).RunAsync(
                "character-extraction",
                new StoryToolInput
                {
                    ArtifactId = input.ArtifactId,
                    Version = input.Version,
                    ArtifactType = ArtifactTypes.EpisodeDraft,
                    ContentHash = ArtifactContentHash.OfText(text),
                },
                text,
                "episode-1");

            Assert.Equal(StoryToolStatus.Succeeded, outcome.Status);
            Assert.Null(outcome.Error);
            Assert.Equal("episode-1:toolResult@1", outcome.ResultRef!.Value.ToString());
            Assert.NotNull(outcome.ResultPath);
            Assert.True(File.Exists(outcome.ResultPath));

            var recorded = await repository.LoadAsync();
            var node = recorded.GetNode(outcome.ResultRef.Value);
            Assert.Equal(ArtifactTypes.ToolResult, node.ArtifactType);
            Assert.Equal("episode-1", node.EpisodeId);
            Assert.Equal(
                new[] { input.ToString() },
                recorded.Inputs(node.Ref).Select(edge => edge.Parent.ToString()));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(outcome.ResultPath!));
            Assert.Equal("succeeded", document.RootElement.GetProperty("status").GetString());
            Assert.Equal(
                "character-extraction",
                document.RootElement.GetProperty("provenance")
                    .GetProperty("toolId")
                    .GetString());
            Assert.Equal(
                1,
                document.RootElement.GetProperty("provenance")
                    .GetProperty("inputs")
                    .GetArrayLength());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Stores_media_and_links_it_to_the_scene_and_tool_result()
    {
        var root = NewRoot();
        try
        {
            var (store, workspace) = await CreateProjectAsync(root);
            await store.SaveStoryBibleAsync("demo", StoryBible.Empty);
            var text = "Mara waits at the switchboard.";
            var input = new ArtifactRef("episode-1:scene-1", 1);
            var repository = new ArtifactGraphRepository(
                new ProjectDatabase(workspace.Project.Directory));
            var graph = new ArtifactGraph("demo");
            graph.AddNode(ArtifactNode.Create(
                "demo",
                input,
                ArtifactTypes.Scene,
                ArtifactStatus.Draft,
                SampleData.Now,
                episodeId: "episode-1",
                recordId: "record-1",
                contentHash: ArtifactContentHash.OfText(text)));
            await repository.SaveAsync(graph);

            var outcome = await Runner(root).RunAsync(
                "media-generation",
                new StoryToolInput
                {
                    ArtifactId = input.ArtifactId,
                    Version = input.Version,
                    ArtifactType = ArtifactTypes.Scene,
                    ContentHash = ArtifactContentHash.OfText(text),
                },
                text,
                "episode-1");

            Assert.Equal(StoryToolStatus.Succeeded, outcome.Status);
            Assert.Null(outcome.Error);
            Assert.Equal(2, outcome.MediaRefs!.Count);
            Assert.Equal("episode-1:media@1", outcome.MediaRefs[0].ToString());
            Assert.Equal("episode-1:media@2", outcome.MediaRefs[1].ToString());

            var recorded = await repository.LoadAsync();
            var media = recorded.GetNode(outcome.MediaRefs[0]);
            Assert.Equal(ArtifactTypes.Media, media.ArtifactType);
            Assert.Contains(
                input.ToString(),
                recorded.Inputs(media.Ref).Select(edge => edge.Parent.ToString()));
            Assert.Contains(
                outcome.ResultRef!.Value.ToString(),
                recorded.Inputs(media.Ref).Select(edge => edge.Parent.ToString()));

            var mediaPath = Path.Combine(
                workspace.Project.Directory,
                MediaStore.DirectoryName,
                $"{media.RecordId}.svg");
            Assert.True(File.Exists(mediaPath));
            Assert.Contains("media-generation", await File.ReadAllTextAsync(mediaPath));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Records_a_failed_result_when_project_inputs_cannot_be_read()
    {
        var root = NewRoot();
        try
        {
            var input = new StoryToolInput
            {
                ArtifactId = "episode-1:episodeDraft",
                Version = 1,
                ArtifactType = ArtifactTypes.EpisodeDraft,
                ContentHash = new string('a', 64),
            };

            var outcome = await Runner(root).RunAsync(
                "character-extraction", input, "Mara waits.", "episode-1");

            Assert.Equal(StoryToolStatus.Failed, outcome.Status);
            Assert.NotNull(outcome.Error);
            Assert.NotNull(outcome.ResultPath);
            Assert.True(File.Exists(outcome.ResultPath));
            Assert.Equal("tool_input_failed", outcome.Result.Error!.Code);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static ProjectToolRunner Runner(string root) =>
        new(
            new StoryToolCatalog(new IStoryTool[]
            {
                new CharacterExtractionTool(),
                new MediaGenerationTool(),
            }),
            new StoryToolRunner(new FixedTimeProvider(SampleData.Now)),
            Path.Combine(root, "demo"),
            new FixedTimeProvider(SampleData.Now));

    private static async Task<(SqliteProjectStore Store, ProjectWorkspace Workspace)>
        CreateProjectAsync(string root)
    {
        var clock = new FixedTimeProvider(SampleData.Now);
        var store = new SqliteProjectStore(new ProjectStoreOptions { Directory = root }, clock);
        var stored = await store.CreateAsync("demo", "Demo");
        var episode = Episode.Create(
            "episode-1", "Episode One", seriesId: null, seasonId: null, SampleData.Now);
        await store.SaveHierarchyAsync("demo", new ProjectHierarchy(
            stored.Project,
            Array.Empty<Series>(),
            Array.Empty<Season>(),
            new[] { episode }));
        var workspace = await new ProjectWorkspaceResolver(store).ResolveAsync(
            "demo", "episode-1", forWriting: true);
        return (store, workspace);
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-tools-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
