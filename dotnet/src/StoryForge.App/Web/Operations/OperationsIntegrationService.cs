using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

public sealed record InboundProcessingResult(
    bool Accepted,
    bool Duplicate,
    string? ReceiptId,
    string? ReasonCode);

/// <summary>
/// Closed integration runtime adapter boundary. It owns inbound verification,
/// rate/size/replay/dedupe checks, safe mapping and action dispatch. Secret
/// values come only from the host resolver and never persist.
/// </summary>
internal sealed class OperationsIntegrationService
{
    private readonly OperationsStore _store;
    private readonly OperationsAuditRecorder _audit;
    private readonly IReadOnlyDictionary<string, IIntegrationAdapter> _adapters;
    private readonly IIntegrationSecretResolver _secrets;
    private readonly Func<DateTimeOffset> _clock;
    private readonly TimeSpan _leaseDuration;
    private readonly TimeSpan _retryDelay;
    private readonly int _maxAttempts;
    private readonly string _leaseOwner =
        $"integrations:{Environment.ProcessId}:{Guid.NewGuid():N}";

    public OperationsIntegrationService(
        OperationsStore store,
        OperationsAuditRecorder audit,
        IEnumerable<IIntegrationAdapter> adapters,
        IIntegrationSecretResolver? secrets = null,
        Func<DateTimeOffset>? clock = null,
        TimeSpan? leaseDuration = null,
        TimeSpan? retryDelay = null,
        int maxAttempts = 3)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(audit);
        ArgumentNullException.ThrowIfNull(adapters);
        _store = store;
        _audit = audit;
        _adapters = adapters
            .GroupBy(adapter => adapter.Kind, StringComparer.OrdinalIgnoreCase)
            .ToDictionary(group => group.Key, group => group.First(), StringComparer.OrdinalIgnoreCase);
        _secrets = secrets ?? new UnavailableIntegrationSecretResolver();
        _clock = clock ?? (() => DateTimeOffset.UtcNow);
        _leaseDuration = leaseDuration ?? TimeSpan.FromSeconds(30);
        _retryDelay = retryDelay ?? TimeSpan.FromSeconds(5);
        _maxAttempts = Math.Max(1, maxAttempts);
    }

    public async Task<InboundProcessingResult> ProcessInboundAsync(
        IntegrationEndpointRecord endpoint,
        IReadOnlyDictionary<string, string> headers,
        byte[] body,
        bool bodyExceeded,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(endpoint);
        _audit.EnsureAvailable();
        var now = _clock();
        var hash = bodyExceeded ? null : Hash(body);
        var bytes = bodyExceeded ? endpoint.MaxBodyBytes + 1 : body.Length;
        string? providerEventId = null;
        if (!bodyExceeded
            && TryHeader(headers, "X-StoryForge-Event-Id", out var candidateEventId)
            && OperationsDefinitionValidator.IsSafeToken(candidateEventId, 128))
        {
            providerEventId = candidateEventId;
        }

        if (bodyExceeded)
        {
            return await RejectAsync(
                endpoint, providerEventId, "payload.too_large", hash, bytes, now, cancellationToken)
                .ConfigureAwait(false);
        }

        if (endpoint.Status != IntegrationEndpointStatuses.Active)
        {
            return await RejectAsync(
                endpoint, providerEventId, "endpoint.disabled", hash, bytes, now, cancellationToken)
                .ConfigureAwait(false);
        }

        var connection = _store.GetConnection(endpoint.OrganizationId, endpoint.ConnectionId);
        if (connection is null || connection.Status != IntegrationConnectionStatuses.Active)
        {
            return await RejectAsync(
                endpoint, providerEventId, "connection.disabled", hash, bytes, now, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!HasGrant(
                _store.ListGrants(endpoint.OrganizationId, endpoint.ConnectionId),
                IntegrationGranteeTypes.Endpoint,
                endpoint.EndpointId,
                IntegrationActionOperations.InboundReceive))
        {
            return await RejectAsync(
                endpoint, providerEventId, "grant.required", hash, bytes, now, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!_adapters.TryGetValue(connection.AdapterKind, out var adapter))
        {
            return await RejectAsync(
                endpoint, providerEventId, "adapter.unavailable", hash, bytes, now,
                cancellationToken).ConfigureAwait(false);
        }

        var alreadyKnown = providerEventId is not null
            && _store.HasInboundReceipt(endpoint.OrganizationId, endpoint.EndpointId, providerEventId);
        if (!alreadyKnown)
        {
            var recent = _store.CountInboundRequests(
                endpoint.OrganizationId, endpoint.EndpointId, now.AddMinutes(-1));
            if (recent >= endpoint.RateLimitPerMinute)
            {
                return await RejectAsync(
                    endpoint, providerEventId, "rate.limited", hash, bytes, now, cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        var secret = await _secrets
            .ResolveSecretAsync(
                endpoint.OrganizationId,
                connection.ConnectionId,
                connection.SecretReference,
                cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrEmpty(secret))
        {
            return await RejectAsync(
                endpoint, providerEventId, "secret.unavailable", hash, bytes, now,
                cancellationToken).ConfigureAwait(false);
        }

        IntegrationVerificationResult verification;
        try
        {
            verification = await adapter.VerifyInboundAsync(
                new IntegrationVerificationRequest(
                    endpoint, connection, headers, body, secret, now),
                cancellationToken).ConfigureAwait(false);
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            return await RejectAsync(
                endpoint, providerEventId, "adapter.error", hash, bytes, now, cancellationToken)
                .ConfigureAwait(false);
        }

        if (!verification.Valid)
        {
            var reason = SafeReason(verification.ReasonCode, "verification.failed");
            return await RejectAsync(
                endpoint,
                SafeOptionalToken(verification.ProviderEventId) ?? providerEventId,
                reason, hash, bytes, now, cancellationToken).ConfigureAwait(false);
        }

        providerEventId = SafeOptionalToken(verification.ProviderEventId);
        if (providerEventId is null)
        {
            return await RejectAsync(
                endpoint, null, "event-id.missing", hash, bytes, now, cancellationToken)
                .ConfigureAwait(false);
        }

        var eventType = SafeOptionalToken(verification.EventType, 100) ?? "unknown";
        var accepted = _store.AcceptInboundEvent(
            endpoint.OrganizationId,
            endpoint,
            providerEventId,
            hash!,
            bytes,
            eventType,
            now);
        var acceptedMetadata = new Dictionary<string, object?>
        {
            ["endpointId"] = endpoint.EndpointId,
            ["connectionId"] = endpoint.ConnectionId,
            ["receiptId"] = accepted.ReceiptId,
            ["outcome"] = accepted.Duplicate ? "duplicate" : "accepted",
            ["providerEventId"] = providerEventId,
            ["mappingType"] = endpoint.MappingType,
        };
        if (!string.IsNullOrWhiteSpace(accepted.BusinessEventId))
        {
            acceptedMetadata["businessEventId"] = accepted.BusinessEventId;
        }

        _audit.RecordMandatoryBackground(
            new OperationsAuditEvent(
                OperationsAuditEvents.IntegrationEventAccepted,
                endpoint.OrganizationId,
                "receive",
                "integration_endpoint",
                endpoint.EndpointId,
                acceptedMetadata),
            "integration.inbound",
            $"inbound:{endpoint.EndpointId}:{providerEventId}");
        return new InboundProcessingResult(true, accepted.Duplicate, accepted.ReceiptId, null);
    }

    public async Task<int> DispatchOnceAsync(CancellationToken cancellationToken = default)
    {
        _audit.EnsureAvailable();
        var now = _clock();
        var claimed = _store.ClaimDueIntegrationActions(
            _leaseOwner, now + _leaseDuration, now, 20);
        var processed = 0;
        foreach (var action in claimed)
        {
            cancellationToken.ThrowIfCancellationRequested();
            await DispatchActionAsync(action, cancellationToken).ConfigureAwait(false);
            processed++;
        }

        return processed;
    }

    public async Task RunLoopAsync(TimeSpan interval, CancellationToken cancellationToken)
    {
        while (!cancellationToken.IsCancellationRequested)
        {
            try
            {
                await DispatchOnceAsync(cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception)
            {
                // A transient storage or audit failure must not stop the host
                // loop; the next tick re-reads durable due actions.
            }

            try
            {
                await Task.Delay(interval, cancellationToken).ConfigureAwait(false);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
    }

    private async Task<InboundProcessingResult> RejectAsync(
        IntegrationEndpointRecord endpoint,
        string? providerEventId,
        string reasonCode,
        string? payloadHash,
        int payloadBytes,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var safeProviderId = SafeOptionalToken(providerEventId);
        var receipt = _store.RecordInboundRejected(
            endpoint.OrganizationId, endpoint, safeProviderId, reasonCode,
            payloadHash, payloadBytes, now);
        var metadata = new Dictionary<string, object?>
        {
            ["reasonCode"] = reasonCode,
            ["endpointId"] = endpoint.EndpointId,
            ["connectionId"] = endpoint.ConnectionId,
            ["receiptId"] = receipt.ReceiptId,
        };
        if (safeProviderId is not null)
        {
            metadata["providerEventId"] = safeProviderId;
        }

        _audit.RecordMandatoryBackground(
            new OperationsAuditEvent(
                OperationsAuditEvents.IntegrationEventRejected,
                endpoint.OrganizationId,
                "receive",
                "integration_endpoint",
                endpoint.EndpointId,
                metadata),
            "integration.inbound",
            $"inbound:{endpoint.EndpointId}:rejected");
        await Task.CompletedTask.ConfigureAwait(false);
        return new InboundProcessingResult(false, false, receipt.ReceiptId, reasonCode);
    }

    private async Task DispatchActionAsync(
        IntegrationActionRecord action,
        CancellationToken cancellationToken)
    {
        var now = _clock();
        if (action.SourceType == "business_event" && action.Attempts == 1)
        {
            var queuedMetadata = new Dictionary<string, object?>
            {
                ["actionId"] = action.ActionId,
                ["connectionId"] = action.ConnectionId,
                ["operation"] = action.Operation,
                ["idempotencyKey"] = action.IdempotencyKey,
                ["sourceType"] = action.SourceType,
                ["sourceId"] = action.SourceId,
            };
            if (action.RuleId is not null)
            {
                queuedMetadata["ruleId"] = action.RuleId;
            }

            _audit.RecordMandatoryBackground(
                new OperationsAuditEvent(
                    OperationsAuditEvents.IntegrationActionQueued,
                    action.OrganizationId,
                    "queue",
                    "integration_action",
                    action.ActionId,
                    queuedMetadata),
                "integration.dispatcher",
                $"action:{action.ActionId}");
        }

        var connection = _store.GetConnection(action.OrganizationId, action.ConnectionId);
        if (connection is null || connection.Status != IntegrationConnectionStatuses.Active)
        {
            await FailAsync(action, "connection.disabled", "The connection is disabled.",
                final: true, cancellationToken).ConfigureAwait(false);
            return;
        }

        var grants = _store.ListGrants(action.OrganizationId, action.ConnectionId);
        var allowed = action.RuleId is not null
            ? HasGrant(grants, IntegrationGranteeTypes.Rule, action.RuleId, action.Operation)
            : grants.Any(grant =>
                grant.Status == IntegrationGrantStatuses.Active
                && OperationsContains(grant.OperationsJson, action.Operation));
        if (!allowed)
        {
            await FailAsync(action, "grant.required",
                "The connection grant does not allow this operation.",
                final: true, cancellationToken).ConfigureAwait(false);
            return;
        }

        if (!_adapters.TryGetValue(connection.AdapterKind, out var adapter))
        {
            await FailAsync(action, "adapter.unavailable",
                "No runtime adapter is registered for this connection.",
                final: true, cancellationToken).ConfigureAwait(false);
            return;
        }

        var secret = await _secrets
            .ResolveSecretAsync(
                action.OrganizationId,
                connection.ConnectionId,
                connection.SecretReference,
                cancellationToken)
            .ConfigureAwait(false);
        if (string.IsNullOrEmpty(secret))
        {
            await FailAsync(action, "secret.unavailable",
                "The host secret resolver returned no value for this vault reference.",
                final: false, cancellationToken).ConfigureAwait(false);
            return;
        }

        IntegrationAdapterResult result;
        try
        {
            using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
            timeout.CancelAfter(TimeSpan.FromSeconds(Math.Clamp(action.TimeoutSeconds, 1, 60)));
            result = await adapter.DispatchAsync(
                new IntegrationAdapterRequest(
                    action, connection, action.RequestJson,
                    action.IdempotencyKey, action.TimeoutSeconds, secret),
                timeout.Token).ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            result = IntegrationAdapterResult.UnknownOutcome(
                "timeout", "The action outcome is unknown after the timeout.");
        }
        catch (OperationCanceledException)
        {
            throw;
        }
        catch (Exception)
        {
            result = IntegrationAdapterResult.Failure(
                "adapter.error", "The adapter failed without a provider response.",
                retryable: true);
        }

        now = _clock();
        if (result.Succeeded)
        {
            var externalId = SafeOptionalToken(result.ExternalId, 128);
            var responseJson = result.ResponseJson ?? "{}";
            var completed = _store.SucceedIntegrationAction(
                action.OrganizationId, action.ActionId, _leaseOwner,
                externalId, result.FreshnessAt, responseJson, now);
            if (completed is null)
            {
                return;
            }

            var metadata = new Dictionary<string, object?>
            {
                ["actionId"] = completed.ActionId,
                ["connectionId"] = completed.ConnectionId,
                ["operation"] = completed.Operation,
                ["attempts"] = completed.Attempts,
            };
            if (externalId is not null)
            {
                metadata["externalId"] = externalId;
            }

            if (result.FreshnessAt is not null)
            {
                metadata["freshnessAt"] = result.FreshnessAt.Value.UtcDateTime
                    .ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);
            }

            if (result.ResponseStatus is not null)
            {
                metadata["responseStatus"] = result.ResponseStatus.Value;
            }

            _audit.RecordMandatoryBackground(
                new OperationsAuditEvent(
                    OperationsAuditEvents.IntegrationActionSucceeded,
                    completed.OrganizationId,
                    "execute",
                    "integration_action",
                    completed.ActionId,
                    metadata),
                "integration.dispatcher",
                $"action:{completed.ActionId}");
            return;
        }

        if (result.Unknown)
        {
            var reason = SafeReason(result.ReasonCode, "unknown");
            var detail = CleanDetail(result.Detail, "The provider outcome is unknown.");
            var unknown = _store.MarkIntegrationActionUnknown(
                action.OrganizationId, action.ActionId, _leaseOwner,
                reason, detail, now);
            if (unknown is null)
            {
                return;
            }

            _audit.RecordMandatoryBackground(
                new OperationsAuditEvent(
                    OperationsAuditEvents.IntegrationActionUnknown,
                    action.OrganizationId,
                    "execute",
                    "integration_action",
                    action.ActionId,
                    new Dictionary<string, object?>
                    {
                        ["actionId"] = action.ActionId,
                        ["connectionId"] = action.ConnectionId,
                        ["operation"] = action.Operation,
                        ["reasonCode"] = reason,
                        ["exceptionWorkItemId"] = unknown.Exception.WorkItemId,
                        ["attempts"] = unknown.Action.Attempts,
                    }),
                "integration.dispatcher",
                $"action:{action.ActionId}");
            return;
        }

        await FailAsync(
            action,
            SafeReason(result.ReasonCode, "provider.failed"),
            CleanDetail(result.Detail, "The provider call failed."),
            final: !result.Retryable,
            cancellationToken).ConfigureAwait(false);
    }

    private async Task FailAsync(
        IntegrationActionRecord action,
        string reasonCode,
        string detail,
        bool final,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var result = _store.FailIntegrationAction(
            action.OrganizationId, action.ActionId, _leaseOwner,
            reasonCode, detail,
            final ? 1 : _maxAttempts,
            _retryDelay * Math.Max(1, action.Attempts),
            _clock());
        if (result is null)
        {
            return;
        }

        var (updated, isFinal) = result.Value;
        _audit.RecordMandatoryBackground(
            new OperationsAuditEvent(
                OperationsAuditEvents.IntegrationActionFailed,
                updated.OrganizationId,
                "execute",
                "integration_action",
                updated.ActionId,
                new Dictionary<string, object?>
                {
                    ["actionId"] = updated.ActionId,
                    ["connectionId"] = updated.ConnectionId,
                    ["operation"] = updated.Operation,
                    ["reasonCode"] = reasonCode,
                    ["attempts"] = updated.Attempts,
                    ["final"] = isFinal ? "true" : "false",
                }),
            "integration.dispatcher",
            $"action:{updated.ActionId}");
        await Task.CompletedTask.ConfigureAwait(false);
    }

    private static bool HasGrant(
        IReadOnlyList<IntegrationGrantRecord> grants,
        string granteeType,
        string granteeId,
        string operation) =>
        grants.Any(grant =>
            grant.Status == IntegrationGrantStatuses.Active
            && string.Equals(grant.GranteeType, granteeType, StringComparison.Ordinal)
            && string.Equals(grant.GranteeId, granteeId, StringComparison.Ordinal)
            && OperationsContains(grant.OperationsJson, operation));

    private static bool OperationsContains(string json, string operation)
    {
        try
        {
            using var document = JsonDocument.Parse(json);
            return document.RootElement.ValueKind == JsonValueKind.Array
                && document.RootElement.EnumerateArray().Any(item =>
                    item.ValueKind == JsonValueKind.String
                    && string.Equals(item.GetString(), operation, StringComparison.Ordinal));
        }
        catch (JsonException)
        {
            return false;
        }
    }

    private static bool TryHeader(
        IReadOnlyDictionary<string, string> headers,
        string name,
        out string value)
    {
        foreach (var pair in headers)
        {
            if (string.Equals(pair.Key, name, StringComparison.OrdinalIgnoreCase))
            {
                value = pair.Value.Trim();
                return true;
            }
        }

        value = string.Empty;
        return false;
    }

    private static string Hash(byte[] body) =>
        Convert.ToHexString(SHA256.HashData(body)).ToLowerInvariant();

    private static string SafeReason(string? value, string fallback) =>
        OperationsDefinitionValidator.IsSafeToken(value, 100) ? value! : fallback;

    private static string? SafeOptionalToken(string? value, int max = 200) =>
        !string.IsNullOrWhiteSpace(value) && OperationsDefinitionValidator.IsSafeToken(value, max)
            ? value.Trim()
            : null;

    private static string CleanDetail(string? value, string fallback)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return fallback;
        }

        var clean = value.Trim();
        if (clean.Any(char.IsControl))
        {
            clean = new string(clean.Where(character => !char.IsControl(character)).ToArray());
        }

        return clean.Length > 1000 ? clean[..1000] : clean;
    }
}
