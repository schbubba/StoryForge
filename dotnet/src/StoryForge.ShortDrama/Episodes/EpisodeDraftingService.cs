using System.Diagnostics;
using System.Runtime.CompilerServices;
using System.Text;
using System.Text.Json;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Context;

namespace StoryForge.ShortDrama.Episodes;

/// <summary>
/// Drafts an episode through the inference service, streaming text as it
/// arrives and reporting provenance from the terminal frame.
/// </summary>
/// <remarks>
/// By default the provider and model are left unset so the inference service
/// selects from what is actually available; an <see cref="InferenceTarget"/> can
/// pin either one for a run. The output budget comes from the brief's target
/// length, so the service does not stop at its own much smaller default before
/// the episode is finished. Timing and engine provenance are collected from the
/// stream and the catalogue after a completed draft. No retry, substitution or
/// degradation happens in this layer; failures surface unchanged so orchestration
/// can decide.
/// </remarks>
public sealed class EpisodeDraftingService : IEpisodeDraftingService
{
    private readonly IInferenceServiceClient _client;
    private readonly EpisodePromptBuilder _promptBuilder;
    private readonly DraftingOptions _options;
    private readonly TimeProvider _clock;

    public EpisodeDraftingService(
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

    public IAsyncEnumerable<EpisodeDraftEvent> DraftAsync(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(plan);

        return StreamAsync(
            brief,
            _promptBuilder.Build(brief, plan, context),
            target,
            maxTokens: _options.EstimateMaxTokens(brief),
            maxCharacters: _options.MaximumDraftCharactersFor(brief),
            cancellationToken: cancellationToken);
    }

    public IAsyncEnumerable<EpisodeDraftEvent> RepairAsync(
        EpisodeBrief brief,
        EpisodeArtifacts plan,
        EpisodeDraft previousDraft,
        IReadOnlyList<string> findings,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(previousDraft);
        ArgumentNullException.ThrowIfNull(findings);

        return StreamAsync(
            brief,
            _promptBuilder.BuildRepair(brief, plan, previousDraft.Text, findings, context),
            target,
            maxTokens: _options.EstimateMaxTokens(brief),
            maxCharacters: _options.MaximumDraftCharactersFor(brief),
            cancellationToken: cancellationToken);
    }

    public IAsyncEnumerable<EpisodeDraftEvent> DraftSceneAsync(
        EpisodeBrief brief,
        EpisodeScenePlan plan,
        EpisodeScenePlanEntry scene,
        IReadOnlyList<string> previousScenes,
        InferenceTarget? target = null,
        EpisodeContextBundle? context = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(brief);
        ArgumentNullException.ThrowIfNull(plan);
        ArgumentNullException.ThrowIfNull(scene);
        ArgumentNullException.ThrowIfNull(previousScenes);

        return StreamAsync(
            brief,
            _promptBuilder.BuildScene(brief, plan, scene, previousScenes, context),
            target,
            maxTokens: _options.EstimateSceneMaxTokens(scene.TargetWords),
            maxCharacters: _options.MaximumSceneDraftCharacters(scene.TargetWords),
            cancellationToken: cancellationToken);
    }

    private async IAsyncEnumerable<EpisodeDraftEvent> StreamAsync(
        EpisodeBrief brief,
        IReadOnlyList<ChatMessage> messages,
        InferenceTarget? target,
        int? maxTokens,
        int maxCharacters,
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        var parameters = new GenerationParameters
        {
            MaxTokens = maxTokens,
            Temperature = _options.Temperature,
            Seed = _options.Seed,
        };

        var request = new InferenceRequest
        {
            Messages = messages,
            Model = target?.ModelId,
            Provider = target?.ProviderId,
            Selection = target?.SelectionCriteria,
            Parameters = parameters,
        };

        var clock = Stopwatch.StartNew();
        var text = new StringBuilder();
        string? providerId = null;
        string? modelId = null;
        double? firstTokenMs = null;
        var completed = false;

        await foreach (var streamEvent in _client
            .StreamAsync(request, cancellationToken)
            .ConfigureAwait(false))
        {
            providerId ??= streamEvent.ProviderId;
            modelId ??= streamEvent.ModelId;

            switch (streamEvent.Kind)
            {
                case StreamEventKind.Delta:
                    if (firstTokenMs is null && !string.IsNullOrEmpty(streamEvent.Delta))
                    {
                        firstTokenMs = Milliseconds(clock);
                    }

                    var delta = streamEvent.Delta ?? string.Empty;
                    if (text.Length + delta.Length > maxCharacters)
                    {
                        throw new DraftLimitExceededException(
                            $"The streamed draft exceeded its {maxCharacters}-character "
                            + "limit; the generation was stopped before it could fill the record.");
                    }

                    text.Append(delta);
                    yield return new EpisodeDraftDelta(delta);
                    break;

                case StreamEventKind.Done:
                    completed = true;
                    var durationMs = Milliseconds(clock);
                    var engine = await DescribeEngineAsync(
                            providerId ?? "unknown",
                            modelId ?? "unknown",
                            cancellationToken)
                        .ConfigureAwait(false);

                    yield return new EpisodeDraftCompleted(new EpisodeDraft
                    {
                        Brief = brief,
                        Text = text.ToString(),
                        ProviderId = providerId ?? "unknown",
                        ModelId = modelId ?? "unknown",
                        RequestId = streamEvent.RequestId,
                        RequestedProviderId = target?.ProviderId,
                        RequestedModelId = target?.ModelId,
                        FinishReason = streamEvent.FinishReason ?? FinishReason.Unknown,
                        Usage = streamEvent.Usage,
                        DurationMs = durationMs,
                        FirstTokenMs = firstTokenMs,
                        ProviderVersion = engine.ProviderVersion,
                        Backend = engine.Backend,
                        Device = engine.Device,
                        RequestedMaxTokens = parameters.MaxTokens,
                        MaxDraftCharacters = maxCharacters,
                        Temperature = parameters.Temperature,
                        Seed = parameters.Seed,
                        PromptHash = EpisodePromptBuilder.ComputeHash(messages),
                        CreatedAt = _clock.GetUtcNow(),
                    });
                    break;

                case StreamEventKind.Metadata:
                case StreamEventKind.Error:
                    // Metadata contributes only provenance above. An error frame
                    // is yielded by the client and then thrown as
                    // InferenceStreamException, so it never completes a draft.
                    break;
            }
        }

        if (!completed)
        {
            // The client guarantees a terminal event, but reporting success
            // without one would defeat that guarantee if it ever regressed.
            throw new InvalidOperationException(
                "The inference stream ended without a completed draft.");
        }
    }

    private async Task<EngineProvenance> DescribeEngineAsync(
        string providerId,
        string modelId,
        CancellationToken cancellationToken)
    {
        if (providerId == "unknown")
        {
            return new EngineProvenance();
        }

        ProviderDescriptor? provider = null;
        ModelDescriptor? model = null;

        try
        {
            provider = await _client.GetProviderAsync(providerId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is InferenceServiceException or HttpRequestException or TimeoutException
            or NotSupportedException)
        {
            // Provenance is diagnostic. A completed draft must not fail because
            // the catalogue endpoint is unavailable.
        }

        if (modelId != "unknown")
        {
            try
            {
                model = await _client.GetModelAsync(modelId, providerId, cancellationToken)
                    .ConfigureAwait(false);
            }
            catch (Exception exception) when (
                exception is InferenceServiceException or HttpRequestException or TimeoutException
                or NotSupportedException)
            {
                // See above: absent model metadata simply leaves fields null.
            }
        }

        var backend = MetadataValue(provider?.Metadata, "backend")
            ?? MetadataValue(model?.Metadata, "backend")
            ?? MetadataValue(model?.Metadata, "engine")
            ?? providerId;
        var device = MetadataValue(provider?.Health?.Details, "device")
            ?? MetadataValue(provider?.Metadata, "device")
            ?? MetadataValue(model?.Metadata, "device")
            ?? DescribeAccelerator(provider?.Resources);

        return new EngineProvenance(provider?.Version, backend, device);
    }

    private static string? MetadataValue(
        IReadOnlyDictionary<string, JsonElement>? values,
        string key)
    {
        if (values is null)
        {
            return null;
        }

        foreach (var pair in values)
        {
            if (!string.Equals(pair.Key, key, StringComparison.OrdinalIgnoreCase))
            {
                continue;
            }

            return pair.Value.ValueKind switch
            {
                JsonValueKind.String => pair.Value.GetString(),
                JsonValueKind.Number or JsonValueKind.True or JsonValueKind.False =>
                    pair.Value.GetRawText(),
                _ => null,
            };
        }

        return null;
    }

    private static string? DescribeAccelerator(ResourceSnapshot? resources)
    {
        var accelerator = resources?.Accelerators.FirstOrDefault();
        if (accelerator is null)
        {
            return null;
        }

        if (!string.IsNullOrWhiteSpace(accelerator.Name))
        {
            return accelerator.Name;
        }

        return accelerator.DeviceIndex is long index
            ? $"{accelerator.Kind}:{index}"
            : accelerator.Kind;
    }

    private static double Milliseconds(Stopwatch clock) =>
        Math.Round(clock.Elapsed.TotalMilliseconds, 1);

    private sealed record EngineProvenance(
        string? ProviderVersion = null,
        string? Backend = null,
        string? Device = null);
}
