using System.Globalization;
using System.Text.Json;
using System.Text.Json.Serialization;
using System.Text.RegularExpressions;

namespace StoryForge.Operations;

public static partial class RuleDefinitionValidator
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
