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

            if (property.Name == "endpointUrl")
            {
                if (!Uri.TryCreate(text, UriKind.Absolute, out var uri)
                    || !uri.Scheme.Equals("https", StringComparison.OrdinalIgnoreCase)
                    || !string.IsNullOrEmpty(uri.UserInfo))
                {
                    throw new OperationsValidationException(
                        "endpointUrl must be an absolute https URL without credentials.");
                }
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
