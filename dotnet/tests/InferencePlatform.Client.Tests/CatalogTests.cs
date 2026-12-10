using System.Net;
using System.Text.Json;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;

namespace InferencePlatform.Client.Tests;

public sealed class CatalogTests
{
    private const string ProviderJson =
        """
        {
          "providers": [
            {
              "provider_id": "mock",
              "display_name": "Mock Provider",
              "version": "1.0.0-test",
              "transport": "in-process",
              "status": "available",
              "description": "deterministic",
              "capabilities": {
                "values": ["chat", "streaming", "future_capability"],
                "discovers_models": true,
                "reports_hardware": true,
                "manages_model_lifecycle": true,
                "max_concurrency": 2,
                "notes": ["notes are advisory"]
              },
              "health": {
                "status": "healthy",
                "message": "ready",
                "latency_ms": 1.5,
                "checked_at": "2026-01-01T00:00:00+00:00",
                "details": { "models": 1 }
              },
              "resources": {
                "cpu_count": 8,
                "system_memory_total_bytes": 68719476736,
                "system_memory_available_bytes": 34359738368,
                "disk_free_bytes": 1099511627776,
                "accelerators": [
                  {
                    "kind": "gpu",
                    "name": "Test GPU",
                    "device_index": 0,
                    "memory_total_bytes": 8589934592,
                    "memory_available_bytes": 4294967296
                  }
                ],
                "captured_at": "2026-01-01T00:00:00+00:00",
                "notes": ["reported by the provider"]
              },
              "metadata": { "nested": { "k": 1 }, "text": "v" }
            }
          ]
        }
        """;

    [Fact]
    public async Task ListProviders_preserves_open_capabilities_hardware_and_nested_metadata()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(HttpStatusCode.OK, ProviderJson);

        var providers = await client.ListProvidersAsync();

        Assert.Single(handler.Requests);
        Assert.Equal("/v1/providers", handler.Requests[0].RequestUri!.AbsolutePath);

        var provider = Assert.Single(providers);
        Assert.Equal("mock", provider.ProviderId);
        Assert.Equal(ProviderStatus.Available, provider.Status);
        Assert.True(provider.Capabilities.DiscoversModels);
        Assert.Equal(2, provider.Capabilities.MaxConcurrency);
        // Unknown identifiers must survive: a newer provider is not lossy.
        Assert.Contains("future_capability", provider.Capabilities.Values);

        Assert.NotNull(provider.Health);
        Assert.Equal(HealthStatus.Healthy, provider.Health!.Status);
        Assert.Equal(1.5, provider.Health.LatencyMs);

        Assert.NotNull(provider.Resources);
        // 64 GiB does not fit in Int32; the schema publishes int64 for this reason.
        Assert.Equal(68_719_476_736, provider.Resources!.SystemMemoryTotalBytes);
        Assert.Equal(1_099_511_627_776, provider.Resources.DiskFreeBytes);
        var accelerator = Assert.Single(provider.Resources.Accelerators);
        Assert.Equal("gpu", accelerator.Kind);
        Assert.Equal(8_589_934_592, accelerator.MemoryTotalBytes);

