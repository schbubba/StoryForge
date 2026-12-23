using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoryForge.Operations;

public static class RuleStates
{
    public const string Enabled = "enabled";
    public const string Disabled = "disabled";

    public static bool IsValid(string? value) => value is Enabled or Disabled;
}

public static class RuleTriggerKinds
{
    public const string Event = "event";
    public const string Time = "time";

    public static bool IsValid(string? value) => value is Event or Time;
}

public static class RuleNotificationValues
{
    public static readonly IReadOnlyCollection<string> Severities =
        Array.AsReadOnly(new[] { "low", "normal", "high", "urgent" });

    public static readonly IReadOnlyCollection<string> SubjectTypes =
        Array.AsReadOnly(new[] { "operation", "work_item", "commitment", "run", "record", "reservation" });

    public static bool IsValidSeverity(string? value) =>
        value is not null && Severities.Contains(value, StringComparer.Ordinal);

    public static bool IsValidSubjectType(string? value) =>
        value is not null && SubjectTypes.Contains(value, StringComparer.Ordinal);
}

/// <summary>The closed Phase 3 rule catalogue (version phase3-v1).</summary>
public static class RuleCatalogue
{
    public const string Version = "phase3-v1";
    public const int MaxConditions = 16;
    public const int MaxActions = 8;
    public const int MaxListItems = 64;
    public const long MinIntervalSeconds = 60;
    public const long MaxOffsetSeconds = 365L * 24 * 60 * 60;

    public static readonly IReadOnlyList<string> Operators =
    [
        "==",
        "!=",
        "<",
        "<=",
        ">",
        ">=",
        "contains",
        "in",
        "is empty",
        "within business hours",
    ];

    public static readonly IReadOnlyList<string> ActionKinds =
    [
        "work_item.create",
        "work_item.update",
        "work_item.transition",
        "work_item.assign",
        "work_item.set_priority",
        "work_item.set_due",
        "operation.transition",
        "record.update",
        "record.transition",
        "commitment.create",
        "commitment.change_due",
        "commitment.fulfill",
        "commitment.cancel",
        "event.emit",
        "workflow.run.request",
        "reservation.request",
    ];

    public static readonly IReadOnlyList<string> TimeReferences =
    [
        "commitment.due_at",
        "commitment.service_window_start",
        "commitment.service_window_end",
        "work_item.due_at",
    ];

    public static readonly IReadOnlyList<string> Weekdays =
        ["mon", "tue", "wed", "thu", "fri", "sat", "sun"];

    public static bool IsValidOperator(string? value) =>
        value is not null && Operators.Contains(value, StringComparer.Ordinal);

    public static bool IsValidActionKind(string? value) =>
        value is not null && ActionKinds.Contains(value, StringComparer.Ordinal);
}

public sealed record RuleDraft(
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Name,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Description,
    RuleTriggerDefinition? Trigger,
    IReadOnlyList<RuleConditionDefinition>? Conditions,
    IReadOnlyList<RuleActionDefinition>? Actions,
    string? AutomationIdentityId,
    string? CatalogueVersion = null);

public sealed record RuleTriggerDefinition(
    string? Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? EventType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Source = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SubjectType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] DateTimeOffset? FixedAt = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? IntervalSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] IReadOnlyList<string>? DaysOfWeek = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? LocalTime = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? TimeZone = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Reference = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] long? OffsetSeconds = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ReferenceId = null);

public sealed record RuleConditionDefinition(
    string Path,
    string Operator,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Value = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? ValuePath = null);

public sealed record RuleActionDefinition(
    string Kind,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, JsonElement>? Target = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, JsonElement>? Fields = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)]
    IReadOnlyDictionary<string, JsonElement>? Inputs = null);

public sealed record RuleRecordFieldMetadata(
    string Name,
    string? Sensitivity,
    string? Type = null,
    IReadOnlyList<string>? EnumValues = null);

public sealed record RuleSampleEvent(
    string? EventType,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? Source = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SubjectType = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? SubjectId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] string? CorrelationId = null,
    [property: JsonIgnore(Condition = JsonIgnoreCondition.WhenWritingNull)] JsonElement? Payload = null);

