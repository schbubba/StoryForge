using StoryForge.App.Storage;
using StoryForge.Core.Episodes;
using StoryForge.Core.Qa;
using StoryForge.Core.Story;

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

        await output.WriteLineAsync(
                $"artifact={qaTarget.ArtifactId} hash={qaTarget.ContentHash} "
                + $"scene={sceneLabel} "
                + $"approved-canon={bible.CanonFacts.Count(fact => fact.IsApproved)}")
            .ConfigureAwait(false);
        foreach (var finding in findings
            .OrderByDescending(finding => finding.Severity)
            .ThenBy(finding => finding.Code, StringComparer.Ordinal))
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
                $"continuity findings={findings.Count} "
                + $"hard={findings.Count(finding => finding.IsHard)} "
                + $"possible={findings.Count(finding => !finding.IsHard)}")
            .ConfigureAwait(false);
        return 0;
    }
}
