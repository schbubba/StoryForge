using System.Globalization;
using System.Text.Json;
using InferencePlatform.Contracts;
using StoryForge.App.Storage;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;

namespace StoryForge.App;

/// <summary>
/// Runs the drafting use case for one brief file: streamed text to the caller's
/// output, then a durable record, lint findings and provenance to diagnostics.
/// </summary>
public sealed class DraftCommand
{
    /// <summary>At most one repair, so a run can produce two completed attempts.</summary>
    public const int MaxAttempts = 2;

    private readonly IEpisodeDraftingService _drafting;
    private readonly DraftLinter _linter;
    private readonly DraftStore _store;

    public DraftCommand(IEpisodeDraftingService drafting, DraftLinter linter, DraftStore store)
    {
        ArgumentNullException.ThrowIfNull(drafting);
        ArgumentNullException.ThrowIfNull(linter);
        ArgumentNullException.ThrowIfNull(store);

        _drafting = drafting;
        _linter = linter;
        _store = store;
    }

    /// <returns>
    /// 0 when a complete draft was written; 1 when the stream ended without one.
    /// </returns>
    public Task<int> ExecuteAsync(
        string briefPath,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            briefPath, new InferenceTarget(), output, error, cancellationToken);

    /// <summary>
    /// Streams one draft using an optional provider/model selection. When lint
    /// fails only on typed brief constraints, makes one repair attempt with those
    /// findings and records both attempts, including a repair that failed.
    /// </summary>
    public async Task<int> ExecuteAsync(
        string briefPath,
        InferenceTarget target,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentException.ThrowIfNullOrWhiteSpace(briefPath);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var brief = await BriefFile.ReadAsync(briefPath, cancellationToken).ConfigureAwait(false);
        var typedConstraintsExist = brief.BannedTerms.Count > 0
            || brief.RequiredMentions.Count > 0
            || brief.MaxScenes is not null;

        // A typed constraint can trigger a replacement draft, so hold the first
        // attempt back until the final one is known. Briefs without typed
        // constraints keep the normal live stream.
        var initial = await CollectAsync(
                _drafting.DraftAsync(brief, target, cancellationToken),
                typedConstraintsExist ? null : output,
                cancellationToken)
            .ConfigureAwait(false);

        if (initial is null)
        {
            await output.WriteLineAsync().ConfigureAwait(false);
            await error.WriteLineAsync("The draft stream ended without a completed draft.")
                .ConfigureAwait(false);
            return 1;
        }

        var initialLint = _linter.Lint(brief, initial);
        var finalDraft = initial;
        var finalLint = initialLint;
        var finalPromptVersion = EpisodePromptBuilder.Version;
        var attempts = new List<DraftAttempt>();
        var repaired = false;
        var repairAttempted = false;

        var errorFindings = initialLint.Findings
            .Where(finding => finding.Severity == LintSeverity.Error)
            .ToArray();
        var typedFindings = errorFindings
            .Where(finding => finding.IsTypedConstraint)
            .ToArray();

        if (!initialLint.Passed
            && typedFindings.Length > 0
            && typedFindings.Length == errorFindings.Length)
        {
            repairAttempted = true;
            attempts.Add(CreateAttempt(
                1,
                "initial",
                EpisodePromptBuilder.Version,
                initial,
                initialLint));

            var findings = typedFindings
                .Select(finding => $"{finding.Code}: {finding.Message}")
                .ToArray();

            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"repair: attempting {findings.Length} typed finding(s) once"))
                .ConfigureAwait(false);

