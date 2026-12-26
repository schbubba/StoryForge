namespace StoryForge.Calendar.Audit;

/// <summary>Safe metadata keys approved for one calendar audit event.</summary>
public sealed record CalendarAuditEventDefinition(
    string EventType,
    IReadOnlyList<string> RequiredKeys,
    IReadOnlyList<string> OptionalKeys,
    IReadOnlyList<string> ArrayKeys)
{
    public bool Allows(string key) =>
        RequiredKeys.Contains(key, StringComparer.Ordinal)
        || OptionalKeys.Contains(key, StringComparer.Ordinal);
}

/// <summary>
/// Approved mandatory platform calendar audit event names and safe metadata
/// keys from the unified calendar design. Values are identifiers, versions,
/// counts, booleans or approved codes. Event content, titles, descriptions,
/// attendee identities, feed URLs, tokens, OAuth values and ICS bodies are
/// never approved.
/// </summary>
public static class CalendarAuditEvents
{
    public const string Category = "calendar";

    public const string EventCreated = "calendar.event.created";
    public const string EventUpdated = "calendar.event.updated";
    public const string EventCancelled = "calendar.event.cancelled";
    public const string FeedCreated = "calendar.feed.created";
    public const string FeedChanged = "calendar.feed.changed";
    public const string FeedRotated = "calendar.feed.rotated";
    public const string FeedRevoked = "calendar.feed.revoked";
    public const string ConnectionConnected = "calendar.connection.connected";
    public const string ConnectionChanged = "calendar.connection.changed";
    public const string ConnectionDisconnected = "calendar.connection.disconnected";
    public const string SyncConflictDetected = "calendar.sync.conflict_detected";
    public const string SyncConflictResolved = "calendar.sync.conflict_resolved";
    public const string SyncDisabled = "calendar.sync.disabled";

    public static readonly IReadOnlyList<CalendarAuditEventDefinition> OrderedDefinitions =
        BuildDefinitions();

    public static readonly IReadOnlyList<string> All = OrderedDefinitions
        .Select(definition => definition.EventType)
        .ToArray();

    public static readonly IReadOnlyDictionary<string, CalendarAuditEventDefinition> Definitions =
        OrderedDefinitions.ToDictionary(
            definition => definition.EventType,
            StringComparer.Ordinal);

    private static IReadOnlyList<CalendarAuditEventDefinition> BuildDefinitions()
    {
        var definitions = new[]
        {
            new CalendarAuditEventDefinition(
                EventCreated,
                ["eventId", "calendarId", "scope", "version"],
                ["hasRecurrence", "visibility", "hasParticipants", "hasReminders"],
                []),
            new CalendarAuditEventDefinition(
                EventUpdated,
                ["eventId", "calendarId", "changeType", "changedFields", "version"],
                ["occurrenceId"],
                ["changedFields"]),
            new CalendarAuditEventDefinition(
                EventCancelled,
                ["eventId", "calendarId", "version"],
                ["occurrenceId", "reasonCode"],
                []),
            new CalendarAuditEventDefinition(
                FeedCreated,
                ["feedId", "calendarId", "scope", "publisherUserId", "fieldSelectionCount"],
                [],
                []),
            new CalendarAuditEventDefinition(
                FeedChanged,
                ["feedId", "changedFields", "version"],
                ["rotated"],
                ["changedFields"]),
            new CalendarAuditEventDefinition(
                FeedRotated,
                ["feedId", "calendarId", "tokenVersion"],
                [],
                []),
            new CalendarAuditEventDefinition(
                FeedRevoked,
                ["feedId"],
                ["reasonCode"],
                []),
            new CalendarAuditEventDefinition(
                ConnectionConnected,
                ["connectionId", "provider", "ownerType", "scopeCount"],
                [],
                []),
            new CalendarAuditEventDefinition(
                ConnectionChanged,
                ["connectionId", "changedFields", "status", "version"],
                ["bindingId", "calendarId"],
                ["changedFields"]),
            new CalendarAuditEventDefinition(
                ConnectionDisconnected,
                ["connectionId", "provider", "remoteRevokeAttempted"],
                ["reasonCode"],
                []),
            new CalendarAuditEventDefinition(
                SyncConflictDetected,
                ["conflictId", "connectionId", "bindingId", "eventId", "fieldCount", "localVersion"],
                [],
                []),
            new CalendarAuditEventDefinition(
                SyncConflictResolved,
                ["conflictId", "eventId", "resolution", "fieldsResolved"],
                [],
                ["fieldsResolved"]),
            new CalendarAuditEventDefinition(
                SyncDisabled,
                ["connectionId", "bindingId", "reasonCode"],
                ["eventId"],
                []),
        };

        return definitions;
    }
}
