using System.Text.Json;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Context;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// Generates the episode outline and scene beats through one non-streaming
/// inference request, then reports the plan stage's provenance.
/// </summary>
/// <remarks>
/// The planner output is parsed before drafting starts. A plan cut off by the
/// output limit gets one compact retry; a plan that is still truncated, did not
/// finish normally, has no scenes, exceeds the brief's scene limit, or cannot fit
/// the drafting prompt is rejected rather than silently repaired by this layer;
/// orchestration decides what to do with the failure.
/// </remarks>
public sealed class EpisodePlanningService : IEpisodePlanningService
{
    private readonly IInferenceServiceClient _client;
    private readonly EpisodePromptBuilder _promptBuilder;
    private readonly DraftingOptions _options;
    private readonly TimeProvider _clock;

    public EpisodePlanningService(
        IInferenceServiceClient client,
        EpisodePromptBuilder promptBuilder,
        DraftingOptions options,
        TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(client);
        ArgumentNullException.ThrowIfNull(promptBuilder);
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);

        options.Validate();

        _client = client;
        _promptBuilder = promptBuilder;
        _options = options;
        _clock = clock;
    }

    public async Task<EpisodePlanStageResult> PlanAsync(
        EpisodeBrief brief,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);

        var messages = _promptBuilder.BuildPlan(brief, context);
        var request = new InferenceRequest
        {
            Messages = messages,
            Model = target?.ModelId,
            Provider = target?.ProviderId,
            Selection = target?.SelectionCriteria,
            Parameters = new GenerationParameters
            {
                MaxTokens = _options.EstimatePlanMaxTokens(brief),
                Temperature = _options.Temperature,
                Seed = _options.Seed,
            },
        };

        var result = await _client.InferAsync(request, cancellationToken).ConfigureAwait(false);
        if (result.FinishReason == FinishReason.Length)
        {
            // A verbose model can spend the whole plan budget on the outline.
            // Retry once with hard size limits instead of failing the job.
            messages = _promptBuilder.BuildPlanRecovery(brief, context);
            request = request with { Messages = messages };
            result = await _client.InferAsync(request, cancellationToken).ConfigureAwait(false);
            if (result.FinishReason == FinishReason.Length)
            {
                throw new InvalidDataException(
                    "The episode plan still stopped at the token limit after a compact "
                    + "retry; increase the output budget.");
            }
        }

        if (result.FinishReason is not (FinishReason.Stop or FinishReason.Unknown))
        {
            throw new InvalidDataException(
                $"The episode plan ended with finish reason {result.FinishReason}.");
        }

        var payload = result.Output.Structured is JsonElement structured
            ? structured.ValueKind == JsonValueKind.String
                ? structured.GetString()
                : structured.GetRawText()
            : result.Output.Text;

        var plan = EpisodePlanParser.Parse(payload ?? string.Empty);
        if (brief.MaxScenes is int maxScenes && plan.Scenes.Count > maxScenes)
        {
            throw new InvalidDataException(
                $"The episode plan has {plan.Scenes.Count} scenes; the brief allows {maxScenes}.");
        }

        // Fail here rather than after the caller has started drafting when the
        // generated plan cannot fit the prompt that will consume it.
        try
        {
            _ = _promptBuilder.Build(brief, plan, context);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                $"The episode plan cannot be drafted: {exception.Message}", exception);
        }

        return new EpisodePlanStageResult(
            plan,
            GenerationStageProvenance.ForPlan(
                result,
                messages,
                EpisodePromptBuilder.PlanVersion,
                target,
                request.Parameters,
                _clock.GetUtcNow()));
    }
}
