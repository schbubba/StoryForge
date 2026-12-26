using System.Collections;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace StoryForge.Calendar.Audit;

public sealed class CalendarAuditValidationException(string message) : Exception(message);

/// <summary>One mandatory calendar audit event before host envelope fields are added.</summary>
public sealed record CalendarAuditEvent(
    string EventType,
    string OrganizationId,
    string Action,
    string TargetType,
    string TargetId,
    IReadOnlyDictionary<string, object?> Metadata);

/// <summary>
/// Validates approved calendar audit events and safe metadata. Values are
/// identifiers, versions, counts, booleans or approved codes. Unknown keys,
/// free text, titles, descriptions, locations, attendees, prompts, external
/// account labels, feed URLs or tokens, OAuth values, ICS bodies, file paths,
/// secrets and signed URLs are rejected before audit storage.
/// </summary>
public static partial class CalendarAuditContract
{
    public const string Category = CalendarAuditEvents.Category;

    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private static readonly HashSet<string> VersionKeys = new(StringComparer.Ordinal)
    {
        "version",
        "tokenVersion",
        "localVersion",
    };

    private static readonly HashSet<string> NonNegativeIntKeys = new(StringComparer.Ordinal)
    {
        "fieldSelectionCount",
        "scopeCount",
        "fieldCount",
    };

    private static readonly HashSet<string> BooleanKeys = new(StringComparer.Ordinal)
    {
        "hasRecurrence",
        "hasParticipants",
        "hasReminders",
        "rotated",
        "remoteRevokeAttempted",
    };

    private static readonly HashSet<string> Scopes = new(StringComparer.Ordinal)
    {
        "personal",
        "organization",
        "project",
    };

    private static readonly HashSet<string> Visibilities = new(StringComparer.Ordinal)
    {
        "default",
        "private",
    };

    private static readonly HashSet<string> OwnerTypes = new(StringComparer.Ordinal)
    {
        "user",
        "organization",
    };

    private static readonly HashSet<string> Resolutions = new(StringComparer.Ordinal)
    {
        "local",
        "external",
    };

    private static readonly HashSet<string> ConnectionStatuses = new(StringComparer.Ordinal)
    {
        "connected",
        "needs_reauth",
        "disabled",
        "revoked",
        "active",
        "paused",
    };

    private static readonly HashSet<string> ChangeTypes = new(StringComparer.Ordinal)
    {
        "series",
        "occurrence",
    };

    private static readonly HashSet<string> ReasonCodes = new(StringComparer.Ordinal)
    {
        "user_requested",
        "admin_requested",
        "permission_lost",
        "scope_revoked",
        "calendar_missing",
        "calendar_archived",
        "calendar_deleted",
        "connection_disabled",
        "provider_revoked",
        "owner_removed",
        "sync_error",
    };

