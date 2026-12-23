using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoryForge.Operations.Audit;

public sealed class OperationsAuditValidationException(string message) : Exception(message);

/// <summary>One mandatory operations audit event before host envelope fields are added.</summary>
public sealed record OperationsAuditEvent(
    string EventType,
    string OrganizationId,
    string Action,
    string TargetType,
    string TargetId,
    IReadOnlyDictionary<string, object?> Metadata);

/// <summary>
/// Validates the approved operations audit events and safe metadata. Values are
/// opaque identifiers, keys, state names, version numbers, relation names,
/// changed-field names, outcomes or reason codes. Free text, personal fields,
/// prompts, secrets and artifact content are rejected.
/// </summary>
public static partial class OperationsAuditContract
{
    public const string Category = "operations";

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private static readonly HashSet<string> VersionKeys = new(StringComparer.Ordinal)
    {
        "version",
        "typeVersion",
        "targetVersion",
    };

    private static readonly HashSet<string> DefinitionKinds = new(StringComparer.Ordinal)
    {
        "operation_type",
        "record_type",
    };

    private static readonly HashSet<string> AssigneeTypes = new(StringComparer.Ordinal)
    {
        "person",
        "team",
        "queue",
    };

    private static readonly HashSet<string> DecisionOutcomes = new(StringComparer.Ordinal)
    {
        "approved",
        "rejected",
        "change_requested",
    };

    private static readonly HashSet<string> LinkTargetTypes = new(StringComparer.Ordinal)
    {
        "project",
        "run",
        "artifact",
        "work_item",
        "operation",
    };

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.:-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeToken();

    [GeneratedRegex("^[A-Za-z0-9_+.-]+(/[A-Za-z0-9_+.-]+)*$", RegexOptions.CultureInvariant)]
    private static partial Regex TimeZoneToken();

    /// <summary>
    /// Returns normalized metadata JSON with the organization id included. The
    /// event type must be one of the approved Phase 1 mandatory names.
    /// </summary>
    public static JsonElement Validate(OperationsAuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        if (string.IsNullOrWhiteSpace(auditEvent.EventType)
            || !OperationsAuditEvents.Definitions.TryGetValue(
                auditEvent.EventType,
                out var definition))
        {
            throw new OperationsAuditValidationException(
                "The operations audit event type is not approved.");
        }

        ValidateToken(auditEvent.OrganizationId, "organizationId", 128);
        ValidateToken(auditEvent.Action, "action", 100);
        ValidateToken(auditEvent.TargetType, "targetType", 64);
        ValidateToken(auditEvent.TargetId, "targetId", 200);

        if (auditEvent.Metadata is null)
        {
            throw new OperationsAuditValidationException(
                "Operations audit metadata is required.");
        }

        var supplied = auditEvent.Metadata;
        if (supplied.ContainsKey("organizationId"))
        {
            throw new OperationsAuditValidationException(
                "organizationId is reserved for the audit envelope.");
        }

        foreach (var key in supplied.Keys)
        {
            if (!definition.Allows(key))
            {
                throw new OperationsAuditValidationException(
                    $"Metadata key '{key}' is not approved for this operations event.");
            }
        }

        foreach (var key in definition.RequiredKeys)
        {
            if (!supplied.ContainsKey(key))
            {
                throw new OperationsAuditValidationException(
                    $"Metadata key '{key}' is required for this operations event.");
            }
        }

        var normalized = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["organizationId"] = auditEvent.OrganizationId,
        };
        foreach (var pair in supplied)
        {
            if (definition.ArrayKeys.Contains(pair.Key, StringComparer.Ordinal))
            {
                normalized[pair.Key] = ValidateArray(
                    pair.Key,
                    pair.Value,
                    requireNonEmpty: string.Equals(
                        pair.Key,
                        "changedFields",
                        StringComparison.Ordinal));
                continue;
            }

            if (VersionKeys.Contains(pair.Key))
            {
                normalized[pair.Key] = ValidateVersion(pair.Key, pair.Value);
                continue;
            }

            if (string.Equals(pair.Key, "timeZone", StringComparison.Ordinal)
                || string.Equals(pair.Key, "priorTimeZone", StringComparison.Ordinal))
            {
                normalized[pair.Key] = ValidateTimeZone(pair.Key, pair.Value);
                continue;
            }

            if (string.Equals(pair.Key, "atRiskLeadSeconds", StringComparison.Ordinal)
                || string.Equals(pair.Key, "resourceCount", StringComparison.Ordinal)
                || string.Equals(pair.Key, "attempts", StringComparison.Ordinal)
                || string.Equals(pair.Key, "responseStatus", StringComparison.Ordinal)
                || string.Equals(pair.Key, "rowCount", StringComparison.Ordinal)
                || string.Equals(pair.Key, "limit", StringComparison.Ordinal))
            {
                normalized[pair.Key] = ValidateNonNegativeInt(pair.Key, pair.Value);
                continue;
            }

            if (string.Equals(pair.Key, "requireIncompleteWork", StringComparison.Ordinal)
                || string.Equals(pair.Key, "truncated", StringComparison.Ordinal))
            {
                normalized[pair.Key] = ValidateBool(pair.Key, pair.Value);
                continue;
            }

            normalized[pair.Key] = ValidateTokenValue(pair.Key, pair.Value, 128);
        }

