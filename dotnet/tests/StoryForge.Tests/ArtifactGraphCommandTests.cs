using System.Globalization;
using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ArtifactGraphCommandTests
{
    [Fact]
    public async Task Lists_versions_and_head_from_the_persisted_graph()
    {
        var (command, root, _) = await CreateCommandAsync();
        try
        {
            var output = new StringWriter();

            var code = await command.ExecuteAsync(
                "demo", "episode-1:episodeDraft", version: null, trace: false, output);

            Assert.Equal(0, code);
            Assert.Equal(
                new[]
                {
                    "project: demo",
                    "artifact: episode-1:episodeDraft",
                    "head: episode-1:episodeDraft@2",
                    "versions: 2",
                    NodeLine(
                        "episode-1:episodeDraft@1", "episodeDraft", "record-4", 'd',
                        SampleData.Now.AddMinutes(3)),
                    NodeLine(
                        "episode-1:episodeDraft@2", "episodeDraft", "record-5", 'e',
                        SampleData.Now.AddMinutes(4)),
                },
                OutputLines(output));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Lists_every_family_when_no_artifact_is_selected()
    {
        var (command, root, _) = await CreateCommandAsync();
        try
        {
            var output = new StringWriter();

            var code = await command.ExecuteAsync(
                "demo", artifactId: null, version: null, trace: false, output);

            Assert.Equal(0, code);
            Assert.Equal(
                new[]
                {
                    "project: demo",
                    "families: 4",
                    "family: episode-1:brief\thead=episode-1:brief@1\tversions=1\ttype=brief\tepisode=episode-1",
                    "family: episode-1:episodeDraft\thead=episode-1:episodeDraft@2\tversions=2\ttype=episodeDraft\tepisode=episode-1",
                    "family: episode-1:outline\thead=episode-1:outline@1\tversions=1\ttype=outline\tepisode=episode-1",
                    "family: episode-1:scene\thead=episode-1:scene@1\tversions=1\ttype=scene\tepisode=episode-1",
                },
                OutputLines(output));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Theory]
    [InlineData(1, false)]
    [InlineData(null, true)]
    public async Task Rejects_detail_flags_without_an_artifact(int? version, bool inputs)
    {
        var (command, root, _) = await CreateCommandAsync();
        try
        {
            var output = new StringWriter();

            var exception = await Assert.ThrowsAsync<ArgumentException>(
                () => command.ExecuteAsync(
                    "demo", artifactId: null, version: version, trace: false,
                    output: output, inputs: inputs));

            Assert.Contains(
                "require an artifact id",
                exception.Message,
                StringComparison.Ordinal);
            Assert.Equal(string.Empty, output.ToString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Lists_an_empty_family_inventory_without_creating_a_graph()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-graph-{Guid.NewGuid():N}");
        try
        {
            var store = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root },
                TimeProvider.System);
            await store.CreateAsync("demo", "Demo");
            var command = new ArtifactGraphCommand(store);
            var output = new StringWriter();

            var code = await command.ExecuteAsync(
                "demo", artifactId: null, version: null, trace: false, output);

            Assert.Equal(0, code);
            Assert.Equal(
                new[] { "project: demo", "families: 0" },
                OutputLines(output));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Prints_direct_inputs_for_a_selected_version()
    {
        var (command, root, _) = await CreateCommandAsync();
        try
        {
            var output = new StringWriter();

            var code = await command.ExecuteAsync(
                "demo", "episode-1:episodeDraft", version: 1, trace: false, output, inputs: true);

            Assert.Equal(0, code);
            var lines = OutputLines(output);
            Assert.Equal("project: demo", lines[0]);
            Assert.Equal("artifact: episode-1:episodeDraft", lines[1]);
            Assert.Equal(
                NodeLine(
                    "episode-1:episodeDraft@1", "episodeDraft", "record-4", 'd',
                    SampleData.Now.AddMinutes(3)),
                lines[2]);
            Assert.Equal("inputs: 2", lines[3]);
            Assert.Contains(
                "edge: child=episode-1:episodeDraft@1\tparent=episode-1:brief@1\trole=primary",
                lines);
            Assert.Contains(
                "edge: child=episode-1:episodeDraft@1\tparent=episode-1:scene@1\trole=primary",
                lines);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Prints_direct_inputs_for_the_head_when_no_version_is_selected()
    {
        var (command, root, _) = await CreateCommandAsync();
        try
        {
            var output = new StringWriter();

            var code = await command.ExecuteAsync(
                "demo", "episode-1:episodeDraft", version: null, trace: false, output,
                inputs: true);

            Assert.Equal(0, code);
            var lines = OutputLines(output);
            Assert.Equal("project: demo", lines[0]);
            Assert.Equal("artifact: episode-1:episodeDraft", lines[1]);
            Assert.Equal(
                NodeLine(
                    "episode-1:episodeDraft@2", "episodeDraft", "record-5", 'e',
                    SampleData.Now.AddMinutes(4)),
                lines[2]);
            Assert.Equal("inputs: 2", lines[3]);
            Assert.Contains(
                "edge: child=episode-1:episodeDraft@2\tparent=episode-1:brief@1\trole=primary",
                lines);
            Assert.Contains(
                "edge: child=episode-1:episodeDraft@2\tparent=episode-1:episodeDraft@1\trole=primary",
                lines);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Prints_one_selected_version()
    {
        var (command, root, _) = await CreateCommandAsync();
        try
        {
            var output = new StringWriter();

            var code = await command.ExecuteAsync(
                "demo", "episode-1:episodeDraft", version: 1, trace: false, output);

            Assert.Equal(0, code);
            Assert.Equal(
                new[]
                {
                    "project: demo",
                    "artifact: episode-1:episodeDraft",
                    NodeLine(
                        "episode-1:episodeDraft@1", "episodeDraft", "record-4", 'd',
                        SampleData.Now.AddMinutes(3)),
                },
                OutputLines(output));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Traces_a_selected_version_through_persisted_edges()
    {
        var (command, root, _) = await CreateCommandAsync();
        try
        {
            var output = new StringWriter();

            var code = await command.ExecuteAsync(
                "demo", "episode-1:episodeDraft", version: 1, trace: true, output);

            Assert.Equal(0, code);
            Assert.Equal(
                new[]
                {
                    "project: demo",
                    "artifact: episode-1:episodeDraft",
                    "trace: episode-1:episodeDraft@1",
                    "nodes: 4",
                    NodeLine(
                        "episode-1:brief@1", "brief", "record-1", 'a', SampleData.Now),
                    NodeLine(
                        "episode-1:outline@1", "outline", "record-2", 'b',
                        SampleData.Now.AddMinutes(1)),
                    NodeLine(
                        "episode-1:scene@1", "scene", "record-3", 'c',
                        SampleData.Now.AddMinutes(2)),
                    NodeLine(
                        "episode-1:episodeDraft@1", "episodeDraft", "record-4", 'd',
                        SampleData.Now.AddMinutes(3)),
                    "edges: 5",
                    "edge: child=episode-1:outline@1\tparent=episode-1:brief@1\trole=primary",
                    "edge: child=episode-1:scene@1\tparent=episode-1:brief@1\trole=context",
                    "edge: child=episode-1:scene@1\tparent=episode-1:outline@1\trole=primary",
                    "edge: child=episode-1:episodeDraft@1\tparent=episode-1:brief@1\trole=primary",
                    "edge: child=episode-1:episodeDraft@1\tparent=episode-1:scene@1\trole=primary",
                },
                OutputLines(output));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Traces_the_head_when_no_version_is_selected()
    {
        var (command, root, _) = await CreateCommandAsync();
        try
        {
            var output = new StringWriter();

            var code = await command.ExecuteAsync(
                "demo", "episode-1:episodeDraft", version: null, trace: true, output);

            Assert.Equal(0, code);
            Assert.Equal(
                new[]
                {
                    "project: demo",
                    "artifact: episode-1:episodeDraft",
                    "trace: episode-1:episodeDraft@2",
                    "nodes: 5",
                    NodeLine(
                        "episode-1:brief@1", "brief", "record-1", 'a', SampleData.Now),
                    NodeLine(
                        "episode-1:outline@1", "outline", "record-2", 'b',
                        SampleData.Now.AddMinutes(1)),
                    NodeLine(
                        "episode-1:scene@1", "scene", "record-3", 'c',
                        SampleData.Now.AddMinutes(2)),
                    NodeLine(
                        "episode-1:episodeDraft@1", "episodeDraft", "record-4", 'd',
                        SampleData.Now.AddMinutes(3)),
                    NodeLine(
                        "episode-1:episodeDraft@2", "episodeDraft", "record-5", 'e',
                        SampleData.Now.AddMinutes(4)),
                    "edges: 7",
                    "edge: child=episode-1:outline@1\tparent=episode-1:brief@1\trole=primary",
                    "edge: child=episode-1:scene@1\tparent=episode-1:brief@1\trole=context",
                    "edge: child=episode-1:scene@1\tparent=episode-1:outline@1\trole=primary",
                    "edge: child=episode-1:episodeDraft@1\tparent=episode-1:brief@1\trole=primary",
                    "edge: child=episode-1:episodeDraft@1\tparent=episode-1:scene@1\trole=primary",
                    "edge: child=episode-1:episodeDraft@2\tparent=episode-1:brief@1\trole=primary",
                    "edge: child=episode-1:episodeDraft@2\tparent=episode-1:episodeDraft@1\trole=primary",
                },
                OutputLines(output));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_unknown_artifact_without_partial_output()
    {
        var (command, root, _) = await CreateCommandAsync();
        try
        {
            var output = new StringWriter();

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ExecuteAsync(
                    "demo", "missing", version: null, trace: false, output));

            Assert.Contains(
                "Artifact 'missing' is not recorded",
                exception.Message,
                StringComparison.Ordinal);
            Assert.Equal(string.Empty, output.ToString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_unknown_version_without_partial_output()
    {
        var (command, root, _) = await CreateCommandAsync();
        try
        {
            var output = new StringWriter();

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ExecuteAsync(
                    "demo", "episode-1:episodeDraft", version: 9, trace: false, output));

            Assert.Contains(
                "Artifact 'episode-1:episodeDraft@9' is not recorded",
                exception.Message,
                StringComparison.Ordinal);
            Assert.Equal(string.Empty, output.ToString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Does_not_migrate_or_write_when_the_artifact_schema_is_missing()
    {
        var (command, root, directory) = await CreateCommandAsync();
        try
        {
            var database = new ProjectDatabase(directory);
            await using (var writable = await database.OpenAsync(create: false, readOnly: false))
            {
                await using var downgrade = writable.CreateCommand();
                downgrade.CommandText = """
                    DROP TABLE artifact_edges;
                    DROP TABLE artifact_nodes;
                    PRAGMA user_version = 3;
                    """;
                await downgrade.ExecuteNonQueryAsync();
            }

            var output = new StringWriter();
            var inventoryException = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ExecuteAsync("demo", null, null, trace: false, output));
            Assert.Contains(
                "open the project",
                inventoryException.Message,
                StringComparison.Ordinal);
            Assert.Equal(string.Empty, output.ToString());

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ExecuteAsync(
                    "demo", "episode-1:episodeDraft", version: null, trace: false, output));

            Assert.Contains("open the project", exception.Message, StringComparison.Ordinal);
            Assert.Equal(string.Empty, output.ToString());

            await using var readOnly = await database.OpenAsync(create: false, readOnly: true);
            Assert.Equal(3, await database.ReadSchemaVersionAsync(readOnly));
            await using var check = readOnly.CreateCommand();
            check.CommandText = """
                SELECT COUNT(*) FROM sqlite_master
                WHERE type = 'table' AND name IN ('artifact_nodes', 'artifact_edges');
                """;
            Assert.Equal(
                0L,
                Convert.ToInt64(await check.ExecuteScalarAsync(), CultureInfo.InvariantCulture));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static async Task<(ArtifactGraphCommand Command, string Root, string Directory)>
        CreateCommandAsync()
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-graph-{Guid.NewGuid():N}");
        var store = new SqliteProjectStore(
            new ProjectStoreOptions { Directory = root },
            TimeProvider.System);
        var stored = await store.CreateAsync("demo", "Demo");
        var repository = new ArtifactGraphRepository(new ProjectDatabase(stored.Directory));
        await repository.SaveAsync(NewGraph());
        return (new ArtifactGraphCommand(store), root, stored.Directory);
    }

    private static ArtifactGraph NewGraph()
    {
        var graph = new ArtifactGraph("demo");
        AddNode(
            graph, "episode-1:brief", ArtifactTypes.Brief, "record-1", 'a', SampleData.Now);
        AddNode(
            graph, "episode-1:outline", ArtifactTypes.Outline, "record-2", 'b',
            SampleData.Now.AddMinutes(1));
        AddNode(
            graph, "episode-1:scene", ArtifactTypes.Scene, "record-3", 'c',
            SampleData.Now.AddMinutes(2));
        AddNode(
            graph, "episode-1:episodeDraft", ArtifactTypes.EpisodeDraft, "record-4", 'd',
            SampleData.Now.AddMinutes(3), version: 1);
        AddNode(
            graph, "episode-1:episodeDraft", ArtifactTypes.EpisodeDraft, "record-5", 'e',
            SampleData.Now.AddMinutes(4), version: 2);

        graph.AddEdge(ArtifactEdge.Create(
            "demo",
            new ArtifactRef("episode-1:outline", 1),
            new ArtifactRef("episode-1:brief", 1),
            ArtifactEdgeRole.Primary));
        graph.AddEdge(ArtifactEdge.Create(
            "demo",
            new ArtifactRef("episode-1:scene", 1),
            new ArtifactRef("episode-1:outline", 1),
            ArtifactEdgeRole.Primary));
        graph.AddEdge(ArtifactEdge.Create(
            "demo",
            new ArtifactRef("episode-1:scene", 1),
            new ArtifactRef("episode-1:brief", 1),
            ArtifactEdgeRole.Context));
        graph.AddEdge(ArtifactEdge.Create(
            "demo",
            new ArtifactRef("episode-1:episodeDraft", 1),
            new ArtifactRef("episode-1:scene", 1),
            ArtifactEdgeRole.Primary));
        graph.AddEdge(ArtifactEdge.Create(
            "demo",
            new ArtifactRef("episode-1:episodeDraft", 1),
            new ArtifactRef("episode-1:brief", 1),
            ArtifactEdgeRole.Primary));
        graph.AddEdge(ArtifactEdge.Create(
            "demo",
            new ArtifactRef("episode-1:episodeDraft", 2),
            new ArtifactRef("episode-1:brief", 1),
            ArtifactEdgeRole.Primary));
        graph.AddEdge(ArtifactEdge.Create(
            "demo",
            new ArtifactRef("episode-1:episodeDraft", 2),
            new ArtifactRef("episode-1:episodeDraft", 1),
            ArtifactEdgeRole.Primary));

        return graph;
    }

    private static void AddNode(
        ArtifactGraph graph,
        string artifactId,
        string artifactType,
        string recordId,
        char hash,
        DateTimeOffset createdAt,
        int version = 1)
    {
        graph.AddNode(ArtifactNode.Create(
            "demo",
            new ArtifactRef(artifactId, version),
            artifactType,
            ArtifactStatus.Draft,
            createdAt,
            episodeId: "episode-1",
            recordId: recordId,
            contentHash: new string(hash, 64)));
    }

    private static string NodeLine(
        string reference,
        string artifactType,
        string recordId,
        char hash,
        DateTimeOffset createdAt) =>
        $"node: {reference}\ttype={artifactType}\tstatus=draft\tepisode=episode-1"
        + $"\trecord={recordId}\thash={new string(hash, 64)}"
        + $"\tcreated={createdAt.ToString("O", CultureInfo.InvariantCulture)}";

    private static string[] OutputLines(StringWriter output) =>
        output.ToString().Split(new[] { "\r\n", "\n" }, StringSplitOptions.RemoveEmptyEntries);

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
