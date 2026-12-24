using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoryForge.Operations;

public static partial class RuleDefinitionValidator
{

    public static RuleActionDefinition NormalizeAction(
        RuleActionDefinition? action,
        int index,
        Func<string, RuleRecordFieldMetadata?>? recordFields)
    {
        if (action is null)
        {
            throw Invalid($"actions[{index}] is required.");
        }

        var kind = action.Kind?.Trim() ?? string.Empty;
        if (!RuleCatalogue.IsValidActionKind(kind))
        {
            throw Invalid(
                $"actions[{index}]: action kind '{kind}' is not in the approved catalogue.");
        }

        var target = NormalizeMappings(action.Target, $"actions[{index}].target", recordFields);
        var fields = NormalizeMappings(action.Fields, $"actions[{index}].fields", recordFields);
        var inputs = NormalizeMappings(action.Inputs, $"actions[{index}].inputs", recordFields);

        var (allowedTarget, requiredTarget, allowedFields, requiredFields) =
            ActionShape(kind);
        RequireKeys(target, allowedTarget, requiredTarget, $"actions[{index}].target");
        if (string.Equals(kind, "event.emit", StringComparison.Ordinal) && target.Count != 0)
        {
            throw Invalid($"actions[{index}]: event.emit does not take a target.");
        }

        var isRecordUpdate = string.Equals(kind, "record.update", StringComparison.Ordinal);
        if (!isRecordUpdate)
        {
            RequireKeys(fields, allowedFields, requiredFields, $"actions[{index}].fields");
        }
        else
        {
            if (fields.Count == 0)
            {
                throw Invalid($"actions[{index}]: record.update requires at least one field.");
            }

            if (fields.Count > RuleCatalogue.MaxConditions)
            {
                throw Invalid(
                    $"actions[{index}]: record.update allows at most "
                    + $"{RuleCatalogue.MaxConditions} fields.");
            }

            foreach (var key in fields.Keys)
            {
                RequireSafeKey(key, $"actions[{index}].fields");
                var metadata = recordFields?.Invoke(key);
                if (metadata is null)
                {
                    throw Invalid(
                        $"actions[{index}]: record field '{key}' is not declared by a record type.");
                }

                if (string.Equals(metadata.Sensitivity, "personal", StringComparison.OrdinalIgnoreCase)
                    || string.Equals(metadata.Sensitivity, "financial", StringComparison.OrdinalIgnoreCase))
                {
                    throw Invalid(
                        $"actions[{index}]: record field '{key}' is sensitivity-tagged "
                        + "and not available to rules.");
                }

                if (!fields.TryGetValue(key, out var fieldValue))
                {
                    continue;
                }

                var expectedType = FieldType(metadata.Type);
                if (fieldValue.ValueKind == JsonValueKind.Object
                    && fieldValue.TryGetProperty("path", out var mappedPath)
                    && mappedPath.ValueKind == JsonValueKind.String)
                {
                    var actualType = ResolvePathType(
                        mappedPath.GetString(), recordFields, out var mappedError);
                    if (mappedError is not null)
                    {
                        throw Invalid($"actions[{index}].fields.{key}: {mappedError}");
                    }

                    if (expectedType != RulePathType.Any
                        && actualType != RulePathType.Any
                        && actualType != expectedType)
                    {
                        throw Invalid(
                            $"actions[{index}].fields.{key} path type does not match "
                            + $"record field '{key}'.");
                    }
                }
                else
                {
                    ValidateLiteralForType(
                        fieldValue, expectedType, $"actions[{index}].fields.{key}");
                    if (metadata.EnumValues is { Count: > 0 } enumValues
                        && fieldValue.ValueKind == JsonValueKind.String
                        && !enumValues.Contains(
                            fieldValue.GetString() ?? string.Empty, StringComparer.Ordinal))
                    {
                        throw Invalid(
                            $"actions[{index}].fields.{key} must be one of the declared "
                            + "record field values.");
                    }
                }
            }
        }

        if (inputs.Count > 0
            && !string.Equals(kind, "workflow.run.request", StringComparison.Ordinal))
        {
            throw Invalid(
                $"actions[{index}]: inputs are only allowed for workflow.run.request.");
        }

        if (inputs.Count > RuleCatalogue.MaxConditions)
        {
            throw Invalid(
                $"actions[{index}]: at most {RuleCatalogue.MaxConditions} input mappings are allowed.");
        }

        if (string.Equals(kind, "event.emit", StringComparison.Ordinal))
        {
            RequireLiteral(fields, "type", $"actions[{index}].fields");
            RequireLiteral(fields, "subjectType", $"actions[{index}].fields");
            RequireLiteral(fields, "severity", $"actions[{index}].fields");
            RequireLiteral(fields, "conditionKey", $"actions[{index}].fields");
            RequireLiteral(fields, "attentionType", $"actions[{index}].fields");
        }

        if (string.Equals(kind, "workflow.run.request", StringComparison.Ordinal))
        {
            RequireLiteral(fields, "workflowId", $"actions[{index}].fields");
            RequireLiteral(fields, "workflowVersion", $"actions[{index}].fields");
        }

        ValidateMappingTypes(index, kind, target, fields, recordFields);
        ValidateActionLiterals(index, kind, target, fields);
        return new RuleActionDefinition(kind, target, fields, inputs);
    }

