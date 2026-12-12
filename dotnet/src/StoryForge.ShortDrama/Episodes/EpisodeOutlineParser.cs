using System.Text.Json;
using StoryForge.Core.Common;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// Parses and validates the structured JSON outline returned by the outline
/// stage. Malformed or incomplete outlines are rejected before approval.
/// </summary>
public static class EpisodeOutlineParser
{
    /// <summary>Parses a JSON outline, rejecting duplicate or missing scene ids.</summary>
    /// <param name="text">Raw model output, optionally fenced with Markdown.</param>
    /// <param name="maxScenes">Scene limit from the brief, when one was set.</param>
    /// <exception cref="InvalidDataException">The outline is unusable.</exception>
    public static EpisodeOutline Parse(string text, int? maxScenes = null)
    {
        ArgumentNullException.ThrowIfNull(text);

        var limit = maxScenes ?? EpisodeBrief.MaxScenesLimit;
        if (limit < 1 || limit > EpisodeBrief.MaxScenesLimit)
        {
            throw new ArgumentOutOfRangeException(nameof(maxScenes));
        }

        var json = StripCodeFence(text);
        if (json.Length == 0)
        {
            throw new InvalidDataException("The episode outline was empty.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(json);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"The episode outline is not valid JSON: {exception.Message}", exception);
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw new InvalidDataException(
                    "The episode outline must be a JSON object.");
            }

            var title = RequiredText(root, "title", "outline");
            var logline = RequiredText(root, "logline", "outline");

            if (!TryGetProperty(root, "acts", out var actsElement)
                || actsElement.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException("The episode outline has no acts array.");
            }

            var acts = new List<EpisodeOutlineAct>();
            var actIds = new HashSet<string>(StringComparer.Ordinal);
            var sceneIds = new HashSet<string>(StringComparer.Ordinal);
            var sceneCount = 0;

            foreach (var actElement in actsElement.EnumerateArray())
            {
                if (actElement.ValueKind != JsonValueKind.Object)
                {
                    throw new InvalidDataException("Every outline act must be an object.");
                }

                var actId = ValidateId(RequiredText(actElement, "id", "act"), "act");
                if (!actIds.Add(actId))
                {
                    throw new InvalidDataException(
                        $"The episode outline act id '{actId}' appears more than once.");
                }

                var actSummary = RequiredText(actElement, "summary", $"act '{actId}'");
                if (!TryGetProperty(actElement, "scenes", out var scenesElement)
                    || scenesElement.ValueKind != JsonValueKind.Array)
                {
                    throw new InvalidDataException(
                        $"Outline act '{actId}' has no scenes array.");
                }

                var scenes = new List<EpisodeOutlineScene>();
                foreach (var sceneElement in scenesElement.EnumerateArray())
                {
                    if (sceneElement.ValueKind != JsonValueKind.Object)
                    {
                        throw new InvalidDataException(
                            $"Every scene in act '{actId}' must be an object.");
                    }

                    var sceneId = ValidateId(
                        RequiredText(sceneElement, "id", $"scene in act '{actId}'"),
                        "scene");
                    if (!sceneIds.Add(sceneId))
                    {
                        throw new InvalidDataException(
                            $"The episode outline scene id '{sceneId}' appears more than once.");
                    }

                    sceneCount++;
                    if (sceneCount > limit)
                    {
                        throw new InvalidDataException(
                            $"The episode outline has more than {limit} scenes.");
                    }

                    var objective = RequiredText(
                        sceneElement, "objective", $"scene '{sceneId}'");
                    var beats = RequiredTextList(
                        sceneElement, "beats", $"scene '{sceneId}'", requireAny: true);
                    var characterIds = OptionalTextList(
                        sceneElement,
                        ["characters", "characterIds"],
                        $"scene '{sceneId}'");
                    var locationIds = OptionalTextList(
                        sceneElement,
                        ["locations", "locationIds"],
                        $"scene '{sceneId}'");
                    var props = OptionalTextList(
                        sceneElement,
                        ["props"],
                        $"scene '{sceneId}'");
                    var sceneContinuity = OptionalTextList(
                        sceneElement,
                        ["continuity"],
                        $"scene '{sceneId}'");

                    scenes.Add(new EpisodeOutlineScene(
                        sceneId,
                        objective,
                        beats,
                        characterIds,
                        locationIds,
                        props,
                        sceneContinuity));
                }

                if (scenes.Count == 0)
                {
                    throw new InvalidDataException(
                        $"Outline act '{actId}' has no scenes.");
                }

                acts.Add(new EpisodeOutlineAct(actId, actSummary, scenes));
            }

            if (acts.Count == 0)
            {
                throw new InvalidDataException("The episode outline has no acts.");
            }

            var continuity = OptionalTextList(root, ["continuity"], "outline");

            var outline = new EpisodeOutline
            {
                Title = title,
                Logline = logline,
                Acts = acts,
                Continuity = continuity,
            };
            EpisodeOutlineValidator.ValidateStructure(outline, maxScenes);
            return outline;
        }
    }

    private static string ValidateId(string value, string kind)
    {
        try
        {
            return SlugId.Validate(value, "id", $"Outline {kind} id");
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(exception.Message, exception);
        }
    }

    private static string RequiredText(JsonElement element, string name, string owner) =>
        ReadText(element, name)
        ?? throw new InvalidDataException(
            $"The {owner} has no non-empty '{name}'.");

    private static IReadOnlyList<string> RequiredTextList(
        JsonElement element,
        string name,
        string owner,
        bool requireAny)
    {
        var values = OptionalTextList(element, [name], owner);
        if (requireAny && values.Count == 0)
        {
            throw new InvalidDataException(
                $"The {owner} has no non-empty '{name}' entries.");
        }

        return values;
    }

    private static IReadOnlyList<string> OptionalTextList(
        JsonElement element,
        IReadOnlyList<string> names,
        string owner)
    {
        foreach (var name in names)
        {
            if (!TryGetProperty(element, name, out var value))
            {
                continue;
            }

            if (value.ValueKind != JsonValueKind.Array)
            {
                throw new InvalidDataException(
                    $"The {owner} '{name}' must be an array.");
            }

            var items = new List<string>();
            var seen = new HashSet<string>(StringComparer.Ordinal);
            foreach (var item in value.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.String
                    || string.IsNullOrWhiteSpace(item.GetString()))
                {
                    throw new InvalidDataException(
                        $"The {owner} '{name}' entries must be non-empty text.");
                }

                var text = item.GetString()!.Trim();
                if (seen.Add(text))
                {
                    items.Add(text);
                }
            }

            return items;
        }

        return Array.Empty<string>();
    }

    private static string? ReadText(JsonElement element, string name)
    {
        if (!TryGetProperty(element, name, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        var text = value.GetString()?.Trim();
        return string.IsNullOrEmpty(text) ? null : text;
    }

    private static bool TryGetProperty(
        JsonElement element,
        string name,
        out JsonElement value)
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
