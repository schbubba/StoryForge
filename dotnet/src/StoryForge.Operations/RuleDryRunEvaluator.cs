using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoryForge.Operations;

public static class RuleDryRunEvaluator
{
    public static RuleDryRunResult Evaluate(
        RuleRecord rule,
        RuleSampleEvent sample,
        DateTimeOffset now,
        IReadOnlyDictionary<string, JsonElement>? state = null)
    {
        var triggerMatched = TriggerMatches(rule.Trigger.Definition, sample);
        var results = new List<RuleDryRunConditionResult>(rule.Conditions.Count);
        var allMatched = triggerMatched;
        for (var index = 0; index < rule.Conditions.Count; index++)
        {
            var condition = rule.Conditions[index];
            var matched = ConditionMatches(condition, sample, now, state);
            results.Add(new RuleDryRunConditionResult(
                index, condition.Path, condition.Operator, matched));
            allMatched = allMatched && matched;
        }

        var planned = rule.Actions
            .Select((action, index) => new RuleDryRunPlannedAction(
                index,
                action.Kind,
                ResolveMappings(action.Target, sample, now, state),
                ResolveMappings(action.Fields, sample, now, state),
                ResolveMappings(action.Inputs, sample, now, state)))
            .ToArray();
        return new RuleDryRunResult(
            rule.RuleId,
            rule.Version,
            rule.Trigger.Kind,
            triggerMatched,
            allMatched,
            results,
            planned);
    }

    public static JsonElement ResolveMappings(
        IReadOnlyDictionary<string, JsonElement>? mappings,
        RuleSampleEvent sample,
        DateTimeOffset now,
        IReadOnlyDictionary<string, JsonElement>? state = null)
    {
        var resolved = new Dictionary<string, object?>(StringComparer.Ordinal);
        if (mappings is not null)
        {
            foreach (var (key, value) in mappings)
            {
                if (value.ValueKind == JsonValueKind.Object
                    && value.TryGetProperty("path", out var pathElement)
                    && pathElement.ValueKind == JsonValueKind.String)
                {
                    var path = pathElement.GetString() ?? string.Empty;
                    var field = ResolveSamplePath(path, sample, now, state);
                    resolved[key] = field is null ? null : field.Value.Clone();
                    continue;
                }

                resolved[key] = value.Clone();
            }
        }

        return JsonSerializer.SerializeToElement(resolved, OperationsJson.Options);
    }

    private static bool TriggerMatches(
        RuleTriggerDefinition trigger,
        RuleSampleEvent sample)
    {
        if (!string.Equals(trigger.Kind, RuleTriggerKinds.Event, StringComparison.Ordinal))
        {
            return true;
        }

        if (!string.Equals(trigger.EventType, sample.EventType, StringComparison.Ordinal))
        {
            return false;
        }

        if (trigger.Source is not null
            && !string.Equals(trigger.Source, sample.Source, StringComparison.Ordinal))
        {
            return false;
        }

        return trigger.SubjectType is null
            || string.Equals(trigger.SubjectType, sample.SubjectType, StringComparison.Ordinal);
    }

    private static bool ConditionMatches(
        RuleConditionDefinition condition,
        RuleSampleEvent sample,
        DateTimeOffset now,
        IReadOnlyDictionary<string, JsonElement>? state)
    {
        var left = ResolveSamplePath(condition.Path, sample, now, state);
        var pathType = FixedType(condition.Path);
        if (string.Equals(condition.Operator, "is empty", StringComparison.Ordinal))
        {
            return IsEmpty(left);
        }

        if (IsMissing(left))
        {
            return false;
        }

        JsonElement right;
        RulePathType rightType = RulePathType.Any;
        if (!string.IsNullOrWhiteSpace(condition.ValuePath))
        {
            var value = ResolveSamplePath(condition.ValuePath, sample, now, state);
            if (IsMissing(value))
            {
                return false;
            }

            right = value!.Value;
            rightType = FixedType(condition.ValuePath);
        }
        else
        {
            right = condition.Value!.Value;
        }

        return condition.Operator switch
        {
            "==" => Equal(left!.Value, right, pathType, rightType),
            "!=" => !Equal(left!.Value, right, pathType, rightType),
            "<" or "<=" or ">" or ">=" => Compare(
                left!.Value, right, pathType, rightType, condition.Operator),
            "contains" => Contains(left!.Value, right, pathType, rightType),
            "in" => InList(left!.Value, right, pathType, rightType),
            _ => false,
        };
    }

