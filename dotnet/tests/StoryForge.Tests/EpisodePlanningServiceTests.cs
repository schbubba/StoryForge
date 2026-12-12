using System.Net.Http;
using System.Text.Json;
using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class EpisodePlanningServiceTests
{
    private readonly EpisodePromptBuilder _promptBuilder = new();

    [Fact]
    public async Task Sends_the_planning_prompt_and_parses_the_outline_and_scenes()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult(),
        };
        var service = CreateService(client);

        var stage = await service.PlanAsync(
            SampleData.Brief(), new InferenceTarget("colibri", "inkling-2-mini-colibri"));

        Assert.Equal(GenerationStageKind.Plan, stage.Provenance.Stage);
        Assert.Equal(SampleData.Plan().Outline, stage.Artifacts.Outline);
        Assert.Equal(SampleData.Plan().Scenes, stage.Artifacts.Scenes);
        Assert.Equal(EpisodePromptBuilder.PlanVersion, stage.Provenance.PromptVersion);
        Assert.Equal(64, stage.Provenance.PromptHash.Length);
        Assert.Equal("req_plan", stage.Provenance.RequestId);
        Assert.Equal("colibri", stage.Provenance.RequestedProviderId);
        Assert.Equal("inkling-2-mini-colibri", stage.Provenance.RequestedModelId);
        Assert.Equal(1, client.InferCallCount);
        var request = Assert.IsType<InferenceRequest>(client.LastInferenceRequest);
        Assert.Equal("colibri", request.Provider);
        Assert.Equal("inkling-2-mini-colibri", request.Model);
        Assert.Equal(
            2240 + DraftingOptions.PlanOutlineTokens,
            request.Parameters.MaxTokens);
        Assert.Contains("Title: The Quiet Part", request.Messages[1].Content!, StringComparison.Ordinal);
        Assert.Contains("Create the episode plan now.", request.Messages[1].Content!, StringComparison.Ordinal);
        Assert.Contains("\"outline\"", request.Messages[0].Content!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sends_the_assembled_project_context_in_the_planning_prompt()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult(),
        };
        var service = CreateService(client);
        var context = ContextSample.Create();

        await service.PlanAsync(ContextSample.Brief, context: context);

        var request = Assert.IsType<InferenceRequest>(client.LastInferenceRequest);
        var user = request.Messages[1].Content!;
        Assert.Contains("Project context:", user, StringComparison.Ordinal);
        Assert.Contains("Mara Vance (mara)", user, StringComparison.Ordinal);
        Assert.Contains("Keep the ending quiet.", user, StringComparison.Ordinal);
        Assert.Equal(1, CountOccurrences(user, "Keep the ending quiet."));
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
                    Structured = JsonSerializer.SerializeToElement(new
                    {
                        outline = "A structured outline.",
                        scenes = new[] { "A structured scene." },
                    }),
                },
            },
        };
        var service = CreateService(client);

        var stage = await service.PlanAsync(SampleData.Brief());

        Assert.Equal("A structured outline.", stage.Artifacts.Outline);
        Assert.Equal(new[] { "A structured scene." }, stage.Artifacts.Scenes);
    }

    [Theory]
    [InlineData(FinishReason.ContentFilter)]
    [InlineData(FinishReason.Error)]
    [InlineData(FinishReason.ToolCalls)]
    public async Task Rejects_a_plan_that_did_not_finish_normally(FinishReason finishReason)
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult() with { FinishReason = finishReason },
        };
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.PlanAsync(SampleData.Brief()));

        Assert.Contains(finishReason.ToString(), exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Recovers_from_a_truncated_plan_with_a_compact_retry()
    {
        var requests = new List<InferenceRequest>();
        var client = new FakeInferenceClient
        {
            InferHandler = (request, _) =>
            {
                requests.Add(request);
                return Task.FromResult(requests.Count == 1
                    ? SampleData.PlanResult() with { FinishReason = FinishReason.Length }
                    : SampleData.PlanResult());
            },
        };
        var service = CreateService(client);

        var stage = await service.PlanAsync(SampleData.Brief());

        Assert.Equal(2, client.InferCallCount);
        Assert.Equal(SampleData.Plan().Outline, stage.Artifacts.Outline);
        Assert.Contains(
            "previous plan response was cut off",
            requests[1].Messages[1].Content!,
            StringComparison.Ordinal);
        Assert.Contains("at most 80 words", requests[1].Messages[1].Content!);
        Assert.Contains("each at most 25 words", requests[1].Messages[1].Content!);
        Assert.Equal(requests[0].Parameters.MaxTokens, requests[1].Parameters.MaxTokens);
        Assert.Equal(EpisodePromptBuilder.PlanVersion, stage.Provenance.PromptVersion);
    }

    [Fact]
    public async Task Rejects_a_plan_still_truncated_after_a_compact_retry()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult() with
            {
                FinishReason = FinishReason.Length,
            },
        };
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.PlanAsync(SampleData.Brief()));

        Assert.Contains("token limit", exception.Message, StringComparison.Ordinal);
        Assert.Contains("compact retry", exception.Message, StringComparison.Ordinal);
        Assert.Equal(2, client.InferCallCount);
    }

    [Fact]
    public async Task Rejects_a_plan_with_more_scenes_than_the_brief_allows()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult(),
        };
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.PlanAsync(SampleData.Brief(maxScenes: 1)));

        Assert.Contains("allows 1", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Rejects_a_plan_that_does_not_fit_the_drafting_prompt()
    {
        var client = new FakeInferenceClient
        {
            InferenceResult = SampleData.PlanResult() with
            {
                Output = new InferenceOutput
                {
                    Text = JsonSerializer.Serialize(new
                    {
                        outline = new string('o', EpisodePromptBuilder.MaxPromptCharacters),
                        scenes = new[] { "A scene." },
                    }),
                },
            },
        };
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidDataException>(
            () => service.PlanAsync(SampleData.Brief()));

        Assert.Contains("cannot be drafted", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Propagates_a_planning_request_failure()
    {
        var client = new FakeInferenceClient
        {
            InferHandler = (_, _) =>
                Task.FromException<InferenceResult>(new HttpRequestException("planning failed")),
        };
        var service = CreateService(client);

        await Assert.ThrowsAsync<HttpRequestException>(
            () => service.PlanAsync(SampleData.Brief()));
    }

    private EpisodePlanningService CreateService(FakeInferenceClient client) =>
        new(
            client,
            _promptBuilder,
            new DraftingOptions(),
            new FixedTimeProvider(SampleData.Now));

    private static int CountOccurrences(string text, string value)
    {
        var count = 0;
        var index = 0;
        while ((index = text.IndexOf(value, index, StringComparison.Ordinal)) >= 0)
        {
            count++;
            index += value.Length;
        }

        return count;
    }
}