            EpisodeDraft? repair = null;
            Exception? repairFailure = null;
            try
            {
                // The repair is buffered too: if the request fails midway, the
                // complete initial draft is still available for the record and
                // output instead of a partial replacement.
                repair = await CollectAsync(
                        _drafting.RepairAsync(brief, initial, findings, target, cancellationToken),
                        null,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception) when (
                exception is InferenceServiceException or HttpRequestException or TimeoutException
                or ArgumentException or InvalidOperationException or JsonException)
            {
                repairFailure = exception;
            }

            if (repair is not null && attempts.Count < MaxAttempts)
            {
                var repairLint = _linter.Lint(brief, repair);
                attempts.Add(CreateAttempt(
                    2,
                    "repair",
                    EpisodePromptBuilder.RepairVersion,
                    repair,
                    repairLint));

                finalDraft = repair;
                finalLint = repairLint;
                finalPromptVersion = EpisodePromptBuilder.RepairVersion;
                repaired = true;

                await error.WriteLineAsync(
                        $"repair: completed request={repair.RequestId} "
                        + $"lint={(repairLint.Passed ? "passed" : "failed")}")
                    .ConfigureAwait(false);
            }
            else
            {
                // A failed repair still ran, so it is recorded with its reason
                // even though the initial draft is the one that is kept.
                attempts.Add(CreateFailedAttempt(
                    2,
                    "repair",
                    EpisodePromptBuilder.RepairVersion,
                    repairFailure));

                var reason = repairFailure is null
                    ? "no completed draft"
                    : $"{repairFailure.GetType().Name}: {repairFailure.Message}";

                await error.WriteLineAsync(
                        $"repair: failed ({reason}); keeping the initial draft")
                    .ConfigureAwait(false);
            }
        }

        if (typedConstraintsExist)
        {
            await output.WriteAsync((repaired ? finalDraft : initial).Text).ConfigureAwait(false);
        }

        await output.WriteLineAsync().ConfigureAwait(false);

        var recordedAttempts = repairAttempted ? attempts : null;
        var stored = await _store
            .SaveAsync(
                brief,
                finalDraft,
                finalLint,
                finalPromptVersion,
                recordedAttempts,
                cancellationToken)
            .ConfigureAwait(false);

        await error.WriteLineAsync($"record={stored.Directory}").ConfigureAwait(false);
        await error.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"lint: {(finalLint.Passed ? "passed" : "failed")} words={finalLint.WordCount} "
                + $"target={finalLint.TargetWordCount?.ToString(CultureInfo.InvariantCulture) ?? "none"} "
                + $"findings={finalLint.Findings.Count}"))
            .ConfigureAwait(false);

        foreach (var finding in finalLint.Findings)
        {
            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"lint: {finding.Severity.ToString().ToLowerInvariant()} {finding.Code}: {finding.Message}"))
                .ConfigureAwait(false);
        }

        await error.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"request={finalDraft.RequestId} provider={finalDraft.ProviderId} model={finalDraft.ModelId} "
                + $"finish={finalDraft.FinishReason} tokens={finalDraft.Usage?.TotalTokens ?? 0}"))
            .ConfigureAwait(false);

        return 0;
    }

    private static async Task<EpisodeDraft?> CollectAsync(
        IAsyncEnumerable<EpisodeDraftEvent> events,
        TextWriter? liveOutput,
        CancellationToken cancellationToken)
    {
        EpisodeDraft? draft = null;
        await foreach (var draftEvent in events
            .WithCancellation(cancellationToken)
            .ConfigureAwait(false))
        {
            switch (draftEvent)
            {
                case EpisodeDraftDelta delta when liveOutput is not null:
                    await liveOutput.WriteAsync(delta.Text).ConfigureAwait(false);
                    break;

                case EpisodeDraftDelta:
                    break;

                case EpisodeDraftCompleted completed:
                    draft = completed.Draft;
                    break;

                default:
                    throw new InvalidOperationException(
                        $"Unhandled draft event {draftEvent.GetType().Name}.");
            }
        }

        return draft;
    }

    private static DraftAttempt CreateAttempt(
        int number,
        string kind,
        string promptVersion,
        EpisodeDraft draft,
        LintReport lint) => new()
        {
            Number = number,
            Kind = kind,
            PromptVersion = promptVersion,
            RequestId = draft.RequestId,
            ProviderId = draft.ProviderId,
            ModelId = draft.ModelId,
            FinishReason = draft.FinishReason,
            Usage = draft.Usage,
            PromptHash = draft.PromptHash,
            Lint = lint,
        };

    private static DraftAttempt CreateFailedAttempt(
        int number,
        string kind,
        string promptVersion,
        Exception? failure) => new()
        {
            Number = number,
            Kind = kind,
            PromptVersion = promptVersion,
            Failure = failure is null
                ? new DraftAttemptFailure
                {
                    Type = "IncompleteStream",
                    Message = "The repair stream ended without a completed draft.",
                }
                : new DraftAttemptFailure
                {
                    Type = failure.GetType().Name,
                    Message = failure.Message,
                },
        };
}
