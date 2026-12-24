using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoryForge.Operations;

public static partial class RuleDefinitionValidator
{

    public static RuleTriggerDefinition NormalizeTrigger(RuleTriggerDefinition trigger)
    {
        var kind = RequireSafeToken(trigger.Kind, "trigger.kind", 16);
        if (!RuleTriggerKinds.IsValid(kind))
        {
            throw Invalid("trigger.kind must be 'event' or 'time'.");
        }

        if (string.Equals(kind, RuleTriggerKinds.Event, StringComparison.Ordinal))
        {
            RejectTimeFields(trigger);
            var eventType = RequireSafeToken(
                trigger.EventType, "trigger.eventType", 128);
            if (!BusinessEventTypes.IsValid(eventType))
            {
                throw Invalid(
                    $"trigger.eventType '{eventType}' is not in the approved registry.");
            }

            string? source = null;
            if (!string.IsNullOrWhiteSpace(trigger.Source))
            {
                source = trigger.Source.Trim();
                if (!BusinessEventSources.IsValid(source))
                {
                    throw Invalid("trigger.source is not a valid business event source.");
                }
            }

            var subjectType = string.IsNullOrWhiteSpace(trigger.SubjectType)
                ? null
                : RequireSafeToken(trigger.SubjectType, "trigger.subjectType", 64);
            return new RuleTriggerDefinition(
                RuleTriggerKinds.Event,
                EventType: eventType,
                Source: source,
                SubjectType: subjectType);
        }

        RejectEventFields(trigger);
        var hasFixed = trigger.FixedAt is not null;
        var hasInterval = trigger.IntervalSeconds is not null;
        var hasWeekly = trigger.DaysOfWeek is not null || trigger.LocalTime is not null;
        var hasOffset = trigger.Reference is not null || trigger.OffsetSeconds is not null;
        var shapes = (hasFixed ? 1 : 0) + (hasInterval ? 1 : 0)
            + (hasWeekly ? 1 : 0) + (hasOffset ? 1 : 0);
        if (shapes != 1)
        {
            throw Invalid(
                "A time trigger must have exactly one of fixedAt, intervalSeconds, "
                + "daysOfWeek/localTime, or reference/offsetSeconds.");
        }

        if (hasFixed)
        {
            if (trigger.FixedAt!.Value.Offset != TimeSpan.Zero)
            {
                throw Invalid("trigger.fixedAt must be a UTC instant.");
            }

            if (trigger.TimeZone is not null)
            {
                throw Invalid("trigger.timeZone is only allowed for weekly schedules.");
            }

            if (trigger.ReferenceId is not null)
            {
                throw Invalid("trigger.referenceId is only allowed for relative time triggers.");
            }

            return new RuleTriggerDefinition(
                RuleTriggerKinds.Time,
                FixedAt: trigger.FixedAt.Value.ToUniversalTime());
        }

        if (hasInterval)
        {
            var seconds = trigger.IntervalSeconds!.Value;
            if (seconds < RuleCatalogue.MinIntervalSeconds
                || seconds > RuleCatalogue.MaxOffsetSeconds)
            {
                throw Invalid(
                    $"trigger.intervalSeconds must be between "
                    + $"{RuleCatalogue.MinIntervalSeconds} and {RuleCatalogue.MaxOffsetSeconds}.");
            }

            if (trigger.TimeZone is not null)
            {
                throw Invalid("trigger.timeZone is only allowed for weekly schedules.");
            }

            if (trigger.ReferenceId is not null)
            {
                throw Invalid("trigger.referenceId is only allowed for relative time triggers.");
            }

            return new RuleTriggerDefinition(
                RuleTriggerKinds.Time,
                IntervalSeconds: seconds);
        }

        if (hasWeekly)
        {
            if (trigger.DaysOfWeek is null
                || trigger.DaysOfWeek.Count == 0
                || trigger.DaysOfWeek.Count > 7)
            {
                throw Invalid(
                    "trigger.daysOfWeek must contain between 1 and 7 weekdays.");
            }

            var days = new List<string>();
            foreach (var day in trigger.DaysOfWeek)
            {
                var normalized = day?.Trim().ToLowerInvariant();
                if (normalized is null
                    || !RuleCatalogue.Weekdays.Contains(normalized, StringComparer.Ordinal)
                    || days.Contains(normalized, StringComparer.Ordinal))
                {
                    throw Invalid(
                        "trigger.daysOfWeek must contain unique values "
                        + "mon, tue, wed, thu, fri, sat or sun.");
                }

                days.Add(normalized);
            }

            if (string.IsNullOrWhiteSpace(trigger.LocalTime)
                || !LocalTime.IsMatch(trigger.LocalTime.Trim()))
            {
                throw Invalid("trigger.localTime must use HH:mm in 24-hour time.");
            }

            if (string.IsNullOrWhiteSpace(trigger.TimeZone))
            {
                throw Invalid(
                    "trigger.timeZone is required for a weekly schedule.");
            }

            var zone = trigger.TimeZone.Trim();
            if (!IsValidTimeZone(zone))
            {
                throw Invalid(
                    $"trigger.timeZone '{zone}' is not a valid IANA time zone.");
            }

            if (trigger.ReferenceId is not null)
            {
                throw Invalid("trigger.referenceId is only allowed for relative time triggers.");
            }

            return new RuleTriggerDefinition(
                RuleTriggerKinds.Time,
                DaysOfWeek: days,
                LocalTime: trigger.LocalTime.Trim(),
                TimeZone: zone);
        }

        if (string.IsNullOrWhiteSpace(trigger.Reference)
            || !RuleCatalogue.TimeReferences.Contains(
                trigger.Reference.Trim(), StringComparer.Ordinal))
        {
            throw Invalid(
                "trigger.reference must be commitment.due_at, "
                + "commitment.service_window_start, commitment.service_window_end "
                + "or work_item.due_at.");
        }

        if (trigger.OffsetSeconds is null)
        {
            throw Invalid(
                "trigger.offsetSeconds is required for a relative time trigger.");
        }

        var offset = trigger.OffsetSeconds.Value;
        if (offset == 0
            || Math.Abs(offset) > RuleCatalogue.MaxOffsetSeconds)
        {
            throw Invalid(
                "trigger.offsetSeconds must be non-zero and between 1 second and 365 days.");
        }

        if (trigger.TimeZone is not null)
        {
            throw Invalid("trigger.timeZone is only allowed for weekly schedules.");
        }

        string? referenceId = null;
        if (!string.IsNullOrWhiteSpace(trigger.ReferenceId))
        {
            referenceId = RequireIdentifier(
                trigger.ReferenceId, "trigger.referenceId", 128);
        }

        return new RuleTriggerDefinition(
            RuleTriggerKinds.Time,
            Reference: trigger.Reference.Trim(),
            OffsetSeconds: offset,
            ReferenceId: referenceId);
    }

