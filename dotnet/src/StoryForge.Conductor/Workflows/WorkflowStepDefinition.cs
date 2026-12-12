namespace StoryForge.Conductor.Workflows;

/// <summary>One configured step in a workflow package.</summary>
public sealed record WorkflowStepDefinition(
    string Id,
    string TypeId,
    string TypeVersion,
    string Description,
    IReadOnlyDictionary<string, string> Configuration,
    IReadOnlyList<WorkflowStepInput> Inputs,
    IReadOnlyList<WorkflowStepOutput> Outputs,
    IReadOnlyList<string> DependsOn,
    IReadOnlyDictionary<string, string> Metadata);