    private static JsonElement? ResolveSamplePath(
        string path,
        RuleSampleEvent sample,
        DateTimeOffset now,
        IReadOnlyDictionary<string, JsonElement>? state)
    {
        if (state is not null
            && !path.StartsWith("event.", StringComparison.Ordinal)
            && !string.Equals(path, "evaluation.now", StringComparison.Ordinal)
            && state.TryGetValue(path, out var stateValue))
        {
            return stateValue.Clone();
        }

        return path switch
        {
            "event.type" => Text(sample.EventType),
            "event.source" => Text(sample.Source),
            "event.subject.type" => Text(sample.SubjectType),
            "event.subject.id" => Text(sample.SubjectId),
            "event.correlationId" => Text(sample.CorrelationId),
            "evaluation.now" => Text(now.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture)),
            _ when path.StartsWith("event.payload.", StringComparison.Ordinal) => ResolvePayload(
                path["event.payload.".Length..], sample),
            _ => null,
        };
    }

    private static JsonElement? ResolvePayload(string key, RuleSampleEvent sample)
    {
        if (sample.Payload is not { } payload
            || payload.ValueKind != JsonValueKind.Object
            || !payload.TryGetProperty(key, out var value))
        {
            return null;
        }

        return value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined
            ? null
            : value.Clone();
    }

    private static RulePathType FixedType(string path) =>
        RuleDefinitionValidator.ResolvePathType(path, _ => null, out _);

    private static bool IsMissing(JsonElement? value) =>
        value is null
        || value.Value.ValueKind is JsonValueKind.Null or JsonValueKind.Undefined;

    private static bool IsEmpty(JsonElement? value)
    {
        if (IsMissing(value))
        {
            return true;
        }

        var element = value!.Value;
        return element.ValueKind switch
        {
            JsonValueKind.String => (element.GetString() ?? string.Empty).Length == 0,
            JsonValueKind.Array => element.GetArrayLength() == 0,
            _ => false,
        };
    }

    private static bool Equal(
        JsonElement left,
        JsonElement right,
        RulePathType leftType,
        RulePathType rightType)
    {
        if (leftType == RulePathType.Timestamp
            && TryTimestamp(left, out var leftInstant)
            && TryTimestamp(right, out var rightInstant))
        {
            return leftInstant == rightInstant;
        }

        if (left.ValueKind == JsonValueKind.Number && right.ValueKind == JsonValueKind.Number)
        {
            return left.GetDecimal() == right.GetDecimal();
        }

        if (left.ValueKind == JsonValueKind.String && right.ValueKind == JsonValueKind.String)
        {
            return string.Equals(
                left.GetString(), right.GetString(), StringComparison.Ordinal);
        }

        if (left.ValueKind is JsonValueKind.True or JsonValueKind.False
            && right.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return left.GetBoolean() == right.GetBoolean();
        }

        return false;
    }

    private static bool Compare(
        JsonElement left,
        JsonElement right,
        RulePathType leftType,
        RulePathType rightType,
        string op)
    {
        int comparison;
        if (leftType == RulePathType.String && left.ValueKind == JsonValueKind.String
            && right.ValueKind == JsonValueKind.String)
        {
            comparison = string.CompareOrdinal(left.GetString(), right.GetString());
        }
        else if (leftType is RulePathType.Timestamp or RulePathType.Any
            && TryTimestamp(left, out var leftInstant)
            && TryTimestamp(right, out var rightInstant))
        {
            comparison = leftInstant.CompareTo(rightInstant);
        }
        else if (left.ValueKind == JsonValueKind.Number
            && right.ValueKind == JsonValueKind.Number)
        {
            comparison = left.GetDecimal().CompareTo(right.GetDecimal());
        }
        else if (leftType == RulePathType.Any
            && left.ValueKind == JsonValueKind.String
            && right.ValueKind == JsonValueKind.String)
        {
            comparison = string.CompareOrdinal(left.GetString(), right.GetString());
        }
        else
        {
            return false;
        }

        return op switch
        {
            "<" => comparison < 0,
            "<=" => comparison <= 0,
            ">" => comparison > 0,
            ">=" => comparison >= 0,
            _ => false,
        };
    }

    private static bool Contains(
        JsonElement left,
        JsonElement right,
        RulePathType leftType,
        RulePathType rightType)
    {
        if (left.ValueKind == JsonValueKind.String && right.ValueKind == JsonValueKind.String)
        {
            return (left.GetString() ?? string.Empty).Contains(
                right.GetString() ?? string.Empty, StringComparison.Ordinal);
        }

        if (left.ValueKind == JsonValueKind.Array)
        {
            foreach (var item in left.EnumerateArray())
            {
                if (Equal(item, right, RulePathType.Any, rightType))
                {
                    return true;
                }
            }
        }

        return false;
    }

    private static bool InList(
        JsonElement left,
        JsonElement right,
        RulePathType leftType,
        RulePathType rightType)
    {
        if (right.ValueKind != JsonValueKind.Array)
        {
            return false;
        }

        foreach (var item in right.EnumerateArray())
        {
            if (Equal(left, item, leftType, RulePathType.Any))
            {
                return true;
            }
        }

        return false;
    }

    private static JsonElement? Text(string? value)
    {
        if (value is null)
        {
            return null;
        }

        return JsonSerializer.SerializeToElement(value, OperationsJson.Options);
    }

    private static bool TryTimestamp(JsonElement value, out DateTimeOffset instant)
    {
        instant = default;
        if (value.ValueKind != JsonValueKind.String)
        {
            return false;
        }

        return DateTimeOffset.TryParse(
            value.GetString(),
            CultureInfo.InvariantCulture,
            DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
            out instant);
    }
}