    public static RuleConditionDefinition NormalizeCondition(
        RuleConditionDefinition? condition,
        int index,
        Func<string, RuleRecordFieldMetadata?>? recordFields)
    {
        if (condition is null)
        {
            throw Invalid($"conditions[{index}] is required.");
        }

        var path = condition.Path?.Trim() ?? string.Empty;
        var pathType = ResolvePathType(path, recordFields, out var pathError);
        if (pathError is not null)
        {
            throw Invalid($"conditions[{index}]: {pathError}");
        }

        var op = condition.Operator?.Trim() ?? string.Empty;
        if (!RuleCatalogue.IsValidOperator(op))
        {
            throw Invalid(
                $"conditions[{index}]: operator '{op}' is not in the approved operator set.");
        }

        if (string.Equals(op, "within business hours", StringComparison.Ordinal))
        {
            throw Invalid(
                $"conditions[{index}]: operator 'within business hours' requires a governing "
                + "calendar and is rejected until Phase 4.");
        }

        var hasValue = condition.Value is { } value
            && value.ValueKind is not (JsonValueKind.Undefined or JsonValueKind.Null);
        var hasPath = !string.IsNullOrWhiteSpace(condition.ValuePath);
        if (string.Equals(op, "is empty", StringComparison.Ordinal))
        {
            if (hasValue || hasPath)
            {
                throw Invalid(
                    $"conditions[{index}]: 'is empty' does not take an operand.");
            }

            return new RuleConditionDefinition(path, op);
        }

        if (hasValue == hasPath)
        {
            throw Invalid(
                $"conditions[{index}]: provide exactly one of value or valuePath.");
        }

        if (hasPath)
        {
            var otherPath = condition.ValuePath!.Trim();
            var otherType = ResolvePathType(otherPath, recordFields, out var otherError);
            if (otherError is not null)
            {
                throw Invalid($"conditions[{index}]: {otherError}");
            }

            if (string.Equals(op, "in", StringComparison.Ordinal))
            {
                throw Invalid(
                    $"conditions[{index}]: 'in' requires a literal list value.");
            }

            ValidateOperandTypes(index, op, pathType, otherType);
            return new RuleConditionDefinition(path, op, ValuePath: otherPath);
        }

        var operand = condition.Value!.Value;
        if (string.Equals(op, "in", StringComparison.Ordinal))
        {
            if (operand.ValueKind != JsonValueKind.Array)
            {
                throw Invalid(
                    $"conditions[{index}]: 'in' requires a literal list value.");
            }

            var count = operand.GetArrayLength();
            if (count == 0 || count > RuleCatalogue.MaxListItems)
            {
                throw Invalid(
                    $"conditions[{index}]: 'in' list must contain 1 to "
                    + $"{RuleCatalogue.MaxListItems} scalars.");
            }

            foreach (var item in operand.EnumerateArray())
            {
                ValidateScalar(item, $"conditions[{index}].value");
                ValidateLiteralForType(item, pathType, $"conditions[{index}].value");
            }

            return new RuleConditionDefinition(path, op, operand.Clone());
        }

        ValidateScalar(operand, $"conditions[{index}].value");
        ValidateOperatorForType(index, op, pathType);
        ValidateLiteralForType(operand, pathType, $"conditions[{index}].value");
        return new RuleConditionDefinition(path, op, operand.Clone());
    }

    private static void RejectTimeFields(RuleTriggerDefinition trigger)
    {
                    if (trigger.FixedAt is not null
                || trigger.IntervalSeconds is not null
                || trigger.DaysOfWeek is not null
                || trigger.LocalTime is not null
                || trigger.TimeZone is not null
                || trigger.Reference is not null
                || trigger.OffsetSeconds is not null
                || trigger.ReferenceId is not null)
        {
            throw Invalid("An event trigger cannot include time condition fields.");
        }
    }

    private static void RejectEventFields(RuleTriggerDefinition trigger)
    {
        if (trigger.EventType is not null
            || trigger.Source is not null
            || trigger.SubjectType is not null)
        {
            throw Invalid("A time trigger cannot include event filter fields.");
        }
    }
}
