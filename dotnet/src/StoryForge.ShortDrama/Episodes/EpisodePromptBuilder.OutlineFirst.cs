using System.Text;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Common;
using StoryForge.ShortDrama.Context;

namespace StoryForge.ShortDrama.Episodes;

public sealed partial class EpisodePromptBuilder
{
    /// <summary>Identifier recorded with a structured outline.</summary>
    public const string OutlineVersion = "episode-outline-v1";

    /// <summary>Identifier recorded with the deterministic scene plan.</summary>
    public const string ScenePlanVersion = "episode-scene-plan-v1";

    /// <summary>Identifier recorded with one generated scene.</summary>
    public const string SceneVersion = "episode-scene-v1";

    /// <summary>Identifier recorded with the deterministic assembly.</summary>
    public const string AssemblyVersion = "episode-assembly-v1";

    private const int PreviousSceneCharacters = 1_200;

    private const string SceneInstructions =
        "You are drafting one scene of an ongoing episodic drama.\n"
        + "Follow the premise, tone and constraints, and never contradict the project context.\n"
        + "Write only this scene as continuous prose that could be read aloud.\n"
        + "Meet the scene's objective and cover every beat in order. Do not summarize, and do not write other scenes.\n"
        + "Return only the scene text: no title, headings, scene number, notes or commentary.";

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

    /// <summary>
    /// Builds one scene prompt from its plan entry, the immediately preceding
    /// scene prose and the scene's filtered project context.
    /// </summary>
    public IReadOnlyList<ChatMessage> BuildScene(
        EpisodeBrief brief,
        EpisodeScenePlan plan,
        EpisodeScenePlanEntry scene,
        IReadOnlyList<string> previousScenes,
        EpisodeContextBundle? context = null)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(previousScenes);

        var user = new StringBuilder()
            .Append(BuildBriefText(brief))
            .Append('\n')
            .Append("Scene ")
            .Append(Invariant(scene.Number))
            .Append(" of ")
            .Append(Invariant(plan.Scenes.Count))
            .Append('\n')
            .Append("Objective: ")
            .Append(scene.Objective)
            .Append('\n');

        if (scene.LocationId is not null)
        {
            user.Append("Location: ").Append(scene.LocationId).Append('\n');
        }

        if (scene.CharacterIds.Count > 0)
        {
            user.Append("Characters: ")
                .AppendJoin(", ", scene.CharacterIds).Append('\n');
        }

        if (scene.Props.Count > 0)
        {
            user.Append("Props: ").AppendJoin(", ", scene.Props).Append('\n');
        }

        user.Append("Beats:\n");
        foreach (var beat in scene.Beats)
        {
            user.Append("- ").Append(beat).Append('\n');
        }

        if (plan.Continuity.Count > 0)
        {
            user.Append("Episode continuity:\n");
            foreach (var item in plan.Continuity)
            {
                user.Append("- ").Append(item).Append('\n');
            }

            user.Append('\n');
        }

        if (scene.Continuity.Count > 0)
        {
            user.Append("Continuity:\n");
            foreach (var item in scene.Continuity)
            {
                user.Append("- ").Append(item).Append('\n');
            }
        }

        if (scene.TargetWords is int targetWords)
        {
            user.Append("Target length: about ").Append(Invariant(targetWords))
                .Append(" words.\n");
        }

        if (context is not null)
        {
            user.Append("\nProject context (scene-relevant only):\n")
                .Append(EpisodeContextAssembler.RenderSceneContext(context, scene))
                .Append('\n');
        }

        if (previousScenes.Count > 0)
        {
            user.Append("\nPrevious scene")
                .Append(previousScenes.Count == 1 ? "" : " ending")
                .Append(":\n")
                .Append(Abbreviate(
                    previousScenes[^1],
                    PreviousSceneCharacters))
                .Append('\n');
        }

        user.Append("\nDraft only scene ").Append(Invariant(scene.Number))
            .Append(" now. Return only the scene text.\n");

        return Compose(SceneInstructions, user.ToString(), LimitFor(context));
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
            + (props.Length == 0
                ? "(none)"
                : string.Join(", ", props.Select(PromptText.Inline)))
            + "\nUse only these ids for scene characters and locations, and only "
            + "these names for props.\n";
    }
}
