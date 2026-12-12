using System.Text.Json;
using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class EpisodeOutlineServiceTests
{
    private readonly EpisodePromptBuilder _promptBuilder = new();

    [Fact]
    public async Task Generates_a_structured_outline_with_outline_provenance()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult(SampleData.OutlineJson()) with
            {
                RequestId = "req_outline",
            },
        };
        var service = CreateService(client);

        var stage = await service.GenerateAsync(
            ContextSample.Brief,
            new InferenceTarget("colibri", "inkling"),
            ContextSample.Create());

        Assert.Equal(GenerationStageKind.Outline, stage.Provenance.Stage);
        Assert.Equal(EpisodePromptBuilder.OutlineVersion, stage.Provenance.PromptVersion);
        Assert.Equal(64, stage.Provenance.PromptHash.Length);
        Assert.Equal("req_outline", stage.Provenance.RequestId);
        Assert.Equal(new[] { "mara" }, stage.AllowedCharacterIds);
        Assert.Equal("scene-01", stage.Outline.Scenes[0].Id);
        Assert.Equal(1, client.InferCallCount);

        var request = Assert.IsType<InferenceRequest>(client.LastInferenceRequest);
        Assert.Contains(
            "Allowed character ids: mara",
            request.Messages[1].Content!,
            StringComparison.Ordinal);
        Assert.Contains(
            "Create the structured episode outline now.",
            request.Messages[1].Content!,
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Uses_structured_output_when_the_service_returns_it()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult() with
            {
                Output = new InferenceOutput
                {
                    Structured = JsonSerializer.SerializeToElement(
                        JsonSerializer.Deserialize<JsonElement>(SampleData.OutlineJson())),
                },
            },
        };
        var service = CreateService(client);

        var stage = await service.GenerateAsync(
            ContextSample.Brief,
            context: ContextSample.Create());

        Assert.Equal("The Quiet Part", stage.Outline.Title);
    }

    [Fact]
    public async Task Accepts_a_flat_outline_that_uses_empty_reference_lists()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult(
                SampleData.OutlineJson(characterId: null)),
        };
        var service = CreateService(client);

        var stage = await service.GenerateAsync(SampleData.Brief());

        Assert.Empty(stage.AllowedCharacterIds);
        Assert.Empty(stage.AllowedProps);
        Assert.Empty(stage.Outline.Scenes[0].CharacterIds);
    }

    [Fact]
    public async Task Rejects_a_flat_outline_that_names_a_prop()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult(
                SampleData.OutlineJson(characterId: null, prop: "tape")),
        };
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.GenerateAsync(SampleData.Brief()));

        Assert.Contains("unknown prop", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rejects_references_when_a_flat_outline_has_no_allowed_ids()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult(SampleData.OutlineJson()),
        };
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.GenerateAsync(SampleData.Brief()));

        Assert.Contains("unknown character", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rejects_an_outline_that_names_an_unknown_character()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult(
                SampleData.OutlineJson(characterId: "ghost")),
        };
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.GenerateAsync(ContextSample.Brief, context: ContextSample.Create()));

        Assert.Contains("scene-01", exception.Message, StringComparison.Ordinal);
        Assert.Contains("ghost", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rejects_an_outline_that_stopped_at_the_token_limit()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult(SampleData.OutlineJson()) with
            {
                FinishReason = FinishReason.Length,
            },
        };
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.GenerateAsync(SampleData.Brief()));

        Assert.Contains("token limit", exception.Message, StringComparison.Ordinal);
    }

    private EpisodeOutlineService CreateService(FakeInferenceClient client) =>
        new(
            client,
            _promptBuilder,
            new DraftingOptions(),
            new FixedTimeProvider(SampleData.Now));
}