public sealed record RuleRecord(
    string RuleId,
    string OrganizationId,
    string? OwnerUserId,
    string Name,
    string? Description,
    string Status,
    int CurrentVersion,
    int Version,
    RuleTriggerRecord Trigger,
    IReadOnlyList<RuleConditionDefinition> Conditions,
    IReadOnlyList<RuleActionDefinition> Actions,
    string AutomationIdentityId,
    string CatalogueVersion,
    DateTimeOffset VersionCreatedAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record RuleSummaryRecord(
    string RuleId,
    string OrganizationId,
    string? OwnerUserId,
    string Name,
    string? Description,
    string Status,
    int CurrentVersion,
    string TriggerId,
    string TriggerKind,
    string AutomationIdentityId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record RuleTriggerRecord(
    string TriggerId,
    string OrganizationId,
    string RuleId,
    int RuleVersion,
    string Kind,
    bool Enabled,
    RuleTriggerDefinition Definition,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string Status = "scheduled",
    DateTimeOffset? NextDueAt = null,
    DateTimeOffset? LastFiredAt = null,
    string CatchUpPolicy = "latest",
    int CatchUpLimit = 5,
    int RetryMaxAttempts = 3,
    int RetryBaseSeconds = 5,
    int AttemptCount = 0,
    string? FailureCode = null,
    string? LastOutcome = null,
    string? ClaimedBy = null,
    DateTimeOffset? ClaimedAt = null,
    DateTimeOffset? ClaimedScheduledFor = null,
    [property: JsonIgnore] string? LeaseToken = null,
    DateTimeOffset? LeaseExpiresAt = null,
    DateTimeOffset? ScheduledReferenceAt = null,
    int LastSkippedCount = 0,
    DateTimeOffset? LastSkippedFirstFor = null,
    DateTimeOffset? LastSkippedLastFor = null,
    int CatchUpRemaining = 0);

public static class TriggerStatuses
{
    public const string Scheduled = "scheduled";
    public const string Due = "due";
    public const string Running = "running";
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Disabled = "disabled";
    public const string Cancelled = "cancelled";

    public static bool IsValid(string? value) =>
        value is Scheduled or Due or Running or Succeeded or Failed or Disabled
            or Cancelled;
}

public static class TriggerCatchUpPolicies
{
    public const string Latest = "latest";
    public const string Skip = "skip";
    public const string All = "all";

    public static bool IsValid(string? value) => value is Latest or Skip or All;
}

public sealed record RuleDryRunConditionResult(
    int Index,
    string Path,
    string Operator,
    bool Matched);

public sealed record RuleDryRunPlannedAction(
    int Index,
    string Kind,
    JsonElement Target,
    JsonElement Fields,
    JsonElement Inputs);

public sealed record RuleDryRunResult(
    string RuleId,
    int Version,
    string TriggerKind,
    bool TriggerMatched,
    bool Matched,
    IReadOnlyList<RuleDryRunConditionResult> Conditions,
    IReadOnlyList<RuleDryRunPlannedAction> PlannedActions);

public static class RuleJson
{
    public static readonly JsonSerializerOptions Options = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };

    public static RuleDraft ParseDraft(JsonElement element) =>
        Deserialize<RuleDraft>(element, "Rule definition");

    public static RuleSampleEvent ParseSampleEvent(JsonElement element) =>
        Deserialize<RuleSampleEvent>(element, "Sample event");

    public static T Deserialize<T>(JsonElement element, string label)
    {
        try
        {
            var value = element.Deserialize<T>(Options);
            return value ?? throw new OperationsValidationException(
                $"{label} must be a JSON object.");
        }
        catch (JsonException exception)
        {
            throw new OperationsValidationException(
                $"{label} is invalid: {exception.Message}");
        }
        catch (NotSupportedException exception)
        {
            throw new OperationsValidationException(
                $"{label} is invalid: {exception.Message}");
        }
    }
}

public static class RuleDefinitionValidator
{
    private static readonly Regex SafeKey = new(
        "^[A-Za-z][A-Za-z0-9_]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SafeIdentifier = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:-]*$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex LocalTime = new(
        "^([01][0-9]|2[0-3]):[0-5][0-9]$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly HashSet<string> EventPayloadKeys = new(StringComparer.Ordinal)
    {
        "operationTypeKey", "typeVersion", "state", "priority", "changedFields",
        "outcomeCode", "reasonCode", "assigneeType", "assigneeId",
        "priorAssigneeType", "priorAssigneeId", "status", "kind", "operationId",
        "workItemId", "recordId", "partyId", "teamId", "queueId", "commitmentId",
        "decisionId", "linkId", "targetType", "targetId", "targetVersion",
        "relation", "sourceType", "sourceId", "outboxId", "requestKey",
        "projectId", "workflowId", "workflowVersion", "runId", "runSequence",
        "waitingStepId", "attempts", "final", "eventType", "correlationId",
        "triggerId", "triggerKind", "actionKinds", "automationIdentityId",
        "version", "skippedCount", "policy", "firstSkippedFor",
        "lastSkippedFor", "conditionKey", "attentionType", "severity",
        "priorState", "newState", "priorStatus", "outcome", "linkId",
        "dependsOnWorkItemId", "dependsOnWorkItemIds", "criteriaKinds",
        "deciderUserId", "linkedRunIds", "artifactReferences", "artifactId",
        "memberCount", "recordTypeVersion",
        "reservationId", "reservationIds", "reservationSetId", "resourceId",
        "resourceIds", "quantity", "startAt", "endAt", "holdExpiresAt",
        "failingResourceId", "competingReservationIds", "changeType",
        "priorStatus", "newStatus", "resourceCount",
    };

    private static readonly IReadOnlyDictionary<string, RulePathType> FixedPaths =
        new Dictionary<string, RulePathType>(StringComparer.Ordinal)
        {
            ["event.type"] = RulePathType.String,
            ["event.source"] = RulePathType.String,
            ["event.subject.type"] = RulePathType.String,
            ["event.subject.id"] = RulePathType.String,
            ["event.correlationId"] = RulePathType.String,
            ["evaluation.now"] = RulePathType.Timestamp,
            ["operation.id"] = RulePathType.String,
            ["operation.operationTypeKey"] = RulePathType.String,
            ["operation.typeVersion"] = RulePathType.Number,
            ["operation.state"] = RulePathType.String,
            ["operation.priority"] = RulePathType.String,
            ["operation.coordinatorUserId"] = RulePathType.String,
            ["work_item.id"] = RulePathType.String,
            ["work_item.kind"] = RulePathType.String,
            ["work_item.status"] = RulePathType.String,
            ["work_item.priority"] = RulePathType.String,
            ["work_item.operationId"] = RulePathType.String,
            ["work_item.queueId"] = RulePathType.String,
            ["work_item.assigneeType"] = RulePathType.String,
            ["work_item.assigneeId"] = RulePathType.String,
            ["work_item.dueAt"] = RulePathType.Timestamp,
            ["work_item.version"] = RulePathType.Number,
            ["commitment.id"] = RulePathType.String,
            ["commitment.kind"] = RulePathType.String,
            ["commitment.state"] = RulePathType.String,
            ["commitment.operationId"] = RulePathType.String,
            ["commitment.dueAt"] = RulePathType.Timestamp,
            ["commitment.serviceWindowStart"] = RulePathType.Timestamp,
            ["commitment.serviceWindowEnd"] = RulePathType.Timestamp,
            ["commitment.timeZone"] = RulePathType.String,
            ["commitment.responsiblePartyId"] = RulePathType.String,
            ["decision.id"] = RulePathType.String,
            ["decision.workItemId"] = RulePathType.String,
            ["decision.status"] = RulePathType.String,
            ["decision.outcome"] = RulePathType.String,
            ["record.id"] = RulePathType.String,
            ["record.recordTypeKey"] = RulePathType.String,
            ["record.typeVersion"] = RulePathType.Number,
            ["record.state"] = RulePathType.String,
            ["record.ownerUserId"] = RulePathType.String,
            ["reservation.id"] = RulePathType.String,
            ["reservation.setId"] = RulePathType.String,
            ["reservation.resourceId"] = RulePathType.String,
            ["reservation.status"] = RulePathType.String,
            ["reservation.operationId"] = RulePathType.String,
            ["reservation.commitmentId"] = RulePathType.String,
            ["reservation.workItemId"] = RulePathType.String,
            ["reservation.quantity"] = RulePathType.Number,
            ["reservation.startAt"] = RulePathType.Timestamp,
            ["reservation.endAt"] = RulePathType.Timestamp,
            ["reservation.holdExpiresAt"] = RulePathType.Timestamp,
        };

    public static RuleDraft Normalize(
        RuleDraft? draft,
        Func<string, RuleRecordFieldMetadata?>? recordFields = null)
    {
        if (draft is null)
        {
            throw Invalid("Rule definition is required.");
        }

        var name = NormalizeText(draft.Name, "name", 1, 120, allowNull: true);
        var description = NormalizeText(
            draft.Description, "description", 1, 1000, allowNull: true);
        var catalogueVersion = string.IsNullOrWhiteSpace(draft.CatalogueVersion)
            ? RuleCatalogue.Version
            : draft.CatalogueVersion.Trim();
        if (!string.Equals(catalogueVersion, RuleCatalogue.Version, StringComparison.Ordinal))
        {
            throw Invalid(
                $"catalogueVersion must be '{RuleCatalogue.Version}'.");
        }

        var identity = RequireIdentifier(
            draft.AutomationIdentityId, "automationIdentityId", 128);
        if (!identity.StartsWith("svc_", StringComparison.Ordinal))
        {
            throw Invalid(
                "automationIdentityId must reference an organization service identity.");
        }

        if (draft.Trigger is null)
        {
            throw Invalid("trigger is required.");
        }

        var trigger = NormalizeTrigger(draft.Trigger);
        var conditions = (draft.Conditions ?? [])
            .Select((condition, index) => NormalizeCondition(
                condition, index, recordFields))
            .ToArray();
        if (conditions.Length > RuleCatalogue.MaxConditions)
        {
            throw Invalid(
                $"A rule version allows at most {RuleCatalogue.MaxConditions} conditions.");
        }

        if (draft.Actions is null || draft.Actions.Count == 0)
        {
            throw Invalid("At least one action is required.");
        }

        if (draft.Actions.Count > RuleCatalogue.MaxActions)
        {
            throw Invalid(
                $"A rule version allows at most {RuleCatalogue.MaxActions} actions.");
        }

        var actions = draft.Actions
            .Select((action, index) => NormalizeAction(action, index, recordFields))
            .ToArray();
        return new RuleDraft(
            name,
            description,
            trigger,
            conditions,
            actions,
            identity,
            catalogueVersion);
    }

    public static RuleSampleEvent NormalizeSampleEvent(RuleSampleEvent? sample)
    {
        if (sample is null)
        {
            throw Invalid("sampleEvent is required.");
        }

        var eventType = RequireSafeToken(sample.EventType, "sampleEvent.eventType", 128);
        if (!BusinessEventTypes.IsValid(eventType))
        {
            throw Invalid(
                $"sampleEvent.eventType '{eventType}' is not in the approved registry.");
        }

        string? source = null;
        if (!string.IsNullOrWhiteSpace(sample.Source))
        {
            source = sample.Source.Trim();
            if (!BusinessEventSources.IsValid(source))
            {
                throw Invalid("sampleEvent.source is not a valid business event source.");
            }
        }

        var subjectType = string.IsNullOrWhiteSpace(sample.SubjectType)
            ? null
            : RequireSafeToken(sample.SubjectType, "sampleEvent.subjectType", 64);
        var subjectId = string.IsNullOrWhiteSpace(sample.SubjectId)
            ? null
            : RequireIdentifier(sample.SubjectId, "sampleEvent.subjectId", 128);
        var correlationId = string.IsNullOrWhiteSpace(sample.CorrelationId)
            ? null
            : RequireIdentifier(sample.CorrelationId, "sampleEvent.correlationId", 256);
        JsonElement? payload = null;
        if (sample.Payload is { } payloadElement)
        {
            if (payloadElement.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null)
            {
                payload = null;
            }
            else if (payloadElement.ValueKind != JsonValueKind.Object)
            {
                throw Invalid("sampleEvent.payload must be a JSON object.");
            }
            else
            {
                var payloadJson = payloadElement.GetRawText();
                try
                {
                    BusinessEventPayloadValidator.Validate(payloadJson);
                }
                catch (OperationsValidationException exception)
                {
                    throw Invalid("sampleEvent.payload is invalid: " + exception.Message);
                }

                payload = payloadElement.Clone();
            }
        }

        return new RuleSampleEvent(
            eventType, source, subjectType, subjectId, correlationId, payload);
    }

    public static RulePathType ResolvePathType(
        string? path,
        Func<string, RuleRecordFieldMetadata?>? recordFields,
        out string? error)
    {
        error = null;
        if (string.IsNullOrWhiteSpace(path))
        {
            error = "Condition path is required.";
            return RulePathType.Any;
        }

        var clean = path.Trim();
        if (clean.Length > 128
            || clean.Any(char.IsControl)
            || clean.Any(char.IsWhiteSpace)
            || clean.Contains("://", StringComparison.Ordinal))
        {
            error = $"Path '{clean}' is not a declared rule path.";
            return RulePathType.Any;
        }

        if (FixedPaths.TryGetValue(clean, out var fixedType))
        {
            return fixedType;
        }

        if (clean.StartsWith("event.payload.", StringComparison.Ordinal))
        {
            var key = clean["event.payload.".Length..];
            if (!EventPayloadKeys.Contains(key))
            {
                error = $"Path '{clean}' uses a payload key that is not approved.";
                return RulePathType.Any;
            }

            return RulePathType.Any;
        }

        if (clean.StartsWith("record.fields.", StringComparison.Ordinal))
        {
            var fieldName = clean["record.fields.".Length..];
            if (!SafeKey.IsMatch(fieldName) || fieldName.Length > 64)
            {
                error = $"Path '{clean}' is not a valid record field path.";
                return RulePathType.Any;
            }

            var metadata = recordFields?.Invoke(fieldName);
            if (metadata is null)
            {
                error = $"Record field '{fieldName}' is not declared by a record type.";
                return RulePathType.Any;
            }

            if (string.Equals(metadata.Sensitivity, "personal", StringComparison.OrdinalIgnoreCase)
                || string.Equals(metadata.Sensitivity, "financial", StringComparison.OrdinalIgnoreCase))
            {
                error =
                    $"Record field '{fieldName}' is sensitivity-tagged and not available to rules.";
                return RulePathType.Any;
            }

            return FieldType(metadata.Type);
        }

        if (clean.StartsWith("calendar.", StringComparison.Ordinal))
        {
            error =
                $"Path '{clean}' is not available until its later phase gate.";
            return RulePathType.Any;
        }

        error = $"Path '{clean}' is not a declared rule path.";
        return RulePathType.Any;
    }

    public static RulePathType FieldType(string? type) =>
        type?.Trim().ToLowerInvariant() switch
        {
            "number" or "integer" or "decimal" or "currency" or "float" => RulePathType.Number,
            "date" or "datetime" or "timestamp" => RulePathType.Timestamp,
            "boolean" or "bool" or "checkbox" => RulePathType.Boolean,
            "multiselect" or "list" or "array" => RulePathType.List,
            "text" or "string" or "select" or "reference" or "long_text"
                or "enum" => RulePathType.String,
            _ => RulePathType.Any,
        };

    public static string? PathError(
        string? path,
        Func<string, RuleRecordFieldMetadata?>? recordFields)
    {
        ResolvePathType(path, recordFields, out var error);
        return error;
    }

    public static void ValidateMappingPath(
        string path,
        Func<string, RuleRecordFieldMetadata?>? recordFields)
    {
        var error = PathError(path, recordFields);
        if (error is not null)
        {
            throw Invalid(error);
        }
    }

    public static bool IsLiteralMapping(JsonElement value) =>
        value.ValueKind != JsonValueKind.Object;

    public static string LiteralString(JsonElement value, string name)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw Invalid($"{name} must be a literal string.");
        }

        return value.GetString() ?? string.Empty;
    }

    public static JsonElement? GetMappingLiteral(
        IReadOnlyDictionary<string, JsonElement>? mappings,
        string key)
    {
        if (mappings is null || !mappings.TryGetValue(key, out var value))
        {
            return null;
        }

        return IsLiteralMapping(value) ? value : null;
    }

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

    private static void ValidateOperandTypes(
        int index,
        string op,
        RulePathType left,
        RulePathType right)
    {
        if (left == RulePathType.Any || right == RulePathType.Any)
        {
            ValidateOperatorForType(index, op, left);
            return;
        }

        if (left != right)
        {
            throw Invalid(
                $"conditions[{index}]: operand types must match for operator '{op}'.");
        }

        ValidateOperatorForType(index, op, left);
    }

    private static void ValidateOperatorForType(
        int index,
        string op,
        RulePathType type)
    {
        if (op is "<" or "<=" or ">" or ">=")
        {
            if (type is RulePathType.Boolean or RulePathType.List or RulePathType.Object)
            {
                throw Invalid(
                    $"conditions[{index}]: operator '{op}' requires a number, timestamp or string.");
            }

            if (type == RulePathType.Any)
            {
                throw Invalid(
                    $"conditions[{index}]: ordered operator '{op}' requires a typed path.");
            }

            return;
        }

        if (op == "contains" && type is RulePathType.Number or RulePathType.Timestamp
            or RulePathType.Boolean or RulePathType.Object)
        {
            throw Invalid(
                $"conditions[{index}]: operator 'contains' requires a string or list path.");
        }
    }

    private static void ValidateLiteralForType(
        JsonElement value,
        RulePathType type,
        string label)
    {
        switch (type)
        {
            case RulePathType.Number:
                if (value.ValueKind != JsonValueKind.Number)
                {
                    throw Invalid($"{label} must be a number for this path.");
                }

                break;
            case RulePathType.Timestamp:
                if (value.ValueKind != JsonValueKind.String
                    || !DateTimeOffset.TryParse(
                        value.GetString(),
                        CultureInfo.InvariantCulture,
                        DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                        out _))
                {
                    throw Invalid($"{label} must be an ISO 8601 timestamp for this path.");
                }

                break;
            case RulePathType.Boolean:
                if (value.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
                {
                    throw Invalid($"{label} must be a boolean for this path.");
                }

                break;
            case RulePathType.String:
                if (value.ValueKind != JsonValueKind.String)
                {
                    throw Invalid($"{label} must be a string for this path.");
                }

                break;
        }
    }

    private static void ValidateScalar(JsonElement value, string label)
    {
        if (value.ValueKind == JsonValueKind.String)
        {
            RequireSafeLiteralString(value.GetString() ?? string.Empty, label);
            return;
        }

        if (value.ValueKind is JsonValueKind.Number
            or JsonValueKind.True
            or JsonValueKind.False)
        {
            return;
        }

        throw Invalid($"{label} and its list items must be scalar values.");
    }

    private static void RequireLiteralScalar(JsonElement value, string label)
    {
        if (!IsLiteralMapping(value))
        {
            throw Invalid($"{label} must be a literal value.");
        }

        ValidateScalar(value, label);
    }

    private static void RequireLiteralToken(JsonElement value, string label, int maxLength)
    {
        var text = LiteralString(value, label);
        if (text.Length == 0
            || text.Length > maxLength
            || !SafeIdentifier.IsMatch(text))
        {
            throw Invalid($"{label} must be a bounded safe token.");
        }

        RequireSafeLiteralString(text, label);
    }

    private static void RequireLiteralIntegerRange(
        JsonElement value,
        string label,
        int minimum,
        int maximum)
    {
        if (value.ValueKind != JsonValueKind.Number
            || !value.TryGetInt32(out var number)
            || number < minimum
            || number > maximum)
        {
            throw Invalid(
                $"{label} must be an integer between {minimum} and {maximum}.");
        }
    }

    private static void RequireLiteralId(JsonElement value, string label)
    {
        var text = LiteralString(value, label);
        if (text.Length == 0 || text.Length > 128 || !SafeIdentifier.IsMatch(text))
        {
            throw Invalid($"{label} must be a safe identifier.");
        }

        RequireSafeLiteralString(text, label);
    }

    private static void RequireLiteralTimestamp(JsonElement value, string label)
    {
        var text = LiteralString(value, label);
        if (!DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out _))
        {
            throw Invalid($"{label} must be an ISO 8601 timestamp.");
        }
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

    private static string? NormalizeText(
        string? value,
        string name,
        int minLength,
        int maxLength,
        bool allowNull)
    {
        if (value is null)
        {
            if (allowNull)
            {
                return null;
            }

            throw Invalid($"{name} is required.");
        }

        var clean = value.Trim();
        if (clean.Length == 0)
        {
            if (allowNull)
            {
                return null;
            }

            throw Invalid($"{name} must not be empty.");
        }

        if (clean.Length < minLength || clean.Length > maxLength)
        {
            throw Invalid($"{name} must be between {minLength} and {maxLength} characters.");
        }

        if (clean.Any(char.IsControl))
        {
            throw Invalid($"{name} must not contain control characters.");
        }

        return clean;
    }

    private static string RequireIdentifier(string? value, string name, int maxLength)
    {
        var clean = value?.Trim() ?? string.Empty;
        if (clean.Length == 0 || clean.Length > maxLength || !SafeIdentifier.IsMatch(clean))
        {
            throw Invalid($"{name} must be a bounded safe identifier.");
        }

        return clean;
    }

    private static string RequireSafeToken(string? value, string name, int maxLength)
    {
        var clean = value?.Trim() ?? string.Empty;
        if (clean.Length == 0 || clean.Length > maxLength || !SafeIdentifier.IsMatch(clean))
        {
            throw Invalid($"{name} must be a bounded safe token.");
        }

        return clean;
    }

    private static void RequireSafeKey(string? value, string label)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 64
            || !SafeKey.IsMatch(value))
        {
            throw Invalid($"{label} has an invalid mapping key.");
        }
    }

    public static void RequireSafeLiteralString(string value, string label)
    {
        if (value.Length > 256)
        {
            throw Invalid($"{label} must not exceed 256 characters.");
        }

        if (value.Any(char.IsControl))
        {
            throw Invalid($"{label} must not contain control characters.");
        }

        var lower = value.ToLowerInvariant();
        foreach (var marker in new[]
                 {
                     "://", "http:", "https:", "javascript:", "data:", "${", "{{", "}}",
                     "<script",
                 })
        {
            if (lower.Contains(marker, StringComparison.Ordinal))
            {
                throw Invalid(
                    $"{label} must not contain a URL or expression syntax.");
            }
        }
    }

    private static bool IsValidTimeZone(string zone)
    {
        if (string.IsNullOrWhiteSpace(zone)
            || zone.Length > 64
            || zone.Any(char.IsControl)
            || zone.Any(char.IsWhiteSpace)
            || zone.Contains("://", StringComparison.Ordinal)
            || string.Equals(zone, "Local", StringComparison.OrdinalIgnoreCase)
            || (!string.Equals(zone, "UTC", StringComparison.Ordinal)
                && !zone.Contains('/', StringComparison.Ordinal)))
        {
            return false;
        }

        try
        {
            return TimeZoneInfo.FindSystemTimeZoneById(zone) is not null;
        }
        catch (TimeZoneNotFoundException)
        {
            return false;
        }
        catch (InvalidTimeZoneException)
        {
            return false;
        }
    }

    private static OperationsValidationException Invalid(string message) =>
        new(message, "operations.rule-invalid");
}