    private static (IReadOnlyList<string> Target, IReadOnlyList<string> RequiredTarget,
        IReadOnlyList<string> Fields, IReadOnlyList<string> RequiredFields) ActionShape(string kind) =>
        kind switch
        {
            "work_item.create" => (["operationId", "queueId"], [], ["kind", "priority", "dueAt"], []),
            "work_item.update" => (["workItemId"], ["workItemId"], ["priority", "queueId", "dueAt"], []),
            "work_item.transition" => (["workItemId"], ["workItemId"], ["targetStatus", "blockedReasonCode"], ["targetStatus"]),
            "work_item.assign" => (["workItemId"], ["workItemId"], ["assigneeType", "assigneeId"], ["assigneeType", "assigneeId"]),
            "work_item.set_priority" => (["workItemId"], ["workItemId"], ["priority"], ["priority"]),
            "work_item.set_due" => (["workItemId"], ["workItemId"], ["dueAt"], ["dueAt"]),
            "operation.transition" => (["operationId"], ["operationId"], ["targetState"], ["targetState"]),
            "record.update" => (["recordId"], ["recordId"], [], []),
            "record.transition" => (["recordId"], ["recordId"], ["targetState"], ["targetState"]),
            "commitment.create" => (["operationId"], ["operationId"], ["kind", "dueAt", "timeZone", "responsiblePartyId"], []),
            "commitment.change_due" => (["commitmentId"], ["commitmentId"], ["dueAt", "timeZone"], []),
            "commitment.fulfill" => (["commitmentId"], ["commitmentId"], [], []),
            "commitment.cancel" => (["commitmentId"], ["commitmentId"], ["reasonCode"], []),
            "event.emit" => ([], [], ["type", "subjectType", "subjectId", "conditionKey", "attentionType", "severity"],
                ["type", "subjectType", "subjectId", "conditionKey", "attentionType", "severity"]),
            "workflow.run.request" => (["projectId"], ["projectId"], ["workflowId", "workflowVersion"],
                ["workflowId", "workflowVersion"]),
            "reservation.request" => (["resourceId", "operationId", "commitmentId", "workItemId"],
                ["resourceId"], ["startAt", "endAt", "quantity", "holdMinutes"],
                ["startAt", "endAt"]),
            _ => throw Invalid($"Action kind '{kind}' is not supported."),
        };

