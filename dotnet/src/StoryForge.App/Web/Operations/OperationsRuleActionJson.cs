using System.Globalization;
using System.Text.Json;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal static class OperationsRuleActionJson
{
    internal static string TargetTypeFor(string kind) => kind switch
    {
        "work_item.create" or "work_item.update" or "work_item.transition"
            or "work_item.assign" or "work_item.set_priority"
            or "work_item.set_due" => "work_item",
        "operation.transition" => "operation",
        "record.update" or "record.transition" => "record",
        "commitment.create" or "commitment.change_due"
            or "commitment.fulfill" or "commitment.cancel" => "commitment",
        "workflow.run.request" => "outbox",
        "event.emit" => "event",
        "reservation.request" => "reservation",
        _ => "rule",
    };

    internal static string? TargetIdFor(
        string kind,
        JsonElement target) => kind switch
    {
        "work_item.create" => null,
        "operation.transition" => ResultString(target, "operationId"),
        "workflow.run.request" => null,
        "reservation.request" => null,
        _ => ResultString(target, "workItemId")
            ?? ResultString(target, "recordId")
            ?? ResultString(target, "commitmentId")
            ?? ResultString(target, "operationId"),
    };

    internal static string RequiredTarget(JsonElement target, string key) =>
        RequiredString(target, key);

    internal static string RequiredString(JsonElement obj, string key)
    {
        if (obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString()))
        {
            return value.GetString()!;
        }

        throw new OperationsValidationException("action.invalid-fields");
    }

    internal static string? PlannedString(JsonElement obj, string key) =>
        obj.ValueKind == JsonValueKind.Object
            && obj.TryGetProperty(key, out var value)
            && value.ValueKind == JsonValueKind.String
            && !string.IsNullOrWhiteSpace(value.GetString())
                ? value.GetString()
                : null;

    internal static string? ResultString(JsonElement obj, string key) =>
        PlannedString(obj, key);

    internal static DateTimeOffset? PlannedTimestamp(JsonElement obj, string key)
    {
        if (obj.ValueKind != JsonValueKind.Object
            || !obj.TryGetProperty(key, out var value)
            || value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        if (value.ValueKind != JsonValueKind.String)
        {
            throw new OperationsValidationException("action.invalid-fields");
        }

        return ParseTimestamp(value.GetString());
    }

    internal static DateTimeOffset ParseTimestamp(string? value)
    {
        if (DateTimeOffset.TryParse(
                value,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            return parsed.ToUniversalTime();
        }

        throw new OperationsValidationException("action.invalid-fields");
    }
}