public enum RulePathType
{
    Any,
    String,
    Number,
    Boolean,
    Timestamp,
    List,
    Object,
}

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

/// <summary>
/// UTC schedule math for Phase 3 time triggers. A weekly schedule converts its
/// local time with the trigger's explicit IANA zone: a nonexistent local time
/// moves forward to the next valid instant and a repeated local time resolves
/// to its first occurrence. The server operating-system zone is never used.
/// </summary>
public static class RuleTimeSchedules
{
    public const int DefaultCatchUpLimit = 5;
    public const int DefaultRetryMaxAttempts = 3;
    public const int DefaultRetryBaseSeconds = 5;
    public const int MaxRetryBackoffSeconds = 300;

    public static string Canonical(DateTimeOffset instant) =>
        instant.ToUniversalTime().ToString(
            "yyyy-MM-dd'T'HH:mm:ss.fffffff'Z'", CultureInfo.InvariantCulture);

    public static bool IsRecurring(RuleTriggerDefinition definition) =>
        definition.IntervalSeconds is not null || definition.DaysOfWeek is not null;

    public static bool IsRelative(RuleTriggerDefinition definition) =>
        definition.Reference is not null;

    public static DateTimeOffset? InitialDue(
        RuleTriggerDefinition definition,
        DateTimeOffset now)
    {
        if (definition.FixedAt is not null)
        {
            return definition.FixedAt.Value.ToUniversalTime();
        }

        if (definition.IntervalSeconds is not null)
        {
            return now.ToUniversalTime().AddSeconds(definition.IntervalSeconds.Value);
        }

        if (definition.DaysOfWeek is not null)
        {
            return NextWeekly(now, definition, inclusive: true);
        }

        return null;
    }

