using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.ShortDrama.Qa;

/// <summary>
/// Runs the deterministic QA checks for one artifact. The same linter used at
/// generation time is reused, but a scene is evaluated against its own target
/// and without requiring the episode's whole cast to appear.
/// </summary>
public sealed class QaDeterministicChecker
{
    private readonly DraftLinter _linter;

    public QaDeterministicChecker(DraftLinter? linter = null)
    {
        _linter = linter ?? new DraftLinter();
    }

    /// <summary>Checks one episode draft or scene.</summary>
    /// <param name="brief">The episode brief.</param>
    /// <param name="text">The exact artifact text.</param>
    /// <param name="sceneId">Set for a single scene; null for a complete draft.</param>
    /// <param name="sceneTargetWords">The scene's planned word target, when it has one.</param>
    /// <param name="extraFindings">Scene-level findings from assembly, when available.</param>
    public QaDeterministicReport Check(
        EpisodeBrief brief,
        string text,
        string? sceneId = null,
        int? sceneTargetWords = null,
        IEnumerable<QaFinding>? extraFindings = null)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(text);

        var isScene = !string.IsNullOrWhiteSpace(sceneId);
        var effectiveBrief = isScene
            ? EpisodeBrief.Create(
                brief.Title,
                brief.Premise,
                brief.Tone,
                sceneTargetWords is int target
                    ? new EpisodeLength(targetWords: target)
                    : null,
                constraints: brief.Constraints,
                cast: null,
                bannedTerms: brief.BannedTerms,
                requiredMentions: brief.RequiredMentions,
                maxScenes: brief.MaxScenes)
            : brief;
        var draft = new EpisodeDraft
        {
            Brief = effectiveBrief,
            Text = text,
            ProviderId = "local",
            ModelId = "qa",
            RequestId = "local-qa",
            FinishReason = FinishReason.Stop,
            CreatedAt = DateTimeOffset.UnixEpoch,
        };
        var lint = _linter.Lint(effectiveBrief, draft);
        var findings = lint.Findings
            .Where(finding => !isScene || finding.Code != "cast_missing")
            .Select(finding => new QaFinding(
                finding.Code,
                ToQaSeverity(finding.Severity),
                finding.Message,
                sceneId))
            .ToList();

        if (extraFindings is not null)
        {
            foreach (var finding in extraFindings)
            {
                if (finding is null)
                {
                    continue;
                }

                if (!findings.Any(existing =>
                    string.Equals(existing.Code, finding.Code, StringComparison.Ordinal)
                    && string.Equals(existing.Message, finding.Message, StringComparison.Ordinal)
                    && string.Equals(existing.SceneId, finding.SceneId, StringComparison.Ordinal)))
                {
                    findings.Add(finding);
                }
            }
        }

        return new QaDeterministicReport
        {
            WordCount = lint.WordCount,
            TargetWordCount = lint.TargetWordCount,
            Findings = findings,
        };
    }

    private static QaSeverity ToQaSeverity(LintSeverity severity) => severity switch
    {
        LintSeverity.Error => QaSeverity.Error,
        LintSeverity.Warning => QaSeverity.Warning,
        _ => QaSeverity.Info,
    };
}
