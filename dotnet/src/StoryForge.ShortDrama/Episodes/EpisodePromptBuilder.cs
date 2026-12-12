using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Common;
using StoryForge.ShortDrama.Context;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// Turns a validated <see cref="EpisodeBrief"/> into the conversation sent to
/// the inference service.
/// </summary>
/// <remarks>
/// The output is deterministic: no culture-sensitive formatting, no timestamps
/// and no environment state, so the same brief always produces the same
/// messages. Sections for absent fields are omitted rather than sent empty.
/// </remarks>
public sealed partial class EpisodePromptBuilder
{
    /// <summary>Largest assembled flat prompt accepted, in characters.</summary>
    public const int MaxPromptCharacters = 12_000;

    /// <summary>
    /// Largest assembled prompt accepted when project context is included, in
    /// characters. The context budget, the generated plan and a previous draft can
    /// all appear in one repair prompt, so this ceiling leaves room for all three
    /// instead of rejecting a normal repair.
    /// </summary>
    public const int MaxContextPromptCharacters = 24_000;

    /// <summary>
    /// Identifier recorded with the plan stage. Bump it whenever the planning
    /// instructions or the plan rendering change.
    /// </summary>
    public const string PlanVersion = "episode-plan-v8";

    /// <summary>
    /// Identifier recorded with every initial draft. Bump it whenever the
    /// instructions, the field order or the wording of the brief rendering change,
    /// so results map to a template. Flattening stored text onto one line is input
    /// normalisation, not a template change, so it does not bump this version or any
    /// other prompt version that embeds the brief: each draft already records the
    /// hash of the exact prompt it used, and a bump would make every stored artifact
    /// unreadable through <see cref="EpisodePromptVersions"/>, which only accepts the
    /// current constants.
    /// </summary>
    public const string Version = "episode-v8";

    /// <summary>Identifier recorded when a draft was repaired or expanded.</summary>
    public const string RepairVersion = "episode-repair-v8";

    /// <summary>Preferred number of words in one planned scene when distributing a target.</summary>
    private const int PreferredWordsPerScene = 140;

    /// <summary>Outline characters kept when a repair prompt must use an abbreviated plan.</summary>
    private const int CompactOutlineCharacters = 800;

    /// <summary>Scene characters kept when a repair prompt must use an abbreviated plan.</summary>
    private const int CompactSceneCharacters = 200;

    /// <summary>Largest scene count a length plan will ask for without a brief limit.</summary>
    private const int DefaultPlannedScenes = 8;

    private const string Instructions =
        "You are drafting one episode of an ongoing episodic drama.\n"
        +         "Write the episode as continuous prose that could be read aloud.\n"
        + "Follow the premise and tone, keep every constraint, and do not introduce events that contradict them.\n"
        + "When project context is supplied, treat its characters, locations, canon and prior events as authoritative and never contradict them.\n"
        + "Meet the requested length: stay within the requested range and write the full episode, not a summary of it.\n"
        + "Return only the episode text: no title, headings, notes or commentary.";

    private const string PlanInstructions =
        "You are planning one episode of an ongoing episodic drama.\n"
        + "Follow the premise and tone, keep every constraint, and do not introduce events that contradict them.\n"
        + "When project context is supplied, treat its characters, locations, canon and prior events as authoritative and never contradict them.\n"
        + "Return only one JSON object with no markdown fences or commentary.\n"
        + "The object must have exactly these keys:\n"
        + "\"outline\": a concise prose outline of the episode.\n"
        + "\"scenes\": an array of scene beats in order, each a concise string, not full prose.\n"
        + "Each beat should name the scene's objective, who is present and the key action or turn. Do not include scene dividers or headings.\n"
        + "Plan enough beats to cover the episode; the drafting stage expands every beat into complete prose and meets the requested length.\n"
        + "Use no more scenes than the brief allows.";

    /// <summary>Builds the system and user messages for one brief.</summary>
    /// <exception cref="ArgumentException">
    /// The assembled prompt exceeds the applicable limit, <see cref="MaxPromptCharacters"/> or
    /// <see cref="MaxContextPromptCharacters"/> when context is supplied; it is
    /// rejected rather than truncated.
    /// </exception>
    public IReadOnlyList<ChatMessage> Build(
        EpisodeBrief brief,
        EpisodeContextBundle? context = null)
    {
        ArgumentNullException.ThrowIfNull(brief);

        return Compose(
            Instructions,
            BuildBriefText(brief) + ProjectContextText(context),
            LimitFor(context));
    }