    public static DateTimeOffset? NextRecurringSlot(
        RuleTriggerDefinition definition,
        DateTimeOffset slot)
    {
        if (definition.IntervalSeconds is not null)
        {
            return slot.ToUniversalTime().AddSeconds(definition.IntervalSeconds.Value);
        }

        if (definition.DaysOfWeek is not null)
        {
            return NextWeekly(slot, definition, inclusive: false);
        }

        return null;
    }

    public static DateTimeOffset NextWeekly(
        DateTimeOffset after,
        RuleTriggerDefinition definition,
        bool inclusive)
    {
        if (definition.DaysOfWeek is null
            || definition.DaysOfWeek.Count == 0
            || string.IsNullOrWhiteSpace(definition.LocalTime)
            || string.IsNullOrWhiteSpace(definition.TimeZone))
        {
            throw new OperationsValidationException("The weekly schedule is incomplete.");
        }

        var parts = definition.LocalTime.Split(':');
        var hour = int.Parse(parts[0], CultureInfo.InvariantCulture);
        var minute = int.Parse(parts[1], CultureInfo.InvariantCulture);
        var zone = TimeZoneInfo.FindSystemTimeZoneById(definition.TimeZone);
        var afterUtc = after.ToUniversalTime();
        var localDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTimeFromUtc(afterUtc.UtcDateTime, zone));
        for (var offset = 0; offset <= 14; offset++)
        {
            var date = localDate.AddDays(offset);
            if (!definition.DaysOfWeek.Contains(
                    WeekdayToken(date.DayOfWeek), StringComparer.Ordinal))
            {
                continue;
            }

            var candidate = ConvertLocalToUtc(
                zone, date.ToDateTime(new TimeOnly(hour, minute)));
            if (inclusive ? candidate >= afterUtc : candidate > afterUtc)
            {
                return candidate;
            }
        }

