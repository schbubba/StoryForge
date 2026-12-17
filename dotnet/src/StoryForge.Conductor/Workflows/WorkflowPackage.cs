namespace StoryForge.Conductor.Workflows;

/// <summary>A validated workflow package rooted at one directory.</summary>
public sealed record WorkflowPackage(
    string RootDirectory,
    string Schema,
    string Id,
    string Name,
    string Version,
    string Description,
    string RuntimeContract,
    IReadOnlyList<string> RequiredCapabilities,
    IReadOnlyList<WorkflowInputDefinition> Inputs,
    IReadOnlyList<WorkflowOutputDefinition> Outputs,
    IReadOnlyList<WorkflowModelDefinition> Models,
    IReadOnlyList<WorkflowStepDefinition> Steps,
    IReadOnlyDictionary<string, string> Metadata,
    string? Category = null,
    string? Subcategory = null);
