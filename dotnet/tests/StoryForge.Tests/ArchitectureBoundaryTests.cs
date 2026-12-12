using System.Reflection;
using System.Runtime.CompilerServices;
using StoryForge.Conductor.Workflows;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Workflows;
using StoryForge.ShortDrama.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Story;

namespace StoryForge.Tests;

/// <summary>
/// The platform assembly must stay independent of the short-drama domain.
/// </summary>
public sealed class ArchitectureBoundaryTests
{
    [Fact]
    public void Core_does_not_reference_the_short_drama_assembly()
    {
        var references = typeof(ArtifactGraph).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.DoesNotContain("StoryForge.ShortDrama", references);
        Assert.DoesNotContain("StoryForge.Conductor", references);
    }

    [Fact]
    public void Core_does_not_grant_internals_to_the_short_drama_assembly()
    {
        var friends = typeof(ArtifactGraph).Assembly
            .GetCustomAttributes<InternalsVisibleToAttribute>()
            .Select(attribute => attribute.AssemblyName);

        Assert.DoesNotContain("StoryForge.ShortDrama", friends);
    }

    [Fact]
    public void Short_drama_references_the_core_assembly()
    {
        var references = typeof(EpisodeBrief).Assembly
            .GetReferencedAssemblies()
            .Select(reference => reference.Name);

        Assert.Contains("StoryForge.Core", references);
    }

    [Fact]
    public void Domain_types_are_owned_by_the_short_drama_assembly()
    {
        Assert.Equal(
            "StoryForge.ShortDrama",
            typeof(EpisodeBrief).Assembly.GetName().Name);
        Assert.Equal(
            "StoryForge.ShortDrama",
            typeof(StoryBible).Assembly.GetName().Name);
        Assert.Equal(
            "StoryForge.ShortDrama",
            typeof(ArtifactTypes).Assembly.GetName().Name);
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