        throw new OperationsValidationException(
            "The weekly schedule could not resolve a next occurrence.");
    }

    public static DateTimeOffset ConvertLocalToUtc(TimeZoneInfo zone, DateTime local)
    {
        var adjusted = DateTime.SpecifyKind(local, DateTimeKind.Unspecified);
        var guard = 0;
        while (zone.IsInvalidTime(adjusted) && guard < 180)
        {
            adjusted = adjusted.AddMinutes(1);
            guard++;
        }

        var unspecified = DateTime.SpecifyKind(adjusted, DateTimeKind.Unspecified);
        if (zone.IsAmbiguousTime(unspecified))
        {
            var offsets = zone.GetAmbiguousTimeOffsets(unspecified);
            var first = offsets.Max();
            return new DateTimeOffset(
                DateTime.SpecifyKind(unspecified - first, DateTimeKind.Utc),
                TimeSpan.Zero);
        }

        var utc = zone.IsInvalidTime(unspecified)
            ? adjusted
            : TimeZoneInfo.ConvertTimeToUtc(unspecified, zone);
        return new DateTimeOffset(
            DateTime.SpecifyKind(utc, DateTimeKind.Utc), TimeSpan.Zero);
    }

    private static string WeekdayToken(DayOfWeek day) => day switch
    {
        DayOfWeek.Monday => "mon",
        DayOfWeek.Tuesday => "tue",
        DayOfWeek.Wednesday => "wed",
        DayOfWeek.Thursday => "thu",
        DayOfWeek.Friday => "fri",
        DayOfWeek.Saturday => "sat",
        _ => "sun",
    };
}
