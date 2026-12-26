namespace StoryForge.Calendar;

public enum CalendarFeedStatus
{
    Active,
    Revoked,
}

public enum CalendarConnectionOwnerType
{
    User,
    Organization,
}

public enum CalendarConnectionStatus
{
    Connected,
    NeedsReauth,
    Disabled,
    Revoked,
}

public enum CalendarSyncBindingDirection
{
    Outbound,
    TwoWay,
}

public enum CalendarSyncBindingStatus
{
    Active,
    Paused,
    Disabled,
}

public enum CalendarSyncConflictState
{
    Open,
    ResolvedLocal,
    ResolvedExternal,
}

public enum CalendarSyncOutboxOperation
{
    Upsert,
    Delete,
}

public enum CalendarSyncOutboxStatus
{
    Pending,
    Dispatching,
    Succeeded,
    Failed,
    Unknown,
}

/// <summary>
/// Host-owned cross-store lookup port. The calendar module never reads app.db
/// or runs.db directly; the host supplies these checks when composing a store.
/// </summary>
public interface ICalendarDirectoryPort
{
    bool IsActiveOrganization(string organizationId);

    bool IsActiveOrganizationUser(string organizationId, string userId);

    bool ProjectBelongsToOrganization(string organizationId, string projectId);
}

public sealed record CalendarFeedRecord(
    string FeedId,
    string OrganizationId,
    string CalendarId,
    CalendarScope Scope,
    string PublisherUserId,
    string FieldSelectionJson,
    string TokenSelector,
    string TokenHash,
    int TokenVersion,
    CalendarFeedStatus Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? RotatedAt,
    DateTimeOffset? RevokedAt,
    DateTimeOffset UpdatedAt,
    int Version);

public sealed record CalendarConnectionRecord(
    string ConnectionId,
    string OrganizationId,
    string OwnerUserId,
    CalendarConnectionOwnerType OwnerType,
    string Provider,
    CalendarConnectionStatus Status,
    string? SecretReference,
    string GrantedScopesJson,
    string? AccountLabel,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? RevokedAt);

public sealed record CalendarSyncBindingRecord(
    string BindingId,
    string OrganizationId,
    string ConnectionId,
    string CalendarId,
    CalendarSyncBindingDirection Direction,
    CalendarSyncBindingStatus Status,
    string ExternalCalendarId,
    string? SyncToken,
    string? ChannelMetadataJson,
    DateTimeOffset? LastSuccessAt,
    string? LastErrorCode,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CalendarSyncMappingRecord(
    string MappingId,
    string OrganizationId,
    string BindingId,
    string EventId,
    string ExternalCalendarId,
    string? ExternalEventId,
    string ICalUid,
    string? ExternalEtag,
    DateTimeOffset? ExternalUpdatedAt,
    int LastSyncedLocalVersion,
    string? LastSyncedHash,
    DateTimeOffset? LocalTombstoneAt,
    DateTimeOffset? ExternalTombstoneAt,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

public sealed record CalendarSyncConflictRecord(
    string ConflictId,
    string OrganizationId,
    string ConnectionId,
    string BindingId,
    string EventId,
    string FieldsJson,
    int LocalVersion,
    string LocalHash,
    string? ExternalEtag,
    string? ExternalHash,
    CalendarSyncConflictState State,
    int Version,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? ResolvedAt);

public sealed record CalendarSyncOutboxRecord(
    string OutboxId,
    string OrganizationId,
    string ConnectionId,
    string BindingId,
    string EventId,
    int EventVersion,
    CalendarSyncOutboxOperation Operation,
    string IdempotencyKey,
    CalendarSyncOutboxStatus Status,
    int Attempts,
    string? LeaseOwner,
    DateTimeOffset? LeaseExpiresAt,
    DateTimeOffset NextAttemptAt,
    string? LastErrorCode,
    string? ExternalEventId,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CompletedAt);
