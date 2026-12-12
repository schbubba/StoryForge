using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>One generated scene supplied to assembly, with its finish reason.</summary>
public sealed record EpisodeSceneText(
    string SceneId,
    int Number,
    string Text,
    FinishReason FinishReason);

/// <summary>
/// One deterministic assembly finding. A null scene id means the finding applies
/// to the whole episode.
/// </summary>
public sealed record EpisodeAssemblyFinding(
    string? SceneId,
    string Code,
    LintSeverity Severity,
    string Message);

/// <summary>One assembled episode draft and its findings, without rewriting prose.</summary>
public sealed record EpisodeAssembly(
    string Text,
    int WordCount,
    IReadOnlyList<string> SceneIds,
    IReadOnlyList<EpisodeAssemblyFinding> Findings,
    bool Passed,
    string ContentHash);

/// <summary>
/// Joins generated scenes in plan order and checks what can be checked without
/// judgement. Prose is never rewritten; problems are reported instead.
/// </summary>
public static class EpisodeAssembler
{
    public static EpisodeAssembly Assemble(
        EpisodeBrief brief,
        EpisodeScenePlan plan,
        IReadOnlyList<EpisodeSceneText> scenes,
        DraftLinter? linter = null)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(scenes);

        if (plan.Scenes.Count == 0)
        {
            throw new InvalidDataException("The scene plan has no scenes to assemble.");
        }

        var plannedIds = plan.Scenes
            .Select(scene => scene.Id)
            .ToHashSet(StringComparer.Ordinal);
        var byId = new Dictionary<string, EpisodeSceneText>(StringComparer.Ordinal);
        foreach (var scene in scenes)
        {
            ArgumentNullException.ThrowIfNull(scene);
            if (!plannedIds.Contains(scene.SceneId))
            {
                throw new InvalidDataException(
                    $"Scene '{scene.SceneId}' is not part of the scene plan.");
            }

            if (!byId.TryAdd(scene.SceneId, scene))
            {
                throw new InvalidDataException(
                    $"Scene '{scene.SceneId}' was supplied more than once for assembly.");
            }
        }

        var findings = new List<EpisodeAssemblyFinding>();
        var text = new System.Text.StringBuilder();

        foreach (var planned in plan.Scenes)
        {
            if (!byId.TryGetValue(planned.Id, out var generated))
            {
                throw new InvalidDataException(
                    $"Scene '{planned.Id}' (number {planned.Number}) has no generated scene.");
            }

            if (generated.Number != planned.Number)
            {
                throw new InvalidDataException(
                    $"Scene '{planned.Id}' was supplied as number {generated.Number} "
                    + $"but the plan places it at {planned.Number}.");
            }

            var prose = generated.Text.Trim();
            if (prose.Length == 0)
            {
                throw new InvalidDataException(
                    $"Scene '{planned.Id}' is empty and cannot be assembled.");
            }

            if (generated.FinishReason == FinishReason.Length)
            {
                throw new InvalidDataException(
                    $"Scene '{planned.Id}' stopped at the token limit and is incomplete; "
                    + "regenerate it before assembly.");
            }

            if (generated.FinishReason != FinishReason.Stop)
            {
                findings.Add(new EpisodeAssemblyFinding(
                    planned.Id,
                    "scene_finish_reason",
                    LintSeverity.Warning,
                    $"Scene '{planned.Id}' finished with '{generated.FinishReason}' "
                    + "rather than 'Stop'."));
            }

            if (!EndsWithTerminalPunctuation(prose))
            {
                findings.Add(new EpisodeAssemblyFinding(
                    planned.Id,
                    "scene_transition",
                    LintSeverity.Warning,
                    $"Scene '{planned.Id}' does not end with terminal punctuation; "
                    + "check the transition into the next scene."));
            }

            if (planned.TargetWords is int targetWords
                && CountWords(prose) < (int)Math.Floor(targetWords * 0.75))
            {
                findings.Add(new EpisodeAssemblyFinding(
                    planned.Id,
                    "scene_length_too_short",
                    LintSeverity.Error,
                    $"Scene '{planned.Id}' is {CountWords(prose)} words; the plan targets "
                    + $"{targetWords}."));
            }

            if (text.Length > 0)
            {
                text.Append("\n\n");
            }

            text.Append(prose);
        }

        var assembled = text.ToString();
        var synthetic = new EpisodeDraft
        {
            Brief = brief,
            Text = assembled,
            ProviderId = "local",
            ModelId = "assembly",
            RequestId = "local-assembly",
            FinishReason = FinishReason.Stop,
            CreatedAt = DateTimeOffset.UnixEpoch,
        };
        var lint = (linter ?? new DraftLinter()).Lint(brief, synthetic);
        foreach (var finding in lint.Findings)
        {
            findings.Add(new EpisodeAssemblyFinding(
                SceneId: null,
                finding.Code,
                finding.Severity,
                finding.Message));
        }

        return new EpisodeAssembly(
            assembled,
            lint.WordCount,
            plan.Scenes.Select(scene => scene.Id).ToArray(),
            findings,
            findings.TrueForAll(finding => finding.Severity != LintSeverity.Error),
            ArtifactContentHash.OfText(assembled));
    }

    private static int CountWords(string text) =>
        text.Split((char[]?)null, StringSplitOptions.RemoveEmptyEntries).Length;

    private static bool EndsWithTerminalPunctuation(string text)
    {
        var trimmed = text.TrimEnd();
        return trimmed.Length > 0
            && trimmed[^1] is '.' or '!' or '?' or '"' or '\'' or '”' or '’';
    }
}
