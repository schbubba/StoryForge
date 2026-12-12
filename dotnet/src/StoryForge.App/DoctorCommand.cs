using System.Diagnostics;
using System.Globalization;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.App;

/// <summary>
/// Reports what the configured inference service can actually do: health, the
/// models it exposes, their output caps, and whether the planning token budget
/// for a brief fits any of them.
/// </summary>
/// <remarks>
/// Read-only unless <c>--smoke</c> is passed, in which case it sends one tiny
/// generation request to prove the service can produce a streamed delta with
/// token usage. The default smoke check uses <c>briefs/smoke.json</c>.
/// </remarks>
public sealed class DoctorCommand
{
    /// <summary>Output cap for the opt-in smoke generation, small enough to stay cheap.</summary>
    public const int SmokeMaxTokens = 16;

    private static string DefaultSmokeBriefPath =>
        Path.Combine(AppContext.BaseDirectory, "briefs", "smoke.json");

    private readonly IInferenceServiceClient _client;
    private readonly DraftingOptions _options;
    private readonly EpisodePromptBuilder _promptBuilder;

    public DoctorCommand(IInferenceServiceClient client, DraftingOptions options)
        : this(client, options, new EpisodePromptBuilder())
    {
    }

    public DoctorCommand(
        IInferenceServiceClient client,
        DraftingOptions options,
        EpisodePromptBuilder promptBuilder)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(promptBuilder);

