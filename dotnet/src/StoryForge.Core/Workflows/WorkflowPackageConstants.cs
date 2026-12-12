namespace StoryForge.Core.Workflows;

/// <summary>Names and versions shared by workflow packages and the runtime.</summary>
public static class WorkflowPackageConstants
{
    /// <summary>The manifest file name at the root of every package.</summary>
    public const string ManifestFileName = "workflow.yaml";

    /// <summary>The workflow manifest schema understood by this build.</summary>
    public const string WorkflowSchema = "storyforge.workflow/v1";

    /// <summary>The workflow manifest schema with named run inputs.</summary>
    public const string WorkflowSchemaV2 = "storyforge.workflow/v2";

    /// <summary>The data-model file schema understood by this build.</summary>
    public const string DataModelSchema = "storyforge.data-model/v1";

    /// <summary>The C# to Python execution contract understood by this build.</summary>
    public const string RuntimeContract = "storyforge.workflow-runtime/v1";

    /// <summary>Longest accepted package, step or model identifier.</summary>
    public const int MaxIdLength = 64;

    /// <summary>Longest accepted workflow or model name.</summary>
    public const int MaxNameLength = 200;

    /// <summary>Longest accepted description.</summary>
    public const int MaxDescriptionLength = 2000;

    /// <summary>Most metadata entries one workflow or step may carry.</summary>
    public const int MaxMetadataEntries = 32;

    /// <summary>Longest accepted metadata value.</summary>
    public const int MaxMetadataValueLength = 200;
}
