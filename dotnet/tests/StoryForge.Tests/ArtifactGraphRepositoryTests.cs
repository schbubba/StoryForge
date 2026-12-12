using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ArtifactGraphRepositoryTests
{
    [Fact]
    public async Task Saves_and_loads_the_graph()
    {
        var root = NewRoot();
        try
        {
            var (repository, _) = await CreateRepositoryAsync(root);
            var graph = NewGraph();

            await repository.SaveAsync(graph);
            var loaded = await repository.LoadAsync();

            Assert.Equal("demo", loaded.ProjectId);
            Assert.Equal(3, loaded.Nodes.Count);
            Assert.Equal(2, loaded.Edges.Count);

            var brief = loaded.GetNode(new ArtifactRef("ep-1:brief", 1));
            Assert.Equal(ArtifactTypes.Brief, brief.ArtifactType);
            Assert.Equal(ArtifactStatus.Approved, brief.Status);
            Assert.Equal("ep-1", brief.EpisodeId);
            Assert.Equal(new string('a', 64), brief.ContentHash);

            var draft = loaded.GetNode(new ArtifactRef("draft", 1));
            Assert.Equal("record-1", draft.RecordId);

            Assert.Equal(
                new[] { "ep-1:brief@1", "scene@1", "draft@1" },
                loaded.Trace(new ArtifactRef("draft", 1))
                    .Select(node => node.Ref.ToString()));
            Assert.Equal(
                new ArtifactRef("ep-1:brief", 1),
                loaded.Head("ep-1:brief")!.Ref);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Saving_replaces_the_stored_graph()
    {
        var root = NewRoot();
        try
        {
            var (repository, _) = await CreateRepositoryAsync(root);
            await repository.SaveAsync(NewGraph());

            var replacement = new ArtifactGraph("demo");
            replacement.AddNode(ArtifactNode.Create(
                "demo",
                new ArtifactRef("outline", 1),
                ArtifactTypes.Outline,
                ArtifactStatus.Pending,
                SampleData.Now));
            await repository.SaveAsync(replacement);

            var loaded = await repository.LoadAsync();

            Assert.Equal("outline@1", Assert.Single(loaded.Nodes).Ref.ToString());
            Assert.Empty(loaded.Edges);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_save_when_the_graph_revision_is_stale()
    {
        var root = NewRoot();
        try
        {
            var (repository, _) = await CreateRepositoryAsync(root);
            var stale = await repository.LoadSnapshotAsync();
            await repository.SaveAsync(NewGraph());

            var exception = await Assert.ThrowsAsync<ArtifactGraphConflictException>(
                () => repository.SaveAsync(stale.Graph, stale.Revision));

            Assert.Contains("expected revision", exception.Message, StringComparison.Ordinal);
            Assert.Equal(3, (await repository.LoadAsync()).Nodes.Count);

            var fresh = await repository.LoadSnapshotAsync();
            await repository.SaveAsync(stale.Graph, fresh.Revision);

            Assert.Empty((await repository.LoadAsync()).Nodes);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_graph_from_another_project()
    {
        var root = NewRoot();
        try
        {
            var (repository, _) = await CreateRepositoryAsync(root);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => repository.SaveAsync(new ArtifactGraph("other")));

            Assert.Contains("contains project 'demo'", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_invalid_stored_status()
    {
        var root = NewRoot();
        try
        {
            var (repository, directory) = await CreateRepositoryAsync(root);
            await repository.SaveAsync(NewGraph());
            await ExecuteAsync(
                directory, "UPDATE artifact_nodes SET status = 'published';");

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => repository.LoadAsync());

            Assert.Contains("invalid artifact node", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_invalid_stored_timestamp()
    {
        var root = NewRoot();
        try
        {
            var (repository, directory) = await CreateRepositoryAsync(root);
            await repository.SaveAsync(NewGraph());
            await ExecuteAsync(
                directory, "UPDATE artifact_nodes SET created_at = 'not-a-date';");

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => repository.LoadAsync());

            Assert.Contains("invalid timestamp", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Load_requires_a_migrated_schema()
    {
        var root = NewRoot();
        try
        {
            var (repository, directory) = await CreateRepositoryAsync(root);
            await ExecuteAsync(directory, """
                DROP TABLE artifact_edges;
                DROP TABLE artifact_nodes;
                PRAGMA user_version = 3;
                """);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => repository.LoadAsync());

            Assert.Contains("open the project", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static async Task<(ArtifactGraphRepository Repository, string Directory)>
        CreateRepositoryAsync(string root)
    {
        var store = new SqliteProjectStore(
            new ProjectStoreOptions { Directory = root },
            TimeProvider.System);
        var stored = await store.CreateAsync("demo", "Demo");
        return (
            new ArtifactGraphRepository(new ProjectDatabase(stored.Directory)),
            stored.Directory);
    }

    private static ArtifactGraph NewGraph()
    {
        var graph = new ArtifactGraph("demo");
        graph.AddNode(ArtifactNode.Create(
            "demo",
            new ArtifactRef("ep-1:brief", 1),
            ArtifactTypes.Brief,
            ArtifactStatus.Approved,
            SampleData.Now,
            episodeId: "ep-1",
            contentHash: new string('a', 64)));
        graph.AddNode(ArtifactNode.Create(
            "demo",
            new ArtifactRef("scene", 1),
            ArtifactTypes.Scene,
            ArtifactStatus.Draft,
            SampleData.Now,
            episodeId: "ep-1"));
        graph.AddNode(ArtifactNode.Create(
            "demo",
            new ArtifactRef("draft", 1),
            ArtifactTypes.EpisodeDraft,
            ArtifactStatus.Draft,
            SampleData.Now,
            episodeId: "ep-1",
            recordId: "record-1"));

        graph.AddEdge(ArtifactEdge.Create(
            "demo",
            new ArtifactRef("scene", 1),
            new ArtifactRef("ep-1:brief", 1),
            ArtifactEdgeRole.Context));
        graph.AddEdge(ArtifactEdge.Create(
            "demo",
            new ArtifactRef("draft", 1),
            new ArtifactRef("scene", 1),
            ArtifactEdgeRole.Primary));

        return graph;
    }

    private static async Task ExecuteAsync(string root, string sql)
    {
        var database = new ProjectDatabase(root);
        await using var connection = await database.OpenAsync(create: false, readOnly: false);
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-artifacts-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
