using System.Reflection;
using System.Runtime.CompilerServices;
using StoryForge.App.Web;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Workflows;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// The platform assemblies must stay independent of any domain package.
/// </summary>
public sealed class ArchitectureBoundaryTests
{
    [Fact]
    public void Core_does_not_reference_the_conductor()
    {
        var references = typeof(ArtifactGraph).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.DoesNotContain("StoryForge.Conductor", references);
    }

    [Fact]
    public void Core_does_not_grant_internals_to_another_storyforge_assembly()
    {
        var friends = typeof(ArtifactGraph).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => attribute.AssemblyName);

        Assert.DoesNotContain("StoryForge.Conductor", friends);
        Assert.DoesNotContain("StoryForge.App", friends);
    }

    [Fact]
    public void Platform_graph_types_are_owned_by_the_core_assembly()
    {
        Assert.Equal(
            "StoryForge.Core",
            typeof(ArtifactGraph).Assembly.GetName().Name);
        Assert.Equal(
            "StoryForge.Core",
            typeof(ArtifactDiff).Assembly.GetName().Name);
    }

    [Fact]
    public void Workflow_contracts_are_owned_by_the_core_assembly()
    {
        Assert.Equal(
            "StoryForge.Core",
            typeof(WorkflowStepTypeDefinition).Assembly.GetName().Name);
        Assert.Equal(
            "StoryForge.Core",
            typeof(WorkflowCapabilityDefinition).Assembly.GetName().Name);
        Assert.Equal(
            "StoryForge.Conductor",
            typeof(WorkflowPackage).Assembly.GetName().Name);
    }

    [Fact]
    public void App_references_operations_and_operations_does_not_reference_app_or_conductor()
    {
        var appReferences = typeof(WebCommand).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);
        var operationsReferences = typeof(OperationsStore).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.Contains("StoryForge.Operations", appReferences);
        Assert.DoesNotContain("StoryForge.App", operationsReferences);
        Assert.DoesNotContain("StoryForge.Conductor", operationsReferences);
    }

    [Fact]
    public void Conductor_and_core_do_not_reference_operations()
    {
        foreach (var assembly in new[]
                 {
                     typeof(WorkflowPackage).Assembly,
                     typeof(ArtifactGraph).Assembly,
                 })
        {
            var references = assembly
                .GetReferencedAssemblies()
                .Select(reference => reference.Name);
            Assert.DoesNotContain("StoryForge.Operations", references);
        }
    }

    [Fact]
    public void Operations_store_is_the_only_sqlite_writer_in_the_operations_assembly()
    {
        var root = RepositoryRoot();
        var sourceDirectory = Path.Combine(root, "dotnet", "src", "StoryForge.Operations");
        var sqliteFiles = Directory
            .GetFiles(sourceDirectory, "*.cs", SearchOption.AllDirectories)
            .Where(path =>
            {
                var text = File.ReadAllText(path);
                return text.Contains("Microsoft.Data.Sqlite", StringComparison.Ordinal)
                    || text.Contains("SqliteConnection", StringComparison.Ordinal);
            })
            .Select(path => Path.GetRelativePath(sourceDirectory, path).Replace('\\', '/'))
            .ToArray();
        Assert.NotEmpty(sqliteFiles);
        Assert.All(
            sqliteFiles,
            file => Assert.StartsWith("OperationsStore", file, StringComparison.Ordinal));

        var operationsDatabaseFiles = Directory
            .GetFiles(
                Path.Combine(root, "dotnet", "src", "StoryForge.App"),
                "*.cs",
                SearchOption.AllDirectories)
            .Where(path => File.ReadAllText(path).Contains(
                "\"operations.db\"",
                StringComparison.Ordinal))
            .Select(path => Path.GetRelativePath(root, path).Replace('\\', '/'))
            .OrderBy(path => path, StringComparer.Ordinal)
            .ToArray();
        // WebCommand owns the operations store; the full-instance backup service
        // may name the same database to snapshot and restore it consistently.
        Assert.Equal(
            [
                "dotnet/src/StoryForge.App/Web/Settings/FullInstanceBackupService.cs",
                "dotnet/src/StoryForge.App/Web/WebCommand.cs",
            ],
            operationsDatabaseFiles);
    }

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("Repository root was not found.");
    }
}
