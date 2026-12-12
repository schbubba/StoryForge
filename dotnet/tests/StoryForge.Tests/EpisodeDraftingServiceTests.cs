using System.Net.Http;
using System.Runtime.CompilerServices;
using InferencePlatform.Contracts.Models;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class EpisodeDraftingServiceTests
{
    private readonly EpisodePromptBuilder _promptBuilder = new();
    private readonly EpisodeArtifacts _plan = SampleData.Plan();

    [Fact]
    public async Task Streams_deltas_and_then_one_completed_draft()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("Hello ", 0),
            SampleData.Delta("world", 1),
            SampleData.Done(totalTokens: 12));
        var service = CreateService(client);
        var brief = SampleData.Brief();

        var events = await CollectAsync(service.DraftAsync(brief, _plan));

        Assert.Equal(2, events.OfType<EpisodeDraftDelta>().ToArray().Length);
        Assert.Equal("Hello ", events[0].AsDelta().Text);
        Assert.IsType<EpisodeDraftCompleted>(events[^1]);

        var draft = events.OfType<EpisodeDraftCompleted>().Single().Draft;
        Assert.Same(brief, draft.Brief);
        Assert.Equal("Hello world", draft.Text);
        Assert.Equal("req_9", draft.RequestId);
        Assert.Equal("mock", draft.ProviderId);
        Assert.Equal("mock-7b", draft.ModelId);
        Assert.Equal(FinishReason.Stop, draft.FinishReason);
        Assert.Equal(12, draft.Usage!.TotalTokens);
        Assert.Equal(SampleData.Now, draft.CreatedAt);
    }

    [Fact]
    public async Task Sends_the_built_prompt_and_leaves_model_selection_to_the_service()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("text"),
            SampleData.Done());
        var service = CreateService(client);

        await CollectAsync(service.DraftAsync(SampleData.Brief(), _plan));

        var request = Assert.IsType<InferenceRequest>(client.LastRequest);
        Assert.Null(request.Provider);
        Assert.Null(request.Model);
        Assert.Null(request.Selection);
        var messages = request.Messages.ToArray();
        Assert.Equal(2, messages.Length);
        Assert.Contains("Title: The Quiet Part", messages[1].Content!, StringComparison.Ordinal);
        Assert.Contains("Outline:\n" + _plan.Outline, messages[1].Content!, StringComparison.Ordinal);
        Assert.Contains("Scene 1:\n" + _plan.Scenes[0], messages[1].Content!, StringComparison.Ordinal);
        Assert.Contains("Scene 2:\n" + _plan.Scenes[1], messages[1].Content!, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Sends_project_context_in_the_draft_prompt_and_hash()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("text"),
            SampleData.Done());
        var service = CreateService(client);
        var context = ContextSample.Create();

        var events = await CollectAsync(service.DraftAsync(
            ContextSample.Brief, _plan, context: context));

        var request = Assert.IsType<InferenceRequest>(client.LastRequest);
        var user = request.Messages[1].Content!;
        Assert.Contains("Project context:", user, StringComparison.Ordinal);
        Assert.Contains("Mara Vance (mara)", user, StringComparison.Ordinal);
        var draft = events.OfType<EpisodeDraftCompleted>().Single().Draft;
        Assert.Equal(
            EpisodePromptBuilder.ComputeHash(
                _promptBuilder.Build(ContextSample.Brief, _plan, context)),
            draft.PromptHash);
    }

    [Fact]
    public async Task Sends_project_context_in_the_repair_prompt_and_hash()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("repaired"),
            SampleData.Done());
        var service = CreateService(client);
        var context = ContextSample.Create();
        var previous = SampleData.Draft(ContextSample.Brief) with { Text = "A ghost waits." };
        var findings = new[] { "banned_term: Banned term 'ghost' appears 1 time(s)." };

        var events = await CollectAsync(service.RepairAsync(
            ContextSample.Brief, _plan, previous, findings, context: context));

        var request = Assert.IsType<InferenceRequest>(client.LastRequest);
        var user = request.Messages[1].Content!;
        Assert.Contains("Project context:", user, StringComparison.Ordinal);
        Assert.Contains("Mara Vance (mara)", user, StringComparison.Ordinal);
        var draft = events.OfType<EpisodeDraftCompleted>().Single().Draft;
        Assert.Equal(
            EpisodePromptBuilder.ComputeHash(_promptBuilder.BuildRepair(
                ContextSample.Brief, _plan, previous.Text, findings, context)),
            draft.PromptHash);
    }

    [Fact]
    public async Task Sends_the_selected_provider_and_model()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(providerId: "colibri", modelId: "inkling-2-mini-colibri"),
            SampleData.Delta("text"),
            SampleData.Done());
        var service = CreateService(client);
        var target = new InferenceTarget("colibri", "inkling-2-mini-colibri");

        var events = await CollectAsync(service.DraftAsync(SampleData.Brief(), _plan, target));

        var request = Assert.IsType<InferenceRequest>(client.LastRequest);
        Assert.Equal("colibri", request.Provider);
        Assert.Equal("inkling-2-mini-colibri", request.Model);
        var draft = events.OfType<EpisodeDraftCompleted>().Single().Draft;
        Assert.Equal("colibri", draft.RequestedProviderId);
        Assert.Equal("inkling-2-mini-colibri", draft.RequestedModelId);
    }

    [Fact]
    public async Task Sends_an_output_budget_derived_from_the_target_runtime()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("text"),
            SampleData.Done());
        var service = CreateService(client);

        await CollectAsync(service.DraftAsync(SampleData.Brief(), _plan));

        var request = Assert.IsType<InferenceRequest>(client.LastRequest);
        Assert.Equal(2240, request.Parameters.MaxTokens);
    }

    [Fact]
    public async Task Sends_no_budget_when_the_brief_asks_for_no_length()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("text"),
            SampleData.Done());
        var service = CreateService(client);

        await CollectAsync(service.DraftAsync(
            EpisodeBrief.Create("Solo", "One room."), _plan));

        var request = Assert.IsType<InferenceRequest>(client.LastRequest);
        Assert.Null(request.Parameters.MaxTokens);
    }

    [Fact]
    public async Task Applies_the_configured_ratio()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("text"),
            SampleData.Done());
        var service = CreateService(client, new DraftingOptions { TokensPerWord = 2.0 });

        await CollectAsync(service.DraftAsync(SampleData.Brief(), _plan));

        var request = Assert.IsType<InferenceRequest>(client.LastRequest);
        Assert.Equal(2240, request.Parameters.MaxTokens);
    }

    [Fact]
    public void Rejects_a_plan_inclusive_prompt_before_streaming()
    {
        var client = new FakeInferenceClient();
        var service = CreateService(client);
        var plan = new EpisodeArtifacts
        {
            Outline = new string('o', EpisodePromptBuilder.MaxPromptCharacters),
            Scenes = new[] { "A scene." },
        };

        Assert.Throws<ArgumentException>(() => service.DraftAsync(SampleData.Brief(), plan));
    }

    [Fact]
    public void Rejects_an_unusable_ratio_before_streaming()
    {
        var client = new FakeInferenceClient();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new EpisodeDraftingService(
                client,
                _promptBuilder,
                new DraftingOptions { TokensPerWord = 0 },
                new FixedTimeProvider(SampleData.Now)));
    }

    [Fact]
    public async Task Keeps_the_provider_and_model_reported_by_metadata()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(providerId: "colibri", modelId: "qwen3-32b"),
            SampleData.Delta("text"),
            SampleData.Done());
        var service = CreateService(client);

        var events = await CollectAsync(service.DraftAsync(SampleData.Brief(), _plan));

        var draft = events.OfType<EpisodeDraftCompleted>().Single().Draft;
        Assert.Equal("colibri", draft.ProviderId);
        Assert.Equal("qwen3-32b", draft.ModelId);
    }

    [Fact]
    public async Task Completes_with_empty_text_when_no_delta_arrived()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Done(finishReason: FinishReason.Length));
        var service = CreateService(client);

        var events = await CollectAsync(service.DraftAsync(SampleData.Brief(), _plan));

        var draft = events.OfType<EpisodeDraftCompleted>().Single().Draft;
        Assert.Equal(string.Empty, draft.Text);
        Assert.Equal(FinishReason.Length, draft.FinishReason);
        Assert.NotNull(draft.DurationMs);
        Assert.Null(draft.FirstTokenMs);
    }

    [Fact]
    public async Task Propagates_a_client_failure_and_reports_no_completion()
    {
        var client = new FakeInferenceClient(Failing);
        var service = CreateService(client);
        var received = new List<EpisodeDraftEvent>();

        await Assert.ThrowsAsync<HttpRequestException>(async () =>
        {
            await foreach (var draftEvent in service.DraftAsync(SampleData.Brief(), _plan))
            {
                received.Add(draftEvent);
            }
        });

        Assert.Single(received.OfType<EpisodeDraftDelta>());
        Assert.Empty(received.OfType<EpisodeDraftCompleted>());
    }

    [Fact]
    public async Task Throws_when_the_stream_ends_without_a_completed_event()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("partial"));
        var service = CreateService(client);

        var exception = await Assert.ThrowsAsync<InvalidOperationException>(
            () => CollectAsync(service.DraftAsync(SampleData.Brief(), _plan)));

        Assert.Contains("without a completed draft", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Stops_streaming_when_the_caller_cancels()
    {
        var client = new FakeInferenceClient(Endless);
        var service = CreateService(client);
        using var cancellation = new CancellationTokenSource();
        var received = new List<EpisodeDraftEvent>();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(async () =>
        {
            await foreach (var draftEvent in service.DraftAsync(
                SampleData.Brief(), _plan, cancellationToken: cancellation.Token))
            {
                received.Add(draftEvent);
                cancellation.Cancel();
            }
        });

        Assert.Single(received.OfType<EpisodeDraftDelta>());
        Assert.Empty(received.OfType<EpisodeDraftCompleted>());
    }

    [Fact]
    public async Task Sends_configured_sampling_parameters()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("text"),
            SampleData.Done());
        var service = CreateService(
            client,
            new DraftingOptions { Temperature = 0.7, Seed = 42 });

        await CollectAsync(service.DraftAsync(SampleData.Brief(), _plan));

        var request = Assert.IsType<InferenceRequest>(client.LastRequest);
        Assert.Equal(0.7, request.Parameters.Temperature);
        Assert.Equal(42, request.Parameters.Seed);
    }

    [Fact]
    public async Task Omits_sampling_parameters_when_not_configured()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("text"),
            SampleData.Done());
        var service = CreateService(client);

        await CollectAsync(service.DraftAsync(SampleData.Brief(), _plan));

        var request = Assert.IsType<InferenceRequest>(client.LastRequest);
        Assert.Null(request.Parameters.Temperature);
        Assert.Null(request.Parameters.Seed);
    }

    [Fact]
    public async Task Records_timing_and_engine_provenance()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("text"),
            SampleData.Done())
        {
            Provider = new ProviderDescriptor
            {
                ProviderId = "mock",
                DisplayName = "Mock provider",
                Version = "2.3.0",
                Transport = "http",
                Status = ProviderStatus.Available,
                Capabilities = new ProviderCapabilities(),
                Health = new HealthReport
                {
                    Status = HealthStatus.Healthy,
                    Details = new Dictionary<string, System.Text.Json.JsonElement>
                    {
                        ["device"] = System.Text.Json.JsonSerializer.SerializeToElement("cuda:0"),
                    },
                },
                Metadata = new Dictionary<string, System.Text.Json.JsonElement>
                {
                    ["backend"] = System.Text.Json.JsonSerializer.SerializeToElement("vulkan"),
                },
            },
            Model = new ModelDescriptor
            {
                ModelId = "mock-7b",
                ProviderId = "mock",
                QualifiedId = "mock:mock-7b",
                State = ModelState.Loaded,
                Capabilities = new ModelCapabilities(),
            },
        };
        var service = CreateService(client);

        var events = await CollectAsync(service.DraftAsync(SampleData.Brief(), _plan));

        var draft = events.OfType<EpisodeDraftCompleted>().Single().Draft;
        Assert.Equal("2.3.0", draft.ProviderVersion);
        Assert.Equal("vulkan", draft.Backend);
        Assert.Equal("cuda:0", draft.Device);
        Assert.NotNull(draft.DurationMs);
        Assert.NotNull(draft.FirstTokenMs);
        Assert.True(draft.FirstTokenMs <= draft.DurationMs);
    }

    [Fact]
    public async Task Records_the_request_that_produced_the_draft()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("text"),
            SampleData.Done());
        var service = CreateService(
            client,
            new DraftingOptions { Temperature = 0.7, Seed = 42 });
        var brief = SampleData.Brief();

        var events = await CollectAsync(service.DraftAsync(brief, _plan));

        var draft = events.OfType<EpisodeDraftCompleted>().Single().Draft;
        Assert.Equal(2240, draft.RequestedMaxTokens);
        Assert.Equal(0.7, draft.Temperature);
        Assert.Equal(42, draft.Seed);
        Assert.Equal(
            EpisodePromptBuilder.ComputeHash(_promptBuilder.Build(brief, _plan)),
            draft.PromptHash);
    }

    [Fact]
    public async Task Sends_a_repair_prompt_with_the_failed_draft_and_findings()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("repaired"),
            SampleData.Done());
        var service = CreateService(client);
        var brief = SampleData.Brief(
            bannedTerms: new[] { "ghost" },
            requiredMentions: new[] { "sea salt" });
        var previous = SampleData.Draft(brief) with { Text = "A ghost waits." };
        var findings = new[] { "banned_term: Banned term 'ghost' appears 1 time(s)." };

        var events = await CollectAsync(
            service.RepairAsync(brief, _plan, previous, findings));

        var request = Assert.IsType<InferenceRequest>(client.LastRequest);
        var user = request.Messages[1].Content!;
        Assert.Contains("Previous draft:\nA ghost waits.", user, StringComparison.Ordinal);
        Assert.Contains(findings[0], user, StringComparison.Ordinal);
        Assert.Contains("Must mention: sea salt", user, StringComparison.Ordinal);
        Assert.Equal(2240, request.Parameters.MaxTokens);

        var draft = events.OfType<EpisodeDraftCompleted>().Single().Draft;
        Assert.Equal("repaired", draft.Text);
        Assert.Equal(
            EpisodePromptBuilder.ComputeHash(
                _promptBuilder.BuildRepair(brief, _plan, previous.Text, findings)),
            draft.PromptHash);
    }

    [Fact]
    public async Task Stops_a_draft_at_the_character_limit()
    {
        var limit = new DraftingOptions().MaximumDraftCharactersFor(SampleData.Brief());
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta(new string('x', limit)),
            SampleData.Delta("overflow"),
            SampleData.Done());
        var service = CreateService(client);
        var received = new List<EpisodeDraftEvent>();

        await Assert.ThrowsAsync<DraftLimitExceededException>(async () =>
        {
            await foreach (var draftEvent in service.DraftAsync(SampleData.Brief(), _plan))
            {
                received.Add(draftEvent);
            }
        });

        Assert.Single(received.OfType<EpisodeDraftDelta>());
        Assert.Empty(received.OfType<EpisodeDraftCompleted>());
    }

    [Fact]
    public async Task A_draft_exactly_at_the_character_limit_completes()
    {
        var limit = new DraftingOptions().MaximumDraftCharactersFor(SampleData.Brief());
        var text = new string('x', limit);
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta(text),
            SampleData.Done());
        var service = CreateService(client);

        var events = await CollectAsync(service.DraftAsync(SampleData.Brief(), _plan));

        var draft = events.OfType<EpisodeDraftCompleted>().Single().Draft;
        Assert.Equal(text, draft.Text);
        Assert.Equal(limit, draft.MaxDraftCharacters);
    }

    [Fact]
    public void Rejects_a_temperature_outside_the_supported_range()
    {
        var client = new FakeInferenceClient();

        Assert.Throws<ArgumentOutOfRangeException>(() =>
            new EpisodeDraftingService(
                client,
                _promptBuilder,
                new DraftingOptions { Temperature = 2.5 },
                new FixedTimeProvider(SampleData.Now)));
    }

    private EpisodeDraftingService CreateService(
        FakeInferenceClient client,
        DraftingOptions? options = null) =>
        new(
            client,
            _promptBuilder,
            options ?? new DraftingOptions(),
            new FixedTimeProvider(SampleData.Now));

    private static async Task<List<EpisodeDraftEvent>> CollectAsync(
        IAsyncEnumerable<EpisodeDraftEvent> source)
    {
        var events = new List<EpisodeDraftEvent>();
        await foreach (var draftEvent in source)
        {
            events.Add(draftEvent);
        }

        return events;
    }

    private static async IAsyncEnumerable<InferenceStreamEvent> Failing(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        await Task.Yield();
        yield return SampleData.Delta("partial");
        throw new HttpRequestException("the service went away");
    }

    private static async IAsyncEnumerable<InferenceStreamEvent> Endless(
        [EnumeratorCancellation] CancellationToken cancellationToken)
    {
        yield return SampleData.Delta("first");
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
    }
}

internal static class DraftEventExtensions
{
    public static EpisodeDraftDelta AsDelta(this EpisodeDraftEvent draftEvent) =>
        Assert.IsType<EpisodeDraftDelta>(draftEvent);
}
