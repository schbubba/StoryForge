using System.Text.Json;

namespace StoryForge.Operations;

/// <summary>Shared JSON options for operations storage and validation.</summary>
public static class OperationsJson
{
    public static JsonSerializerOptions Options { get; } = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };
}
