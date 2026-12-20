using YamlDotNet.Serialization;

namespace StoryForge.App.Web.Workflows;

internal static partial class WorkflowBuilderPackage
{
    private sealed class BuilderWorkflowYaml
    {
        [YamlMember(Alias = "schema")]
        public string? Schema { get; set; }

        [YamlMember(Alias = "id")]
        public string? Id { get; set; }

        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "version")]
        public string? Version { get; set; }

        [YamlMember(Alias = "description")]
        public string? Description { get; set; }

        [YamlMember(Alias = "category")]
        public string? Category { get; set; }

        [YamlMember(Alias = "subcategory")]
        public string? Subcategory { get; set; }

        [YamlMember(Alias = "metadata")]
        public Dictionary<string, string>? Metadata { get; set; }

        [YamlMember(Alias = "runtime")]
        public BuilderRuntimeYaml? Runtime { get; set; }

        [YamlMember(Alias = "requirements")]
        public BuilderRequirementsYaml? Requirements { get; set; }

        [YamlMember(Alias = "inputs")]
        public List<BuilderInputYaml>? Inputs { get; set; }

        [YamlMember(Alias = "outputs")]
        public List<BuilderOutputYaml>? Outputs { get; set; }

        [YamlMember(Alias = "models")]
        public List<BuilderModelReferenceYaml>? Models { get; set; }

        [YamlMember(Alias = "steps")]
        public List<BuilderStepYaml>? Steps { get; set; }
    }

    private sealed class BuilderRuntimeYaml
    {
        [YamlMember(Alias = "contract")]
        public string? Contract { get; set; }
    }

    private sealed class BuilderRequirementsYaml
    {
        [YamlMember(Alias = "capabilities")]
        public List<string>? Capabilities { get; set; }
    }

    private sealed class BuilderModelReferenceYaml
    {
        [YamlMember(Alias = "path")]
        public string? Path { get; set; }
    }

    private sealed class BuilderInputYaml
    {
        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }

        [YamlMember(Alias = "required")]
        public bool Required { get; set; }

        [YamlMember(Alias = "description")]
        public string? Description { get; set; }
    }

    private sealed class BuilderOutputYaml
    {
        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }

        [YamlMember(Alias = "from")]
        public string? From { get; set; }
    }

    private sealed class BuilderStepInputYaml
    {
        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }

        [YamlMember(Alias = "from")]
        public string? From { get; set; }
    }

    private sealed class BuilderStepOutputYaml
    {
        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }
    }

    private sealed class BuilderStepYaml
    {
        [YamlMember(Alias = "id")]
        public string? Id { get; set; }

        [YamlMember(Alias = "uses")]
        public string? Uses { get; set; }

        [YamlMember(Alias = "description")]
        public string? Description { get; set; }

        [YamlMember(Alias = "when")]
        public string? When { get; set; }

        [YamlMember(Alias = "service-kind")]
        public string? ServiceKind { get; set; }

        [YamlMember(Alias = "operation")]
        public string? Operation { get; set; }

        [YamlMember(Alias = "metadata")]
        public Dictionary<string, string>? Metadata { get; set; }

        [YamlMember(Alias = "config")]
        public Dictionary<string, string>? Config { get; set; }

        [YamlMember(Alias = "inputs")]
        public List<BuilderStepInputYaml>? Inputs { get; set; }

        [YamlMember(Alias = "outputs")]
        public List<BuilderStepOutputYaml>? Outputs { get; set; }

        [YamlMember(Alias = "depends-on")]
        public List<string>? DependsOn { get; set; }
    }

    private sealed class BuilderModelYaml
    {
        [YamlMember(Alias = "schema")]
        public string? Schema { get; set; }

        [YamlMember(Alias = "id")]
        public string? Id { get; set; }

        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "version")]
        public string? Version { get; set; }

        [YamlMember(Alias = "kind")]
        public string? Kind { get; set; }

        [YamlMember(Alias = "description")]
        public string? Description { get; set; }

        [YamlMember(Alias = "fields")]
        public List<BuilderFieldYaml>? Fields { get; set; }
    }

    private sealed class BuilderFieldYaml
    {
        [YamlMember(Alias = "name")]
        public string? Name { get; set; }

        [YamlMember(Alias = "type")]
        public string? Type { get; set; }

        [YamlMember(Alias = "required")]
        public bool Required { get; set; }

        [YamlMember(Alias = "description")]
        public string? Description { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }

        [YamlMember(Alias = "items")]
        public BuilderItemsYaml? Items { get; set; }

        [YamlMember(Alias = "constraints")]
        public Dictionary<string, string>? Constraints { get; set; }
    }

    private sealed class BuilderItemsYaml
    {
        [YamlMember(Alias = "type")]
        public string? Type { get; set; }

        [YamlMember(Alias = "model")]
        public string? Model { get; set; }
    }
}
