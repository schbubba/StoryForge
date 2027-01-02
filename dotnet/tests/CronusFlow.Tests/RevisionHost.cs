using System.Text;
using CronusFlow.App.Web;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Projects;

namespace CronusFlow.Tests;

/// <summary>
/// One host for the revision route tests: a temporary data directory, two
/// projects that share the outline family, one script family, a local step
/// runtime and a running web server.
/// </summary>
internal sealed class RevisionHost : IAsyncDisposable
{
    private readonly string _root;
    private readonly WebServerHandle _server;
    private readonly RevisionRuntime _runtime;
    private readonly HttpClient _client;

    private RevisionHost(
        string root,
        WebServerHandle server,
        RevisionRuntime runtime,
        HttpClient client,
        WorkflowRunStore store,
        ProjectStore projects,
        ProjectRecord project)
    {
        _root = root;
        _server = server;
        _runtime = runtime;
        _client = client;
        Store = store;
        Projects = projects;
        Project = project;
    }

    public WorkflowRunStore Store { get; }

    public ProjectStore Projects { get; }

    public ProjectRecord Project { get; }

    public HttpClient Client => _client;

    public RevisionRuntime Runtime => _runtime;

    public string Outline => WorkflowRunStore.FamilyId("artifact-test", "outline");

    public string Script => WorkflowRunStore.FamilyId("artifact-test", "script");

    public string Notes => WorkflowRunStore.FamilyId("artifact-test", "notes");

    public static async Task<RevisionHost> StartAsync(TimeSpan? inferenceTimeout = null)
    {
        var root = RevisionFixture.TemporaryDirectory();
        RevisionRuntime? runtime = null;
        WebServerHandle? server = null;
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var projects = new ProjectStore(database);
            var project = projects.Create("Revisions", null);
            var other = projects.Create("Other", null);
            RevisionFixture.Seed(store, project.ProjectId, "run_a", "outline", "{\"title\":\"A\"}");
            RevisionFixture.Seed(store, other.ProjectId, "run_b", "outline", "{\"title\":\"A\"}");
            RevisionFixture.Seed(store, project.ProjectId, "run_script", "script", "{\"title\":\"S\"}");
            RevisionFixture.Seed(
                store,
                project.ProjectId,
                "run_notes",
                "notes",
                "Once upon a time.",
                "text/plain");
            store.RecordArtifactDecision(
                project.ProjectId,
                WorkflowRunStore.FamilyId("artifact-test", "script"),
                1,
                "approved",
                null,
                "tester");

            runtime = await RevisionRuntime.StartAsync();
            Directory.CreateDirectory(Path.Combine(root, "workflows"));
            server = await new WebCommand().StartAsync(
                new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = Path.Combine(root, "workflows"),
                    DataDirectory = root,
                    InferenceBaseAddress = runtime.BaseAddress,
                    InferenceTimeout = inferenceTimeout ?? TimeSpan.FromSeconds(20),
                });
            return new RevisionHost(
                root,
                server,
                runtime,
                server.CreateClient(),
                store,
                projects,
                project);
        }
        catch
        {
            if (server is not null)
            {
                await server.DisposeAsync();
            }

            if (runtime is not null)
            {
                await runtime.DisposeAsync();
            }

            RevisionFixture.Delete(root);
            throw;
        }
    }

    public string ContentPath(string artifactId, int version)
    {
        var artifact = Store.GetProjectArtifact(Project.ProjectId, artifactId, version)
            ?? throw new InvalidOperationException("The artifact version was not seeded.");
        return Path.Combine(
            ProjectStorage.ArtifactsDirectory(Store.DatabasePath, Project.ProjectId),
            Path.GetFileName(artifact.RelativePath));
    }

    public void AddApproval(string artifactId) =>
        Store.RecordArtifactDecision(
            Project.ProjectId,
            artifactId,
            1,
            "approved",
            null,
            "tester");

    public void AddRevision(
        string revisionId,
        string artifactId,
        int version,
        string content)
    {
        var bytes = Encoding.UTF8.GetBytes(content);
        var hash = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(bytes))
            .ToLowerInvariant();
        var relativePath = ProjectStorage.ArtifactRelativePath(
            Project.ProjectId,
            hash + ".json");
        var directory = ProjectStorage.ArtifactsDirectory(
            Store.DatabasePath,
            Project.ProjectId);
        Directory.CreateDirectory(directory);
        File.WriteAllBytes(Path.Combine(directory, hash + ".json"), bytes);
        _ = Store.AddArtifactRevision(
            revisionId,
            Project.ProjectId,
            artifactId,
            version,
            "Use B.",
            "tester",
            "application/json",
            relativePath,
            bytes.LongLength,
            hash);
    }

    public async ValueTask DisposeAsync()
    {
        _client.Dispose();
        await _server.DisposeAsync();
        await _runtime.DisposeAsync();
        RevisionFixture.Delete(_root);
    }
}
