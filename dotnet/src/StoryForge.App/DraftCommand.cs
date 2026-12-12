using System.Globalization;
using System.Text.Json;
using InferencePlatform.Contracts;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Context;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Tools;

namespace StoryForge.App;

/// <summary>
/// Runs the drafting use case for one brief file: generate and persist the plan
/// stage, stream the draft stage to the caller's output, then write a durable
/// record, lint findings and per-stage provenance to diagnostics.
/// </summary>
public sealed class DraftCommand
{
    private const string CharacterExtractionToolId = "character-extraction";

    private readonly IEpisodeDraftingService _drafting;
    private readonly EpisodeGenerationPipeline _pipeline;
    private readonly DraftLinter _linter;
    private readonly DraftStore _store;

    public DraftCommand(
        IEpisodeDraftingService drafting,
        IEpisodePlanningService planning,
        DraftLinter linter,
        DraftStore store)
    {
        ArgumentNullException.ThrowIfNull(drafting);
        ArgumentNullException.ThrowIfNull(planning);
        ArgumentNullException.ThrowIfNull(linter);
        ArgumentNullException.ThrowIfNull(store);

        _drafting = drafting;
        _pipeline = new EpisodeGenerationPipeline(planning, drafting);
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
    /// fails with typed constraints, makes one repair attempt with every error
    /// finding. If the draft is still short, expands it up to twice. Length-only
    /// failures expand directly. The best-ranked result is kept, and every
    /// attempt is recorded.
    /// </summary>
    public async Task<int> ExecuteAsync(
        string briefPath,
        InferenceTarget target,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(briefPath);

        var brief = await BriefFile.ReadAsync(briefPath, cancellationToken).ConfigureAwait(false);
        return await ExecuteAsync(
                brief, target, _store, DraftRecordScope.Flat,
                output, error, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Streams a draft into a resolved project or episode scope.</summary>
    public Task<int> ExecuteAsync(
        EpisodeBrief brief,
        InferenceTarget target,
        DraftStore store,
        DraftRecordScope scope,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default) =>
        ExecuteCoreAsync(
            brief, target, store, scope, artifacts: null, context: null,
            output, error, cancellationToken);

    /// <summary>
    /// Streams a draft into a project scope and records its brief, outline, scene
    /// and draft versions in the project artifact graph.
    /// </summary>
    public Task<int> ExecuteAsync(
        EpisodeBrief brief,
        InferenceTarget target,
        DraftStore store,
        DraftRecordScope scope,
        DraftArtifactRecorder? artifacts,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default) =>
        ExecuteCoreAsync(
            brief, target, store, scope, artifacts, context: null,
            output, error, cancellationToken);

    /// <summary>
    /// Streams a draft into a project scope with the episode context included in
    /// planning, drafting and repair prompts.
    /// </summary>
    public Task<int> ExecuteAsync(
        EpisodeBrief brief,
        InferenceTarget target,
        DraftStore store,
        DraftRecordScope scope,
        DraftArtifactRecorder? artifacts,
        EpisodeContextBundle? context,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default,
        DraftJobCheckpoint? checkpoint = null,
        ProjectToolRunner? toolRunner = null) =>
        ExecuteCoreAsync(
            brief, target, store, scope, artifacts, context,
            output, error, cancellationToken, checkpoint, toolRunner);

    private async Task<int> ExecuteCoreAsync(
        EpisodeBrief brief,
        InferenceTarget target,
        DraftStore store,
        DraftRecordScope scope,
        DraftArtifactRecorder? artifacts,
        EpisodeContextBundle? context,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken,
        DraftJobCheckpoint? checkpoint = null,
        ProjectToolRunner? toolRunner = null)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        var typedConstraintsExist = brief.BannedTerms.Count > 0
            || brief.RequiredMentions.Count > 0
            || brief.MaxScenes is not null;
        var lengthTargetExists = brief.Length?.WordsAt(
            EpisodeLength.DefaultWordsPerMinute) is not null;
        var bufferOutput = typedConstraintsExist || lengthTargetExists;

        // The plan stage finishes and is persisted before drafting starts. A
        // later failure or cancellation therefore leaves the outline and scene
        // beats intact instead of discarding completed work.
        StoredPlanStage storedPlan;
        EpisodeArtifacts plan;
        if (checkpoint?.ResumePlanDirectory is string resumePlanDirectory)
        {
            storedPlan = await store
                .LoadPlanStageAsync(resumePlanDirectory, cancellationToken)
                .ConfigureAwait(false);
            plan = storedPlan.Artifacts;
        }
        else
        {
            EpisodePlanStageResult planStage;
            try
            {
                planStage = await _pipeline
                    .PlanAsync(brief, target, context, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                await error.WriteLineAsync($"stage=plan failed: {exception.Message}")
                    .ConfigureAwait(false);
                throw;
            }

            plan = planStage.Artifacts;
            storedPlan = await store
                .SavePlanStageAsync(plan, planStage.Provenance, cancellationToken)
                .ConfigureAwait(false);
            if (checkpoint?.PlanCompleted is { } planCompleted)
            {
                await planCompleted(storedPlan).ConfigureAwait(false);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();

        // A typed constraint or a length target can trigger a replacement draft,
        // so hold the first attempt back until the final one is known. Briefs
        // with neither keep the normal live stream.
        EpisodeDraft? initial;
        try
        {
            initial = await _pipeline
                .DraftAsync(
                    brief,
                    plan,
                    target,
                    context,
                    bufferOutput ? null : text => new ValueTask(output.WriteAsync(text)),
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            await error.WriteLineAsync($"stage=draft failed: {exception.Message}")
                .ConfigureAwait(false);
            throw;
        }

        if (initial is null)
        {
            await output.WriteLineAsync().ConfigureAwait(false);
            await error.WriteLineAsync(
                    "stage=draft: the stream ended without a completed draft.")
                .ConfigureAwait(false);
            return 1;
        }

        var initialLint = _linter.Lint(brief, initial);
        var outcome = await ResolveAsync(
                brief, plan, initial, initialLint, target, context, error, cancellationToken)
            .ConfigureAwait(false);

        if (bufferOutput)
        {
            await output.WriteAsync(outcome.Draft.Text).ConfigureAwait(false);
        }

        await output.WriteLineAsync().ConfigureAwait(false);

        // The plan files and their provenance are already on disk. The record
        // carries the kept draft's prompt version and its own provenance.
        var stored = await store
            .SaveAsync(
                brief,
                outcome.Draft,
                outcome.Lint,
                outcome.PromptVersion,
                outcome.Attempts,
                scope,
                storedPlan,
                cancellationToken)
            .ConfigureAwait(false);

        // The record is durable before any graph work. A graph failure therefore
        // leaves readable content without a false identity or a reused version.
        await error.WriteLineAsync($"record={stored.Directory}").ConfigureAwait(false);

        if (artifacts is not null)
        {
            var artifactPlan = await artifacts
                .RecordWithRetryAsync(
                    scope,
                    brief,
                    outcome.Draft.Text,
                    plan,
                    stored.Record.Id,
                    stored.Record.CreatedAt,
                    cancellationToken: cancellationToken)
                .ConfigureAwait(false);

            stored = await store
                .AttachArtifactAsync(stored, scope, artifactPlan.Ref, cancellationToken)
                .ConfigureAwait(false);
        }

        if (toolRunner is not null
            && stored.Record.ArtifactId is string artifactId
            && stored.Record.ArtifactVersion is int artifactVersion)
        {
            try
            {
                var toolOutcome = await toolRunner
                    .RunAsync(
                        CharacterExtractionToolId,
                        new StoryToolInput
                        {
                            ArtifactId = artifactId,
                            Version = artifactVersion,
                            ArtifactType = scope.ArtifactType,
                            ContentHash = ArtifactContentHash.OfText(outcome.Draft.Text),
                        },
                        outcome.Draft.Text,
                        scope.EpisodeId,
                        cancellationToken)
                    .ConfigureAwait(false);
                await error.WriteLineAsync(string.Create(
                        CultureInfo.InvariantCulture,
                        $"tool={toolOutcome.ToolId} status={toolOutcome.Status} "
                        + $"result={toolOutcome.ResultRef?.ToString() ?? "unrecorded"} "
                        + $"file={toolOutcome.ResultPath ?? "none"} "
                        + $"media={toolOutcome.MediaRefs?.Count ?? 0}"))
                    .ConfigureAwait(false);
                if (toolOutcome.Error is not null)
                {
                    await error.WriteLineAsync(toolOutcome.Error).ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                throw;
            }
            catch (Exception exception)
            {
                await error.WriteLineAsync(
                        $"tool={CharacterExtractionToolId} status=unavailable "
                        + $"error={exception.Message}")
                    .ConfigureAwait(false);
            }
        }

        if (checkpoint?.DraftCompleted is { } draftCompleted)
        {
            await draftCompleted(stored).ConfigureAwait(false);
        }

        await error.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"lint: {(outcome.Lint.Passed ? "passed" : "failed")} words={outcome.Lint.WordCount} "
                + $"target={outcome.Lint.TargetWordCount?.ToString(CultureInfo.InvariantCulture) ?? "none"} "
                + $"findings={outcome.Lint.Findings.Count}"))
            .ConfigureAwait(false);

        foreach (var finding in outcome.Lint.Findings)
        {
            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"lint: {finding.Severity.ToString().ToLowerInvariant()} {finding.Code}: {finding.Message}"))
                .ConfigureAwait(false);
        }

        await error.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"request={outcome.Draft.RequestId} provider={outcome.Draft.ProviderId} "
                + $"model={outcome.Draft.ModelId} finish={outcome.Draft.FinishReason} "
                + $"tokens={outcome.Draft.Usage?.TotalTokens ?? 0}"))
            .ConfigureAwait(false);

        return 0;
    }

    /// <summary>
    /// Chooses the draft to keep and the attempts to record. A typed failure
    /// gets one repair with all error findings; a length failure expands up to
    /// twice. A failed repair keeps the initial draft and is recorded with its
    /// reason.
    /// </summary>
    private async Task<DraftOutcome> ResolveAsync(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        EpisodeDraft initial,
        LintReport initialLint,
        InferenceTarget target,
        EpisodeContextBundle? context,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var errorFindings = ErrorFindings(initialLint);

        if (initialLint.Passed)
        {
            return new DraftOutcome(
                initial, initialLint, EpisodePromptBuilder.Version, null);
        }

        if (!errorFindings.Any(finding => finding.IsTypedConstraint))
        {
            if (!HasLengthFinding(initialLint))
            {
                return new DraftOutcome(
                    initial, initialLint, EpisodePromptBuilder.Version, null);
            }

            return await ExpandLengthAsync(
                    brief,
                    plan,
                    initial,
                    initialLint,
                    new List<DraftAttempt> { InitialAttempt(initial, initialLint) },
                    EpisodePromptBuilder.Version,
                    target,
                    context,
                    error,
                    cancellationToken)
                .ConfigureAwait(false);
        }

        var attempts = new List<DraftAttempt>
        {
            InitialAttempt(initial, initialLint),
        };

        var findings = errorFindings
            .Select(finding => $"{finding.Code}: {finding.Message}")
            .ToArray();

        await error.WriteLineAsync(string.Create(
                CultureInfo.InvariantCulture,
                $"repair: attempting {findings.Length} finding(s) once"))
            .ConfigureAwait(false);

        EpisodeDraft? repair = null;
        Exception? repairFailure = null;
        try
        {
            // The repair is buffered too: if the request fails midway, the
            // complete initial draft is still available for the record and
            // output instead of a partial replacement.
            repair = await CollectAsync(
                    _drafting.RepairAsync(
                        brief, plan, initial, findings, target, context, cancellationToken),
                    null,
                    cancellationToken)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception exception)
        {
            // Any other failure of the repair request keeps the initial draft;
            // losing it would be worse than recording an unexpected exception.
            repairFailure = exception;
        }

        if (repair is null)
        {
            var reason = repairFailure is null
                ? DraftAttemptFailure.IncompleteStream()
                : DescribeFailure(repairFailure);

            attempts.Add(DraftAttempt.Failed(
                2, "repair", EpisodePromptBuilder.RepairVersion, reason));

            await error.WriteLineAsync(
                    $"repair: failed ({reason.Code}: {reason.Message}); keeping the initial draft")
                .ConfigureAwait(false);

            return new DraftOutcome(
                initial, initialLint, EpisodePromptBuilder.Version, attempts);
        }

        var repairLint = _linter.Lint(brief, repair);
        attempts.Add(DraftAttempt.Completed(
            2, "repair", EpisodePromptBuilder.RepairVersion, repair, repairLint));

        await error.WriteLineAsync(
                $"repair: completed request={repair.RequestId} "
                + $"lint={(repairLint.Passed ? "passed" : "failed")}")
            .ConfigureAwait(false);

        if (repairLint.Passed || !HasLengthFinding(repairLint))
        {
            return new DraftOutcome(
                repair, repairLint, EpisodePromptBuilder.RepairVersion, attempts);
        }

        await error.WriteLineAsync(
                "length: repair is still short; expanding the repaired draft")
            .ConfigureAwait(false);

        return await ExpandLengthAsync(
                brief,
                plan,
                repair,
                repairLint,
                attempts,
                EpisodePromptBuilder.RepairVersion,
                target,
                context,
                error,
                cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Expands a draft that still has a length finding. Each request receives the
    /// best draft so far and every remaining error; two attempts are allowed.
    /// A candidate replaces the current draft only when it ranks better, so a
    /// longer but truncated or newly invalid draft cannot replace a passing one.
    /// </summary>
    private async Task<DraftOutcome> ExpandLengthAsync(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        EpisodeDraft initial,
        LintReport initialLint,
        List<DraftAttempt> attempts,
        string promptVersion,
        InferenceTarget target,
        EpisodeContextBundle? context,
        TextWriter error,
        CancellationToken cancellationToken)
    {
        var current = initial;
        var lint = initialLint;
        var currentPromptVersion = promptVersion;
        var targetWords = brief.Length?.WordsAt(EpisodeLength.DefaultWordsPerMinute);
        var nextAttemptNumber = attempts.Count + 1;
        var lastAttempt = nextAttemptNumber + 1;

        for (var attempt = nextAttemptNumber; attempt <= lastAttempt; attempt++)
        {
            if (!HasLengthFinding(lint))
            {
                break;
            }

            var findings = ErrorFindings(lint)
                .Select(finding => $"{finding.Code}: {finding.Message}")
                .ToArray();

            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"length: draft is {lint.WordCount} words; expanding toward {targetWords} "
                    + $"(attempt {attempt - nextAttemptNumber + 1}/2)"))
                .ConfigureAwait(false);

            EpisodeDraft? expanded = null;
            Exception? failure = null;
            try
            {
                expanded = await CollectAsync(
                        _drafting.RepairAsync(
                            brief,
                            plan,
                            current,
                            findings,
                            target,
                            context,
                            cancellationToken),
                        null,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                throw;
            }
            catch (Exception exception)
            {
                failure = exception;
            }

            if (expanded is null)
            {
                var reason = failure is null
                    ? DraftAttemptFailure.IncompleteStream()
                    : DescribeFailure(failure);
                attempts.Add(DraftAttempt.Failed(
                    attempt, "expand", EpisodePromptBuilder.RepairVersion, reason));
                await error.WriteLineAsync(
                        $"length: expansion failed ({reason.Code}: {reason.Message}); "
                        + "keeping the best draft so far")
                    .ConfigureAwait(false);
                break;
            }

            var expandedLint = _linter.Lint(brief, expanded);
            attempts.Add(DraftAttempt.Completed(
                attempt, "expand", EpisodePromptBuilder.RepairVersion, expanded, expandedLint));

            if (IsBetterExpansion(expandedLint, lint))
            {
                current = expanded;
                lint = expandedLint;
                currentPromptVersion = EpisodePromptBuilder.RepairVersion;
            }

            await error.WriteLineAsync(string.Create(
                    CultureInfo.InvariantCulture,
                    $"length: expanded to {expandedLint.WordCount} words "
                    + $"lint={(expandedLint.Passed ? "passed" : "failed")}"))
                .ConfigureAwait(false);

            if (lint.Passed)
            {
                break;
            }
        }

        return new DraftOutcome(current, lint, currentPromptVersion, attempts);
    }

    private static DraftAttempt InitialAttempt(EpisodeDraft draft, LintReport lint) =>
        DraftAttempt.Completed(1, "initial", EpisodePromptBuilder.Version, draft, lint);

    private static bool HasLengthFinding(LintReport lint) =>
        lint.Findings.Any(finding =>
            finding.Severity == LintSeverity.Error
            && string.Equals(finding.Code, "length_too_short", StringComparison.Ordinal));

    private static LintFinding[] ErrorFindings(LintReport lint) =>
        lint.Findings
            .Where(finding => finding.Severity == LintSeverity.Error)
            .ToArray();

    private static bool IsBetterExpansion(LintReport candidate, LintReport current)
    {
        if (candidate.Passed != current.Passed)
        {
            return candidate.Passed;
        }

        var candidateErrors = ErrorFindings(candidate);
        var currentErrors = ErrorFindings(current);
        var currentCodes = currentErrors
            .Select(finding => finding.Code)
            .ToHashSet(StringComparer.Ordinal);

        // An expansion may fix length, but it must not introduce a new kind of
        // failure (for example a banned term or a truncated ending).
        if (candidateErrors.Any(finding => !currentCodes.Contains(finding.Code)))
        {
            return false;
        }

        if (candidateErrors.Length != currentErrors.Length)
        {
            return candidateErrors.Length < currentErrors.Length;
        }

        return candidate.WordCount > current.WordCount;
    }

    private static DraftAttemptFailure DescribeFailure(Exception exception)
    {
        var code = exception switch
        {
            InferenceServiceException => DraftAttemptFailure.InferenceServiceCode,
            HttpRequestException or IOException or TimeoutException =>
                DraftAttemptFailure.TransportCode,
            JsonException => DraftAttemptFailure.InvalidResponseCode,
            _ => DraftAttemptFailure.RequestFailedCode,
        };

        var serviceFailure = exception as InferenceServiceException;

        return DraftAttemptFailure.Create(
            code,
            exception.GetType().Name,
            exception.Message,
            serviceFailure?.RequestId,
            serviceFailure?.ErrorCode,
            serviceFailure?.StatusCode);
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

    /// <summary>The draft that was kept and what the record should say about it.</summary>
    private sealed record DraftOutcome(
        EpisodeDraft Draft,
        LintReport Lint,
        string PromptVersion,
        IReadOnlyList<DraftAttempt>? Attempts);
}