        var normalizedMetadata = new Dictionary<string, object?>(StringComparer.Ordinal);
        foreach (var pair in normalized)
        {
            normalizedMetadata[pair.Key] = pair.Value;
        }

        ValidateSemantics(auditEvent.EventType, normalizedMetadata);
        return JsonSerializer.SerializeToElement(normalizedMetadata, Json);
    }

    /// <summary>
    /// decision.recorded requires the human decider as the actor. Other events
    /// use the existing host actor rules.
    /// </summary>
    public static void ValidateActor(
        OperationsAuditEvent auditEvent,
        string actorType,
        string? actorUserId,
        JsonElement metadata)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        if (!OperationsAuditEvents.Definitions.ContainsKey(auditEvent.EventType))
        {
            throw new OperationsAuditValidationException(
                "The operations audit event type is not approved.");
        }

        if (!string.Equals(
                auditEvent.EventType,
                OperationsAuditEvents.DecisionRecorded,
                StringComparison.Ordinal))
        {
            return;
        }

        if (!string.Equals(actorType, "human", StringComparison.Ordinal))
        {
            throw new OperationsAuditValidationException(
                "decision.recorded requires a human actor.");
        }

        var decider = metadata.GetProperty("deciderUserId").GetString();
        if (string.IsNullOrWhiteSpace(actorUserId)
            || !string.Equals(actorUserId, decider, StringComparison.Ordinal))
        {
            throw new OperationsAuditValidationException(
                "decision.recorded actor must be the human decider.");
        }
    }

    private static void ValidateSemantics(
        string eventType,
        IReadOnlyDictionary<string, object?> metadata)
    {
        if (string.Equals(
                eventType,
                OperationsAuditEvents.OperationUpdated,
                StringComparison.Ordinal)
            && metadata.ContainsKey("priorState") != metadata.ContainsKey("newState"))
        {
            throw new OperationsAuditValidationException(
                "operation.updated carries both priorState and newState when state changes.");
        }

        if (string.Equals(
                eventType,
                OperationsAuditEvents.OperationClosed,
                StringComparison.Ordinal)
            && !metadata.ContainsKey("state")
            && !metadata.ContainsKey("outcomeCode"))
        {
            throw new OperationsAuditValidationException(
                "operation.closed requires a closed state or outcomeCode.");
        }

        if (metadata.TryGetValue("definitionKind", out var definitionKind)
            && definitionKind is string kind
            && !DefinitionKinds.Contains(kind))
        {
            throw new OperationsAuditValidationException(
                "definitionKind must be operation_type or record_type.");
        }

        if (string.Equals(
                eventType,
                OperationsAuditEvents.DecisionRecorded,
                StringComparison.Ordinal)
            && metadata.TryGetValue("outcome", out var outcome)
            && outcome is string decisionOutcome
            && !DecisionOutcomes.Contains(decisionOutcome))
        {
            throw new OperationsAuditValidationException(
                "decision outcome is not approved.");
        }

        if (string.Equals(
                eventType,
                OperationsAuditEvents.CalendarChanged,
                StringComparison.Ordinal)
            && metadata.TryGetValue("changeType", out var changeType)
            && changeType is string change
            && change is not ("created" or "updated" or "deleted"))
        {
            throw new OperationsAuditValidationException(
                "calendar.changed changeType must be created, updated or deleted.");
        }

        if (string.Equals(
                eventType,
                OperationsAuditEvents.ResourceChanged,
                StringComparison.Ordinal))
        {
            if (metadata.TryGetValue("changeType", out var resourceChange)
                && resourceChange is string resourceChangeText
                && resourceChangeText is not ("created" or "updated" or "deleted"))
            {
                throw new OperationsAuditValidationException(
                    "resource.changed changeType must be created, updated or deleted.");
            }

            if (!metadata.ContainsKey("resourceId")
                && !metadata.ContainsKey("resourceTypeId"))
            {
                throw new OperationsAuditValidationException(
                    "resource.changed requires resourceId or resourceTypeId.");
            }
        }

        if (string.Equals(
                eventType,
                OperationsAuditEvents.ReservationCreated,
                StringComparison.Ordinal)
            || string.Equals(
                eventType,
                OperationsAuditEvents.ReservationChanged,
                StringComparison.Ordinal)
            || string.Equals(
                eventType,
                OperationsAuditEvents.ReservationCancelled,
                StringComparison.Ordinal))
        {
            foreach (var key in new[] { "status", "priorStatus", "newStatus" })
            {
                if (metadata.TryGetValue(key, out var statusValue)
                    && statusValue is string status
                    && status is not ("held" or "confirmed" or "cancelled" or "fulfilled"
                        or "no_show" or "expired"))
                {
                    throw new OperationsAuditValidationException(
                        $"{key} must be a reservation status.");
                }
            }

            if (metadata.TryGetValue("changeType", out var reservationChange)
                && reservationChange is string reservationChangeText
                && reservationChangeText is not ("confirmed" or "moved" or "fulfilled" or "no_show"
                    or "expired"))
            {
                throw new OperationsAuditValidationException(
                    "reservation.changed changeType is not approved.");
            }
        }

        if (string.Equals(
                eventType,
                OperationsAuditEvents.CommitmentRiskPolicyChanged,
                StringComparison.Ordinal)
            && metadata.TryGetValue("requireIncompleteWork", out var requireWork)
            && requireWork is not bool)
        {
            throw new OperationsAuditValidationException(
                "requireIncompleteWork must be a boolean.");
        }

        if (string.Equals(
                eventType,
                OperationsAuditEvents.AutomationIdentityChanged,
                StringComparison.Ordinal)
            && metadata.TryGetValue("state", out var identityState)
            && identityState is string state)
        {
            if (state is not ("designated" or "changed" or "cleared"))
            {
                throw new OperationsAuditValidationException(
                    "automation identity state must be designated, changed or cleared.");
            }

            if (state is "designated" or "changed"
                && !metadata.ContainsKey("newIdentityId"))
            {
                throw new OperationsAuditValidationException(
                    "newIdentityId is required for this automation identity change.");
            }

            if (state is "changed" or "cleared"
                && !metadata.ContainsKey("priorIdentityId"))
            {
                throw new OperationsAuditValidationException(
                    "priorIdentityId is required for this automation identity change.");
            }
        }

        foreach (var key in new[]
                 {
                     "assigneeType",
                     "priorAssigneeType",
                 })
        {
            if (metadata.TryGetValue(key, out var assigneeType)
                && assigneeType is string type
                && !AssigneeTypes.Contains(type))
            {
                throw new OperationsAuditValidationException(
                    $"{key} must be person, team or queue.");
            }
        }

        if (string.Equals(
                eventType,
                OperationsAuditEvents.OperationLinkCreated,
                StringComparison.Ordinal)
            || string.Equals(
                eventType,
                OperationsAuditEvents.OperationLinkRemoved,
                StringComparison.Ordinal))
        {
            if (metadata.TryGetValue("targetType", out var targetType)
                && targetType is string type
                && !LinkTargetTypes.Contains(type))
            {
                throw new OperationsAuditValidationException(
                    "A link target must be project, run, artifact, work_item or operation.");
            }
        }
    }

    private static string ValidateTimeZone(string key, object? value)
    {
        if (value is not string text
            || string.IsNullOrWhiteSpace(text)
            || text.Length > 64
            || !TimeZoneToken().IsMatch(text))
        {
            throw new OperationsAuditValidationException(
                $"Metadata '{key}' must be a bounded IANA time zone name.");
        }

        return text;
    }

    private static long ValidateNonNegativeInt(string key, object? value)
    {
        if (value is int number && number >= 0)
        {
            return number;
        }

        if (value is long longNumber && longNumber >= 0)
        {
            return longNumber;
        }

        throw new OperationsAuditValidationException(
            $"Metadata '{key}' must be a non-negative integer.");
    }

    private static bool ValidateBool(string key, object? value)
    {
        if (value is bool flag)
        {
            return flag;
        }

        throw new OperationsAuditValidationException(
            $"Metadata '{key}' must be a boolean.");
    }

    private static string ValidateTokenValue(string key, object? value, int maxLength)
    {
        if (value is not string text)
        {
            throw new OperationsAuditValidationException(
                $"Metadata '{key}' must be a safe identifier value.");
        }

        return ValidateToken(text, key, maxLength);
    }

    private static object ValidateVersion(string key, object? value) =>
        value switch
        {
            int number when number > 0 => (long)number,
            long number when number > 0 => number,
            string text => ValidateToken(text, key, 64),
            _ => throw new OperationsAuditValidationException(
                $"Metadata '{key}' must be a positive version number or version key."),
        };

    private static IReadOnlyList<string> ValidateArray(
        string key,
        object? value,
        bool requireNonEmpty)
    {
        if (value is string || value is not IEnumerable<string> items)
        {
            throw new OperationsAuditValidationException(
                $"Metadata '{key}' must be a list of safe identifiers.");
        }

        var result = new List<string>();
        foreach (var item in items)
        {
            if (result.Count >= 64)
            {
                throw new OperationsAuditValidationException(
                    $"Metadata '{key}' has too many values.");
            }

            result.Add(ValidateToken(item, key, 128));
        }

        if (requireNonEmpty && result.Count == 0)
        {
            throw new OperationsAuditValidationException(
                $"Metadata '{key}' must contain at least one value.");
        }

        return result;
    }

    private static string ValidateToken(string? value, string key, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maxLength
            || !SafeToken().IsMatch(value))
        {
            throw new OperationsAuditValidationException(
                $"Metadata '{key}' must be a bounded safe identifier.");
        }

        return value;
    }
}
