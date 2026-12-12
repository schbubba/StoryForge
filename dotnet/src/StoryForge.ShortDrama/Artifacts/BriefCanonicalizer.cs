using StoryForge.Core.Artifacts;

using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.ShortDrama.Artifacts;

/// <summary>
/// Renders a brief to a deterministic canonical form so equal briefs share one
/// content hash regardless of how their collections were built.
/// </summary>
/// <remarks>
/// Every field is written on its own line with a length prefix, so text that
/// contains separators or newlines cannot be confused with a different brief.
/// The format is invariant: no culture-sensitive formatting, timestamps or
/// environment state. Bump <see cref="FormatVersion"/> only with the intent to
/// re-version every stored brief.
/// </remarks>
public static class BriefCanonicalizer
{
    /// <summary>Version of the canonical text shape.</summary>
    public const string FormatVersion = "brief-v1";

    /// <summary>Renders the canonical text for one brief.</summary>
    public static string Canonicalize(EpisodeBrief brief)
    {
        ArgumentNullException.ThrowIfNull(brief);

        var text = new StringBuilder()
            .Append(FormatVersion).Append('\n');

        AppendText(text, "title", brief.Title);
        AppendText(text, "premise", brief.Premise);
        AppendOptionalText(text, "tone", brief.Tone);
        AppendOptionalNumber(text, "minutes", brief.Length?.TargetMinutes);
        AppendOptionalNumber(text, "words", brief.Length?.TargetWords);

        AppendList(text, "constraints", "constraint", brief.Constraints);
        AppendCast(text, brief.Cast);
        AppendList(text, "banned", "bannedTerm", brief.BannedTerms);
        AppendList(text, "required", "requiredMention", brief.RequiredMentions);
        AppendOptionalNumber(text, "maxScenes", brief.MaxScenes);

        return text.ToString();
    }

    /// <summary>SHA-256 of the canonical text, lowercase hex.</summary>
    public static string ComputeHash(EpisodeBrief brief)
    {
        var canonical = Canonicalize(brief);
        return Convert.ToHexString(
                SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
    }

    private static void AppendText(StringBuilder text, string name, string value)
    {
        text.Append(name).Append('=').Append(Length(value)).Append(':')
            .Append(value).Append('\n');
    }

    private static void AppendOptionalText(StringBuilder text, string name, string? value)
    {
        if (value is null)
        {
            text.Append(name).Append("=-\n");
            return;
        }

        AppendText(text, name, value);
    }

    private static void AppendOptionalNumber(StringBuilder text, string name, int? value)
    {
        text.Append(name).Append('=')
            .Append(value.HasValue ? Invariant(value.Value) : "-")
            .Append('\n');
    }

    private static void AppendList(
        StringBuilder text,
        string countName,
        string itemName,
        IReadOnlyList<string> values)
    {
        text.Append(countName).Append('=').Append(Invariant(values.Count)).Append('\n');
        foreach (var value in values)
        {
            AppendText(text, itemName, value);
        }
    }

    private static void AppendCast(StringBuilder text, IReadOnlyList<CastMember> cast)
    {
        text.Append("cast=").Append(Invariant(cast.Count)).Append('\n');
        foreach (var member in cast)
        {
            AppendText(text, "cast.name", member.Name);
            AppendOptionalText(text, "cast.role", member.Role);
            AppendOptionalText(text, "cast.description", member.Description);
        }
    }

    private static string Length(string value) => Invariant(value.Length);

    private static string Invariant(int value) => value.ToString(CultureInfo.InvariantCulture);
}