    private static void ValidateMappingTypes(
        int index,
        string kind,
        IReadOnlyDictionary<string, JsonElement> target,
        IReadOnlyDictionary<string, JsonElement> fields,
        Func<string, RuleRecordFieldMetadata?>? recordFields)
    {
        void Check(
            IReadOnlyDictionary<string, JsonElement> mappings,
            string key,
            RulePathType expected,
            string label)
        {
            if (!mappings.TryGetValue(key, out var value)
                || value.ValueKind != JsonValueKind.Object
                || !value.TryGetProperty("path", out var pathElement)
                || pathElement.ValueKind != JsonValueKind.String)
            {
                return;
            }

            var actual = ResolvePathType(pathElement.GetString(), recordFields, out var error);
            if (error is not null)
            {
                throw Invalid($"{label}.{key}: {error}");
            }

            if (actual != RulePathType.Any && actual != expected)
            {
                throw Invalid($"{label}.{key} path type does not match the field type.");
            }
        }

        foreach (var key in new[]
                 {
                     "operationId", "workItemId", "recordId", "commitmentId", "queueId",
                     "projectId", "resourceId",
                 })
        {
            Check(target, key, RulePathType.String, $"actions[{index}].target");
        }

        var stringFields = new[]
        {
            "priority", "targetState", "assigneeType", "assigneeId", "timeZone",
            "reasonCode", "blockedReasonCode", "conditionKey", "attentionType",
            "type", "subjectType", "severity", "kind", "subjectId", "queueId",
            "responsiblePartyId", "workflowId", "workflowVersion",
        };
        foreach (var key in stringFields)
        {
            Check(fields, key, RulePathType.String, $"actions[{index}].fields");
        }

        Check(fields, "dueAt", RulePathType.Timestamp, $"actions[{index}].fields");
        Check(fields, "startAt", RulePathType.Timestamp, $"actions[{index}].fields");
        Check(fields, "endAt", RulePathType.Timestamp, $"actions[{index}].fields");
        Check(fields, "quantity", RulePathType.Number, $"actions[{index}].fields");
        Check(fields, "holdMinutes", RulePathType.Number, $"actions[{index}].fields");
    }

    private static void RequireLiteral(
        IReadOnlyDictionary<string, JsonElement> mappings,
        string key,
        string label)
    {
        if (mappings.TryGetValue(key, out var value) && !IsLiteralMapping(value))
        {
            throw Invalid($"{label}.{key} must be a literal value.");
        }
    }

    private static void ValidateActionLiterals(
        int index,
        string kind,
        IReadOnlyDictionary<string, JsonElement> target,
        IReadOnlyDictionary<string, JsonElement> fields)
    {
        foreach (var (key, value) in target)
        {
            if (IsLiteralMapping(value))
            {
                RequireLiteralId(value, $"actions[{index}].target.{key}");
            }
        }

        if (kind is "work_item.update" or "commitment.change_due"
            && fields.Count == 0)
        {
            throw Invalid($"actions[{index}]: {kind} requires at least one field.");
        }

        foreach (var (key, value) in fields)
        {
            if (!IsLiteralMapping(value))
            {
                continue;
            }

            switch (key)
            {
                case "priority":
                    var priority = LiteralString(value, $"actions[{index}].fields.{key}");
                    if (!WorkItemPriorities.IsValid(priority))
                    {
                        throw Invalid(
                            $"actions[{index}]: priority must be low, normal, high or urgent.");
                    }

                    break;
                case "targetStatus":
                    var status = LiteralString(value, $"actions[{index}].fields.{key}");
                    if (status is not ("open" or "assigned" or "in_progress" or "blocked"))
                    {
                        throw Invalid(
                            $"actions[{index}]: work_item.transition targetStatus must be "
                            + "open, assigned, in_progress or blocked.");
                    }

                    break;
                case "assigneeType":
                    var assigneeType = LiteralString(value, $"actions[{index}].fields.{key}");
                    if (!WorkItemAssigneeTypes.IsValid(assigneeType))
                    {
                        throw Invalid(
                            $"actions[{index}]: assigneeType must be person, team or queue.");
                    }

                    break;
                case "severity":
                    var severity = LiteralString(value, $"actions[{index}].fields.{key}");
                    if (!RuleNotificationValues.IsValidSeverity(severity))
                    {
                        throw Invalid(
                            $"actions[{index}]: severity must be low, normal, high or urgent.");
                    }

                    break;
                case "subjectType":
                    var subjectType = LiteralString(value, $"actions[{index}].fields.{key}");
                    if (!RuleNotificationValues.IsValidSubjectType(subjectType))
                    {
                        throw Invalid(
                            $"actions[{index}]: subjectType is not an allowed notification subject.");
                    }

                    break;
                case "type":
                    var eventType = LiteralString(value, $"actions[{index}].fields.{key}");
                    if (!string.Equals(eventType, "notification.requested", StringComparison.Ordinal))
                    {
                        throw Invalid(
                            $"actions[{index}]: event.emit type must be notification.requested.");
                    }

                    break;
                case "targetState":
                case "blockedReasonCode":
                case "reasonCode":
                case "conditionKey":
                case "attentionType":
                case "kind":
                    RequireLiteralToken(value, $"actions[{index}].fields.{key}", 64);
                    break;
                case "dueAt":
                case "startAt":
                case "endAt":
                    RequireLiteralTimestamp(value, $"actions[{index}].fields.{key}");
                    break;
                case "quantity":
                    RequireLiteralIntegerRange(
                        value, $"actions[{index}].fields.{key}", 1, 100000);
                    break;
                case "holdMinutes":
                    RequireLiteralIntegerRange(
                        value, $"actions[{index}].fields.{key}", 1, 10080);
                    break;
                case "timeZone":
                    var zone = LiteralString(value, $"actions[{index}].fields.{key}");
                    if (!IsValidTimeZone(zone))
                    {
                        throw Invalid(
                            $"actions[{index}]: timeZone '{zone}' is not a valid IANA time zone.");
                    }

                    break;
                case "workflowId":
                case "workflowVersion":
                    RequireLiteralToken(value, $"actions[{index}].fields.{key}", 128);
                    break;
                case "assigneeId":
                case "queueId":
                case "subjectId":
                case "responsiblePartyId":
                    RequireLiteralId(value, $"actions[{index}].fields.{key}");
                    break;
                default:
                    if (kind == "record.update")
                    {
                        RequireLiteralScalar(value, $"actions[{index}].fields.{key}");
                    }

                    break;
            }
        }
    }

