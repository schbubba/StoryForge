using System.Text.Json.Nodes;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>A run pins the package content hash it started from.</summary>
public sealed class PackagePinTests
{
    [Fact]
    public async Task A_run_keeps_its_hash_after_the_package_changes()
    {
        var root = TemporaryDirectory();
        try
        {
            var packageRoot = Path.Combine(root, "package");
            Directory.CreateDirectory(packageRoot);
            await File.WriteAllTextAsync(
                Path.Combine(packageRoot, "workflow.yaml"),
                "id: pin-test\n");
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(
                store,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform),
                new FakeRuntime());
            var package = Package(packageRoot);

            var first = service.Start(package, Inputs(), projectId: "project_test");
            var firstHash = store.GetRun(first)!.PackageHash;

            Assert.False(string.IsNullOrWhiteSpace(firstHash));
            Assert.Equal(64, firstHash!.Length);
            var firstSnapshot = store.GetRun(first)!.PackageSnapshotPath!;
            Assert.StartsWith(
                Path.Combine(root, "data", "projects", "project_test", "packages", firstHash),
                firstSnapshot,
                StringComparison.OrdinalIgnoreCase);
            Assert.True(File.Exists(Path.Combine(firstSnapshot, "workflow.yaml")));
            Assert.Equal(firstSnapshot, store.GetRun(first)!.ResolvedPackagePath);

            await File.WriteAllTextAsync(
                Path.Combine(packageRoot, "workflow.yaml"),
                "id: pin-test\n# edited\n");

            var second = service.Start(package, Inputs(), projectId: "project_test");
            Assert.NotEqual(firstHash, store.GetRun(second)!.PackageHash);
            Assert.Equal(firstHash, store.GetRun(first)!.PackageHash);
            Assert.Equal(
                "id: pin-test\n",
                await File.ReadAllTextAsync(
                    Path.Combine(firstSnapshot, "workflow.yaml")));

            var third = service.Start(package, Inputs(), projectId: "project_test");
            Assert.Equal(
                store.GetRun(second)!.PackageSnapshotPath,
                store.GetRun(third)!.PackageSnapshotPath);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void A_missing_package_creates_no_run()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var service = new WorkflowRunService(
                store,
                new WorkflowPackageLoader(WorkflowStepTypeCatalog.Platform),
                new FakeRuntime());
            var package = Package(Path.Combine(root, "missing"));

            var error = Assert.Throws<IOException>(
                () => service.Start(package, Inputs(), projectId: "project_test"));

            Assert.Contains("could not be hashed", error.Message, StringComparison.Ordinal);
            Assert.Empty(store.ListRuns());
        }
        finally
        {
            Delete(root);
        }
    }

    private static WorkflowPackage Package(string root) => new(
        root,
        "schema",
        "pin-test",
        "Pin test",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

    private static Dictionary<string, JsonNode?> Inputs() =>
        new(StringComparer.Ordinal);

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-pin-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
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

    private sealed class FakeRuntime : IWorkflowStepRuntime
    {
        public Task<WorkflowStepResponse> ExecuteAsync(
            WorkflowStepRequest request,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("The runtime must not run.");
    }
}
