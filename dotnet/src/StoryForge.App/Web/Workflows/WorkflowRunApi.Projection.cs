using System.Text.Json;
using System.Text.Json.Nodes;

namespace StoryForge.App.Web.Workflows;

public sealed partial class WorkflowRunApi
{
    private static IReadOnlyDictionary<string, string>? Connections(string? connectionsJson)
    {
        if (string.IsNullOrWhiteSpace(connectionsJson))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<Dictionary<string, string>>(connectionsJson);
        }
        catch (JsonException exception)
        {
            throw new InvalidOperationException(
                "Stored run connection bindings are invalid.",
                exception);
        }
    }

    private static IReadOnlyList<string> OutputNames(string? outputsJson)
    {
        if (string.IsNullOrWhiteSpace(outputsJson))
        {
            return [];
        }

        try
        {
            return JsonNode.Parse(outputsJson) is JsonObject outputs
                ? outputs.Select(pair => pair.Key).ToArray()
                : [];
        }
        catch (JsonException)
        {
            return [];
        }
    }

    private static IReadOnlyList<string> Diagnostics(string? diagnosticsJson)
    {
        if (string.IsNullOrWhiteSpace(diagnosticsJson))
        {
            return [];
        }

        try
        {
            return JsonSerializer.Deserialize<string[]>(diagnosticsJson) ?? [];
        }
        catch (JsonException)
        {
            return [];
        }
    }
}
