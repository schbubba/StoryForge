namespace StoryForge.Core.Workflows;

/// <summary>The shape of a value that crosses a step boundary.</summary>
public enum WorkflowDataKind
{
    /// <summary>UTF-8 text.</summary>
    Text,

    /// <summary>A structured object described by a data model.</summary>
    Object,

    /// <summary>Opaque bytes, such as an image or audio asset.</summary>
    Binary
}