        _client = client;
        _options = options;
        _promptBuilder = promptBuilder;
    }

    /// <returns>
    /// 0 when the service is healthy, has models, the budget fits and the smoke
    /// check passes; 5 when a check failed; 4 when the service could not be reached.
    /// </returns>
    public Task<int> ExecuteAsync(
        string? briefPath,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(briefPath, smoke: false, output, error, cancellationToken);

    /// <param name="smoke">
    /// Send one tiny generation request after the read-only checks. Without an
    /// explicit <paramref name="briefPath"/> it uses <c>briefs/smoke.json</c>.
    /// </param>
    /// <returns>
    /// 0 when the service is healthy, has models, the budget fits and the smoke
    /// check passes; 5 when a check failed; 4 when the service could not be reached.
    /// </returns>
    public Task<int> ExecuteAsync(
        string? briefPath,
        bool smoke,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default) =>
        ExecuteAsync(
            briefPath, smoke, new InferenceTarget(), output, error, cancellationToken);

    /// <summary>Reports health and checks an optional provider/model selection.</summary>
    public async Task<int> ExecuteAsync(
        string? briefPath,
        bool smoke,
        InferenceTarget target,
        TextWriter output,
        TextWriter error,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(target);
        ArgumentNullException.ThrowIfNull(output);
        ArgumentNullException.ThrowIfNull(error);

        ServiceHealth health;
        IReadOnlyList<ModelDescriptor> models;
        try
        {
            health = await _client.GetHealthAsync(cancellationToken).ConfigureAwait(false);
            models = await _client
                .ListModelsAsync(cancellationToken: cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (exception is HttpRequestException or TimeoutException)
        {
            await error.WriteLineAsync(
                    $"Cannot reach the inference service: {exception.Message}")
                .ConfigureAwait(false);
            return 4;
        }

        // The service describes itself; treat its text as untrusted output.
        await output.WriteLineAsync(
                $"service: {TerminalText.Sanitize(health.Service, singleLine: true)} "
                + TerminalText.Sanitize(health.Version, singleLine: true))
            .ConfigureAwait(false);
        await output.WriteLineAsync($"status: {health.Status}").ConfigureAwait(false);
        await output.WriteLineAsync(
                $"contract: {TerminalText.Sanitize(health.ContractVersion, singleLine: true)}")
            .ConfigureAwait(false);

        var effectiveBriefPath = briefPath ?? (smoke ? DefaultSmokeBriefPath : null);
        EpisodeBrief? brief = null;
        if (effectiveBriefPath is not null)
        {
            brief = await BriefFile.ReadAsync(effectiveBriefPath, cancellationToken)
                .ConfigureAwait(false);
            await output.WriteLineAsync(
                    $"brief: {TerminalText.Sanitize(brief.Title, singleLine: true)}")
                .ConfigureAwait(false);
        }

        // Planning is the first request and carries the outline allowance, so
        // its budget is the one every selected model must cover.
        var budget = brief is null ? null : _options.EstimatePlanMaxTokens(brief);

        await WriteBudgetAsync(output, brief, budget).ConfigureAwait(false);

        var selectedModels = target.IsSpecified
            ? models.Where(model => Matches(model, target)).ToArray()
            : models.ToArray();

        await output.WriteLineAsync(
                $"selection: provider={target.ProviderId ?? "auto"} "
                + $"model={target.ModelId ?? "auto"}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                target.IsSpecified
                    ? $"models: {models.Count.ToString(CultureInfo.InvariantCulture)} "
                        + $"({selectedModels.Length.ToString(CultureInfo.InvariantCulture)} selected)"
                    : $"models: {models.Count.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);

        foreach (var model in selectedModels.OrderBy(m => m.QualifiedId, StringComparer.Ordinal))
        {
            var cap = model.MaxOutputTokens is long value
                ? value.ToString(CultureInfo.InvariantCulture)
                : "unknown";

            var fit = budget is not int required || model.MaxOutputTokens is not long max
                ? string.Empty
                : max >= required
                    ? " fits"
                    : $" over by {(required - max).ToString(CultureInfo.InvariantCulture)}";

            await output.WriteLineAsync(
                    $"  {model.QualifiedId} [{model.State}] max_output={cap}{fit}")
                .ConfigureAwait(false);
        }

        var problems = new List<string>();
        if (health.Status != HealthStatus.Healthy)
        {
            problems.Add($"service health is {health.Status}");
        }

        if (models.Count == 0)
        {
            problems.Add("no models are available");
        }
        else if (target.IsSpecified && selectedModels.Length == 0)
        {
            problems.Add(
                $"no model matches provider={target.ProviderId ?? "any"} "
                + $"model={target.ModelId ?? "any"}");
        }

        if (budget is int budgetTokens && selectedModels.Length > 0)
        {
            var caps = selectedModels.Select(model => model.MaxOutputTokens).ToArray();
            if (caps.All(cap => cap is long value && value < budgetTokens))
            {
                problems.Add(
                    $"no model's output cap covers the "
                    + $"{budgetTokens.ToString(CultureInfo.InvariantCulture)}-token budget");
            }
        }

        if (smoke && brief is not null && (!target.IsSpecified || selectedModels.Length > 0))
        {
            var failure = await RunSmokeAsync(brief, target, output, cancellationToken)
                .ConfigureAwait(false);
            if (failure is not null)
            {
                problems.Add(failure);
            }
        }

        if (problems.Count == 0)
        {
            await output.WriteLineAsync("doctor: ok").ConfigureAwait(false);
            return 0;
        }

        foreach (var problem in problems)
        {
            await output.WriteLineAsync($"problem: {problem}").ConfigureAwait(false);
        }

        return 5;
    }

    private static bool Matches(ModelDescriptor model, InferenceTarget target)
    {
        if (target.ProviderId is string providerId
            && !string.Equals(model.ProviderId, providerId, StringComparison.OrdinalIgnoreCase))
        {
            return false;
        }

        if (target.ModelId is not string modelId)
        {
            return true;
        }

        return modelId.Contains(':')
            ? string.Equals(model.QualifiedId, modelId, StringComparison.OrdinalIgnoreCase)
            : string.Equals(model.ModelId, modelId, StringComparison.OrdinalIgnoreCase);
    }

    private async Task<string?> RunSmokeAsync(
        EpisodeBrief brief,
        InferenceTarget target,
        TextWriter output,
        CancellationToken cancellationToken)
    {
        var request = new InferenceRequest
        {
            Messages = _promptBuilder.Build(brief),
            Model = target.ModelId,
            Provider = target.ProviderId,
            Parameters = new GenerationParameters { MaxTokens = SmokeMaxTokens },
        };

        var clock = Stopwatch.StartNew();
        TimeSpan? load = null;
        TimeSpan? firstToken = null;
        TimeSpan? total = null;
        var sawDelta = false;
        TokenUsage? usage = null;
        FinishReason? finishReason = null;
        string? providerId = null;
        string? modelId = null;

        try
        {
            await foreach (var streamEvent in _client
                .StreamAsync(request, cancellationToken)
                .ConfigureAwait(false))
            {
                load ??= clock.Elapsed;
                providerId ??= streamEvent.ProviderId;
                modelId ??= streamEvent.ModelId;

                if (streamEvent.Kind == StreamEventKind.Delta)
                {
                    if (!string.IsNullOrWhiteSpace(streamEvent.Delta))
                    {
                        sawDelta = true;
                        firstToken ??= clock.Elapsed;
                    }

                    continue;
                }

                if (streamEvent.Kind == StreamEventKind.Error)
                {
                    return await FailSmokeAsync(
                            output,
                            $"smoke generation failed: {streamEvent.Error?.Message ?? "the stream reported an error"}",
                            load,
                            firstToken,
                            total)
                        .ConfigureAwait(false);
                }

                if (streamEvent.Kind == StreamEventKind.Done)
                {
                    total = clock.Elapsed;
                    usage = streamEvent.Usage;
                    finishReason = streamEvent.FinishReason;
                    break;
                }
            }
        }
        catch (Exception exception) when (
            exception is InferenceServiceException or HttpRequestException or TimeoutException)
        {
            return await FailSmokeAsync(
                    output,
                    $"smoke generation failed: {exception.Message}",
                    load,
                    firstToken,
                    total)
                .ConfigureAwait(false);
        }

        if (total is null)
        {
            return await FailSmokeAsync(
                    output,
                    "smoke generation failed: the stream ended without a completed frame",
                    load,
                    firstToken,
                    total)
                .ConfigureAwait(false);
        }

        if (!sawDelta)
        {
            return await FailSmokeAsync(
                    output,
                    "smoke generation failed: no text delta was streamed",
                    load,
                    firstToken,
                    total)
                .ConfigureAwait(false);
        }

        if (usage is null || usage.TotalTokens <= 0)
        {
            return await FailSmokeAsync(
                    output,
                    "smoke generation failed: the completed frame reported no token usage",
                    load,
                    firstToken,
                    total)
                .ConfigureAwait(false);
        }

        await output.WriteLineAsync(
                $"smoke: ok provider={providerId ?? "unknown"} model={modelId ?? "unknown"} "
                + $"finish={finishReason?.ToString() ?? "Unknown"} "
                + $"tokens={usage.TotalTokens.ToString(CultureInfo.InvariantCulture)}")
            .ConfigureAwait(false);
        await output.WriteLineAsync(
                $"smoke: load={FormatElapsed(load)} first-token={FormatElapsed(firstToken)} "
                + $"total={FormatElapsed(total)}")
            .ConfigureAwait(false);

        return null;
    }

    private static async Task<string> FailSmokeAsync(
        TextWriter output,
        string reason,
        TimeSpan? load,
        TimeSpan? firstToken,
        TimeSpan? total)
    {
        await output.WriteLineAsync(
                $"smoke: failed load={FormatElapsed(load)} first-token={FormatElapsed(firstToken)} "
                + $"total={FormatElapsed(total)}")
            .ConfigureAwait(false);

        return reason;
    }

    private static string FormatElapsed(TimeSpan? elapsed) =>
        elapsed is null
            ? "n/a"
            : elapsed.Value.TotalSeconds.ToString("0.00", CultureInfo.InvariantCulture) + "s";

    private async Task WriteBudgetAsync(
        TextWriter output,
        EpisodeBrief? brief,
        int? budget)
    {
        if (brief is null)
        {
            await output.WriteLineAsync(
                    "budget: not checked (pass --brief <path>)")
                .ConfigureAwait(false);
            return;
        }

        if (budget is not int tokens)
        {
            await output.WriteLineAsync(
                    "budget: none (the brief sets no target length)")
                .ConfigureAwait(false);
            return;
        }

        var words = brief.Length?.WordsAt(EpisodeLength.DefaultWordsPerMinute);
        var ratio = _options.TokensPerWord.ToString("0.###", CultureInfo.InvariantCulture);

        await output.WriteLineAsync(
                words is int target
                    ? $"budget: {tokens.ToString(CultureInfo.InvariantCulture)} tokens "
                        + $"({target.ToString(CultureInfo.InvariantCulture)} words at {ratio} tokens/word "
                        + $"+ {DraftingOptions.PlanOutlineTokens.ToString(CultureInfo.InvariantCulture)} outline)"
                    : $"budget: {tokens.ToString(CultureInfo.InvariantCulture)} tokens")
            .ConfigureAwait(false);
    }
}
