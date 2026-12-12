using StoryForge.App.Storage;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Qa;
using StoryForge.ShortDrama.Story;

namespace StoryForge.App;

/// <summary>Runs deterministic and optional model-assisted continuity checks.</summary>
public sealed class QaContinuityCommand
{
    private readonly QaTargetReader _targets;
    private readonly QaContinuityChecker _checker;
    private readonly IQaContinuityJudge? _judge;

    public QaContinuityCommand(
        QaTargetReader targets,
        QaContinuityChecker checker,
        IQaContinuityJudge? judge = null)
    {
        ArgumentNullException.ThrowIfNull(targets);
        ArgumentNullException.ThrowIfNull(checker);
        _targets = targets;
        _checker = checker;
        _judge = judge;
    }

    public async Task<int> ExecuteAsync(
        DraftStore store,
        string id,
        string? sceneId,
        StoryBible bible,
        bool useJudge,
        InferenceTarget? target,
        TextWriter output,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(bible);
        ArgumentNullException.ThrowIfNull(output);

        if (useJudge && _judge is null)
        {
            throw new InvalidOperationException("No continuity judge is configured.");
        }

        var qaTarget = await _targets
            .LoadAsync(store, id, sceneId, cancellationToken)
            .ConfigureAwait(false);
        var context = new QaContinuityContext(
            qaTarget.Brief,
            bible,
            qaTarget.EpisodeId,
            qaTarget.SceneNumber,
            qaTarget.SceneId,
            qaTarget.SceneCharacterIds,
            qaTarget.LocationId,
            qaTarget.SceneProps);
        var sceneLabel = qaTarget.SceneId ?? "(episode)";
        var findings = _checker.Check(qaTarget.Text, context).ToList();
        QaContinuityJudgment? judgment = null;
        if (useJudge)
        {
            judgment = await _judge!
                .ReviewAsync(context, qaTarget.Text, target, cancellationToken)
                .ConfigureAwait(false);
            findings.AddRange(judgment.Findings);
        }

        var combined = Combine(findings);
        var approvedCanon = bible.CanonFacts.Count(fact =>
            fact.IsApproved && bible.FindSuperseding(fact.Id) is null);
        await output.WriteLineAsync(
                $"artifact={qaTarget.ArtifactId} hash={qaTarget.ContentHash} "
                + $"scene={sceneLabel} approved-canon={approvedCanon}")
            .ConfigureAwait(false);
        foreach (var finding in combined)
        {
            var severity = finding.IsHard ? "hard" : "possible";
            var factLabel = finding.FactId ?? "-";
            await output.WriteLineAsync(
                    $"finding severity={severity} "
                    + $"code={finding.Code} "
                    + $"fact={factLabel} "
                    + $"scene={finding.SceneId ?? sceneLabel} "
                    + $"message={finding.Message} "
                    + $"evidence={finding.Evidence}")
                .ConfigureAwait(false);
        }

        if (judgment is not null)
        {
            await output.WriteLineAsync(
                    $"judge provider={judgment.ProviderId} model={judgment.ModelId} "
                    + $"prompt={judgment.PromptVersion} summary={judgment.Summary}")
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync(
                $"continuity findings={combined.Count} "
                + $"hard={combined.Count(finding => finding.IsHard)} "
                + $"possible={combined.Count(finding => !finding.IsHard)}")
            .ConfigureAwait(false);
        return 0;
    }

    private static IReadOnlyList<QaContinuityFinding> Combine(
        IEnumerable<QaContinuityFinding> findings) =>
        findings
            .GroupBy(finding => (
                finding.Code, finding.FactId, finding.SceneId, finding.Evidence))
            .Select(group => group.OrderBy(finding => finding.Severity).First())
            .OrderBy(finding => finding.Severity)
            .ThenBy(finding => finding.Code, StringComparer.Ordinal)
            .ThenBy(finding => finding.FactId, StringComparer.Ordinal)
            .ThenBy(finding => finding.Evidence, StringComparer.Ordinal)
            .ToArray();
}
