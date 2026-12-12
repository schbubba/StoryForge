using System.Text.Json;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// Parses the planner's JSON response into the outline and scene-beat artifacts
/// that are sent to the drafting prompt and persisted with the run.
/// </summary>
public static class EpisodePlanParser
{
    /// <summary>Largest scene count accepted from a planner response.</summary>
    public const int MaxScenes = EpisodeBrief.MaxScenesLimit;

    /// <summary>Parses one JSON object with <c>outline</c> and <c>scenes</c>.</summary>
    /// <exception cref="InvalidDataException">The plan is empty, malformed or incomplete.</exception>
    public static EpisodeArtifacts Parse(string text)
    {
        ArgumentNullException.ThrowIfNull(text);

        var json = StripCodeFence(text);
        if (json.Length == 0)
        {
            throw new InvalidDataException("The episode plan was empty.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"The episode plan is not valid JSON: {exception.Message}", exception);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException("The episode plan must be a JSON object.");
            }

            var outline = ReadText(root, "outline")
                ?? throw new InvalidDataException("The episode plan has no outline.");

            if (!TryGetProperty(root, "scenes", out var scenesElement)
                || scenesElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("The episode plan has no scenes array.");
            }

            var scenes = new List<string>();
            var index = 0;
            foreach (var scene in scenesElement.EnumerateArray())
            {
                if (scene.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(scene.GetString()))
                {
                    throw new InvalidDataException(
                        $"The episode plan scene {index + 1} is not non-empty text.");
                }

                scenes.Add(scene.GetString()!.Trim());
                index++;
            }

            if (scenes.Count == 0)
            {
                throw new InvalidDataException("The episode plan has no scenes.");
            }

            if (scenes.Count > MaxScenes)
            {
                throw new InvalidDataException(
                    $"The episode plan has {scenes.Count} scenes; at most {MaxScenes} are accepted.");
            }

            return new EpisodeArtifacts
            {
                Outline = outline,
                Scenes = scenes,
            };
        }
    }

    private static string? ReadText(JsonElement root, string name)
    {
        if (!TryGetProperty(root, name, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static bool TryGetProperty(JsonElement element, string name, out JsonElement value)
    {
        foreach (var property in element.EnumerateObject())
        {
            if (string.Equals(property.Name, name, StringComparison.OrdinalIgnoreCase))
            {
                value = property.Value;
                return true;
            }
        }

        value = default;
        return false;
    }

    private static string StripCodeFence(string text)
    {
        var trimmed = text.Trim();
        if (!trimmed.StartsWith("```", StringComparison.Ordinal))
        {
            return trimmed;
        }

        var firstNewline = trimmed.IndexOf('\n');
        if (firstNewline < 0)
        {
            return trimmed;
        }

        var body = trimmed[(firstNewline + 1)..];
        var closingFence = body.LastIndexOf("```", StringComparison.Ordinal);
        return (closingFence >= 0 ? body[..closingFence] : body).Trim();
    }
}
