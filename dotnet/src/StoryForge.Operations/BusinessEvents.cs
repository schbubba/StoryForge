using System.Text;
using System.Text.Json;

namespace StoryForge.Operations;

/// <summary>Approved stable dotted business event type registry (Phase 3 gate).</summary>
public static class BusinessEventTypes
{
    private static readonly HashSet<string> Registered = new(StringComparer.Ordinal)
    {
        "operation.created",
        "operation.updated",
        "operation.state_changed",
        "operation.closed",
        "operation.cancelled",
        "operation.link.created",
        "operation.link.removed",
        "record.created",
        "record.updated",
        "party.created",
        "party.updated",
        "team.created",
        "team.updated",
        "team.disabled",
        "queue.created",
        "queue.updated",
        "queue.disabled",
        "commitment.created",
        "commitment.due_changed",
        "commitment.fulfilled",
        "commitment.cancelled",
        "commitment.at_risk",
        "commitment.breached",
        "work_item.created",
        "work_item.updated",
        "work_item.status_changed",
        "work_item.assigned",
        "work_item.reassigned",
        "work_item.completed",
        "work_item.cancelled",
        "work_item.dependency_added",
        "work_item.dependency_removed",
        "work_item.decision_requested",
        "decision.recorded",
        "work_item.run_requested",
        "work_item.run_dispatched",
        "operation.run.requested",
        "operation.run.dispatched",
        "outbox.dispatch.failed",
        "run.queued",
        "run.started",
        "run.waiting_for_approval",
        "run.succeeded",
        "run.failed",
        "run.cancelled",
        "run.resumed",
        "run.changes_requested",
        "run.retry_requested",
        "run.resume_requested",
        "integration.event.received",
        "run.reconciled",
        "trigger.fired",
        "trigger.slot_skipped",
        "trigger.failed",
        "rule.run.failed",
        "notification.requested",
        "reservation.created",
        "reservation.changed",
        "reservation.cancelled",
    };

    public static IReadOnlyCollection<string> All { get; } =
        Array.AsReadOnly(Registered.OrderBy(value => value, StringComparer.Ordinal).ToArray());

    public static bool IsValid(string? value) =>
        !string.IsNullOrWhiteSpace(value) && Registered.Contains(value);
}

public static class BusinessEventSources
{
    public const string Internal = "internal";
    public const string Run = "run";
    public const string Integration = "integration";
    public const string User = "user";
    public const string System = "system";

    public static bool IsValid(string? value) =>
        value is Internal or Run or Integration or User or System;
}

public sealed record BusinessEventRecord(
    long Sequence,
    string EventId,
    string OrganizationId,
    string EventType,
    string SubjectType,
    string SubjectId,
    string Source,
    string? CorrelationId,
    string EventKey,
    string PayloadJson,
    DateTimeOffset OccurredAt,
    DateTimeOffset CreatedAt);

public sealed record BusinessEventPageRecord(
    IReadOnlyList<BusinessEventRecord> Items,
    string? NextCursor);

public sealed record BusinessEventDuplicateRecord(
    string OrganizationId,
    string EventKey,
    string EventType,
    long DuplicateCount,
    DateTimeOffset FirstDuplicateAt,
    DateTimeOffset LastDuplicateAt);

/// <summary>
/// Opaque Events API cursor: a versioned encoding of the last returned
/// organization sequence. One cursor shape for query and stream recovery.
/// </summary>
public static class BusinessEventCursor
{
    private const string Prefix = "seq:";

    public static string Encode(long sequence)
    {
        if (sequence <= 0)
        {
            throw new ArgumentOutOfRangeException(nameof(sequence));
        }

        return Convert.ToBase64String(
                Encoding.UTF8.GetBytes(Prefix + sequence.ToString(
                    System.Globalization.CultureInfo.InvariantCulture)))
            .TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    public static bool TryDecode(string? cursor, out long sequence)
    {
        sequence = 0;
        if (string.IsNullOrWhiteSpace(cursor) || cursor.Length > 64)
        {
            return false;
        }

        var normalized = cursor.Trim().Replace('-', '+').Replace('_', '/');
        var padding = normalized.Length % 4;
        if (padding > 0)
        {
            normalized = normalized.PadRight(normalized.Length + (4 - padding), '=');
        }

        try
        {
            var text = Encoding.UTF8.GetString(Convert.FromBase64String(normalized));
            if (!text.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return false;
            }

            return long.TryParse(
                    text[Prefix.Length..],
                    System.Globalization.NumberStyles.None,
                    System.Globalization.CultureInfo.InvariantCulture,
                    out sequence)
                && sequence > 0;
        }
        catch (FormatException)
        {
            return false;
        }
    }
}

/// <summary>
/// Safe business event payload rules from the Phase 3 gate: a JSON object of
/// at most 4096 serialized bytes, depth 2, 24 keys, 16 array items and 256
/// characters per string. Personal fields, free text, prompts, secrets and
/// artifact content are never accepted.
/// </summary>
public static class BusinessEventPayloadValidator
{
    public const int MaxBytes = 4096;
    public const int MaxDepth = 2;
    public const int MaxKeys = 24;
    public const int MaxArrayItems = 16;
    public const int MaxStringLength = 256;