    /// <summary>Builds the planning prompt for an episode outline and scene beats.</summary>
    public IReadOnlyList<ChatMessage> BuildPlan(
        EpisodeBrief brief,
        EpisodeContextBundle? context = null)
    {
        ArgumentNullException.ThrowIfNull(brief);

        return Compose(
            PlanInstructions,
            BuildBriefText(brief) + ProjectContextText(context)
                + PlanLengthGuidance(brief)
                + "\nCreate the episode plan now.\n",
            LimitFor(context));
    }

    /// <summary>
    /// Builds a compact planning prompt for the one retry allowed after the model
    /// truncated its first plan. It keeps the same JSON shape and scene count but
    /// sets hard bounds on the outline and each beat so the retry fits the budget.
    /// </summary>
    public IReadOnlyList<ChatMessage> BuildPlanRecovery(
        EpisodeBrief brief,
        EpisodeContextBundle? context = null)
    {
        ArgumentNullException.ThrowIfNull(brief);

        var scenes = TargetWords(brief) is int target
            ? PlannedSceneCount(brief, target)
            : Math.Clamp(brief.MaxScenes ?? DefaultPlannedScenes, 1, DefaultPlannedScenes);
        var recovery = "\nThe previous plan response was cut off by the output limit. "
            + "Return a complete but compact plan: the outline must be at most 80 words. "
            + "Return at most " + Invariant(scenes) + " scene beats, each at most 25 words. "
            + "Do not repeat the brief and do not add commentary.\n";

        return Compose(
            PlanInstructions,
            BuildBriefText(brief) + ProjectContextText(context)
                + PlanLengthGuidance(brief)
                + recovery
                + "\nCreate the compact episode plan now.\n",
            LimitFor(context));
    }

    /// <summary>
    /// Builds the drafting prompt from the generated outline and scene beats.
    /// The same values are persisted as the run's outline and scene artifacts.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The plan has no scenes, or the assembled prompt exceeds the applicable limit
    /// (<see cref="MaxPromptCharacters"/> or <see cref="MaxContextPromptCharacters"/>);
    /// it is rejected rather than truncated.
    /// </exception>
    public IReadOnlyList<ChatMessage> Build(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        EpisodeContextBundle? context = null)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ValidatePlan(plan);

        var user = new StringBuilder()
            .Append(BuildBriefText(brief))
            .Append(ProjectContextText(context))
            .Append('\n');
        AppendPlanText(plan, user);
        AppendDraftLengthGuidance(brief, plan.Scenes.Count, user);
        user.Append("Draft the complete episode from this outline and these scene beats. ")
            .Append("Expand each beat into full prose, keep the scene order and every event, and make the result read as continuous prose. ")
            .Append("Return only the episode text: no title, headings, notes or commentary.");

