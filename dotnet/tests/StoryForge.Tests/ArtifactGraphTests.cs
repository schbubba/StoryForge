using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ArtifactGraphTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 6, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Creates_a_node_with_its_scope_and_status()
    {
        var node = ArtifactNode.Create(
            "demo",
            new ArtifactRef("ep-1:brief", 1),
            ArtifactTypes.Brief,
            ArtifactStatus.Draft,
            Now,
            episodeId: "ep-1",
            recordId: "20261206T120000Z-abc123",
            contentHash: new string('a', 64));

        Assert.Equal("demo", node.ProjectId);
        Assert.Equal("ep-1:brief@1", node.Ref.ToString());
        Assert.Equal(ArtifactTypes.Brief, node.ArtifactType);
        Assert.Equal("ep-1", node.EpisodeId);
        Assert.Equal(ArtifactStatus.Draft, node.Status);
        Assert.Equal("20261206T120000Z-abc123", node.RecordId);
        Assert.Equal(new string('a', 64), node.ContentHash);
        Assert.Equal(Now, node.CreatedAt);
    }

    [Theory]
    [InlineData(0)]
    [InlineData(-1)]
    public void Rejects_a_version_below_one(int version)
    {
        Assert.Throws<ArgumentOutOfRangeException>(
            () => new ArtifactRef("ep-1:brief", version));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("ep 1")]
    [InlineData("ep/1")]
    [InlineData("ep@1")]
    public void Rejects_an_unusable_artifact_id(string artifactId)
    {
        Assert.Throws<ArgumentException>(() => new ArtifactRef(artifactId, 1));
    }

    [Fact]
    public void Rejects_an_unknown_status()
    {
        Assert.Throws<ArgumentException>(() => ArtifactNode.Create(
            "demo",
            new ArtifactRef("draft", 1),
            ArtifactTypes.EpisodeDraft,
            "published",
            Now));
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("episode draft")]
    public void Rejects_an_unusable_artifact_type(string artifactType)
    {
        Assert.Throws<ArgumentException>(() => ArtifactNode.Create(
            "demo",
            new ArtifactRef("draft", 1),
            artifactType,
            ArtifactStatus.Draft,
            Now));
    }

    [Theory]
    [InlineData("ABC")]
    [InlineData("abcdef")]
    public void Rejects_a_content_hash_that_is_not_sha256(string hash)
    {
        Assert.Throws<ArgumentException>(() => ArtifactNode.Create(
            "demo",
            new ArtifactRef("draft", 1),
            ArtifactTypes.EpisodeDraft,
            ArtifactStatus.Draft,
            Now,
            contentHash: hash));
    }

    [Theory]
    [InlineData("..")]
    [InlineData("with/slash")]
    public void Rejects_an_unusable_record_id(string recordId)
    {
        Assert.Throws<ArgumentException>(() => ArtifactNode.Create(
            "demo",
            new ArtifactRef("draft", 1),
            ArtifactTypes.EpisodeDraft,
            ArtifactStatus.Draft,
            Now,
            recordId: recordId));
    }

    [Fact]
    public void Records_versions_and_reports_the_newest_as_head()
    {
        var graph = new ArtifactGraph("demo");
        graph.AddNode(Node("draft", 2));
        graph.AddNode(Node("draft", 1));

        Assert.Equal(new[] { 1, 2 }, graph.Versions("draft").Select(node => node.Ref.Version));
        Assert.Equal(new ArtifactRef("draft", 2), graph.Head("draft")!.Ref);
        Assert.Null(graph.Head("missing"));
    }

    [Fact]
    public void Rejects_a_duplicate_node()
    {
        var graph = new ArtifactGraph("demo");
        graph.AddNode(Node("draft", 1));

        var exception = Assert.Throws<ArgumentException>(() => graph.AddNode(Node("draft", 1)));
        Assert.Contains("already recorded", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_node_from_another_project()
    {
        var graph = new ArtifactGraph("demo");
        var foreign = ArtifactNode.Create(
            "other",
            new ArtifactRef("draft", 1),
            ArtifactTypes.EpisodeDraft,
            ArtifactStatus.Draft,
            Now);

        Assert.Throws<ArgumentException>(() => graph.AddNode(foreign));
    }

    [Fact]
    public void Rejects_an_edge_with_a_missing_endpoint()
    {
        var graph = new ArtifactGraph("demo");
        graph.AddNode(Node("draft", 1));

        Assert.Throws<ArgumentException>(
            () => graph.AddEdge(Edge("draft", 1, "missing", 1)));
        Assert.Throws<ArgumentException>(
            () => graph.AddEdge(Edge("missing", 1, "draft", 1)));
    }

    [Fact]
    public void Rejects_an_artifact_as_its_own_input()
    {
        var exception = Assert.Throws<ArgumentException>(
            () => Edge("draft", 1, "draft", 1));
        Assert.Contains("own input", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_unknown_edge_role()
    {
        Assert.Throws<ArgumentException>(
            () => Edge("draft", 1, "brief", 1, "supporting"));
    }

    [Fact]
    public void Rejects_a_same_family_input_that_is_not_older()
    {
        var graph = new ArtifactGraph("demo");
        graph.AddNode(Node("draft", 1));
        graph.AddNode(Node("draft", 2));

        var exception = Assert.Throws<ArgumentException>(
            () => graph.AddEdge(Edge("draft", 1, "draft", 2)));
        Assert.Contains("must be older", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_edge_that_would_create_a_cycle()
    {
        var graph = new ArtifactGraph("demo");
        graph.AddNode(Node("outline", 1, ArtifactTypes.Outline));
        graph.AddNode(Node("draft", 1));
        graph.AddEdge(Edge("draft", 1, "outline", 1));

        var exception = Assert.Throws<ArgumentException>(
            () => graph.AddEdge(Edge("outline", 1, "draft", 1)));
        Assert.Contains("cycle", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Ignores_an_identical_edge_but_rejects_a_conflicting_role()
    {
        var graph = new ArtifactGraph("demo");
        graph.AddNode(Node("brief", 1, ArtifactTypes.Brief));
        graph.AddNode(Node("draft", 1));

        graph.AddEdge(Edge("draft", 1, "brief", 1, ArtifactEdgeRole.Context));
        graph.AddEdge(Edge("draft", 1, "brief", 1, ArtifactEdgeRole.Context));

        Assert.Single(graph.Edges);

        var exception = Assert.Throws<ArgumentException>(
            () => graph.AddEdge(Edge("draft", 1, "brief", 1, ArtifactEdgeRole.Primary)));
        Assert.Contains("already has", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Traces_parents_first_and_includes_context_by_default()
    {
        var graph = Fixture();

        var trace = graph.Trace(new ArtifactRef("draft", 1));

        Assert.Equal(
            new[] { "outline@1", "ep-1:brief@1", "scene@1", "draft@1" },
            trace.Select(node => node.Ref.ToString()));
    }

    [Fact]
    public void Traces_only_primary_inputs_when_context_is_excluded()
    {
        var graph = Fixture();

        var trace = graph.Trace(new ArtifactRef("draft", 1), includeContext: false);

        Assert.Equal(
            new[] { "outline@1", "scene@1", "draft@1" },
            trace.Select(node => node.Ref.ToString()));
    }

    [Fact]
    public void Traces_each_version_once_across_a_diamond()
    {
        var graph = new ArtifactGraph("demo");
        graph.AddNode(Node("outline", 1, ArtifactTypes.Outline));
        graph.AddNode(Node("scene-a", 1, ArtifactTypes.Scene));
        graph.AddNode(Node("scene-b", 1, ArtifactTypes.Scene));
        graph.AddNode(Node("scene-plan", 1, ArtifactTypes.ScenePlan));

        graph.AddEdge(Edge("scene-b", 1, "outline", 1));
        graph.AddEdge(Edge("scene-a", 1, "outline", 1));
        graph.AddEdge(Edge("scene-plan", 1, "scene-b", 1));
        graph.AddEdge(Edge("scene-plan", 1, "scene-a", 1));

        var trace = graph.Trace(new ArtifactRef("scene-plan", 1));

        Assert.Equal(
            new[] { "outline@1", "scene-a@1", "scene-b@1", "scene-plan@1" },
            trace.Select(node => node.Ref.ToString()));
    }

    [Fact]
    public void Rejects_a_trace_of_an_unrecorded_version()
    {
        var graph = new ArtifactGraph("demo");

        Assert.Throws<ArgumentException>(
            () => graph.Trace(new ArtifactRef("draft", 1)));
    }

    [Fact]
    public void Clone_preserves_the_graph_and_detaches_later_mutations()
    {
        var graph = Fixture();

        var clone = graph.Clone();
        var revision = clone.Revision();
        var cloneIds = clone.Nodes.Select(node => node.Ref.ArtifactId).ToArray();
        clone.AddNode(Node("draft", 2));
        clone.AddEdge(Edge("draft", 2, "draft", 1));

        Assert.Equal(revision, graph.Revision());
        Assert.Single(graph.Versions("draft"));
        Assert.Equal(2, clone.Head("draft")!.Ref.Version);
        Assert.Equal(
            new[] { "outline", "ep-1:brief", "scene", "draft" },
            cloneIds);
    }

    private static ArtifactGraph Fixture()
    {
        var graph = new ArtifactGraph("demo");
        graph.AddNode(Node("outline", 1, ArtifactTypes.Outline));
        graph.AddNode(Node("ep-1:brief", 1, ArtifactTypes.Brief));
        graph.AddNode(Node("scene", 1, ArtifactTypes.Scene));
        graph.AddNode(Node("draft", 1));

        graph.AddEdge(Edge("scene", 1, "outline", 1));
        graph.AddEdge(Edge("scene", 1, "ep-1:brief", 1, ArtifactEdgeRole.Context));
        graph.AddEdge(Edge("draft", 1, "scene", 1));

        return graph;
    }

    private static ArtifactNode Node(
        string artifactId,
        int version,
        string artifactType = ArtifactTypes.EpisodeDraft,
        string status = ArtifactStatus.Draft)
    {
        return ArtifactNode.Create(
            "demo",
            new ArtifactRef(artifactId, version),
            artifactType,
            status,
            Now);
    }

    private static ArtifactEdge Edge(
        string childId,
        int childVersion,
        string parentId,
        int parentVersion,
        string role = ArtifactEdgeRole.Primary)
    {
        return ArtifactEdge.Create(
            "demo",
            new ArtifactRef(childId, childVersion),
            new ArtifactRef(parentId, parentVersion),
            role);
    }
}
