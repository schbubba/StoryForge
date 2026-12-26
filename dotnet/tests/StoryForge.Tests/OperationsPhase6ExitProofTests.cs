using System.Net;
using System.Net.Http;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Audit;
using StoryForge.App.Web.Operations;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.Tests;

/// <summary>
/// Phase 6 exit proof with a fake runtime adapter and fake secret resolver.
/// Covers org-scoped connections and grants, vault references, inbound
/// verification/replay/size/rate/dedupe/mapping, mandatory audits, action
/// outbox dispatch, grants at dispatch, timeout/unknown exceptions and the
/// notification.requested delivery path.
/// </summary>
public sealed class OperationsPhase6ExitProofTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);
    private const string SecretValue = "super-secret-value-never-persisted";

    [Fact]
    public void Connections_grants_and_endpoints_are_org_scoped_validated_and_store_only_vault_references()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));

        Assert.Throws<OperationsValidationException>(() => store.CreateConnection(
            "org_a",
            new IntegrationConnectionWriteInput(
                "Raw secret", "webhook", SecretValue, null, null),
            BaseTime));

        var created = store.CreateConnection(
            "org_a",
            new IntegrationConnectionWriteInput(
                "Intake webhook", "webhook", "vault://integrations/intake",
                null, JsonSerializer.SerializeToElement(new { endpointUrl = "https://example.test/hook" })),
            BaseTime);
        var connection = created.Current;
        Assert.StartsWith("conn_", connection.ConnectionId);
        Assert.Equal(1, connection.Version);
        Assert.Equal("vault://integrations/intake", connection.SecretReference);
        Assert.DoesNotContain(SecretValue, JsonSerializer.Serialize(connection));
        Assert.Null(store.GetConnection("org_b", connection.ConnectionId));
        Assert.Empty(store.ListConnections("org_b"));

        Assert.Throws<OperationsPreconditionFailedException>(() => store.UpdateConnection(
            "org_a", connection.ConnectionId,
            new IntegrationConnectionWriteInput("Renamed", null, null, null, null),
            BaseTime.AddMinutes(5), BaseTime.AddMinutes(1)));
        var updated = store.UpdateConnection(
            "org_a", connection.ConnectionId,
            new IntegrationConnectionWriteInput(
                "Renamed webhook", null, "vault://integrations/intake-v2", "disabled", null),
            connection.UpdatedAt, BaseTime.AddMinutes(1));
        Assert.Equal(2, updated.Current.Version);
        Assert.Equal("disabled", updated.Current.Status);
        Assert.Equal("vault://integrations/intake-v2", updated.Current.SecretReference);
        Assert.Contains("name", updated.ChangedFields);
        Assert.Contains("secretReference", updated.ChangedFields);

        Assert.Throws<OperationsValidationException>(() => store.CreateGrant(
            "org_a", connection.ConnectionId,
            new IntegrationGrantWriteInput("rule", "rule_1", ["not-allowed"], null),
            BaseTime));
        var grant = store.CreateGrant(
            "org_a", connection.ConnectionId,
            new IntegrationGrantWriteInput(
                "rule", "rule_1",
                [IntegrationActionOperations.NotificationDeliver], null),
            BaseTime).Current;
        Assert.Equal("active", grant.Status);
        Assert.Null(store.GetGrant("org_b", grant.GrantId));
        var revoked = store.UpdateGrant(
            "org_a", grant.GrantId,
            new IntegrationGrantWriteInput(null, null, null, "revoked"),
            grant.UpdatedAt, BaseTime.AddMinutes(2)).Current;
        Assert.Equal("revoked", revoked.Status);
        Assert.Equal(2, revoked.Version);

        var endpoint = store.CreateEndpoint(
            "org_a",
            new IntegrationEndpointWriteInput(
                connection.ConnectionId, "Orders intake", "work_item.create",
                JsonSerializer.SerializeToElement(new { priority = "high", kind = "task" }),
                null, 4096, 30, 120),
            BaseTime).Current;
        Assert.StartsWith("inend_", endpoint.EndpointId);
        Assert.Equal(4096, endpoint.MaxBodyBytes);
        Assert.Equal(30, endpoint.RateLimitPerMinute);
        Assert.Equal(120, endpoint.ReplayWindowSeconds);
        Assert.Single(store.ListEndpoints("org_a"));
        Assert.Empty(store.ListEndpoints("org_b"));

        using var sqlite = new SqliteConnection($"Data Source={store.DatabasePath};Pooling=False");
        sqlite.Open();
        using var command = sqlite.CreateCommand();
        command.CommandText = """
            SELECT name FROM sqlite_master
            WHERE type = 'table' AND name LIKE 'integration_%'
            ORDER BY name;
            """;
        using var reader = command.ExecuteReader();
        var tables = new List<string>();
        while (reader.Read())
        {
            tables.Add(reader.GetString(0));
        }

        Assert.Contains("integration_connections", tables);
        Assert.Contains("integration_connection_grants", tables);
        Assert.Contains("integration_inbound_endpoints", tables);
        Assert.Contains("integration_action_outbox", tables);
        Assert.Contains("integration_action_exceptions", tables);
        Assert.DoesNotContain(SecretValue, ReadDatabaseText(store.DatabasePath));
    }

    [Fact]
    public async Task Webhook_destinations_reject_non_public_addresses_dns_answers_and_redirects()
    {
        using var data = new TempDirectory();
        var store = new OperationsStore(Path.Combine(data.Path, "operations.db"));
        var blockedUrls = new[]
        {
            "https://127.0.0.1/hook",
            "https://10.1.2.3/hook",
            "https://172.16.0.1/hook",
            "https://192.168.1.1/hook",
            "https://169.254.169.254/latest/meta-data",
            "https://100.64.0.1/hook",
            "https://192.31.196.1/hook",
            "https://192.52.193.1/hook",
            "https://192.175.48.1/hook",
            "https://[::1]/hook",
            "https://[::ffff:127.0.0.1]/hook",
            "https://[fd00:ec2::254]/hook",
            "https://[2001:2::1]/hook",
            "https://[2001:10::1]/hook",
            "https://[2001:20::1]/hook",
            "https://localhost/hook",
            "https://metadata.google.internal/hook",
        };
        foreach (var url in blockedUrls)
        {
            Assert.Throws<OperationsValidationException>(() => store.CreateConnection(
                "org_a",
                new IntegrationConnectionWriteInput(
                    "Blocked " + Guid.NewGuid().ToString("N"),
                    "webhook",
                    "vault://integrations/blocked",
                    null,
                    JsonSerializer.SerializeToElement(new { endpointUrl = url })),
                BaseTime));
        }

        var allowed = store.CreateConnection(
            "org_a",
            new IntegrationConnectionWriteInput(
                "Public webhook",
                "webhook",
                "vault://integrations/public",
                null,
                JsonSerializer.SerializeToElement(
                    new { endpointUrl = "https://93.184.216.34/hook" })),
            BaseTime).Current;
        Assert.Equal(1, allowed.Version);

        Task<IReadOnlyList<IPAddress>> PrivateResolver(string host, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("10.20.30.40")]);
        Task<IReadOnlyList<IPAddress>> PublicResolver(string host, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<IPAddress>>([IPAddress.Parse("93.184.216.34")]);

        await Assert.ThrowsAsync<OperationsValidationException>(() =>
            WebhookDestinationPolicy.ValidateForSaveAsync(
                JsonSerializer.SerializeToElement(
                    new { endpointUrl = "https://hooks.example.com/hook" }),
                CancellationToken.None,
                PrivateResolver));
        await WebhookDestinationPolicy.ValidateForSaveAsync(
            JsonSerializer.SerializeToElement(
                new { endpointUrl = "https://hooks.example.com/hook" }),
            CancellationToken.None,
            PublicResolver);

        Assert.False(await WebhookDestinationPolicy.IsAllowedForDispatchAsync(
            new Uri("https://hooks.example.com/hook"),
            PrivateResolver,
            CancellationToken.None));
        Assert.False(await WebhookDestinationPolicy.IsAllowedForDispatchAsync(
            new Uri("https://[::ffff:10.0.0.8]/hook"),
            PublicResolver,
            CancellationToken.None));
        Assert.True(await WebhookDestinationPolicy.IsAllowedForDispatchAsync(
            new Uri("https://hooks.example.com/hook"),
            PublicResolver,
            CancellationToken.None));
        Assert.True(IntegrationValidation.IsPublicAddress(
            IPAddress.Parse("2606:4700:4700::1111")));

        Task<IReadOnlyList<IPAddress>> MultiPublicResolver(
            string host, CancellationToken token) =>
            Task.FromResult<IReadOnlyList<IPAddress>>(
                [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("93.184.216.35")]);
        var attempts = new List<IPAddress>();
        Task<Stream> FakeConnector(IPAddress address, int port, CancellationToken token)
        {
            attempts.Add(address);
            return attempts.Count == 1
                ? Task.FromException<Stream>(new IOException("first address failed"))
                : Task.FromResult<Stream>(new MemoryStream());
        }

        using (var stream = await WebhookDestinationPolicy.ConnectPublicAsync(
                   "hooks.example.com",
                   443,
                   MultiPublicResolver,
                   CancellationToken.None,
                   FakeConnector))
        {
            Assert.IsType<MemoryStream>(stream);
        }

        Assert.Equal(
            [IPAddress.Parse("93.184.216.34"), IPAddress.Parse("93.184.216.35")],
            attempts);
        var blockedConnectAttempts = 0;
        await Assert.ThrowsAsync<WebhookDestinationBlockedException>(() =>
            WebhookDestinationPolicy.ConnectPublicAsync(
                "hooks.example.com",
                443,
                PrivateResolver,
                CancellationToken.None,
                (address, port, token) =>
                {
                    blockedConnectAttempts++;
                    return Task.FromResult<Stream>(new MemoryStream());
                }));
        Assert.Equal(0, blockedConnectAttempts);

        var privateHandler = new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        using (var privateClient = new HttpClient(privateHandler))
        {
            var adapter = new WebhookIntegrationAdapter(
                privateClient,
                kind: IntegrationAdapterKinds.Webhook,
                addressResolver: PrivateResolver);
            var result = await adapter.DispatchAsync(
                AdapterRequest("https://hooks.example.com/hook"),
                CancellationToken.None);
            Assert.False(result.Succeeded);
            Assert.Equal("destination.blocked", result.ReasonCode);
            Assert.Equal(0, privateHandler.Calls);
        }

        var publicHandler = new StubHandler(_ => new HttpResponseMessage(System.Net.HttpStatusCode.OK));
        using (var publicClient = new HttpClient(publicHandler))
        {
            var adapter = new WebhookIntegrationAdapter(
                publicClient,
                kind: IntegrationAdapterKinds.SignedWebhook,
                addressResolver: PublicResolver);
            var result = await adapter.DispatchAsync(
                AdapterRequest("https://hooks.example.com/hook"),
                CancellationToken.None);
            Assert.True(result.Succeeded);
            Assert.Equal(1, publicHandler.Calls);
        }

        using var defaultHandler = WebhookIntegrationAdapter.CreateDefaultHandler(PublicResolver);
        Assert.False(defaultHandler.AllowAutoRedirect);

        var redirectHandler = new StubHandler(_ => new HttpResponseMessage(
            System.Net.HttpStatusCode.Redirect)
        {
            Headers = { Location = new Uri("https://elsewhere.example.com/hook") },
        });
        using (var redirectClient = new HttpClient(redirectHandler))
        {
            var adapter = new WebhookIntegrationAdapter(
                redirectClient,
                kind: IntegrationAdapterKinds.SignedWebhook,
                addressResolver: PublicResolver);
            var result = await adapter.DispatchAsync(
                AdapterRequest("https://hooks.example.com/hook"),
                CancellationToken.None);
            Assert.False(result.Succeeded);
            Assert.Equal("provider.redirect", result.ReasonCode);
            Assert.Equal(302, result.ResponseStatus);
            Assert.Equal(1, redirectHandler.Calls);
        }
    }

    [Fact]
    public async Task Inbound_verification_limits_dedupe_mapping_and_audits_are_mandatory()
    {
        using var data = new TempDirectory();
        var kit = CreateKit(data.Path);
        var connection = kit.Store.CreateConnection(
            "org_a",
            new IntegrationConnectionWriteInput(
                "Inbound", "webhook", "vault://integrations/inbound", null, null),
            BaseTime).Current;
        var endpoint = kit.Store.CreateEndpoint(
            "org_a",
            new IntegrationEndpointWriteInput(
                connection.ConnectionId, "Orders", "work_item.create",
                JsonSerializer.SerializeToElement(new { priority = "high", kind = "task" }),
                null, 2048, 10, 120),
            BaseTime).Current;
        kit.Store.CreateGrant(
            "org_a", connection.ConnectionId,
            new IntegrationGrantWriteInput(
                "endpoint", endpoint.EndpointId,
                [IntegrationActionOperations.InboundReceive], null),
            BaseTime);
        var fake = new FakeIntegrationAdapter("webhook");
        var service = CreateService(kit, fake, new FakeSecretResolver(SecretValue));

        var accepted = await service.ProcessInboundAsync(
            endpoint,
            Headers("evt_provider_1", "order.created", "valid"),
            "{\"orderId\":\"o_1\"}"u8.ToArray(),
            false);
        Assert.True(accepted.Accepted);
        Assert.False(accepted.Duplicate);
        Assert.NotNull(accepted.ReceiptId);
        var workItem = Assert.Single(
            kit.Store.ListWorkItems("org_a"),
            item => item.Kind == "task");
        Assert.Equal("Integration event: order.created", workItem.Title);
        Assert.Equal("high", workItem.Priority);
        Assert.Single(
            kit.Store.ListBusinessEvents("org_a", eventType: "integration.event.received"));
        Assert.Single(kit.Store.ListReceipts("org_a"));

        var duplicate = await service.ProcessInboundAsync(
            endpoint,
            Headers("evt_provider_1", "order.created", "valid"),
            "{\"orderId\":\"o_1\"}"u8.ToArray(),
            false);
        Assert.True(duplicate.Accepted);
        Assert.True(duplicate.Duplicate);
        Assert.Single(kit.Store.ListWorkItems("org_a"));
        Assert.Single(kit.Store.ListReceipts("org_a"));

        var invalid = await service.ProcessInboundAsync(
            endpoint,
            Headers("evt_provider_2", "order.created", "invalid"),
            "{\"orderId\":\"o_2\"}"u8.ToArray(),
            false);
        Assert.False(invalid.Accepted);
        Assert.Equal("verification.invalid", invalid.ReasonCode);

        var tooLarge = await service.ProcessInboundAsync(
            endpoint,
            Headers("evt_provider_3", "order.created", "valid"),
            [],
            true);
        Assert.False(tooLarge.Accepted);
        Assert.Equal("payload.too_large", tooLarge.ReasonCode);

        var secondConnection = kit.Store.CreateConnection(
            "org_a",
            new IntegrationConnectionWriteInput(
                "Inbound rate", "webhook", "vault://integrations/inbound", null, null),
            BaseTime).Current;
        var limitedEndpoint = kit.Store.CreateEndpoint(
            "org_a",
            new IntegrationEndpointWriteInput(
                secondConnection.ConnectionId, "Limited", "event.record", null,
                null, 1024, 1, 120),
            BaseTime).Current;
        kit.Store.CreateGrant(
            "org_a", secondConnection.ConnectionId,
            new IntegrationGrantWriteInput(
                "endpoint", limitedEndpoint.EndpointId,
                [IntegrationActionOperations.InboundReceive], null),
            BaseTime);
        var rateFirst = await service.ProcessInboundAsync(
            limitedEndpoint,
            Headers("evt_rate_1", "order.created", "valid"),
            "{}"u8.ToArray(),
            false);
        Assert.True(rateFirst.Accepted);
        var rateSecond = await service.ProcessInboundAsync(
            limitedEndpoint,
            Headers("evt_rate_2", "order.created", "valid"),
            "{}"u8.ToArray(),
            false);
        Assert.False(rateSecond.Accepted);
        Assert.Equal("rate.limited", rateSecond.ReasonCode);

        var acceptedAudits = kit.AuditStore.Query(new AuditQuery(
            EventType: OperationsAuditEvents.IntegrationEventAccepted, Limit: 20));
        Assert.True(acceptedAudits.Items.Count >= 2);
        Assert.Contains(acceptedAudits.Items, item =>
            JsonSerializer.Serialize(item).Contains("\"outcome\":\"duplicate\"", StringComparison.Ordinal));
        var rejectedAudits = kit.AuditStore.Query(new AuditQuery(
            EventType: OperationsAuditEvents.IntegrationEventRejected, Limit: 20));
        Assert.True(rejectedAudits.Items.Count >= 3);
        var allAuditJson = JsonSerializer.Serialize(
            kit.AuditStore.Query(new AuditQuery(Limit: 100)).Items);
        Assert.DoesNotContain(SecretValue, allAuditJson);
        Assert.DoesNotContain(SecretValue, ReadDatabaseText(kit.Store.DatabasePath));
    }

    [Fact]
    public async Task Action_outbox_checks_grants_dispatches_with_idempotency_and_unknown_outcome_never_retries()
    {
        using var data = new TempDirectory();
        var kit = CreateKit(data.Path);
        var connection = kit.Store.CreateConnection(
            "org_a",
            new IntegrationConnectionWriteInput(
                "Notifications", "webhook", "vault://integrations/notify", null, null),
            BaseTime).Current;
        var grant = kit.Store.CreateGrant(
            "org_a", connection.ConnectionId,
            new IntegrationGrantWriteInput(
                "rule", "rule_1",
                [IntegrationActionOperations.NotificationDeliver], null),
            BaseTime).Current;
        var payload = JsonSerializer.SerializeToElement(new
        {
            conditionKey = "overdue",
            attentionType = "deadline",
            severity = "high",
            ruleId = "rule_1",
            ruleRunId = "rrun_1",
        });
        var queued = kit.Store.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId,
                IntegrationActionOperations.NotificationDeliver,
                "rule_1", "notif:overdue:work_item:wi_1", payload),
            BaseTime);
        Assert.True(queued.Created);
        var duplicateQueue = kit.Store.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId,
                IntegrationActionOperations.NotificationDeliver,
                "rule_1", "notif:overdue:work_item:wi_1", payload),
            BaseTime.AddSeconds(1));
        Assert.False(duplicateQueue.Created);
        Assert.Equal(queued.Action.ActionId, duplicateQueue.Action.ActionId);
        Assert.Throws<OperationsConflictException>(() => kit.Store.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId,
                IntegrationActionOperations.WebhookPost,
                "rule_1", "webhook:1", payload),
            BaseTime.AddSeconds(2)));

        var fake = new FakeIntegrationAdapter("webhook")
        {
            Dispatch = request => IntegrationAdapterResult.Success(
                externalId: "ext_1",
                freshnessAt: BaseTime,
                responseStatus: 202),
        };
        var service = CreateService(kit, fake, new FakeSecretResolver(SecretValue));
        Assert.Equal(1, await service.DispatchOnceAsync());
        var succeeded = kit.Store.GetAction("org_a", queued.Action.ActionId)!;
        Assert.Equal(IntegrationActionStatuses.Succeeded, succeeded.Status);
        Assert.Equal("ext_1", succeeded.ExternalId);
        Assert.Equal(BaseTime, succeeded.ExternalFreshnessAt);
        Assert.Equal(1, fake.DispatchCalls);
        Assert.Contains(
            kit.AuditStore.Query(new AuditQuery(
                EventType: OperationsAuditEvents.IntegrationActionSucceeded, Limit: 10)).Items,
            item => JsonSerializer.Serialize(item).Contains("ext_1", StringComparison.Ordinal));

        var unknownQueued = kit.Store.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId,
                IntegrationActionOperations.NotificationDeliver,
                "rule_1", "notif:unknown:1", payload),
            BaseTime).Action;
        fake.Dispatch = _ => IntegrationAdapterResult.UnknownOutcome(
            "timeout", "The provider outcome is unknown after timeout.");
        Assert.Equal(1, await service.DispatchOnceAsync());
        var callsAfterUnknown = fake.DispatchCalls;
        var unknown = kit.Store.GetAction("org_a", unknownQueued.ActionId)!;
        Assert.Equal(IntegrationActionStatuses.Unknown, unknown.Status);
        Assert.NotNull(unknown.ExceptionWorkItemId);
        var exception = Assert.Single(
            kit.Store.ListExceptions("org_a"), item => item.ActionId == unknown.ActionId);
        Assert.Equal("open", exception.Status);
        Assert.Equal(unknown.ExceptionWorkItemId, exception.WorkItemId);
        var exceptionWorkItem = Assert.Single(
            kit.Store.ListWorkItems("org_a"), item => item.WorkItemId == unknown.ExceptionWorkItemId);
        Assert.Equal("integration_exception", exceptionWorkItem.Kind);
        Assert.Equal("open", exceptionWorkItem.Status);

        var retry = Assert.Throws<OperationsConflictException>(() =>
            kit.Store.RetryFailedIntegrationAction(
                "org_a", unknown.ActionId, BaseTime.AddMinutes(1)));
        Assert.Equal("integration.action.unknown", retry.Code);
        Assert.Equal(0, await service.DispatchOnceAsync());
        Assert.Equal(callsAfterUnknown, fake.DispatchCalls);

        var resolved = kit.Store.ResolveIntegrationException(
            "org_a", exception.ExceptionId, "Provider confirmed no send.", BaseTime.AddMinutes(2));
        Assert.Equal("resolved", resolved.Status);
        Assert.Equal("Provider confirmed no send.", resolved.ResolutionNote);
        Assert.Equal("done", Assert.Single(
            kit.Store.ListWorkItems("org_a"),
            item => item.WorkItemId == exception.WorkItemId).Status);
        Assert.Contains(
            kit.AuditStore.Query(new AuditQuery(
                EventType: OperationsAuditEvents.IntegrationActionUnknown, Limit: 10)).Items,
            item => JsonSerializer.Serialize(item).Contains(
                unknown.ExceptionWorkItemId!, StringComparison.Ordinal));

        var revokedQueued = kit.Store.EnqueueIntegrationAction(
            "org_a",
            new IntegrationActionEnqueueInput(
                connection.ConnectionId,
                IntegrationActionOperations.NotificationDeliver,
                "rule_1", "notif:revoked:1", payload),
            BaseTime).Action;
        kit.Store.UpdateGrant(
            "org_a", grant.GrantId,
            new IntegrationGrantWriteInput(null, null, null, "revoked"),
            grant.UpdatedAt, BaseTime.AddMinutes(4));
        var callsBeforeRevoked = fake.DispatchCalls;
        fake.Dispatch = _ => IntegrationAdapterResult.Success();
        Assert.Equal(1, await service.DispatchOnceAsync());
        Assert.Equal(callsBeforeRevoked, fake.DispatchCalls);
        var revokedResult = kit.Store.GetAction("org_a", revokedQueued.ActionId)!;
        Assert.Equal(IntegrationActionStatuses.Failed, revokedResult.Status);
        Assert.Equal("grant.required", revokedResult.LastErrorCode);
        Assert.Contains(
            kit.AuditStore.Query(new AuditQuery(
                EventType: OperationsAuditEvents.IntegrationActionFailed, Limit: 10)).Items,
            item => JsonSerializer.Serialize(item).Contains("grant.required", StringComparison.Ordinal));
        Assert.Equal(3, kit.Store.ListActions("org_a", limit: 100).Count);
        Assert.DoesNotContain(SecretValue, ReadDatabaseText(kit.Store.DatabasePath));
    }

    private static IntegrationTestKit CreateKit(string data)
    {
        var store = new OperationsStore(Path.Combine(data, "operations.db"));
        var auditStore = new AuditStore(Path.Combine(data, "audit.db"));
        var trail = new AuditTrail(new AuditService(auditStore), data);
        return new IntegrationTestKit(store, auditStore, trail);
    }

    private static IntegrationAdapterRequest AdapterRequest(string endpointUrl) =>
        new(
            new IntegrationActionRecord(
                "org_a", "act_1", "conn_1", IntegrationActionOperations.WebhookPost,
                "rule_1", null, "rule", "rule_1", "{}", "{}", "idem_1",
                IntegrationActionStatuses.Pending, 0, 30, null, null, null,
                null, null, null, null, null, null, BaseTime, BaseTime, null),
            new IntegrationConnectionRecord(
                "org_a", "conn_1", "Hook", IntegrationAdapterKinds.SignedWebhook,
                IntegrationConnectionStatuses.Active, "vault://integrations/hook",
                JsonSerializer.Serialize(new Dictionary<string, string>
                {
                    ["endpointUrl"] = endpointUrl,
                }),
                1, BaseTime, BaseTime),
            "{}", "idem_1", 30, SecretValue);

    private static OperationsIntegrationService CreateService(
        IntegrationTestKit kit,
        IIntegrationAdapter adapter,
        IIntegrationSecretResolver secrets) =>
        new(
            kit.Store,
            new OperationsAuditRecorder(kit.Trail),
            [adapter],
            secrets,
            () => BaseTime);

    private static string ReadDatabaseText(string path)
    {
        using var stream = new FileStream(
            path, FileMode.Open, FileAccess.Read, FileShare.ReadWrite);
        using var reader = new StreamReader(stream);
        return reader.ReadToEnd();
    }

    private static Dictionary<string, string> Headers(
        string eventId,
        string eventType,
        string signature) =>
        new(StringComparer.OrdinalIgnoreCase)
        {
            ["X-StoryForge-Event-Id"] = eventId,
            ["X-StoryForge-Event-Type"] = eventType,
            ["X-StoryForge-Signature"] = signature,
        };

    private sealed record IntegrationTestKit(
        OperationsStore Store,
        AuditStore AuditStore,
        AuditTrail Trail);

    private sealed class StubHandler(
        Func<HttpRequestMessage, HttpResponseMessage> respond) : HttpMessageHandler
    {
        public int Calls { get; private set; }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            Calls++;
            return Task.FromResult(respond(request));
        }
    }

    private sealed class FakeSecretResolver(string? secret) : IIntegrationSecretResolver
    {
        public Task<string?> ResolveSecretAsync(
            string organizationId,
            string connectionId,
            string secretReference,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(
                secretReference.StartsWith("vault://", StringComparison.Ordinal)
                    ? secret
                    : null);
    }

    private sealed class FakeIntegrationAdapter(string kind) : IIntegrationAdapter
    {
        public string Kind { get; } = kind;

        public int DispatchCalls { get; private set; }

        public Func<IntegrationAdapterRequest, IntegrationAdapterResult> Dispatch { get; set; } =
            _ => IntegrationAdapterResult.Success();

        public Task<IntegrationVerificationResult> VerifyInboundAsync(
            IntegrationVerificationRequest request,
            CancellationToken cancellationToken)
        {
            if (!request.Headers.TryGetValue("X-StoryForge-Signature", out var signature)
                || !string.Equals(signature, "valid", StringComparison.Ordinal))
            {
                return Task.FromResult(new IntegrationVerificationResult(
                    false, "verification.invalid",
                    request.Headers.GetValueOrDefault("X-StoryForge-Event-Id"), null));
            }

            return Task.FromResult(new IntegrationVerificationResult(
                true,
                null,
                request.Headers.GetValueOrDefault("X-StoryForge-Event-Id"),
                request.Headers.GetValueOrDefault("X-StoryForge-Event-Type")));
        }

        public Task<IntegrationAdapterResult> DispatchAsync(
            IntegrationAdapterRequest request,
            CancellationToken cancellationToken)
        {
            DispatchCalls++;
            return Task.FromResult(Dispatch(request));
        }
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-operations-phase6-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(Path))
            {
                Directory.Delete(Path, recursive: true);
            }
        }
    }
}