    private static readonly HashSet<string> ForbiddenKeys = new(StringComparer.OrdinalIgnoreCase)
    {
        "title",
        "description",
        "name",
        "displayName",
        "prompt",
        "note",
        "content",
        "body",
        "message",
        "text",
        "email",
        "phone",
        "address",
        "contactReference",
        "secret",
        "token",
        "password",
        "credentials",
        "inputs",
        "fields",
        "data",
        "payload",
        "artifactContent",
        "freeText",
    };

    public static void Validate(string payloadJson)
    {
        if (string.IsNullOrWhiteSpace(payloadJson))
        {
            throw Invalid("Business event payload must be a JSON object.");
        }

        if (Encoding.UTF8.GetByteCount(payloadJson) > MaxBytes)
        {
            throw Invalid($"Business event payload exceeds {MaxBytes} serialized bytes.");
        }

        JsonDocument document;
        try
        {
            document = JsonDocument.Parse(payloadJson);
        }
        catch (JsonException)
        {
            throw Invalid("Business event payload is not valid JSON.");
        }

        using (document)
        {
            var root = document.RootElement;
            if (root.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("Business event payload must be a JSON object.");
            }

            var keys = 0;
            WalkObject(root, depth: 1, ref keys);
        }
    }

    private static void WalkObject(JsonElement element, int depth, ref int keys)
    {
        foreach (var property in element.EnumerateObject())
        {
            keys++;
            if (keys > MaxKeys)
            {
                throw Invalid($"Business event payload exceeds {MaxKeys} keys.");
            }

            if (string.IsNullOrWhiteSpace(property.Name) || property.Name.Length > 64)
            {
                throw Invalid("Business event payload has an invalid key.");
            }

            if (ForbiddenKeys.Contains(property.Name))
            {
                throw Invalid(
                    $"Business event payload key '{property.Name}' is not allowed.");
            }

            WalkValue(property.Value, depth + 1, ref keys);
        }
    }

    private static void WalkValue(JsonElement value, int depth, ref int keys)
    {
        switch (value.ValueKind)
        {
            case JsonValueKind.Object:
                if (depth > MaxDepth)
                {
                    throw Invalid(
                        $"Business event payload exceeds depth {MaxDepth}.");
                }

                WalkObject(value, depth, ref keys);
                return;
            case JsonValueKind.Array:
                if (depth > MaxDepth)
                {
                    throw Invalid(
                        $"Business event payload exceeds depth {MaxDepth}.");
                }

                if (value.GetArrayLength() > MaxArrayItems)
                {
                    throw Invalid(
                        $"Business event payload exceeds {MaxArrayItems} array items.");
                }

                foreach (var item in value.EnumerateArray())
                {
                    if (item.ValueKind is JsonValueKind.Object or JsonValueKind.Array)
                    {
                        throw Invalid(
                            $"Business event payload exceeds depth {MaxDepth}.");
                    }

                    WalkScalar(item);
                }

                return;
            case JsonValueKind.String:
            case JsonValueKind.Number:
            case JsonValueKind.True:
            case JsonValueKind.False:
            case JsonValueKind.Null:
                WalkScalar(value);
                return;
            default:
                throw Invalid("Business event payload has an unsupported value.");
        }
    }

    private static void WalkScalar(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            return;
        }

        var text = value.GetString() ?? string.Empty;
        if (text.Length > MaxStringLength)
        {
            throw Invalid(
                $"Business event payload string exceeds {MaxStringLength} characters.");
        }

        if (text.Any(character => char.IsControl(character)))
        {
            throw Invalid(
                "Business event payload strings must not contain control characters.");
        }
    }

    private static OperationsValidationException Invalid(string message) =>
        new(message, "operations.invalid-event-payload");
}
