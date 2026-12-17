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
    IReadOnlyDictionary<string, string> Metadata,
    string? When,
    string? ServiceKind = null,
    string? Operation = null)
{
    /// <summary>Every step this step reads, declared or through an input.</summary>
    public IEnumerable<string> Dependencies()
    {
        var dependencies = new HashSet<string>(DependsOn, StringComparer.Ordinal);
        foreach (var input in Inputs)
        {
            if (input.From is null
                || input.From.StartsWith("inputs.", StringComparison.Ordinal))
            {
                continue;
            }

            var dot = input.From.IndexOf('.', StringComparison.Ordinal);
            if (dot > 0)
            {
                dependencies.Add(input.From[..dot]);
            }
        }

        return dependencies;
    }
}
