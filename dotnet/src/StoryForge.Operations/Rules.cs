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