        return Compose(Instructions, user.ToString(), LimitFor(context));
    }

    /// <summary>
    /// Builds a repair prompt that keeps the generated outline and scenes as the
    /// source of truth for the replacement draft. When the full plan would push
    /// the prompt past the applicable limit, the plan is abbreviated so the
    /// repair can still run; the previous draft and findings are never truncated.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// The plan is unusable, no findings were supplied, or even the abbreviated
    /// prompt exceeds the applicable limit (<see cref="MaxPromptCharacters"/> or
    /// <see cref="MaxContextPromptCharacters"/>).
    /// </exception>
    public IReadOnlyList<ChatMessage> BuildRepair(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        string previousDraft,
        IReadOnlyList<string> findings,
        EpisodeContextBundle? context = null)
    {
        ValidatePlan(plan);

        return BuildRepairCore(brief, plan, previousDraft, findings, context);
    }

    private static IReadOnlyList<ChatMessage> BuildRepairCore(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        string previousDraft,
        IReadOnlyList<string> findings,
        EpisodeContextBundle? context)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentException.ThrowIfNullOrWhiteSpace(previousDraft);
        ArgumentNullException.ThrowIfNull(findings);

        if (findings.Count == 0)
        {
            throw new ArgumentException("At least one finding is required.", nameof(findings));
        }

        var limit = LimitFor(context);
        var full = BuildRepairUser(
            brief, plan, previousDraft, findings, context, compactPlan: false);
        if (Instructions.Length + full.Length <= limit)
        {
            return Compose(Instructions, full, limit);
        }

        // A full plan plus a long previous draft can exceed the flat ceiling.
        // Keep the repair usable by abbreviating the plan instead of failing.
        var compact = BuildRepairUser(
            brief, plan, previousDraft, findings, context, compactPlan: true);
        return Compose(Instructions, compact, limit);
    }

    private static string BuildRepairUser(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        string previousDraft,
        IReadOnlyList<string> findings,
        EpisodeContextBundle? context,
        bool compactPlan)
    {
        var user = new StringBuilder()
            .Append(BuildBriefText(brief))
            .Append(ProjectContextText(context))
            .Append('\n');

        AppendPlanText(plan, user, compactPlan);
        AppendDraftLengthGuidance(brief, plan.Scenes.Count, user);
        user.Append("The previous draft failed these requirements:\n");

        foreach (var finding in findings)
        {
            user.Append("- ").Append(finding).Append('\n');
        }

        user.Append('\n')
            .Append("Previous draft:\n")
            .Append(previousDraft).Append('\n')
            .Append('\n')
            .Append("Rewrite the complete episode to fix only these failures. ")
            .Append("Keep every other brief requirement, the requested length and the same tone. ")
            .Append("Return only the episode text: no title, headings, notes or commentary.");

        return user.ToString();
    }

    private static void ValidatePlan(EpisodeArtifacts plan)
    {
        ArgumentNullException.ThrowIfNull(plan);

        if (string.IsNullOrWhiteSpace(plan.Outline))
        {
            throw new ArgumentException("The episode plan has no outline.", nameof(plan));
        }

        if (plan.Scenes.Count == 0)
        {
            throw new ArgumentException(
                "The episode plan has no scenes.", nameof(plan));
        }

        if (plan.Scenes.Any(string.IsNullOrWhiteSpace))
        {
            throw new ArgumentException(
                "Every planned scene must contain text.", nameof(plan));
        }
    }

    private static string ProjectContextText(EpisodeContextBundle? context) =>
        context is null
            ? string.Empty
            : "Project context:\n" + context.ProjectText + "\n";

    private static int LimitFor(EpisodeContextBundle? context) =>
        context is null ? MaxPromptCharacters : MaxContextPromptCharacters;

    private static void AppendPlanText(
        EpisodeArtifacts plan,
        StringBuilder user,
        bool compact = false)
    {
        var suffix = compact ? " (abbreviated)" : string.Empty;
        user.Append("Outline").Append(suffix).Append(":\n")
            .Append(compact
                ? Abbreviate(plan.Outline, CompactOutlineCharacters)
                : plan.Outline)
            .Append('\n')
            .Append('\n');

        for (var index = 0; index < plan.Scenes.Count; index++)
        {
            var scene = plan.Scenes[index];
            user.Append("Scene ").Append(Invariant(index + 1)).Append(suffix).Append(":\n")
                .Append(compact
                    ? Abbreviate(scene, CompactSceneCharacters)
                    : scene)
                .Append('\n')
                .Append('\n');
        }
    }

    private static string Abbreviate(string value, int maxCharacters)
    {
        if (value.Length <= maxCharacters)
        {
            return value;
        }

        var cut = maxCharacters;
        var space = value.LastIndexOf(' ', cut);
        if (space > maxCharacters / 2)
        {
            cut = space;
        }

        return value[..cut].TrimEnd() + "...";
    }

    private static string BuildBriefText(EpisodeBrief brief)
    {
        var user = new StringBuilder()
            .Append("Title: ").Append(PromptText.Inline(brief.Title)).Append('\n')
            .Append("Premise: ").Append(PromptText.Inline(brief.Premise)).Append('\n');

        if (brief.Tone is not null)
        {
            user.Append("Tone: ").Append(PromptText.Inline(brief.Tone)).Append('\n');
        }

        var length = DescribeLength(brief.Length);
        if (length is not null)
        {
            user.Append("Target length: ").Append(length).Append('\n');
        }

        if (brief.Cast.Count > 0)
        {
            user.Append("Cast:\n");
            foreach (var member in brief.Cast)
            {
                user.Append("- ").Append(PromptText.Inline(member.Name));
                if (member.Role is not null)
                {
                    user.Append(" (").Append(PromptText.Inline(member.Role)).Append(')');
                }

                if (member.Description is not null)
                {
                    user.Append(": ").Append(PromptText.Inline(member.Description));
                }

                user.Append('\n');
            }
        }

        if (brief.Constraints.Count > 0)
        {
            user.Append("Constraints:\n");
            foreach (var constraint in brief.Constraints)
            {
                user.Append("- ").Append(PromptText.Inline(constraint)).Append('\n');
            }
        }

        if (brief.BannedTerms.Count > 0)
        {
            user.Append("Banned terms (never use these): ");
            user.AppendJoin(", ", brief.BannedTerms.Select(PromptText.Inline)).Append('\n');
        }

        if (brief.RequiredMentions.Count > 0)
        {
            user.Append("Must mention: ");
            user.AppendJoin(", ", brief.RequiredMentions.Select(PromptText.Inline)).Append('\n');
        }

        if (brief.MaxScenes is int maxScenes)
        {
            user.Append("Scenes: at most ").Append(Invariant(maxScenes))
                .Append("; separate scenes with a line containing only ")
                .Append(EpisodeFormat.SceneDivider).Append('\n');
        }

        return user.ToString();
    }

    private static IReadOnlyList<ChatMessage> Compose(
        string system,
        string user,
        int maxCharacters)
    {
        var total = system.Length + user.Length;
        if (total > maxCharacters)
        {
            throw new ArgumentException(
                $"The assembled prompt is {total} characters; the limit is {maxCharacters}.",
                nameof(user));
        }

        return new[]
        {
            new ChatMessage { Role = MessageRole.System, Content = system },
            new ChatMessage { Role = MessageRole.User, Content = user },
        };
    }

    /// <summary>
    /// SHA-256 of the assembled messages, lowercase hex. Recorded so a draft can
    /// be tied to the exact prompt even after the template changes.
    /// </summary>
    public static string ComputeHash(IReadOnlyList<ChatMessage> messages)
    {
        ArgumentNullException.ThrowIfNull(messages);

        var text = new StringBuilder();
        foreach (var message in messages)
        {
            text.Append(message.Role.ToString()).Append('\n')
                .Append(message.Content).Append('\n');
        }

        return Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(text.ToString())))
            .ToLowerInvariant();
    }

    private static string PlanLengthGuidance(EpisodeBrief brief)
    {
        if (TargetWords(brief) is not int target)
        {
            return string.Empty;
        }

        var scenes = PlannedSceneCount(brief, target);
        var perScene = WordsPerScene(target, scenes);
        var minimum = MinimumWords(target);
        var maximum = MaximumWords(target);

        return "\nLength plan: target " + Invariant(target) + " words ("
            + Invariant(minimum) + " to " + Invariant(maximum) + "); plan "
            + Invariant(scenes) + " scene beats. The drafting stage will expand them "
            + "into full scenes of about " + Invariant(perScene) + " words each.\n";
    }

    private static void AppendDraftLengthGuidance(
        EpisodeBrief brief,
        int sceneCount,
        StringBuilder user)
    {
        if (TargetWords(brief) is not int target)
        {
            return;
        }

        var minimum = MinimumWords(target);
        var maximum = MaximumWords(target);
        var perScene = WordsPerScene(target, sceneCount);

        user.Append("The finished episode must be between ").Append(Invariant(minimum))
            .Append(" and ").Append(Invariant(maximum)).Append(" words; aim for ")
            .Append(Invariant(target)).Append(". Expand the ").Append(Invariant(sceneCount))
            .Append(" scene beats into full scenes of about ").Append(Invariant(perScene))
            .Append(" words each. The scene beats are plans, not finished prose: do not ")
            .Append("summarize them or copy them as short paragraphs. Do not repeat a ")
            .Append("sentence, image or event; every paragraph must add new action, dialogue ")
            .Append("or detail. ");
    }

    private static int? TargetWords(EpisodeBrief brief) =>
        brief.Length?.WordsAt(EpisodeLength.DefaultWordsPerMinute);

    private static int MinimumWords(int target) =>
        (int)Math.Floor(target * 0.75);

    private static int MaximumWords(int target) =>
        (int)Math.Ceiling(target * 1.25);

    private static int PlannedSceneCount(EpisodeBrief brief, int target)
    {
        var desired = (int)Math.Ceiling(target / (double)PreferredWordsPerScene);
        var maximum = brief.MaxScenes ?? DefaultPlannedScenes;
        return Math.Clamp(desired, 1, Math.Min(maximum, DefaultPlannedScenes));
    }

    private static int WordsPerScene(int target, int scenes) =>
        (int)Math.Ceiling(target / (double)scenes);

    private static string? DescribeLength(EpisodeLength? length)
    {
        if (length is null)
        {
            return null;
        }

        var minutes = length.TargetMinutes;
        var words = length.TargetWords;
        if (minutes.HasValue && words.HasValue)
        {
            return $"about {Invariant(minutes.Value)} minutes (roughly {Invariant(words.Value)} words)";
        }

        return minutes.HasValue
            ? $"about {Invariant(minutes.Value)} minutes"
            : $"roughly {Invariant(words!.Value)} words";
    }

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}
