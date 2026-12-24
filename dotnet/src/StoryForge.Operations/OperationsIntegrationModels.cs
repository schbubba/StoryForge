using System.Net;
using System.Net.Sockets;
using System.Text.Json;

namespace StoryForge.Operations;

public static class IntegrationAdapterKinds
{
    public const string Webhook = "webhook";
    public const string SignedWebhook = "signed_webhook";

    public static bool IsValid(string? value) => value is Webhook or SignedWebhook;
}

public static class IntegrationConnectionStatuses
{
    public const string Active = "active";
    public const string Disabled = "disabled";

    public static bool IsValid(string? value) => value is Active or Disabled;
}

public static class IntegrationGranteeTypes
{
    public const string Endpoint = "endpoint";
    public const string Rule = "rule";

    public static bool IsValid(string? value) => value is Endpoint or Rule;
}

public static class IntegrationGrantStatuses
{
    public const string Active = "active";
    public const string Revoked = "revoked";

    public static bool IsValid(string? value) => value is Active or Revoked;
}

public static class IntegrationEndpointStatuses
{
    public const string Active = "active";
    public const string Disabled = "disabled";

    public static bool IsValid(string? value) => value is Active or Disabled;
}

public static class IntegrationActionOperations
{
    public const string NotificationDeliver = "notification.deliver";
    public const string WebhookPost = "webhook.post";
    public const string InboundReceive = "inbound.receive";

    public static readonly IReadOnlyList<string> All =
        [NotificationDeliver, WebhookPost];

    public static readonly IReadOnlyList<string> GrantCatalogue =
        [InboundReceive, NotificationDeliver, WebhookPost];

    public static bool IsValid(string? value) =>
        value is NotificationDeliver or WebhookPost;
}

public static class IntegrationActionStatuses
{
    public const string Pending = "pending";
    public const string Dispatching = "dispatching";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Unknown = "unknown";

    public static bool IsValid(string? value) =>
        value is Pending or Dispatching or Succeeded or Failed or Unknown;
}

public static class IntegrationMappingTypes
{
    public const string EventRecord = "event.record";
    public const string WorkItemCreate = "work_item.create";

    public static bool IsValid(string? value) => value is EventRecord or WorkItemCreate;
}

public static class IntegrationReceiptStatuses
{
    public const string Accepted = "accepted";
    public const string Rejected = "rejected";
    public const string Duplicate = "duplicate";
}

public sealed record IntegrationConnectionWriteInput(
    string? Name,
    string? AdapterKind,
    string? SecretReference,
    string? Status,
    JsonElement? Config);

public sealed record IntegrationGrantWriteInput(
    string? GranteeType,
    string? GranteeId,
    IReadOnlyList<string>? Operations,
    string? Status);

public sealed record IntegrationEndpointWriteInput(
    string? ConnectionId,
    string? Name,
    string? MappingType,
    JsonElement? MappingConfig,
    string? Status,
    int? MaxBodyBytes,
    int? RateLimitPerMinute,
    int? ReplayWindowSeconds);

public sealed record IntegrationActionEnqueueInput(
    string? ConnectionId,
    string? Operation,
    string? RuleId,
    string? IdempotencyKey,
    JsonElement? Payload);

