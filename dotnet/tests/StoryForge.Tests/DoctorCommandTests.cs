using InferencePlatform.Contracts.Models;
using StoryForge.App;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DoctorCommandTests
{
    [Fact]
    public async Task Reports_health_models_and_a_fitting_budget()
    {
        var briefPath = await WriteBriefAsync(minutes: 8);
        try
        {
            var client = new FakeInferenceClient
            {
                Health = Health(),
                Models = new[] { Model("small", 1024), Model("big", 4096) },
            };
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await new DoctorCommand(client, new DraftingOptions())
                .ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            var report = output.ToString();
            Assert.Contains("service: inference 1.0", report, StringComparison.Ordinal);
            Assert.Contains("status: Healthy", report, StringComparison.Ordinal);
            Assert.Contains("models: 2", report, StringComparison.Ordinal);
            Assert.Contains(
                "budget: 2752 tokens (1120 words at 2 tokens/word + 512 outline)",
                report,
                StringComparison.Ordinal);
            Assert.Contains("test:big [Loaded] max_output=4096 fits", report, StringComparison.Ordinal);
            Assert.Contains("test:small [Loaded] max_output=1024 over by 1728", report, StringComparison.Ordinal);
            Assert.Contains("doctor: ok", report, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Fails_when_no_model_can_hold_the_budget()
    {
        var briefPath = await WriteBriefAsync(minutes: 8);
        try
        {
            var client = new FakeInferenceClient
            {
                Health = Health(),
                Models = new[] { Model("a", 512), Model("b", 800) },
            };
            var output = new StringWriter();

            var exitCode = await new DoctorCommand(client, new DraftingOptions())
                .ExecuteAsync(briefPath, output, new StringWriter());

            Assert.Equal(5, exitCode);
            Assert.Contains(
                "no model's output cap covers the 2752-token budget",
                output.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Does_not_fail_when_a_cap_is_unknown()
    {
        var briefPath = await WriteBriefAsync(minutes: 8);
        try
        {
            var client = new FakeInferenceClient
            {
                Health = Health(),
                Models = new[] { Model("known", 512), Model("unknown", null) },
            };
            var output = new StringWriter();

            var exitCode = await new DoctorCommand(client, new DraftingOptions())
                .ExecuteAsync(briefPath, output, new StringWriter());

            Assert.Equal(0, exitCode);
            Assert.Contains("max_output=unknown", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Fails_when_there_are_no_models()
    {
        var client = new FakeInferenceClient { Health = Health() };
        var output = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(null, output, new StringWriter());

        Assert.Equal(5, exitCode);
        Assert.Contains("problem: no models are available", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Fails_when_the_service_reports_degraded_health()
    {
        var client = new FakeInferenceClient
        {
            Health = Health(HealthStatus.Degraded),
            Models = new[] { Model("a", 4096) },
        };
        var output = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(null, output, new StringWriter());

        Assert.Equal(5, exitCode);
        Assert.Contains("problem: service health is Degraded", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reports_an_unreachable_service_as_exit_4()
    {
        var client = new FakeInferenceClient
        {
            DiscoveryFailure = new HttpRequestException("connection refused"),
        };
        var error = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(null, new StringWriter(), error);

        Assert.Equal(4, exitCode);
        Assert.Contains("Cannot reach the inference service", error.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Skips_the_budget_check_without_a_brief()
    {
        var client = new FakeInferenceClient
        {
            Health = Health(),
            Models = new[] { Model("a", 4096) },
        };
        var output = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(null, output, new StringWriter());

        Assert.Equal(0, exitCode);
        Assert.Contains("budget: not checked", output.ToString(), StringComparison.Ordinal);
    }

    [Fact]
    public async Task Reports_a_brief_that_asks_for_no_length()
    {
        var briefPath = await WriteBriefAsync(minutes: null);
        try
        {
            var client = new FakeInferenceClient
            {
                Health = Health(),
                Models = new[] { Model("a", 4096) },
            };
            var output = new StringWriter();

            var exitCode = await new DoctorCommand(client, new DraftingOptions())
                .ExecuteAsync(briefPath, output, new StringWriter());

            Assert.Equal(0, exitCode);
            Assert.Contains(
                "budget: none (the brief sets no target length)",
                output.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Checks_only_the_selected_model_and_smokes_it()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(providerId: "test", modelId: "big"),
            SampleData.Delta("Ivy opens the return slot."),
            SampleData.Done(totalTokens: 16))
        {
            Health = Health(),
            Models = new[] { Model("small", 512), Model("big", 4096) },
        };
        var output = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(
                null,
                smoke: true,
                target: new InferenceTarget("test", "big"),
                output,
                new StringWriter());

        Assert.Equal(0, exitCode);
        var report = output.ToString();
        Assert.Contains("selection: provider=test model=big", report, StringComparison.Ordinal);
        Assert.Contains("models: 2 (1 selected)", report, StringComparison.Ordinal);
        Assert.Contains("test:big", report, StringComparison.Ordinal);
        Assert.DoesNotContain("test:small", report, StringComparison.Ordinal);
        Assert.Equal("test", client.LastRequest!.Provider);
        Assert.Equal("big", client.LastRequest.Model);
    }

    [Fact]
    public async Task Fails_when_the_selection_matches_no_model()
    {
        var client = new FakeInferenceClient { Health = Health(), Models = new[] { Model("a", 4096) } };
        var output = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(
                null,
                smoke: false,
                target: new InferenceTarget("test", "missing"),
                output,
                new StringWriter());

        Assert.Equal(5, exitCode);
        Assert.Contains(
            "problem: no model matches provider=test model=missing",
            output.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Smoke_streams_a_tiny_request_and_reports_timings()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("Ivy opens the return slot."),
            SampleData.Done(totalTokens: 16)) { Health = Health(), Models = new[] { Model("a", 4096) } };
        var output = new StringWriter();
        var error = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(null, smoke: true, output, error);

        Assert.Equal(0, exitCode);
        var report = output.ToString();
        Assert.Contains("brief: The Late Return", report, StringComparison.Ordinal);
        Assert.Contains(
            "smoke: ok provider=mock model=mock-7b finish=Stop tokens=16",
            report,
            StringComparison.Ordinal);
        Assert.Contains("smoke: load=", report, StringComparison.Ordinal);
        Assert.Contains("first-token=", report, StringComparison.Ordinal);
        Assert.Contains("total=", report, StringComparison.Ordinal);
        Assert.Contains("doctor: ok", report, StringComparison.Ordinal);
        Assert.Equal(DoctorCommand.SmokeMaxTokens, client.LastRequest!.Parameters.MaxTokens);
        Assert.NotEmpty(client.LastRequest.Messages);
        Assert.Equal(string.Empty, error.ToString());
    }

    [Fact]
    public async Task Smoke_fails_without_token_usage()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Delta("Ivy opens the return slot."),
            SampleData.Done() with { Usage = null }) { Health = Health(), Models = new[] { Model("a", 4096) } };
        var output = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(null, smoke: true, output, new StringWriter());

        Assert.Equal(5, exitCode);
        Assert.Contains(
            "problem: smoke generation failed: the completed frame reported no token usage",
            output.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Smoke_fails_without_a_text_delta()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            SampleData.Done(totalTokens: 16)) { Health = Health(), Models = new[] { Model("a", 4096) } };
        var output = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(null, smoke: true, output, new StringWriter());

        Assert.Equal(5, exitCode);
        Assert.Contains(
            "problem: smoke generation failed: no text delta was streamed",
            output.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Smoke_fails_when_the_stream_reports_an_error()
    {
        var client = new FakeInferenceClient(
            SampleData.Metadata(),
            new InferenceStreamEvent
            {
                Kind = StreamEventKind.Error,
                RequestId = "req_9",
                Error = new ServiceError { Code = "engine_failed", Message = "engine crashed" },
                ContractVersion = "1.0.0",
            }) { Health = Health(), Models = new[] { Model("a", 4096) } };
        var output = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(null, smoke: true, output, new StringWriter());

        Assert.Equal(5, exitCode);
        Assert.Contains(
            "problem: smoke generation failed: engine crashed",
            output.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Smoke_fails_when_the_stream_throws()
    {
        var client = new FakeInferenceClient(
            _ => throw new TimeoutException("stream timed out"))
        { Health = Health(), Models = new[] { Model("a", 4096) } };
        var output = new StringWriter();

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(null, smoke: true, output, new StringWriter());

        Assert.Equal(5, exitCode);
        Assert.Contains(
            "problem: smoke generation failed: stream timed out",
            output.ToString(),
            StringComparison.Ordinal);
    }

    [Fact]
    public async Task Doctor_without_smoke_does_not_generate()
    {
        var client = new FakeInferenceClient { Health = Health(), Models = new[] { Model("a", 4096) } };

        var exitCode = await new DoctorCommand(client, new DraftingOptions())
            .ExecuteAsync(null, new StringWriter(), new StringWriter());

        Assert.Equal(0, exitCode);
        Assert.Null(client.LastRequest);
    }

    private static ServiceHealth Health(HealthStatus status = HealthStatus.Healthy) => new()
    {
        Status = status,
        Service = "inference",
        Version = "1.0",
        ContractVersion = "1.0.0",
    };

    private static ModelDescriptor Model(string id, long? maxOutputTokens) => new()
    {
        ModelId = id,
        ProviderId = "test",
        QualifiedId = $"test:{id}",
        State = ModelState.Loaded,
        Capabilities = new ModelCapabilities(),
        MaxOutputTokens = maxOutputTokens,
    };

    private static async Task<string> WriteBriefAsync(int? minutes)
    {
        var path = Path.Combine(Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        var length = minutes is int value ? $", \"targetMinutes\": {value}" : string.Empty;
        await File.WriteAllTextAsync(
            path,
            $"{{\"title\": \"The Quiet Part\", \"premise\": \"A dispatcher waits.\"{length}}}");
        return path;
    }
}
