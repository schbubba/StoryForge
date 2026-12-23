using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using InferencePlatform.Generated.Models;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Settings;

namespace StoryForge.Tests;

/// <summary>Provider settings routes, driven by a stub runtime over a stub transport.</summary>
public sealed class ProviderSettingsApiTests
{
    [Fact]
    public async Task Host_lists_provider_state_and_model_counts_without_a_key()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            var body = await client.GetStringAsync("/api/settings/providers");
            using var document = JsonDocument.Parse(body);
            var providers = document.RootElement
                .GetProperty("providers")
                .EnumerateArray()
                .ToArray();

            Assert.Equal(2, providers.Length);
            Assert.Equal("cloud-fake", providers[0].GetProperty("providerId").GetString());
            Assert.False(providers[0].GetProperty("enabled").GetBoolean());
            Assert.False(providers[0].GetProperty("verified").GetBoolean());
            Assert.Equal(0, providers[0].GetProperty("modelCount").GetInt32());
            Assert.True(providers[0].GetProperty("apiKeySet").GetBoolean());
            Assert.Equal("environment", providers[0].GetProperty("apiKeySource").GetString());
            Assert.True(providers[0].GetProperty("restartRequired").GetBoolean());
            Assert.Equal(JsonValueKind.Null, providers[0].GetProperty("warning").ValueKind);
            Assert.Equal("local-fake", providers[1].GetProperty("providerId").GetString());
            Assert.True(providers[1].GetProperty("enabled").GetBoolean());
            Assert.True(providers[1].GetProperty("verified").GetBoolean());
            Assert.Equal(2, providers[1].GetProperty("modelCount").GetInt32());
            Assert.True(providers[1].GetProperty("apiKeySet").GetBoolean());
            Assert.Equal("managed", providers[1].GetProperty("apiKeySource").GetString());
            Assert.False(providers[1].GetProperty("restartRequired").GetBoolean());
            Assert.Equal(
                "A managed credential is in use; the environment credential is ignored.",
                providers[1].GetProperty("warning").GetString());
            Assert.DoesNotContain("sk-test-secret", body, StringComparison.Ordinal);
            Assert.DoesNotContain(data, body, StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_verifies_a_known_provider_and_refuses_an_unknown_one()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var verified = await client.PostAsJsonAsync(
                "/api/settings/providers/local-fake/verify",
                new { });
            Assert.Equal(HttpStatusCode.OK, verified.StatusCode);
            var body = await verified.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(body);
            Assert.Equal(
                "local-fake",
                document.RootElement.GetProperty("providerId").GetString());
            Assert.Equal(
                "http://127.0.0.1:8081/v1/models",
                document.RootElement.GetProperty("baseUrl").GetString());
            Assert.Equal(200, document.RootElement.GetProperty("statusCode").GetInt32());
            Assert.DoesNotContain("sk-test-secret", body, StringComparison.Ordinal);

            using var unknown = await client.PostAsJsonAsync(
                "/api/settings/providers/missing/verify",
                new { });
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            Assert.DoesNotContain(
                runtime.Requests,
                request => request.Path.Contains("missing", StringComparison.Ordinal));
            var audit = await AuditEventsAsync(client, "provider.verified");
            Assert.DoesNotContain("sk-test-secret", audit, StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_propagates_host_actor_as_delegated_metadata_to_runtime_admin()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var verified = await client.PostAsJsonAsync(
                "/api/settings/providers/local-fake/verify",
                new { });
            Assert.Equal(HttpStatusCode.OK, verified.StatusCode);

            var request = Assert.Single(
                runtime.Requests,
                item => item.Path == "/v1/admin/integrations/local-fake/verify");
            Assert.False(string.IsNullOrWhiteSpace(request.DelegatedActor));
            var padded = request.DelegatedActor!
                .Replace('-', '+')
                .Replace('_', '/');
            padded += new string('=', (4 - padded.Length % 4) % 4);
            using var delegated = JsonDocument.Parse(
                Encoding.UTF8.GetString(Convert.FromBase64String(padded)));
            Assert.Equal("human", delegated.RootElement.GetProperty("type").GetString());
            Assert.Equal(
                "user_local_owner",
                delegated.RootElement.GetProperty("id").GetString());
            Assert.Equal(
                "Local owner",
                delegated.RootElement.GetProperty("name").GetString());
            Assert.DoesNotContain(
                "sk-test-secret",
                request.DelegatedActor,
                StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_verifies_without_a_body_and_refuses_invalid_json()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var bodyless = await client.PostAsync(
                "/api/settings/providers/local-fake/verify",
                null);
            Assert.Equal(HttpStatusCode.OK, bodyless.StatusCode);

            using var empty = await client.PostAsync(
                "/api/settings/providers/local-fake/verify",
                new StringContent(string.Empty, Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.OK, empty.StatusCode);

            using var invalid = await client.PostAsync(
                "/api/settings/providers/local-fake/verify",
                new StringContent("not json", Encoding.UTF8, "application/json"));
            Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

            using var notJson = await client.PostAsync(
                "/api/settings/providers/local-fake/verify",
                new StringContent("{}", Encoding.UTF8, "text/plain"));
            Assert.Equal(HttpStatusCode.BadRequest, notJson.StatusCode);

            Assert.Equal(
                2,
                runtime.Requests.Count(
                    request => request.Path.Contains("/verify", StringComparison.Ordinal)));
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_reports_a_refused_enable_as_a_bad_request()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime { RefuseEnable = true };
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var response = await client.PatchAsJsonAsync(
                "/api/settings/providers/cloud-fake",
                new { enabled = true });

            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            Assert.Contains(
                "verification",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_enables_a_provider_and_refuses_an_invalid_change()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var enabled = await client.PatchAsJsonAsync(
                "/api/settings/providers/cloud-fake",
                new { enabled = true });
            Assert.Equal(HttpStatusCode.OK, enabled.StatusCode);
            var body = await enabled.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(body);
            Assert.True(document.RootElement.GetProperty("enabled").GetBoolean());
            Assert.DoesNotContain("sk-test-secret", body, StringComparison.Ordinal);

            var update = Assert.Single(
                runtime.Requests,
                request => request.Method == HttpMethod.Put);
            Assert.Contains(
                "\"cloud-fake\":true",
                update.Body,
                StringComparison.Ordinal);
            // The runtime replaces a submitted map whole, so the sibling's
            // enable flag must travel in the same body or it would be cleared.
            Assert.Contains(
                "\"local-fake\":true",
                update.Body,
                StringComparison.Ordinal);
            // An enable must not re-submit the endpoint map: the runtime's
            // verification gate reads every enabled provider in it.
            Assert.DoesNotContain(
                "integration_endpoints",
                update.Body,
                StringComparison.Ordinal);

            var listed = await client.GetStringAsync("/api/settings/providers");
            using var after = JsonDocument.Parse(listed);
            var local = after.RootElement
                .GetProperty("providers")
                .EnumerateArray()
                .Single(entry => entry.GetProperty("providerId").GetString() == "local-fake");
            Assert.True(local.GetProperty("enabled").GetBoolean());
            Assert.Equal("managed", local.GetProperty("apiKeySource").GetString());
            Assert.Equal(
                "A managed credential is in use; the environment credential is ignored.",
                local.GetProperty("warning").GetString());

            using var empty = await client.PatchAsJsonAsync(
                "/api/settings/providers/cloud-fake",
                new { });
            Assert.Equal(HttpStatusCode.BadRequest, empty.StatusCode);

            using var bodyless = await client.PatchAsync(
                "/api/settings/providers/cloud-fake",
                null);
            Assert.Equal(HttpStatusCode.BadRequest, bodyless.StatusCode);

            using var unknownField = await client.PatchAsJsonAsync(
                "/api/settings/providers/cloud-fake",
                new { enabled = true, apiKey = "sk-test-secret" });
            Assert.Equal(HttpStatusCode.BadRequest, unknownField.StatusCode);

            using var unknown = await client.PatchAsJsonAsync(
                "/api/settings/providers/missing",
                new { enabled = true });
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

            using var badUrl = await client.PostAsJsonAsync(
                "/api/settings/providers/local-fake/verify",
                new { baseUrl = "not a url" });
            Assert.Equal(HttpStatusCode.BadRequest, badUrl.StatusCode);
            await AuditEventsAsync(client, "provider.updated");
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_reports_a_moved_endpoint_as_unverified()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var moved = await client.PatchAsJsonAsync(
                "/api/settings/providers/local-fake",
                new { baseUrl = "http://127.0.0.1:9090" });
            Assert.Equal(HttpStatusCode.OK, moved.StatusCode);
            using var document = JsonDocument.Parse(
                await moved.Content.ReadAsStringAsync());
            Assert.False(document.RootElement.GetProperty("verified").GetBoolean());

            var update = Assert.Single(
                runtime.Requests,
                request => request.Method == HttpMethod.Put);
            Assert.Contains(
                "\"cloud-fake\":\"http://127.0.0.1:8082\"",
                update.Body,
                StringComparison.Ordinal);
            Assert.DoesNotContain(
                "\"providers\"",
                update.Body,
                StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_reports_a_slow_runtime_as_a_gateway_timeout()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime { Delay = TimeSpan.FromSeconds(2) };
        try
        {
            await using var server = await StartAsync(
                data,
                runtime,
                TimeSpan.FromMilliseconds(50));
            using var client = server.CreateClient();

            using var response = await client.GetAsync("/api/settings/providers");
            Assert.Equal(HttpStatusCode.GatewayTimeout, response.StatusCode);
            Assert.Contains(
                "did not answer",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_reports_a_missing_admin_scope_as_forbidden()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime { ConfigStatus = HttpStatusCode.Forbidden };
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var response = await client.GetAsync("/api/settings/providers");
            Assert.Equal(HttpStatusCode.Forbidden, response.StatusCode);
            Assert.Contains(
                "admin scope",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_reports_an_unreachable_runtime_as_a_bad_gateway()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime { Unreachable = true };
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var response = await client.GetAsync("/api/settings/providers");
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.Contains("could not be reached", body, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-test-secret", body, StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_reports_a_config_without_integrations_as_a_bad_gateway()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime { OmitIntegrations = true };
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var response = await client.GetAsync("/api/settings/providers");
            Assert.Equal(HttpStatusCode.BadGateway, response.StatusCode);
            Assert.Contains(
                "does not understand",
                await response.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public void Provider_patch_names_only_maps_the_runtime_config_declares()
    {
        var patch = new ProviderConfigPatch
        {
            Providers = new RuntimeConfig_providers(),
            IntegrationEndpoints = new RuntimeConfig_integration_endpoints(),
        };
        patch.Providers.AdditionalData["local-fake"] = true;
        patch.IntegrationEndpoints.AdditionalData["local-fake"] = "http://127.0.0.1:8081";

        var written = patch.GetFieldDeserializers().Keys.ToArray();
        Assert.Equal(
            ["integration_endpoints", "providers"],
            written.OrderBy(name => name, StringComparer.Ordinal).ToArray());

        // The patch names its maps by hand, so a rename in the contract must
        // fail here: every key it writes is a field the generated model declares.
        var declared = new RuntimeConfig()
            .GetFieldDeserializers()
            .Keys
            .ToHashSet(StringComparer.Ordinal);
        Assert.All(written, name => Assert.Contains(name, declared));
    }

    [Fact]
    public async Task Host_lists_provider_models_and_refuses_a_disabled_provider()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            var body = await client.GetStringAsync("/api/settings/providers/local-fake/models");
            using var document = JsonDocument.Parse(body);
            Assert.Equal(
                "local-fake",
                document.RootElement.GetProperty("providerId").GetString());
            var models = document.RootElement
                .GetProperty("models")
                .EnumerateArray()
                .ToArray();
            Assert.Equal(2, models.Length);
            Assert.Equal("llama", models[0].GetProperty("modelId").GetString());
            Assert.Equal("loaded", models[0].GetProperty("state").GetString());
            var capabilities = models[0]
                .GetProperty("capabilities")
                .EnumerateArray()
                .ToArray();
            Assert.Single(capabilities);
            Assert.Equal("chat", capabilities[0].GetString());

            using var disabled = await client.GetAsync(
                "/api/settings/providers/cloud-fake/models");
            Assert.Equal(HttpStatusCode.Conflict, disabled.StatusCode);

            using var unknown = await client.GetAsync(
                "/api/settings/providers/missing/models");
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_loads_and_unloads_a_model_and_refuses_a_second_load()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            using var loaded = await client.PostAsync(
                "/api/settings/providers/local-fake/models/qwen/load",
                null);
            Assert.Equal(HttpStatusCode.OK, loaded.StatusCode);
            using var loadedBody = JsonDocument.Parse(
                await loaded.Content.ReadAsStringAsync());
            Assert.Equal("qwen", loadedBody.RootElement.GetProperty("modelId").GetString());
            Assert.Equal("loaded", loadedBody.RootElement.GetProperty("state").GetString());

            using var second = await client.PostAsync(
                "/api/settings/providers/local-fake/models/qwen/load",
                null);
            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);

            using var already = await client.PostAsync(
                "/api/settings/providers/local-fake/models/llama/load",
                null);
            Assert.Equal(HttpStatusCode.Conflict, already.StatusCode);

            using var unknown = await client.PostAsync(
                "/api/settings/providers/local-fake/models/missing/load",
                null);
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);

            using var unloaded = await client.PostAsync(
                "/api/settings/providers/local-fake/models/qwen/unload",
                null);
            Assert.Equal(HttpStatusCode.OK, unloaded.StatusCode);
            using var unloadedBody = JsonDocument.Parse(
                await unloaded.Content.ReadAsStringAsync());
            Assert.Equal(
                "not_loaded",
                unloadedBody.RootElement.GetProperty("state").GetString());

            var unload = Assert.Single(
                runtime.Requests,
                request => request.Path.EndsWith("/unload", StringComparison.Ordinal));
            Assert.Equal(HttpMethod.Post, unload.Method);
            await AuditEventsAsync(
                client,
                "provider.model.loaded",
                "provider.model.unloaded");
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_lists_every_runtime_model()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();

            var body = await client.GetStringAsync("/api/settings/models");
            using var document = JsonDocument.Parse(body);
            var models = document.RootElement
                .GetProperty("models")
                .EnumerateArray()
                .ToArray();

            Assert.Equal(2, models.Length);
            Assert.Contains(
                models,
                model => model.GetProperty("providerId").GetString() == "local-fake");
            Assert.Contains(
                models,
                model => model.GetProperty("modelId").GetString() == "qwen");
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_forwards_only_the_credential_field_and_never_echoes_it()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();
            const string secret = "sk-rotated-only-secret";

            using var setResponse = await client.PutAsJsonAsync(
                "/api/settings/providers/local-fake/credential",
                new { apiKey = secret });
            var setBody = await setResponse.Content.ReadAsStringAsync();
            Assert.True(setResponse.StatusCode == HttpStatusCode.OK, setBody);
            Assert.DoesNotContain(secret, setBody, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-test-secret", setBody, StringComparison.Ordinal);
            using var setDocument = JsonDocument.Parse(setBody);
            Assert.Equal(
                "local-fake",
                setDocument.RootElement.GetProperty("providerId").GetString());
            Assert.True(setDocument.RootElement.GetProperty("apiKeySet").GetBoolean());
            Assert.Equal(
                "managed",
                setDocument.RootElement.GetProperty("apiKeySource").GetString());
            Assert.False(
                setDocument.RootElement.GetProperty("restartRequired").GetBoolean());

            var setRequest = Assert.Single(
                runtime.Requests,
                request => request.Method == HttpMethod.Put
                    && request.Path.EndsWith("/credential", StringComparison.Ordinal));
            using (var sent = JsonDocument.Parse(setRequest.Body))
            {
                var property = Assert.Single(sent.RootElement.EnumerateObject());
                Assert.Equal("api_key", property.Name);
                Assert.Equal(secret, property.Value.GetString());
            }

            using var removeResponse = await client.PutAsJsonAsync(
                "/api/settings/providers/local-fake/credential",
                new { apiKey = (string?)null });
            Assert.Equal(HttpStatusCode.OK, removeResponse.StatusCode);
            var removeBody = await removeResponse.Content.ReadAsStringAsync();
            Assert.DoesNotContain(secret, removeBody, StringComparison.Ordinal);
            using var removeDocument = JsonDocument.Parse(removeBody);
            Assert.False(removeDocument.RootElement.GetProperty("apiKeySet").GetBoolean());
            Assert.Equal(
                "unset",
                removeDocument.RootElement.GetProperty("apiKeySource").GetString());

            var removeRequest = runtime.Requests.Last(
                request => request.Method == HttpMethod.Put
                    && request.Path.EndsWith("/credential", StringComparison.Ordinal));
            using (var sent = JsonDocument.Parse(removeRequest.Body))
            {
                var property = Assert.Single(sent.RootElement.EnumerateObject());
                Assert.Equal("api_key", property.Name);
                Assert.Equal(JsonValueKind.Null, property.Value.ValueKind);
            }
            var audit = await AuditEventsAsync(client, "provider.credential.updated");
            Assert.DoesNotContain(secret, audit, StringComparison.Ordinal);
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_refuses_invalid_credentials_without_forwarding_them()
    {
        var data = TemporaryDirectory();
        var runtime = new StubRuntime();
        try
        {
            await using var server = await StartAsync(data, runtime);
            using var client = server.CreateClient();
            const string secret = "sk-must-not-echo";

            using var unknown = await client.PutAsJsonAsync(
                "/api/settings/providers/local-fake/credential",
                new { apiKey = secret, extra = true });
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
            Assert.DoesNotContain(
                secret,
                await unknown.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            using var blank = await client.PutAsJsonAsync(
                "/api/settings/providers/local-fake/credential",
                new { apiKey = "   " });
            Assert.Equal(HttpStatusCode.BadRequest, blank.StatusCode);

            using var missing = await client.PutAsJsonAsync(
                "/api/settings/providers/local-fake/credential",
                new { });
            Assert.Equal(HttpStatusCode.BadRequest, missing.StatusCode);

            using var wrongType = await client.PutAsJsonAsync(
                "/api/settings/providers/local-fake/credential",
                new { apiKey = 42 });
            Assert.Equal(HttpStatusCode.BadRequest, wrongType.StatusCode);

            using var bodyless = await client.PutAsync(
                "/api/settings/providers/local-fake/credential",
                null);
            Assert.Equal(HttpStatusCode.BadRequest, bodyless.StatusCode);

            using var notJson = await client.PutAsync(
                "/api/settings/providers/local-fake/credential",
                new StringContent("{}", Encoding.UTF8, "text/plain"));
            Assert.Equal(HttpStatusCode.BadRequest, notJson.StatusCode);

            using var unknownProvider = await client.PutAsJsonAsync(
                "/api/settings/providers/missing/credential",
                new { apiKey = "sk-unknown-provider" });
            Assert.Equal(HttpStatusCode.NotFound, unknownProvider.StatusCode);

            Assert.DoesNotContain(
                runtime.Requests,
                request => request.Method == HttpMethod.Put
                    && request.Path.EndsWith("/credential", StringComparison.Ordinal));
        }
        finally
        {
            runtime.Dispose();
            Delete(data);
        }
    }

    [Fact]
    public void Runtime_contract_has_the_field_names_the_client_reads()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepositoryRoot(), "openapi.json")));
        var schemas = document.RootElement
            .GetProperty("components")
            .GetProperty("schemas");

        AssertProperties(
            schemas,
            "IntegrationConfigView",
            "definition_id",
            "enabled",
            "verified",
            "api_key_source",
            "restart_required",
            "warning");
        AssertProperties(
            schemas,
            "IntegrationCredentialUpdateRequest",
            "api_key");
        AssertProperties(
            schemas,
            "IntegrationCredentialStatusResponse",
            "api_key_set",
            "api_key_source",
            "restart_required",
            "warning");
        AssertProperties(
            schemas,
            "IntegrationVerificationResponse",
            "definition_id",
            "base_url",
            "health_method",
            "health_path",
            "status_code",
            "latency_ms",
            "verified_at");
        AssertProperties(schemas, "ProviderCapabilityEntry", "provider_id", "model_count");
        AssertProperties(schemas, "RuntimeConfig", "providers", "integration_endpoints");
        AssertProperties(
            schemas,
            "MediaIntegrationConfigView",
            "definition_id",
            "api_key_set",
            "api_key_source",
            "restart_required",
            "warning");
        AssertProperties(
            schemas,
            "RuntimeConfigResponse",
            "integrations",
            "media_integrations");
    }

    private static void AssertProperties(
        JsonElement schemas,
        string schema,
        params string[] names)
    {
        Assert.True(schemas.TryGetProperty(schema, out var value), schema);
        var properties = value.GetProperty("properties");
        foreach (var name in names)
        {
            Assert.True(properties.TryGetProperty(name, out _), $"{schema}.{name}");
        }
    }

    private static async Task<string> AuditEventsAsync(
        HttpClient client,
        params string[] expectedEventTypes)
    {
        using var response = await client.GetAsync("/api/audit/events?limit=200");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var text = await response.Content.ReadAsStringAsync();
        using var document = JsonDocument.Parse(text);
        var types = document.RootElement.GetProperty("items")
            .EnumerateArray()
            .Select(item => item.GetProperty("eventType").GetString()!)
            .ToHashSet(StringComparer.Ordinal);
        foreach (var expected in expectedEventTypes)
        {
            Assert.Contains(expected, types);
        }
        return text;
    }

    private static async Task<WebServerHandle> StartAsync(
        string data,
        StubRuntime runtime,
        TimeSpan? providerTimeout = null)
    {
        var http = new HttpClient(runtime)
        {
            BaseAddress = new Uri("http://runtime.test"),
        };
        // Serve a UI build, as the shipped host does, so an unmatched API path
        // takes the same fallback route here as in production.
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        File.WriteAllText(Path.Combine(ui, "index.html"), "<!doctype html><title>test</title>");
        return await new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = WorkflowsDirectory(),
            DataDirectory = data,
            UiDirectory = ui,
            RuntimeHttpClient = http,
            ProviderTimeout = providerTimeout,
        });
    }

    private static string WorkflowsDirectory() =>
        Path.Combine(RepositoryRoot(), "workflows");

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-providers-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    /// <summary>A runtime stand-in that replaces the free-form maps whole, as the runtime does.</summary>
    private sealed class StubRuntime : HttpMessageHandler
    {
        private readonly Dictionary<string, bool> _providers = new(StringComparer.Ordinal)
        {
            ["local-fake"] = true,
        };

        private readonly Dictionary<string, string> _endpoints = new(StringComparer.Ordinal)
        {
            ["local-fake"] = "http://127.0.0.1:8081",
            ["cloud-fake"] = "http://127.0.0.1:8082",
        };

        private readonly Dictionary<string, bool> _verified = new(StringComparer.Ordinal)
        {
            ["local-fake"] = true,
            ["cloud-fake"] = false,
        };

        private readonly Dictionary<string, string> _modelStates = new(StringComparer.Ordinal)
        {
            ["local-fake/llama"] = "loaded",
            ["local-fake/qwen"] = "not_loaded",
        };

        public sealed record CapturedRequest(
            HttpMethod Method,
            string Path,
            string Body,
            string? DelegatedActor,
            string? Authorization);

        public List<CapturedRequest> Requests { get; } = [];

        public bool Unreachable { get; init; }

        public TimeSpan Delay { get; init; }

        public HttpStatusCode ConfigStatus { get; init; } = HttpStatusCode.OK;

        public bool RefuseEnable { get; init; }

        public bool OmitIntegrations { get; init; }

        public string ConfigBody()
        {
            var config = new Dictionary<string, object>
            {
                ["providers"] = _providers,
                ["integration_endpoints"] = _endpoints,
            };
            if (OmitIntegrations)
            {
                return JsonSerializer.Serialize(new { config });
            }

            return JsonSerializer.Serialize(new
            {
                config,
                integrations = new object[]
                {
                    new
                    {
                        definition_id = "cloud-fake",
                        enabled = _providers.GetValueOrDefault("cloud-fake"),
                        verified = _verified.GetValueOrDefault("cloud-fake"),
                        api_key_set = true,
                        api_key_source = "environment",
                        restart_required = true,
                        warning = (string?)null,
                        api_key = "sk-test-secret",
                        base_url = "http://127.0.0.1:8082",
                    },
                    new
                    {
                        definition_id = "local-fake",
                        enabled = true,
                        verified = _verified.GetValueOrDefault("local-fake"),
                        api_key_set = true,
                        api_key_source = "managed",
                        restart_required = false,
                        warning = "A managed credential is in use; the environment credential is ignored.",
                        base_url = "http://127.0.0.1:8081",
                    },
                },
            });
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var body = request.Content is null
                ? string.Empty
                : await request.Content.ReadAsStringAsync(cancellationToken);
            var delegated = request.Headers.TryGetValues(
                "X-StoryForge-Delegated-Actor",
                out var delegatedValues)
                ? delegatedValues.FirstOrDefault()
                : null;
            Requests.Add(new CapturedRequest(
                request.Method,
                request.RequestUri!.AbsolutePath,
                body,
                delegated,
                request.Headers.Authorization?.ToString()));

            if (Unreachable)
            {
                throw new HttpRequestException("The runtime refused the connection.");
            }

            if (Delay > TimeSpan.Zero)
            {
                await Task.Delay(Delay, cancellationToken);
            }

            if (request.Method == HttpMethod.Get
                && request.RequestUri.AbsolutePath == "/v1/admin/config")
            {
                if (ConfigStatus != HttpStatusCode.OK)
                {
                    return Error(
                        ConfigStatus,
                        "The host token has no admin scope.");
                }

                return Json(ConfigBody());
            }

            if (request.Method == HttpMethod.Get
                && request.RequestUri.AbsolutePath == "/v1/capabilities")
            {
                return Json("""
                    {
                      "capabilities": [],
                      "providers": [
                        { "provider_id": "local-fake", "model_count": 2 },
                        { "provider_id": "cloud-fake", "model_count": 0 }
                      ],
                      "models": [],
                      "media_engines": []
                    }
                    """);
            }

            if (request.Method == HttpMethod.Put
                && request.RequestUri.AbsolutePath == "/v1/admin/config")
            {
                if (RefuseEnable)
                {
                    return Error(
                        HttpStatusCode.BadRequest,
                        "Integration 'cloud-fake' has not passed endpoint verification; "
                        + "test the connection before enabling it");
                }

                // The runtime replaces a free-form map; it does not merge it.
                using var document = JsonDocument.Parse(body);
                if (document.RootElement.TryGetProperty("providers", out var providers))
                {
                    _providers.Clear();
                    foreach (var entry in providers.EnumerateObject())
                    {
                        _providers[entry.Name] = entry.Value.ValueKind == JsonValueKind.True;
                    }
                }

                if (document.RootElement.TryGetProperty(
                        "integration_endpoints",
                        out var endpoints))
                {
                    var before = new Dictionary<string, string>(
                        _endpoints,
                        StringComparer.Ordinal);
                    _endpoints.Clear();
                    foreach (var entry in endpoints.EnumerateObject())
                    {
                        if (entry.Value.GetString() is { } value)
                        {
                            _endpoints[entry.Name] = value;
                        }
                    }

                    // A moved endpoint no longer matches its verification record.
                    foreach (var entry in _endpoints)
                    {
                        if (!before.TryGetValue(entry.Key, out var previous)
                            || previous != entry.Value)
                        {
                            _verified[entry.Key] = false;
                        }
                    }
                }

                return Json("""{"restart_required":true,"updated_at":"2026-12-14T18:00:00Z"}""");
            }

            if (request.Method == HttpMethod.Put
                && request.RequestUri.AbsolutePath
                    == "/v1/admin/integrations/local-fake/credential")
            {
                using var document = JsonDocument.Parse(body);
                var key = document.RootElement.GetProperty("api_key");
                if (key.ValueKind == JsonValueKind.Null)
                {
                    return Json("""
                        {
                          "api_key_set": false,
                          "api_key_source": "unset",
                          "restart_required": false,
                          "warning": null
                        }
                        """);
                }

                return Json("""
                    {
                      "api_key_set": true,
                      "api_key_source": "managed",
                      "restart_required": false,
                      "warning": "A managed credential is in use; the environment credential is ignored."
                    }
                    """);
            }

            if (request.Method == HttpMethod.Post
                && request.RequestUri.AbsolutePath
                    == "/v1/admin/integrations/local-fake/verify")
            {
                return Json("""
                    {
                      "definition_id": "local-fake",
                      "base_url": "http://127.0.0.1:8081/v1/models",
                      "health_method": "GET",
                      "health_path": "/v1/models",
                      "status_code": 200,
                      "latency_ms": 12.5,
                      "verified_at": "2026-12-14T18:00:00Z"
                    }
                    """);
            }

            if (request.Method == HttpMethod.Get
                && request.RequestUri.AbsolutePath == "/v1/models")
            {
                return Json(ModelsBody(provider: null));
            }

            if (request.Method == HttpMethod.Get
                && request.RequestUri.AbsolutePath.StartsWith(
                    "/v1/providers/",
                    StringComparison.Ordinal)
                && request.RequestUri.AbsolutePath.EndsWith(
                    "/models",
                    StringComparison.Ordinal))
            {
                return Json(ModelsBody(ProviderOf(request.RequestUri.AbsolutePath)));
            }

            if (request.Method == HttpMethod.Post
                && request.RequestUri.AbsolutePath.EndsWith(
                    "/load",
                    StringComparison.Ordinal))
            {
                var parts = request.RequestUri.AbsolutePath.Split('/');
                var key = $"{parts[3]}/{parts[5]}";
                if (!_modelStates.ContainsKey(key))
                {
                    return Error(HttpStatusCode.NotFound, "No such model.");
                }

                _modelStates[key] = "loaded";
                return Json(ModelBody(parts[3], parts[5]));
            }

            if (request.Method == HttpMethod.Post
                && request.RequestUri.AbsolutePath.EndsWith(
                    "/unload",
                    StringComparison.Ordinal))
            {
                var parts = request.RequestUri.AbsolutePath.Split('/');
                var key = $"{parts[3]}/{parts[5]}";
                if (!_modelStates.ContainsKey(key))
                {
                    return Error(HttpStatusCode.NotFound, "No such model.");
                }

                _modelStates[key] = "not_loaded";
                return new HttpResponseMessage(HttpStatusCode.NoContent);
            }

            return Error(HttpStatusCode.NotFound, "No such route.");
        }

        private static string ProviderOf(string path) => path.Split('/')[3];

        private string ModelsBody(string? provider)
        {
            var models = _modelStates
                .Where(entry => provider is null
                    || entry.Key.StartsWith($"{provider}/", StringComparison.Ordinal))
                .Select(entry =>
                {
                    var parts = entry.Key.Split('/');
                    return Model(parts[0], parts[1], entry.Value);
                })
                .ToArray();
            return JsonSerializer.Serialize(new { count = models.Length, models });
        }

        private static string ModelBody(string provider, string model) =>
            JsonSerializer.Serialize(Model(provider, model, "loaded"));

        private static object Model(string provider, string model, string state) => new
        {
            provider_id = provider,
            model_id = model,
            state,
            capabilities = new { values = new[] { "chat" } },
        };

        private static HttpResponseMessage Json(string body) =>
            new(HttpStatusCode.OK)
            {
                Content = new StringContent(body, Encoding.UTF8, "application/json"),
            };

        private static HttpResponseMessage Error(HttpStatusCode status, string message) =>
            new(status)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(new
                    {
                        error = new { code = "refused", message },
                    }),
                    Encoding.UTF8,
                    "application/json"),
            };
    }
}
