using System.Text.Json;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.Core.Context;

namespace StoryForge.Core.Episodes;

/// <summary>
/// Generates the episode outline and scene beats through one non-streaming
/// inference request, then reports the plan stage's provenance.
/// </summary>
/// <remarks>
/// The planner output is parsed before drafting starts. A plan that was cut off
/// by the output limit, did not finish normally, has no scenes, exceeds the
/// brief's scene limit, or cannot fit the drafting prompt is rejected rather than
/// silently repaired by this layer; orchestration decides what to do with the
/// failure.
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

    public async Task<GenerationStageResult<EpisodeArtifacts>> PlanAsync(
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
            Parameters = new GenerationParameters
            {
                MaxTokens = _options.EstimatePlanMaxTokens(brief),
                Temperature = _options.Temperature,
                Seed = _options.Seed,
            },
        };

        var result = await _client.InferAsync(request, cancellationToken).ConfigureAwait(false);
        if (result.FinishReason is not (FinishReason.Stop or FinishReason.Unknown))
        {
            throw new InvalidDataException(
                result.FinishReason == FinishReason.Length
                    ? "The episode plan stopped at the token limit; increase the output budget."
                    : $"The episode plan ended with finish reason {result.FinishReason}.");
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

        return new GenerationStageResult<EpisodeArtifacts>(
            GenerationStageKind.Plan,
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
