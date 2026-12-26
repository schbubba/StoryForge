using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Web;
using StoryForge.App.Web.Operations;
using StoryForge.App.Web.Settings;
using StoryForge.Core.Organizations;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.Tests;

/// <summary>
/// Host and runtime-boundary tests for Operations integration secrets stored
/// in the managed runtime vault.
/// </summary>
public sealed class OperationsIntegrationSecretTests
{
    [Fact]
    public async Task Runtime_integration_secret_resolver_round_trips_and_fails_closed()
    {
        var store = new FakeIntegrationVaultStore();
        using var httpClient = new HttpClient(
            new FakeIntegrationVaultHandler(store, "runtime-admin-token"),
            disposeHandler: false);
        using var transport = new ProviderSettingsTransport(
            new Uri("http://127.0.0.1:1"),
            "runtime-admin-token",
            httpClient: httpClient);
        var resolver = new RuntimeIntegrationSecretResolver(transport);
        var reference = IntegrationSecretReferences.BuildReference("org_a", "conn-one");
        const string first = "managed-integration-secret-value";
        const string second = "rotated-integration-secret-value";

        Assert.Equal("vault://integrations/org_a/conn-one", reference);
        Assert.True(IntegrationSecretReferences.TryParse(
            reference, out var parsedOrg, out var parsedConnection));
        Assert.Equal("org_a", parsedOrg);
        Assert.Equal("conn-one", parsedConnection);
        Assert.False(IntegrationSecretReferences.TryParse(
            "vault://integrations/owner-hook", out _, out _));
        Assert.False(IntegrationSecretReferences.TryParse(
            "raw-secret-value", out _, out _));

        var stored = await transport.UpdateIntegrationSecretAsync(
            "org_a", "conn-one", first, CancellationToken.None);
        Assert.True(stored.SecretSet);
        Assert.False(stored.Removed);
        Assert.Equal(
            first,
            await resolver.ResolveSecretAsync("org_a", "conn-one", reference, CancellationToken.None));
        Assert.Null(await resolver.ResolveSecretAsync(
            "org_b", "conn-one", reference, CancellationToken.None));
        Assert.Null(await resolver.ResolveSecretAsync(
            "org_a", "conn-one", "vault://integrations/owner-hook", CancellationToken.None));
        Assert.Null(await resolver.ResolveSecretAsync(
            "org_a",
            "conn-one",
            IntegrationSecretReferences.BuildReference("org_a", "conn-two"),
            CancellationToken.None));

        var rotated = await transport.UpdateIntegrationSecretAsync(
            "org_a", "conn-one", second, CancellationToken.None);
        Assert.True(rotated.SecretSet);
        Assert.Equal(
            second,
            await resolver.ResolveSecretAsync("org_a", "conn-one", reference, CancellationToken.None));

        var removed = await transport.UpdateIntegrationSecretAsync(
            "org_a", "conn-one", null, CancellationToken.None);
        Assert.False(removed.SecretSet);
        Assert.True(removed.Removed);
        Assert.Null(await resolver.ResolveSecretAsync(
            "org_a", "conn-one", reference, CancellationToken.None));

        await transport.UpdateIntegrationSecretAsync(
            "org_a", "conn-one", first, CancellationToken.None);
        store.Unavailable = true;
        Assert.Null(await resolver.ResolveSecretAsync(
            "org_a", "conn-one", reference, CancellationToken.None));
        store.Unavailable = false;
        store.Corrupt = true;
        Assert.Null(await resolver.ResolveSecretAsync(
            "org_a", "conn-one", reference, CancellationToken.None));
        Assert.DoesNotContain(
            store.Requests,
            request => request.Contains("secret-value", StringComparison.Ordinal));
        Assert.Null(await new UnavailableIntegrationSecretResolver().ResolveSecretAsync(
            "org_a", "conn-one", reference, CancellationToken.None));
    }