    private static readonly HashSet<string> EventFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "title",
        "description",
        "location",
        "meetingUrl",
        "startAt",
        "endAt",
        "startDate",
        "endDateExclusive",
        "timeZone",
        "allDay",
        "recurrence",
        "reminders",
        "visibility",
        "participants",
        "status",
        "occurrence",
    };

    private static readonly HashSet<string> FeedFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "fields",
        "calendar",
        "publisher",
        "status",
        "version",
    };

    private static readonly HashSet<string> ConnectionFields = new(StringComparer.OrdinalIgnoreCase)
    {
        "grant",
        "scopes",
        "status",
        "bindings",
        "binding",
        "calendar",
        "owner",
        "connection",
    };

    private static readonly string[] UnsafeValueFragments =
    [
        "secret",
        "password",
        "passphrase",
        "token",
        "bearer",
        "credential",
        "apikey",
        "api_key",
        "privatekey",
        "private_key",
        "prompt",
        "oauth",
        "ya29.",
    ];

    [GeneratedRegex("^[A-Za-z0-9][A-Za-z0-9_.:+-]*$", RegexOptions.CultureInvariant)]
    private static partial Regex SafeToken();

    /// <summary>
    /// Returns normalized metadata JSON with the organization id included. The
    /// event type must be one of the approved calendar event names.
    /// </summary>
    public static JsonElement Validate(CalendarAuditEvent auditEvent)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        if (string.IsNullOrWhiteSpace(auditEvent.EventType)
            || !CalendarAuditEvents.Definitions.TryGetValue(
                auditEvent.EventType,
                out var definition))
        {
            throw new CalendarAuditValidationException(
                "The calendar audit event type is not approved.");
        }

        ValidateToken(auditEvent.OrganizationId, "organizationId", 128);
        ValidateToken(auditEvent.Action, "action", 100);
        ValidateToken(auditEvent.TargetType, "targetType", 64);
        ValidateToken(auditEvent.TargetId, "targetId", 200);

        if (auditEvent.Metadata is null)
        {
            throw new CalendarAuditValidationException(
                "Calendar audit metadata is required.");
        }

        var supplied = auditEvent.Metadata;
        if (supplied.ContainsKey("organizationId"))
        {
            throw new CalendarAuditValidationException(
                "organizationId is reserved for the audit envelope.");
        }

        foreach (var key in supplied.Keys)
        {
            if (!definition.Allows(key))
            {
                // Do not echo the caller-supplied key: a rejected key can
                // itself carry sensitive free text or a secret sentinel.
                throw new CalendarAuditValidationException(
                    "Calendar audit metadata contains a key that is not approved for this event.");
            }
        }

        foreach (var key in definition.RequiredKeys)
        {
            if (!supplied.ContainsKey(key))
            {
                throw new CalendarAuditValidationException(
                    $"Metadata key '{key}' is required for this calendar event.");
            }
        }

        var normalized = new SortedDictionary<string, object?>(StringComparer.Ordinal)
        {
            ["organizationId"] = auditEvent.OrganizationId,
        };
        foreach (var pair in supplied)
        {
            var key = pair.Key;
            if (definition.ArrayKeys.Contains(key, StringComparer.Ordinal))
            {
                normalized[key] = ValidateArray(
                    auditEvent.EventType,
                    key,
                    pair.Value,
                    requireNonEmpty: true);
                continue;
            }

            if (VersionKeys.Contains(key))
            {
                normalized[key] = ValidateVersion(key, pair.Value);
                continue;
            }

            if (NonNegativeIntKeys.Contains(key))
            {
                normalized[key] = ValidateNonNegativeInt(key, pair.Value);
                continue;
            }

            if (BooleanKeys.Contains(key))
            {
                normalized[key] = ValidateBool(key, pair.Value);
                continue;
            }

            if (string.Equals(key, "scope", StringComparison.Ordinal))
            {
                normalized[key] = ValidateEnum(key, pair.Value, Scopes, "personal, organization or project");
                continue;
            }

            if (string.Equals(key, "visibility", StringComparison.Ordinal))
            {
                normalized[key] = ValidateEnum(key, pair.Value, Visibilities, "default or private");
                continue;
            }

            if (string.Equals(key, "ownerType", StringComparison.Ordinal))
            {
                normalized[key] = ValidateEnum(key, pair.Value, OwnerTypes, "user or organization");
                continue;
            }

            if (string.Equals(key, "resolution", StringComparison.Ordinal))
            {
                normalized[key] = ValidateEnum(key, pair.Value, Resolutions, "local or external");
                continue;
            }

            if (string.Equals(key, "status", StringComparison.Ordinal))
            {
                normalized[key] = ValidateEnum(
                    key,
                    pair.Value,
                    ConnectionStatuses,
                    "an approved connection or binding status");
                continue;
            }

            if (string.Equals(key, "provider", StringComparison.Ordinal))
            {
                if (pair.Value is not string provider
                    || !string.Equals(provider, "google", StringComparison.Ordinal))
                {
                    throw new CalendarAuditValidationException(
                        "Metadata 'provider' must be google.");
                }

                normalized[key] = provider;
                continue;
            }

            if (string.Equals(key, "changeType", StringComparison.Ordinal))
            {
                normalized[key] = ValidateEnum(
                    key,
                    pair.Value,
                    ChangeTypes,
                    "series or occurrence");
                continue;
            }

            if (string.Equals(key, "reasonCode", StringComparison.Ordinal))
            {
                normalized[key] = ValidateEnum(
                    key,
                    pair.Value,
                    ReasonCodes,
                    "an approved reason code");
                continue;
            }

            normalized[key] = ValidateTokenValue(key, pair.Value, MaxTokenLength(key));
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
    /// A conflict resolution is a human decision. Other calendar events can be
    /// recorded by a human route or a service worker.
    /// </summary>
    public static void ValidateActor(
        CalendarAuditEvent auditEvent,
        string actorType,
        string? actorUserId,
        JsonElement metadata)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        if (!CalendarAuditEvents.Definitions.ContainsKey(auditEvent.EventType))
        {
            throw new CalendarAuditValidationException(
                "The calendar audit event type is not approved.");
        }

        if (!string.Equals(
                auditEvent.EventType,
                CalendarAuditEvents.SyncConflictResolved,
                StringComparison.Ordinal))
        {
            return;
        }

        if (!string.Equals(actorType, "human", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(actorUserId))
        {
            throw new CalendarAuditValidationException(
                "calendar.sync.conflict_resolved requires a human actor.");
        }

        if (metadata.ValueKind != JsonValueKind.Object)
        {
            throw new CalendarAuditValidationException(
                "Calendar audit metadata is required.");
        }
    }

    private static void ValidateSemantics(
        string eventType,
        IReadOnlyDictionary<string, object?> metadata)
    {
        if (string.Equals(eventType, CalendarAuditEvents.EventCreated, StringComparison.Ordinal))
        {
            var scope = metadata["scope"] as string;
            if (string.Equals(scope, "personal", StringComparison.Ordinal)
                && metadata.TryGetValue("hasParticipants", out var hasParticipants)
                && hasParticipants is true)
            {
                throw new CalendarAuditValidationException(
                    "Personal calendar events cannot have participants.");
            }
        }
    }

    private static int MaxTokenLength(string key) =>
        key switch
        {
            "eventId" or "calendarId" or "feedId" or "connectionId" or "bindingId"
                or "conflictId" or "occurrenceId" or "publisherUserId" => 128,
            _ => 200,
        };

    private static string ValidateTokenValue(string key, object? value, int maxLength)
    {
        if (value is not string text)
        {
            throw new CalendarAuditValidationException(
                $"Metadata '{key}' must be a safe identifier value.");
        }

        return ValidateToken(text, key, maxLength);
    }

    private static string ValidateEnum(
        string key,
        object? value,
        IReadOnlySet<string> allowed,
        string description)
    {
        if (value is not string text || !allowed.Contains(text))
        {
            throw new CalendarAuditValidationException(
                $"Metadata '{key}' must be {description}.");
        }

        return text;
    }

    private static long ValidateVersion(string key, object? value) =>
        value switch
        {
            int number when number > 0 => number,
            long number when number > 0 => number,
            _ => throw new CalendarAuditValidationException(
                $"Metadata '{key}' must be a positive integer version."),
        };

    private static long ValidateNonNegativeInt(string key, object? value) =>
        value switch
        {
            int number when number >= 0 => number,
            long number when number >= 0 => number,
            _ => throw new CalendarAuditValidationException(
                $"Metadata '{key}' must be a non-negative integer."),
        };

    private static bool ValidateBool(string key, object? value) =>
        value is bool flag
            ? flag
            : throw new CalendarAuditValidationException(
                $"Metadata '{key}' must be a boolean.");

    private static IReadOnlyList<string> ValidateArray(
        string eventType,
        string key,
        object? value,
        bool requireNonEmpty)
    {
        var allowed = AllowedArrayValues(eventType, key);
        if (value is string || value is not IEnumerable items)
        {
            throw new CalendarAuditValidationException(
                $"Metadata '{key}' must be a list of approved field names.");
        }

        var result = new List<string>();
        foreach (var item in items)
        {
            if (result.Count >= 64)
            {
                throw new CalendarAuditValidationException(
                    $"Metadata '{key}' has too many values.");
            }

            if (item is not string text || !allowed.Contains(text))
            {
                throw new CalendarAuditValidationException(
                    $"Metadata '{key}' must be a list of approved field names.");
            }

            result.Add(text);
        }

        if (requireNonEmpty && result.Count == 0)
        {
            throw new CalendarAuditValidationException(
                $"Metadata '{key}' must contain at least one value.");
        }

        return result;
    }

    private static IReadOnlySet<string> AllowedArrayValues(string eventType, string key)
    {
        if (string.Equals(key, "changedFields", StringComparison.Ordinal))
        {
            return eventType switch
            {
                CalendarAuditEvents.FeedChanged => FeedFields,
                CalendarAuditEvents.ConnectionChanged => ConnectionFields,
                _ => EventFields,
            };
        }

        if (string.Equals(key, "fieldsResolved", StringComparison.Ordinal))
        {
            return EventFields;
        }

        return new HashSet<string>(StringComparer.Ordinal);
    }

    private static string ValidateToken(string? value, string key, int maxLength)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > maxLength
            || !SafeToken().IsMatch(value))
        {
            throw new CalendarAuditValidationException(
                $"Metadata '{key}' must be a bounded safe identifier.");
        }

        var lower = value.ToLowerInvariant();
        foreach (var fragment in UnsafeValueFragments)
        {
            if (lower.Contains(fragment, StringComparison.Ordinal))
            {
                throw new CalendarAuditValidationException(
                    $"Metadata '{key}' contains a forbidden value.");
            }
        }

        return value;
    }
}
