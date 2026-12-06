using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using InferencePlatform.Contracts.Models;

namespace StoryForge.Core.Episodes;

/// <summary>
/// Turns a validated <see cref="EpisodeBrief"/> into the conversation sent to
/// the inference service.
/// </summary>
/// <remarks>
/// The output is deterministic: no culture-sensitive formatting, no timestamps
/// and no environment state, so the same brief always produces the same
/// messages. Sections for absent fields are omitted rather than sent empty.
/// </remarks>
public sealed class EpisodePromptBuilder
{
    /// <summary>Largest assembled prompt accepted, in characters.</summary>
    public const int MaxPromptCharacters = 12_000;

    /// <summary>
    /// Identifier recorded with every initial draft. Bump it whenever the
    /// instructions or the brief rendering change, so results map to a template.
    /// </summary>
    public const string Version = "episode-v3";

    /// <summary>Identifier recorded when a draft was repaired after typed lint failures.</summary>
    public const string RepairVersion = "episode-repair-v1";

    private const string Instructions =
        "You are drafting one episode of an ongoing episodic drama.\n"
        + "Write the episode as continuous prose that could be read aloud.\n"
        + "Follow the premise and tone, keep every constraint, and do not introduce events that contradict them.\n"
        + "Respect the requested length.\n"
        + "Return only the episode text: no title, headings, notes or commentary.";

    /// <summary>Builds the system and user messages for one brief.</summary>
    /// <exception cref="ArgumentException">
    /// The assembled prompt exceeds <see cref="MaxPromptCharacters"/>; it is
    /// rejected rather than truncated.
    /// </exception>
    public IReadOnlyList<ChatMessage> Build(EpisodeBrief brief)
    {
        ArgumentNullException.ThrowIfNull(brief);

        return Compose(Instructions, BuildBriefText(brief));
    }

    /// <summary>
    /// Builds a compact repair prompt from the original brief, the failed draft
    /// and the typed findings the next attempt must fix.
    /// </summary>
    /// <exception cref="ArgumentException">
    /// No findings were supplied or the assembled prompt exceeds
    /// <see cref="MaxPromptCharacters"/>; it is rejected rather than truncated.
    /// </exception>
    public IReadOnlyList<ChatMessage> BuildRepair(
        EpisodeBrief brief,
        string previousDraft,
        IReadOnlyList<string> findings)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentException.ThrowIfNullOrWhiteSpace(previousDraft);
        ArgumentNullException.ThrowIfNull(findings);

        if (findings.Count == 0)
        {
            throw new ArgumentException("At least one finding is required.", nameof(findings));
        }

        var user = new StringBuilder()
            .Append(BuildBriefText(brief))
            .Append('\n')
            .Append("The previous draft failed these typed constraints:\n");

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

        return Compose(Instructions, user.ToString());
    }

    private static string BuildBriefText(EpisodeBrief brief)
    {
        var user = new StringBuilder()
            .Append("Title: ").Append(brief.Title).Append('\n')
            .Append("Premise: ").Append(brief.Premise).Append('\n');

        if (brief.Tone is not null)
        {
            user.Append("Tone: ").Append(brief.Tone).Append('\n');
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
                user.Append("- ").Append(member.Name);
                if (member.Role is not null)
                {
                    user.Append(" (").Append(member.Role).Append(')');
                }

                if (member.Description is not null)
                {
                    user.Append(": ").Append(member.Description);
                }

                user.Append('\n');
            }
        }

        if (brief.Constraints.Count > 0)
        {
            user.Append("Constraints:\n");
            foreach (var constraint in brief.Constraints)
            {
                user.Append("- ").Append(constraint).Append('\n');
            }
        }

        if (brief.BannedTerms.Count > 0)
        {
            user.Append("Banned terms (never use these): ");
            user.AppendJoin(", ", brief.BannedTerms).Append('\n');
        }

        if (brief.RequiredMentions.Count > 0)
        {
            user.Append("Must mention: ");
            user.AppendJoin(", ", brief.RequiredMentions).Append('\n');
        }

        if (brief.MaxScenes is int maxScenes)
        {
            user.Append("Scenes: at most ").Append(Invariant(maxScenes))
                .Append("; separate scenes with a line containing only ")
                .Append(EpisodeFormat.SceneDivider).Append('\n');
        }

        return user.ToString();
    }

    private static IReadOnlyList<ChatMessage> Compose(string system, string user)
    {
        var total = system.Length + user.Length;
        if (total > MaxPromptCharacters)
        {
            throw new ArgumentException(
                $"The assembled prompt is {total} characters; the limit is {MaxPromptCharacters}.",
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