    [Fact]
    public async Task Host_inbound_resolves_integration_secret_from_runtime_vault()
    {
        using var data = new TempDirectory();
        var store = new FakeIntegrationVaultStore();
        using var runtimeClient = new HttpClient(
            new FakeIntegrationVaultHandler(store, "runtime-admin-token"),
            disposeHandler: false);
        await using var server = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data.Path,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data.Path, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            AdminBearerToken = "runtime-admin-token",
            RuntimeHttpClient = runtimeClient,
        });
        using var client = server.CreateClient();
        string connectionId;
        using (var create = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/operations/integrations/connections",
                   new
                   {
                       name = "Managed inbound",
                       adapterKind = "signed_webhook",
                       status = "active",
                   },
                   "conn-managed-1"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            connectionId = body.RootElement.GetProperty("connectionId").GetString()!;
            Assert.Equal(
                IntegrationSecretReferences.BuildReference(
                    OrganizationIds.LocalOrganization, connectionId),
                body.RootElement.GetProperty("secretReference").GetString());
        }

        const string webhookSecret = "managed-webhook-signing-secret";
        store.Secrets[$"{OrganizationIds.LocalOrganization}/{connectionId}"] = webhookSecret;
        string endpointId;
        using (var endpoint = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/operations/integrations/endpoints",
                   new
                   {
                       connectionId,
                       name = "Managed inbound endpoint",
                       mappingType = "work_item.create",
                       mappingConfig = new Dictionary<string, string>
                       {
                           ["priority"] = "high",
                           ["kind"] = "task",
                       },
                       status = "active",
                       maxBodyBytes = 4096,
                       rateLimitPerMinute = 10,
                       replayWindowSeconds = 120,
                   },
                   "endpoint-managed-1"))
        {
            Assert.Equal(HttpStatusCode.Created, endpoint.StatusCode);
            using var body = JsonDocument.Parse(await endpoint.Content.ReadAsStringAsync());
            endpointId = body.RootElement.GetProperty("endpointId").GetString()!;
        }

        using (var grant = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/operations/integrations/connections/{connectionId}/grants",
                   new
                   {
                       granteeType = "endpoint",
                       granteeId = endpointId,
                       operations = new[] { "inbound.receive" },
                       status = "active",
                   },
                   "grant-managed-1"))
        {
            Assert.Equal(HttpStatusCode.Created, grant.StatusCode);
        }

        const string payload = "{\"orderId\":\"o_1\"}";
        var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds()
            .ToString(CultureInfo.InvariantCulture);
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(webhookSecret));
        var signature = Convert.ToHexString(
                hmac.ComputeHash(Encoding.UTF8.GetBytes($"{timestamp}.{payload}")))
            .ToLowerInvariant();
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/operations/integrations/inbound/{endpointId}")
        {
            Content = new StringContent(payload, Encoding.UTF8, "application/json"),
        };
        request.Headers.Add("X-StoryForge-Event-Id", "evt_managed_1");
        request.Headers.Add("X-StoryForge-Timestamp", timestamp);
        request.Headers.Add("X-StoryForge-Signature", $"sha256={signature}");
        request.Headers.Add("X-StoryForge-Event-Type", "order.created");
        using var response = await client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.Contains(
            store.Requests,
            requestPath => requestPath.EndsWith(
                $"{OrganizationIds.LocalOrganization}/{connectionId}/secret/resolve",
                StringComparison.Ordinal));
        Assert.DoesNotContain(
            store.Requests,
            requestPath => requestPath.Contains(webhookSecret, StringComparison.Ordinal));

        // A connection that points at another connection's canonical reference
        // must fail closed before the runtime resolves that other secret.
        var otherReference = IntegrationSecretReferences.BuildReference(
            OrganizationIds.LocalOrganization, "conn_other");
        store.Secrets[$"{OrganizationIds.LocalOrganization}/conn_other"] = webhookSecret;
        using (var update = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/operations/integrations/connections/{connectionId}",
                   new { secretReference = otherReference },
                   "conn-managed-other-ref"))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        }

        using (var mismatched = new HttpRequestMessage(
                   HttpMethod.Post,
                   $"/api/operations/integrations/inbound/{endpointId}")
               {
                   Content = new StringContent(payload, Encoding.UTF8, "application/json"),
               })
        {
            mismatched.Headers.Add("X-StoryForge-Event-Id", "evt_managed_2");
            mismatched.Headers.Add("X-StoryForge-Timestamp", timestamp);
            mismatched.Headers.Add("X-StoryForge-Signature", $"sha256={signature}");
            mismatched.Headers.Add("X-StoryForge-Event-Type", "order.created");
            using var mismatchedResponse = await client.SendAsync(mismatched);
            Assert.Equal(HttpStatusCode.Unauthorized, mismatchedResponse.StatusCode);
        }

        Assert.DoesNotContain(
            store.Requests,
            requestPath => requestPath.Contains("conn_other/secret/resolve", StringComparison.Ordinal));
    }

    [Fact]
    public async Task Action_dispatch_rejects_secret_reference_for_another_connection()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var auditStore = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var trail = new AuditTrail(new AuditService(auditStore), data.Path);
        var vault = new FakeIntegrationVaultStore();
        using var runtimeClient = new HttpClient(
            new FakeIntegrationVaultHandler(vault, "runtime-admin-token"),
            disposeHandler: false);
        using var transport = new ProviderSettingsTransport(
            new Uri("http://127.0.0.1:1"),
            "runtime-admin-token",
            httpClient: runtimeClient);
        var resolver = new RuntimeIntegrationSecretResolver(transport);
        var adapter = new RecordingWebhookAdapter();
        var now = new DateTimeOffset(2026, 12, 26, 12, 0, 0, TimeSpan.Zero);
        var service = new OperationsIntegrationService(
            store,
            new OperationsAuditRecorder(trail),
            [adapter],
            resolver,
            () => now);
        const string organizationId = "org_action";
        var connection = store.CreateConnection(
            organizationId,
            new IntegrationConnectionWriteInput(
                "Mismatched dispatch",
                "webhook",
                "vault://integrations/org_action/conn_other",
                null,
                null),
            now).Current;
        Assert.NotEqual("conn_other", connection.ConnectionId);
        store.CreateGrant(
            organizationId,
            connection.ConnectionId,
            new IntegrationGrantWriteInput(
                "rule",
                "rule_dispatch",
                [IntegrationActionOperations.NotificationDeliver],
                null),
            now);
        vault.Secrets[$"{organizationId}/conn_other"] = "other-connection-secret";
        var payload = JsonSerializer.SerializeToElement(new
        {
            conditionKey = "overdue",
            attentionType = "deadline",
            severity = "high",
            ruleId = "rule_dispatch",
            ruleRunId = "rrun_dispatch",
        });
        var queued = store.EnqueueIntegrationAction(
            organizationId,
            new IntegrationActionEnqueueInput(
                connection.ConnectionId,
                IntegrationActionOperations.NotificationDeliver,
                "rule_dispatch",
                "notif:dispatch:mismatch:1",
                payload),
            now);

        Assert.Equal(1, await service.DispatchOnceAsync());

        var action = store.GetAction(organizationId, queued.Action.ActionId)!;
        Assert.Equal(IntegrationActionStatuses.Pending, action.Status);
        Assert.Equal("secret.unavailable", action.LastErrorCode);
        Assert.Equal(0, adapter.DispatchCalls);
        Assert.DoesNotContain(
            vault.Requests,
            requestPath => requestPath.Contains("conn_other/secret/resolve", StringComparison.Ordinal));
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.Add("Idempotency-Key", idempotencyKey);
        }

        return await client.SendAsync(request);
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class RecordingWebhookAdapter : IIntegrationAdapter
    {
        public string Kind => "webhook";

        public int DispatchCalls { get; private set; }

        public Task<IntegrationVerificationResult> VerifyInboundAsync(
            IntegrationVerificationRequest request,
            CancellationToken cancellationToken) =>
            Task.FromResult(new IntegrationVerificationResult(false, "unused", null, null));

        public Task<IntegrationAdapterResult> DispatchAsync(
            IntegrationAdapterRequest request,
            CancellationToken cancellationToken)
        {
            DispatchCalls++;
            return Task.FromResult(IntegrationAdapterResult.Success());
        }
    }

    private sealed class FakeIntegrationVaultStore
    {
        public ConcurrentDictionary<string, string> Secrets { get; } =
            new(StringComparer.Ordinal);

        public ConcurrentQueue<string> Requests { get; } = new();

        public volatile bool Unavailable;

        public volatile bool Corrupt;
    }

    private sealed class FakeIntegrationVaultHandler : HttpMessageHandler
    {
        private const string Prefix = "/v1/admin/integrations/connections/";
        private readonly FakeIntegrationVaultStore _store;
        private readonly string _bearerToken;

        public FakeIntegrationVaultHandler(
            FakeIntegrationVaultStore store,
            string bearerToken)
        {
            _store = store;
            _bearerToken = bearerToken;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Scheme != "Bearer"
                || request.Headers.Authorization?.Parameter != _bearerToken)
            {
                return Json(HttpStatusCode.Forbidden, new
                {
                    error = new { code = "forbidden", message = "Admin scope required" },
                });
            }

            if (_store.Unavailable)
            {
                return Json(HttpStatusCode.ServiceUnavailable, new
                {
                    error = new
                    {
                        code = "secret_vault_unavailable",
                        message = "The credential vault is not available",
                    },
                });
            }

            if (_store.Corrupt)
            {
                return Json(HttpStatusCode.InternalServerError, new
                {
                    error = new
                    {
                        code = "secret_vault_error",
                        message = "The credential vault could not be read",
                    },
                });
            }

            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (!path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.NotFound, new
                {
                    error = new { message = "not found" },
                });
            }

            var parts = path[Prefix.Length..]
                .Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not (3 or 4)
                || parts[2] != "secret"
                || (parts.Length == 4 && parts[3] != "resolve"))
            {
                return Json(HttpStatusCode.NotFound, new
                {
                    error = new { message = "not found" },
                });
            }

            var key = $"{parts[0]}/{parts[1]}";
            var resolve = parts.Length == 4;
            _store.Requests.Enqueue(
                $"{request.Method.Method} {key}/secret{(resolve ? "/resolve" : string.Empty)}");
            if (resolve)
            {
                if (request.Method != HttpMethod.Post)
                {
                    return Json(HttpStatusCode.MethodNotAllowed, new
                    {
                        error = new { message = "method" },
                    });
                }

                if (!_store.Secrets.TryGetValue(key, out var value))
                {
                    return Json(HttpStatusCode.NotFound, new
                    {
                        error = new
                        {
                            code = "connection_secret_missing",
                            message = "missing",
                        },
                    });
                }

                return Json(HttpStatusCode.OK, new { secret = value });
            }

            if (request.Method != HttpMethod.Put || request.Content is null)
            {
                return Json(HttpStatusCode.MethodNotAllowed, new
                {
                    error = new { message = "method" },
                });
            }

            using var document = JsonDocument.Parse(
                await request.Content.ReadAsStringAsync(cancellationToken));
            if (!document.RootElement.TryGetProperty("secret", out var secretElement))
            {
                return Json(HttpStatusCode.UnprocessableEntity, new
                {
                    error = new { message = "body" },
                });
            }

            var removed = false;
            if (secretElement.ValueKind == JsonValueKind.Null)
            {
                removed = _store.Secrets.TryRemove(key, out _);
            }
            else if (secretElement.ValueKind == JsonValueKind.String)
            {
                _store.Secrets[key] = secretElement.GetString()!;
            }
            else
            {
                return Json(HttpStatusCode.UnprocessableEntity, new
                {
                    error = new { message = "body" },
                });
            }

            return Json(HttpStatusCode.OK, new
            {
                secret_set = _store.Secrets.ContainsKey(key),
                removed,
                restart_required = false,
                warning = (string?)null,
            });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(body),
                    Encoding.UTF8,
                    "application/json"),
            };
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-integration-secrets-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
