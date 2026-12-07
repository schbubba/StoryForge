using InferencePlatform.Contracts.Models;
using StoryForge.Core.Context;

namespace StoryForge.Core.Episodes;

public sealed partial class EpisodePromptBuilder
{
    /// <summary>Identifier recorded with a structured outline.</summary>
    public const string OutlineVersion = "episode-outline-v1";

    /// <summary>Identifier recorded with the deterministic scene plan.</summary>
    public const string ScenePlanVersion = "episode-scene-plan-v1";

    private const string OutlineInstructions =
        "You are planning one episode of an ongoing episodic drama.\n"
        + "Follow the premise and tone, keep every constraint, and do not introduce events that contradict them.\n"
        + "When project context is supplied, treat its characters, locations, canon and prior events as authoritative and never contradict them.\n"
        + "Return only one JSON object with no markdown fences or commentary.\n"
        + "The object must have these keys:\n"
        + "\"title\": the episode title.\n"
        + "\"logline\": one sentence describing the episode's dramatic question.\n"
        + "\"acts\": an ordered array of acts. Each act has \"id\", \"summary\" and an ordered \"scenes\" array.\n"
        + "Each scene has \"id\", \"objective\", \"beats\", \"characters\", \"locations\", \"props\" and \"continuity\".\n"
        + "\"beats\" is an ordered array of concise story beats, not full prose.\n"
        + "\"characters\" and \"locations\" are arrays of ids from the allowed id lists; use [] when none apply.\n"
        + "\"props\" is an array of prop names from the allowed prop list; use [] when none apply.\n"
        + "\"continuity\" is an array of constraints the scene must preserve.\n"
        + "The top-level object also has \"continuity\", an array of episode-wide constraints.\n"
        + "Use stable lowercase ids: act-01, act-02, scene-01, scene-02 and so on. Scene ids must be unique across the whole outline.\n"
        + "Plan enough scenes to cover the episode and use no more scenes than the brief allows.";

    /// <summary>
    /// Builds the structured outline prompt. When project context is supplied its
    /// character and location ids are listed explicitly so the model can reference
    /// them and the parser can validate them.
    /// </summary>
    public IReadOnlyList<ChatMessage> BuildOutline(
        EpisodeBrief brief,
        EpisodeContextBundle? context = null)
    {
        ArgumentNullException.ThrowIfNull(brief);

        return Compose(
            OutlineInstructions,
            BuildBriefText(brief) + ProjectContextText(context)
                + AllowedIdsText(context)
                + PlanLengthGuidance(brief)
                + "\nCreate the structured episode outline now.\n",
            LimitFor(context));
    }

    private static string AllowedIdsText(EpisodeContextBundle? context)
    {
        if (context is null)
        {
            return "\nNo project context is supplied. Use [] for every scene's "
                + "characters, locations, and props.\n";
        }

        var characterIds = context.Characters
            .Select(item => item.Character.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var locationIds = context.Locations
            .Select(item => item.Location.Id)
            .Distinct(StringComparer.Ordinal)
            .ToArray();
        var props = context.Locations
            .SelectMany(item => item.Location.Props)
            .Distinct(StringComparer.Ordinal)
            .ToArray();

        return "\nAllowed character ids: "
            + (characterIds.Length == 0 ? "(none)" : string.Join(", ", characterIds))
            + "\nAllowed location ids: "
            + (locationIds.Length == 0 ? "(none)" : string.Join(", ", locationIds))
            + "\nAllowed props: "
            + (props.Length == 0 ? "(none)" : string.Join(", ", props))
            + "\nUse only these ids for scene characters and locations, and only "
            + "these names for props.\n";
    }
}
