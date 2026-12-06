using System.Globalization;
using System.Text.RegularExpressions;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Episodes;

namespace StoryForge.Core.Drafts;

/// <summary>
/// Checks a draft for the failures that can be detected without judgement:
/// length, missing cast, truncation, borrowed formatting and repetition.
/// </summary>
/// <remarks>
/// Findings are produced in a fixed order so two runs over the same draft
/// always produce the same report.
/// </remarks>
public sealed class DraftLinter
{
    private const int MinimumSentenceLength = 40;
    private const int SampleLength = 80;

    private readonly LintOptions _options;

    public DraftLinter(LintOptions? options = null)
    {
        _options = options ?? new LintOptions();

        if (_options.WordsPerMinute <= 0)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), _options.WordsPerMinute, "WordsPerMinute must be positive.");
        }

        if (_options.LengthTolerance is < 0 or >= 1)
        {
            throw new ArgumentOutOfRangeException(
                nameof(options), _options.LengthTolerance, "LengthTolerance must be between 0 and 1.");
        }
    }

    public LintReport Lint(EpisodeBrief brief, EpisodeDraft draft)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(draft);

        var text = draft.Text;
        var words = CountWords(text);
        var target = TargetWords(brief);
        var findings = new List<LintFinding>();

        if (words == 0)
        {
            findings.Add(Error("empty_draft", "The draft contains no words."));
        }

        if (target is int targetWords)
        {
            var minimum = (int)Math.Floor(
                targetWords * (1 - _options.LengthTolerance));
            var maximum = (int)Math.Ceiling(
                targetWords * (1 + _options.LengthTolerance));

            if (words > 0 && words < minimum)
            {
                findings.Add(Error(
                    "length_too_short",
                    $"Draft is {Number(words)} words; the target is {Number(targetWords)} "
                    + $"(minimum {Number(minimum)})."));
            }

            if (words > maximum)
            {
                findings.Add(Warning(
                    "length_too_long",
                    $"Draft is {Number(words)} words; the target is {Number(targetWords)} "
                    + $"(maximum {Number(maximum)})."));
            }
        }

        foreach (var member in brief.Cast)
        {
            if (!text.Contains(member.Name, StringComparison.OrdinalIgnoreCase))
            {
                findings.Add(Error(
                    "cast_missing",
                    $"Cast member '{member.Name}' does not appear in the draft."));
            }
        }

        foreach (var term in brief.BannedTerms)
        {
            var occurrences = CountTerm(text, term);
            if (occurrences > 0)
            {
                findings.Add(Error(
                    TypedConstraintLint.BannedTerm,
                    $"Banned term '{term}' appears {Number(occurrences)} time(s)."));
            }
        }

        foreach (var mention in brief.RequiredMentions)
        {
            if (CountTerm(text, mention) == 0)
            {
                findings.Add(Error(
                    TypedConstraintLint.RequiredMention,
                    $"Required mention '{mention}' does not appear."));
            }
        }

        if (words > 0 && brief.MaxScenes is int maxScenes)
        {
            var scenes = CountScenes(text);
            if (scenes > maxScenes)
            {
                findings.Add(Error(
                    TypedConstraintLint.TooManyScenes,
                    $"Draft has {Number(scenes)} scenes; the maximum is {Number(maxScenes)}."));
            }
        }

        if (draft.FinishReason == FinishReason.Length)
        {
            findings.Add(Error(
                "truncated",
                "Generation stopped at the token limit; the draft is incomplete."));
        }
        else if (draft.FinishReason != FinishReason.Stop)
        {
            findings.Add(Warning(
                "finish_reason",
                $"Generation finished with '{draft.FinishReason}' rather than 'Stop'."));
        }

        AddFormattingFindings(text, findings);

        foreach (var repeated in RepeatedSentences(text))
        {
            findings.Add(Warning(
                "repeated_sentence",
                $"A sentence appears {Number(repeated.Count)} times: \"{Shorten(repeated.Sample)}\""));
        }

        return new LintReport
        {
            Passed = findings.TrueForAll(finding => finding.Severity != LintSeverity.Error),
            WordCount = words,
            TargetWordCount = target,
            Findings = findings,
        };
    }

    private int? TargetWords(EpisodeBrief brief) =>
        brief.Length?.WordsAt(_options.WordsPerMinute);

    private static void AddFormattingFindings(string text, List<LintFinding> findings)
    {
        var lines = text.Split('\n');

        if (lines.Any(line => line.TrimStart().StartsWith('#')))
        {
            findings.Add(Warning(
                "markdown_heading",
                "The draft contains a markdown heading; the prompt asks for prose only."));
        }

        if (lines.Any(line => !IsSceneDivider(line)
            && line.Contains("**", StringComparison.Ordinal)))
        {
            findings.Add(Warning(
                "markdown_emphasis",
                "The draft contains markdown emphasis; the prompt asks for prose only."));
        }

        if (text.Contains("```", StringComparison.Ordinal))
        {
            findings.Add(Warning(
                "code_fence",
                "The draft contains a code fence; the prompt asks for prose only."));
        }

        var first = lines.Select(line => line.Trim()).FirstOrDefault(line => line.Length > 0);
        if (first is not null && LooksLikeMetaText(first))
        {
            findings.Add(Warning(
                "meta_text",
                $"The draft opens with meta text rather than the episode: \"{Shorten(first)}\""));
        }
    }

    private static bool LooksLikeMetaText(string line) =>
        line.StartsWith("Title:", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("Episode:", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("Here is", StringComparison.OrdinalIgnoreCase)
        || line.StartsWith("Sure,", StringComparison.OrdinalIgnoreCase);

    private static IEnumerable<(int Count, string Sample)> RepeatedSentences(string text)
    {
        var counts = new Dictionary<string, (int Count, string Sample)>(StringComparer.Ordinal);
        var order = new List<string>();

        foreach (var piece in text.Split(new[] { '.', '!', '?' }, StringSplitOptions.RemoveEmptyEntries))
        {
            var sample = Collapse(piece);
            if (sample.Length < MinimumSentenceLength)
            {
                continue;
            }

            var key = sample.ToLowerInvariant();
            if (counts.TryGetValue(key, out var existing))
            {
                counts[key] = (existing.Count + 1, existing.Sample);
            }
            else
            {
                counts[key] = (1, sample);
                order.Add(key);
            }
        }

        return order
            .Where(key => counts[key].Count > 1)
            .Select(key => counts[key])
            .ToArray();
    }

    private static string Collapse(string value) =>
        Regex.Replace(value.Trim(), "\\s+", " ");

    private static int CountTerm(string text, string term)
    {
        var pattern = $@"(?<![\p{{L}}\p{{N}}]){Regex.Escape(term)}(?![\p{{L}}\p{{N}}])";
        return Regex.Matches(
            text, pattern, RegexOptions.IgnoreCase | RegexOptions.CultureInvariant).Count;
    }

    private static int CountScenes(string text) =>
        text.Split('\n').Count(IsSceneDivider) + 1;

    private static bool IsSceneDivider(string line) =>
        string.Equals(
            line.Trim(), EpisodeFormat.SceneDivider, StringComparison.Ordinal);

    private static int CountWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static string Shorten(string value) =>
        value.Length <= SampleLength ? value : value[..(SampleLength - 3)] + "...";

    private static string Number(int value) => value.ToString(CultureInfo.InvariantCulture);

    private static LintFinding Error(string code, string message) =>
        new(code, LintSeverity.Error, message);

    private static LintFinding Warning(string code, string message) =>
        new(code, LintSeverity.Warning, message);
}
