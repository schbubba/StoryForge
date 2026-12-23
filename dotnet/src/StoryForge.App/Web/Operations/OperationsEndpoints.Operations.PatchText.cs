using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static string? PatchText(System.Text.Json.JsonElement body, string name)
    {
        if (!body.TryGetProperty(name, out var value))
        {
            return null;
        }

        if (value.ValueKind == System.Text.Json.JsonValueKind.Null)
        {
            return string.Empty;
        }

        if (value.ValueKind != System.Text.Json.JsonValueKind.String)
        {
            throw new OperationsValidationException($"{name} must be a string or null.");
        }

        return value.GetString() ?? string.Empty;
    }
}
