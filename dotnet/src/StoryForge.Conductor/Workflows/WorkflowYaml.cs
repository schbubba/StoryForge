namespace StoryForge.Conductor.Workflows;

internal sealed class WorkflowYaml
{
    public string? Schema { get; set; }

    public string? Id { get; set; }

    public string? Name { get; set; }

    public string? Version { get; set; }

    public string? Description { get; set; }

    public string? Category { get; set; }

    public string? Subcategory { get; set; }

    public RuntimeYaml? Runtime { get; set; }

    public RequirementsYaml? Requirements { get; set; }

    public Dictionary<string, string>? Metadata { get; set; }

    public List<InputYaml>? Inputs { get; set; }

    public List<WorkflowOutputYaml>? Outputs { get; set; }

    public List<ModelReferenceYaml>? Models { get; set; }

    public List<StepYaml>? Steps { get; set; }
}

internal sealed class RuntimeYaml
{
    public string? Contract { get; set; }
}

internal sealed class RequirementsYaml
{
    public List<string>? Capabilities { get; set; }
}

internal sealed class ModelReferenceYaml
{
    public string? Path { get; set; }
}

internal sealed class ModelYaml
{
    public string? Schema { get; set; }

    public string? Id { get; set; }

    public string? Name { get; set; }

    public string? Version { get; set; }

    public string? Kind { get; set; }

    public string? Description { get; set; }

    public List<FieldYaml>? Fields { get; set; }
}

internal sealed class FieldYaml
{
    public string? Name { get; set; }

    public string? Type { get; set; }

    public bool Required { get; set; }

    public string? Description { get; set; }

    public string? Model { get; set; }

    public ItemsYaml? Items { get; set; }

    public Dictionary<string, string>? Constraints { get; set; }
}

internal sealed class ItemsYaml
{
    public string? Type { get; set; }

    public string? Model { get; set; }
}

internal sealed class StepYaml
{
    public string? Id { get; set; }

    public string? Uses { get; set; }

    public string? Description { get; set; }

    public string? When { get; set; }

    public string? ServiceKind { get; set; }

    public string? Operation { get; set; }

    public Dictionary<string, string>? Metadata { get; set; }

    public Dictionary<string, string>? Config { get; set; }

    public List<InputYaml>? Inputs { get; set; }

    public List<OutputYaml>? Outputs { get; set; }

    public List<string>? DependsOn { get; set; }
}

internal sealed class InputYaml
{
    public string? Name { get; set; }

    public string? Model { get; set; }

    public string? From { get; set; }

    public bool Required { get; set; }

    public string? Description { get; set; }
}

internal sealed class WorkflowOutputYaml
{
    public string? Name { get; set; }

    public string? Model { get; set; }

    public string? From { get; set; }
}

internal sealed class OutputYaml
{
    public string? Name { get; set; }

    public string? Model { get; set; }
}
