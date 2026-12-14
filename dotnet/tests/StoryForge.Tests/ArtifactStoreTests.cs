using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Project artifacts gain versions, lineage and a legacy backfill.</summary>
public sealed class ArtifactStoreTests
{
    private static string Family => WorkflowRunStore.FamilyId("artifact-test", "outline");

    [Fact]
    public void Versions_increment_per_family_and_link_the_previous_version()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Artifacts", null);

            var first = Run(store, project.ProjectId, "run_a");
            store.AddArtifact(Artifact(first, "outline", 1, new string('a', 64)));
            var second = Run(store, project.ProjectId, "run_b");
            store.AddArtifact(Artifact(second, "outline", 1, new string('b', 64)));

            var versions = store.ListProjectArtifacts(project.ProjectId);
            Assert.Equal(2, versions.Count);
            Assert.Equal([1, 2], versions.Select(version => version.Version));
            Assert.Equal(project.ProjectId, versions[0].ProjectId);
            Assert.Equal("application/json", versions[0].MediaType);

            var parents = store.ArtifactParents(project.ProjectId, Family, 2);
            var parent = Assert.Single(parents);
            Assert.Equal(1, parent.ParentVersion);
            Assert.Equal(ArtifactEdgeRole.Primary, parent.Role);
            Assert.Empty(store.ArtifactParents(project.ProjectId, Family, 1));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Missing_versions_and_self_edges_are_refused()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var left = projects.Create("Left", null);
            var right = projects.Create("Right", null);
            var leftRun = Run(store, left.ProjectId, "run_left");
            store.AddArtifact(Artifact(leftRun, "outline", 1, new string('c', 64)));
            var rightRun = Run(store, right.ProjectId, "run_right");
            store.AddArtifact(Artifact(rightRun, "outline", 1, new string('d', 64)));

            Assert.Throws<ArgumentException>(() => store.AddProjectArtifactEdge(
                left.ProjectId,
                new ArtifactRef(Family, 2),
                new ArtifactRef(Family, 1),
                ArtifactEdgeRole.Primary));
            Assert.Throws<ArgumentException>(() => store.AddProjectArtifactEdge(
                right.ProjectId,
                new ArtifactRef(Family, 1),
                new ArtifactRef(Family, 1),
                ArtifactEdgeRole.Primary));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void An_edge_to_a_missing_version_is_refused()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Artifacts", null);
            var run = Run(store, project.ProjectId, "run_a");
            store.AddArtifact(Artifact(run, "outline", 1, new string('a', 64)));

            Assert.Throws<ArgumentException>(() => store.AddProjectArtifactEdge(
                project.ProjectId,
                new ArtifactRef(Family, 2),
                new ArtifactRef(WorkflowRunStore.FamilyId("artifact-test", "draft"), 1),
                ArtifactEdgeRole.Primary));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void A_cycle_between_families_is_refused()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Artifacts", null);
            var run = Run(store, project.ProjectId, "run_a");
            store.AddArtifact(Artifact(run, "outline", 1, new string('a', 64)));
            store.AddArtifact(Artifact(run, "draft", 2, new string('b', 64)));
            var outline = new ArtifactRef(Family, 1);
            var draft = new ArtifactRef(
                WorkflowRunStore.FamilyId("artifact-test", "draft"),
                1);

            store.AddProjectArtifactEdge(
                project.ProjectId,
                outline,
                draft,
                ArtifactEdgeRole.Primary);

            Assert.Throws<ArgumentException>(() => store.AddProjectArtifactEdge(
                project.ProjectId,
                draft,
                outline,
                ArtifactEdgeRole.Primary));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Existing_artifacts_are_backfilled_into_the_legacy_project()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var run = "run_legacy";
            Run(store, null, run);
            store.AddArtifact(Artifact(run, "outline", 1, new string('a', 64)));

            var projects = new ProjectStore(database);
            var legacy = projects.Get(ProjectStore.LegacyProjectId);
            Assert.NotNull(legacy);

            var versions = store.ListProjectArtifacts(legacy.ProjectId);
            var version = Assert.Single(versions);
            Assert.Equal(Family, version.ArtifactId);
            Assert.Equal(1, version.Version);
            Assert.Empty(store.ArtifactParents(legacy.ProjectId, Family, 1));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void A_second_backfill_keeps_versions_and_package_families()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            Run(store, null, "run_a", "pkg-a");
            Run(store, null, "run_b", "pkg-b");
            store.AddArtifact(Artifact("run_a", "outline", 1, new string('a', 64)));
            store.AddArtifact(Artifact("run_b", "outline", 1, new string('b', 64)));

            _ = new ProjectStore(database);
            var versions = store.ListProjectArtifacts(ProjectStore.LegacyProjectId);
            Assert.Equal(2, versions.Count);
            Assert.Equal(["pkg-a:outline", "pkg-b:outline"],
                versions.Select(version => version.ArtifactId));
            Assert.All(versions, version => Assert.Equal(1, version.Version));

            _ = new ProjectStore(database);
            Assert.Equal(2, new WorkflowRunStore(database)
                .ListProjectArtifacts(ProjectStore.LegacyProjectId).Count);
        }
        finally
        {
            Delete(root);
        }
    }

    private static string Run(
        WorkflowRunStore store,
        string? projectId,
        string runId,
        string workflowId = "artifact-test")
    {
        store.CreateRun(
            runId,
            Package(workflowId),
            "{}",
            null,
            null,
            projectId,
            new string('a', 64),
            "package");
        store.Transition(runId, WorkflowRunStatuses.Succeeded, null, "run.succeeded");
        return runId;
    }

    private static WorkflowArtifactRecord Artifact(
        string runId,
        string stepId,
        int attempt,
        string hash) =>
        new(
            runId,
            stepId,
            attempt,
            hash,
            "application/json",
            $"artifacts/{hash}.json",
            2,
            $"step:{stepId}#{attempt}",
            DateTimeOffset.UtcNow);

    private static WorkflowPackage Package(string workflowId = "artifact-test") => new(
        "package",
        "schema",
        workflowId,
        "Artifact test",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-artifact-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