    private static Dictionary<string, JsonElement> NormalizeMappings(
        IReadOnlyDictionary<string, JsonElement>? mappings,
        string label,
        Func<string, RuleRecordFieldMetadata?>? recordFields)
    {
        var result = new Dictionary<string, JsonElement>(StringComparer.Ordinal);
        if (mappings is null)
        {
            return result;
        }

        if (mappings.Count > 24)
        {
            throw Invalid($"{label} allows at most 24 mappings.");
        }

        foreach (var (key, value) in mappings)
        {
            RequireSafeKey(key, label);
            if (value.ValueKind == JsonValueKind.Object)
            {
                if (value.EnumerateObject().Count() != 1
                    || !value.TryGetProperty("path", out var pathElement)
                    || pathElement.ValueKind != JsonValueKind.String)
                {
                    throw Invalid(
                        $"{label}.{key} must be a scalar literal or a {{\"path\"}} mapping.");
                }

                var path = pathElement.GetString()?.Trim() ?? string.Empty;
                ValidateMappingPath(path, recordFields);
                result[key] = JsonSerializer.SerializeToElement(
                    new Dictionary<string, object?> { ["path"] = path },
                    OperationsJson.Options);
                continue;
            }

            if (value.ValueKind is JsonValueKind.String
                or JsonValueKind.Number
                or JsonValueKind.True
                or JsonValueKind.False)
            {
                if (value.ValueKind == JsonValueKind.String)
                {
                    RequireSafeLiteralString(value.GetString() ?? string.Empty, $"{label}.{key}");
                }

                result[key] = value.Clone();
                continue;
            }

            throw Invalid(
                $"{label}.{key} must be a scalar literal or a {{\"path\"}} mapping.");
        }

        return result;
    }

    private static void RequireKeys(
        IReadOnlyDictionary<string, JsonElement> mappings,
        IReadOnlyList<string> allowed,
        IReadOnlyList<string> required,
        string label)
    {
        foreach (var key in mappings.Keys)
        {
            if (!allowed.Contains(key, StringComparer.Ordinal))
            {
                throw Invalid($"{label} key '{key}' is not allowed.");
            }
        }

        foreach (var key in required)
        {
            if (!mappings.ContainsKey(key))
            {
                throw Invalid($"{label} key '{key}' is required.");
            }
        }
    }
}