public sealed record IntegrationConnectionRecord(
    string OrganizationId,
    string ConnectionId,
    string Name,
    string AdapterKind,
    string Status,
    string SecretReference,
    string ConfigJson,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record IntegrationGrantRecord(
    string OrganizationId,
    string GrantId,
    string ConnectionId,
    string GranteeType,
    string GranteeId,
    string OperationsJson,
    string Status,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record IntegrationEndpointRecord(
    string OrganizationId,
    string EndpointId,
    string ConnectionId,
    string Name,
    string MappingType,
    string MappingConfigJson,
    string Status,
    int MaxBodyBytes,
    int RateLimitPerMinute,
    int ReplayWindowSeconds,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record IntegrationReceiptRecord(
    string OrganizationId,
    string ReceiptId,
    string EndpointId,
    string ConnectionId,
    string? ProviderEventId,
    string Status,
    string? ReasonCode,
    string? DedupeKey,
    string? PayloadHash,
    int PayloadBytes,
    DateTimeOffset ReceivedAt);

public sealed record IntegrationActionRecord(
    string OrganizationId,
    string ActionId,
    string ConnectionId,
    string Operation,
    string? RuleId,
    string? SourceEventId,
    string SourceType,
    string SourceId,
    string TargetJson,
    string RequestJson,
    string IdempotencyKey,
    string Status,
    int Attempts,
    int TimeoutSeconds,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset? NextAttemptAt,
    string? LastErrorCode,
    string? LastError,
    string? ExternalId,
    DateTimeOffset? ExternalFreshnessAt,
    string? ResponseJson,
    string? ExceptionWorkItemId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt);

public sealed record IntegrationActionExceptionRecord(
    string OrganizationId,
    string ExceptionId,
    string ActionId,
    string ConnectionId,
    string WorkItemId,
    string Status,
    string ReasonCode,
    string Detail,
    string? ResolutionNote,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ResolvedAt);

public sealed record IntegrationMutationResult<T>(
    T Current,
    IReadOnlyList<string> ChangedFields,
    bool Reused);

public sealed record IntegrationActionEnqueueResult(
    IntegrationActionRecord Action,
    bool Created);

public sealed record IntegrationInboundResult(
    string ReceiptId,
    bool Duplicate,
    string BusinessEventId,
    string? WorkItemId);

public static class IntegrationValidation
{
    public static string RequireName(string? value)
    {
        var name = value?.Trim() ?? string.Empty;
        if (name.Length is < 1 or > 120 || name.Any(char.IsControl))
        {
            throw new OperationsValidationException(
                "name must be 1 to 120 printable characters.");
        }

        return name;
    }

    public static string RequireSecretReference(string? value)
    {
        var reference = value?.Trim() ?? string.Empty;
        if (!reference.StartsWith("vault://", StringComparison.Ordinal)
            || reference.Length > 256
            || reference.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is ':' or '/' or '.' or '_' or '-')))
        {
            throw new OperationsValidationException(
                "secretReference must be a vault:// reference, never a secret value.");
        }

        return reference;
    }

    public static string NormalizeSafeConfig(JsonElement? config, string[] allowedKeys)
    {
        if (config is null || config.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined)
        {
            return "{}";
        }

        if (config.Value.ValueKind != JsonValueKind.Object)
        {
            throw new OperationsValidationException("config must be a JSON object.");
        }

        var normalized = new SortedDictionary<string, object?>(StringComparer.Ordinal);
        foreach (var property in config.Value.EnumerateObject())
        {
            if (!allowedKeys.Contains(property.Name, StringComparer.Ordinal))
            {
                throw new OperationsValidationException(
                    $"config key '{property.Name}' is not allowed.");
            }

            if (property.Value.ValueKind != JsonValueKind.String)
            {
                throw new OperationsValidationException(
                    $"config key '{property.Name}' must be a string.");
            }

            var text = property.Value.GetString() ?? string.Empty;
            if (text.Length > 512 || text.Any(character => char.IsControl(character)))
            {
                throw new OperationsValidationException(
                    $"config key '{property.Name}' is not a safe value.");
            }

            if (property.Name == "endpointUrl"
                && !TryParseOutboundEndpointUrl(text, out _, out var endpointError))
            {
                throw new OperationsValidationException(endpointError!);
            }

            normalized[property.Name] = text;
        }

        var json = JsonSerializer.Serialize(normalized, OperationsJson.Options);
        if (json.Length > 4096)
        {
            throw new OperationsValidationException("config is too large.");
        }

        return json;
    }

    public static bool TryParseOutboundEndpointUrl(
        string? text,
        out Uri? uri,
        out string? error)
    {
        uri = null;
        error = null;
        if (!Uri.TryCreate(text, UriKind.Absolute, out var parsed)
            || !parsed.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
            || !string.IsNullOrEmpty(parsed.UserInfo))
        {
            error = "endpointUrl must be an absolute https URL without credentials.";
            return false;
        }

        var host = parsed.IdnHost.TrimEnd('.');
        if (string.IsNullOrWhiteSpace(host))
        {
            error = "endpointUrl must include a host.";
            return false;
        }

        if (IPAddress.TryParse(host.Trim('[', ']'), out var address))
        {
            if (!IsPublicAddress(address))
            {
                error = "endpointUrl must resolve to a public address.";
                return false;
            }
        }
        else if (!IsPublicHostName(host))
        {
            error = "endpointUrl must use a public host name.";
            return false;
        }

        uri = parsed;
        return true;
    }

    public static bool IsPublicHostName(string? host)
    {
        var value = (host ?? string.Empty).Trim().TrimEnd('.').ToLowerInvariant();
        if (value.Length == 0 || !value.Contains('.'))
        {
            return false;
        }

        if (value == "localhost"
            || value == "metadata"
            || value.StartsWith("metadata.", StringComparison.Ordinal)
            || value.EndsWith(".localhost", StringComparison.Ordinal)
            || value.EndsWith(".local", StringComparison.Ordinal)
            || value.EndsWith(".internal", StringComparison.Ordinal)
            || value.EndsWith(".home.arpa", StringComparison.Ordinal)
            || value.EndsWith(".lan", StringComparison.Ordinal)
            || value.EndsWith(".home", StringComparison.Ordinal)
            || value.EndsWith(".corp", StringComparison.Ordinal)
            || value.EndsWith(".intranet", StringComparison.Ordinal)
            || value.EndsWith(".localdomain", StringComparison.Ordinal))
        {
            return false;
        }

        return true;
    }

    public static bool IsPublicAddress(IPAddress address)
    {
        ArgumentNullException.ThrowIfNull(address);
        if (address.IsIPv4MappedToIPv6)
        {
            address = address.MapToIPv4();
        }

        if (address.AddressFamily == AddressFamily.InterNetwork)
        {
            var bytes = address.GetAddressBytes();
            if (bytes[0] == 0
                || bytes[0] == 10
                || bytes[0] == 127
                || bytes[0] >= 224
                || (bytes[0] == 100 && bytes[1] is >= 64 and <= 127)
                || (bytes[0] == 169 && bytes[1] == 254)
                || (bytes[0] == 172 && bytes[1] is >= 16 and <= 31)
                || (bytes[0] == 192 && bytes[1] == 168)
                || (bytes[0] == 192 && bytes[1] == 0 && bytes[2] is 0 or 2)
                || (bytes[0] == 192 && bytes[1] == 31 && bytes[2] == 196)
                || (bytes[0] == 192 && bytes[1] == 52 && bytes[2] == 193)
                || (bytes[0] == 192 && bytes[1] == 88 && bytes[2] == 99)
                || (bytes[0] == 192 && bytes[1] == 175 && bytes[2] == 48)
                || (bytes[0] == 198 && bytes[1] is 18 or 19 or 51)
                || (bytes[0] == 203 && bytes[1] == 0 && bytes[2] == 113))
            {
                return false;
            }

            return true;
        }

        if (address.AddressFamily != AddressFamily.InterNetworkV6)
        {
            return false;
        }

        if (IPAddress.IsLoopback(address) || address.Equals(IPAddress.IPv6Any))
        {
            return false;
        }

        var v6 = address.GetAddressBytes();
        var firstTwelveZero = true;
        for (var index = 0; index < 12; index++)
        {
            if (v6[index] != 0)
            {
                firstTwelveZero = false;
                break;
            }
        }

        if (firstTwelveZero || (v6[0] & 0xe0) != 0x20)
        {
            return false;
        }

        // Reject documentation, IETF special-purpose 2001::/23 (Teredo,
        // benchmarking, ORCHID and similar) and 6to4 prefixes.
        if ((v6[0] == 0x20 && v6[1] == 0x01 && v6[2] == 0x0d && v6[3] == 0xb8)
            || (v6[0] == 0x20 && v6[1] == 0x01 && v6[2] <= 0x01)
            || (v6[0] == 0x20 && v6[1] == 0x02))
        {
            return false;
        }

        return true;
    }

    public static IReadOnlyList<string> NormalizeOperations(
        IReadOnlyList<string>? operations,
        IReadOnlyList<string> allowed)
    {
        if (operations is null || operations.Count == 0)
        {
            throw new OperationsValidationException("operations must contain at least one operation.");
        }

        var normalized = operations
            .Select(value => value?.Trim() ?? string.Empty)
            .Distinct(StringComparer.Ordinal)
            .OrderBy(value => value, StringComparer.Ordinal)
            .ToArray();
        if (normalized.Any(value => !allowed.Contains(value, StringComparer.Ordinal)))
        {
            throw new OperationsValidationException(
                "operations contains an operation outside the closed catalogue.");
        }

        return normalized;
    }

    public static string RequireGranteeId(string? value)
    {
        var id = value?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(id, 128))
        {
            throw new OperationsValidationException("granteeId must be a safe identifier.");
        }

        return id;
    }

    public static string RequireIdempotencyKey(string? value)
    {
        var key = value?.Trim() ?? string.Empty;
        if (!OperationsDefinitionValidator.IsSafeToken(key, 200))
        {
            throw new OperationsValidationException("idempotencyKey must be a safe token.");
        }

        return key;
    }

    public static string? OptionalSafeToken(string? value, string field, int max = 200)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var clean = value.Trim();
        if (!OperationsDefinitionValidator.IsSafeToken(clean, max))
        {
            throw new OperationsValidationException($"{field} must be a safe token.");
        }

        return clean;
    }
}