        Assert.Equal(1, provider.Metadata["nested"].GetProperty("k").GetInt32());
        Assert.Equal("v", provider.Metadata["text"].GetString());
    }

    [Fact]
    public async Task ListModels_sends_provider_and_refresh_filters()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(HttpStatusCode.OK, """{ "models": [], "count": 0 }""");

        var models = await client.ListModelsAsync("colibri", refresh: true);

        Assert.Empty(models);
        var query = handler.Requests[0].RequestUri!.Query;
        Assert.Contains("provider_id=colibri", query);
        Assert.Contains("refresh=true", query);
    }

    [Fact]
    public async Task GetModel_keeps_64_bit_sizes_and_read_only_qualified_id()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.OK,
            """
            {
              "model_id": "org/model",
              "provider_id": "colibri",
              "qualified_id": "colibri:org/model",
              "state": "not_loaded",
              "context_window": 32768,
              "parameter_count": 30000000000,
              "size_bytes": 17000000000,
              "memory_requirement_bytes": 19000000000,
              "capabilities": {
                "values": ["text_generation", "chat"],
                "input_modalities": ["text"],
                "output_modalities": ["text"],
                "notes": []
              }
            }
            """);

        var model = await client.GetModelAsync("org/model", providerId: "colibri");

        Assert.Equal("colibri:org/model", model.QualifiedId);
        Assert.Equal(ModelState.NotLoaded, model.State);
        Assert.Equal(30_000_000_000, model.ParameterCount);
        Assert.Equal(17_000_000_000, model.SizeBytes);
        Assert.Equal(19_000_000_000, model.MemoryRequirementBytes);

        var uri = handler.Requests[0].RequestUri!;
        // The service route accepts a slash in a model id, so it must be escaped
        // as one path segment rather than split into two.
        Assert.Contains("org%2Fmodel", uri.AbsolutePath);
        Assert.Contains("provider=colibri", uri.Query);
    }

    [Fact]
    public async Task Capabilities_preserve_identifiers_this_client_does_not_know()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.OK,
            """
            {
              "capabilities": ["chat", "quantum_entanglement"],
              "providers": [
                {
                  "provider_id": "mock",
                  "capabilities": { "values": ["chat"], "max_concurrency": 1 },
                  "model_count": 1
                }
              ],
              "models": [
                {
                  "provider_id": "mock",
                  "model_id": "mock-7b",
                  "capabilities": { "values": ["chat", "quantum_entanglement"] }
                }
              ]
            }
            """);

        var report = await client.GetCapabilitiesAsync();

        Assert.Equal(new[] { "chat", "quantum_entanglement" }, report.Capabilities);
        Assert.Equal(1, Assert.Single(report.Providers).ModelCount);
        Assert.Contains("quantum_entanglement", Assert.Single(report.Models).Capabilities.Values);
    }

    [Fact]
    public async Task Capabilities_explain_a_missing_media_engine()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.OK,
            """
            {
              "capabilities": [],
              "media_engines": [
                { "engine_id": "fake-image", "available": true },
                {
                  "engine_id": "ace-step",
                  "available": false,
                  "reason": "the 'diffusers' package is not installed"
                }
              ]
            }
            """);

        var report = await client.GetCapabilitiesAsync();

        Assert.Equal(2, report.MediaEngines.Count);
        Assert.True(report.MediaEngines[0].Available);
        Assert.Null(report.MediaEngines[0].Reason);
        var missing = Assert.Single(report.MediaEngines, engine => !engine.Available);
        Assert.Equal("ace-step", missing.EngineId);
        Assert.Equal("the 'diffusers' package is not installed", missing.Reason);
    }

    [Fact]
    public async Task Capabilities_reject_a_media_engine_without_an_available_flag()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.OK,
            """
            {
              "capabilities": [],
              "media_engines": [ { "engine_id": "ace-step" } ]
            }
            """);

        var error = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.GetCapabilitiesAsync());

        Assert.Contains("'available'", error.Message);
    }

    [Fact]
    public async Task Health_returns_the_diagnostic_body_of_a_503_instead_of_throwing()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.ServiceUnavailable,
            """
            {
              "status": "unhealthy",
              "service": "python-inference",
              "version": "0.1.0",
              "contract_version": "1.0.0",
              "providers": [],
              "details": { "provider_count": 0 }
            }
            """);

        var health = await client.GetHealthAsync();

        Assert.Equal(HealthStatus.Unhealthy, health.Status);
        Assert.Equal("python-inference", health.Service);
        Assert.Equal(InferenceContract.Version, health.ContractVersion);
        Assert.Equal(0, health.Details["provider_count"].GetInt32());
    }

    [Fact]
    public async Task GetProvider_and_provider_models_use_the_expected_routes()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.OK,
            """{ "provider_id": "mock", "display_name": "Mock", "status": "available" }""");
        handler.Json(HttpStatusCode.OK, """{ "models": [], "count": 0 }""");

        var provider = await client.GetProviderAsync("mock");
        var models = await client.ListProviderModelsAsync("mock", refresh: true);

        Assert.Equal("mock", provider.ProviderId);
        Assert.Empty(models);
        Assert.Equal("/v1/providers/mock", handler.Requests[0].RequestUri!.AbsolutePath);
        Assert.Equal("/v1/providers/mock/models", handler.Requests[1].RequestUri!.AbsolutePath);
        Assert.Contains("refresh=true", handler.Requests[1].RequestUri!.Query);
    }

    [Fact]
    public void Metadata_values_are_not_stringified()
    {
        using var document = JsonDocument.Parse("""{ "nested": { "k": 1 }, "list": [1, 2] }""");
        var nested = document.RootElement.GetProperty("nested");
        Assert.Equal(JsonValueKind.Object, nested.ValueKind);
        Assert.Equal(1, nested.GetProperty("k").GetInt32());
    }
}
