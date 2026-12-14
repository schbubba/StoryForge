namespace StoryForge.Conductor.Workflows;

/// <summary>One named final output of a workflow and the step output it reads.</summary>
public sealed record WorkflowOutputDefinition(
    string Name,
    string ModelPath,
    string From)
{
    /// <summary>The step the from value reads.</summary>
    public string SourceStep => From.Split('.')[0];

    /// <summary>The step output the from value names.</summary>
    public string SourceOutput
    {
        get
        {
            var dot = From.IndexOf('.', StringComparison.Ordinal);
            return dot > 0 ? From[(dot + 1)..] : string.Empty;
        }
    }
}
