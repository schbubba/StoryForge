using System.Reflection;
using System.Runtime.CompilerServices;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Workflows;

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
}
