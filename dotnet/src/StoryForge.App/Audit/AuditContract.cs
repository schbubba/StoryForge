using System.Text.Json;
using System.Text.Json.Serialization;

namespace StoryForge.App.Audit;

/// <summary>Versioned audit event contract (storyforge.audit/v1).</summary>
internal static class AuditContract
{
    public const int SchemaVersion = 1;
    public const string ServiceName = "storyforge-audit";
    public const string Contract = "storyforge.audit/v1";

    public static readonly string[] Roles = ["producer", "reader", "exporter", "admin"];

    public static readonly string[] Outcomes = ["success", "failure", "denied", "error"];

    public static readonly string[] Severities = ["info", "warning", "critical"];

    public static readonly string[] ActorTypes =
        ["human", "agent", "service", "system", "anonymous"];

    public static readonly string[] Categories =
    [
        "authentication",
        "authorization",
        "data_access",
        "projects",
        "workflows",
        "agents",
        "credentials",
        "deployment",
        "administration",
        "system",
        "operations",
        "reporting",
        "calendar",
    ];

    public static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = false,
        UnmappedMemberHandling = JsonUnmappedMemberHandling.Disallow,
    };
}

internal sealed record AuditActorRef(string Type, string? Id, string Name);

internal sealed record AuditTargetRef(string Type, string? Id);

internal sealed record AuditSourceRef(
    string Service,
    string? Host = null,
    string? Client = null,
    string? SessionId = null,
    string? RequestId = null,
    string? CorrelationId = null,
    string? RemoteAddress = null);

internal sealed record AuditEventSubmission(
    int SchemaVersion,
    string? EventId,
    string EventType,
    string Category,
    DateTimeOffset OccurredAt,
    string Outcome,
    string Severity,
    AuditActorRef Actor,
    IReadOnlyList<AuditActorRef>? Delegation,
    AuditTargetRef? Target,
    string Action,
    string? Reason,
    JsonElement? Metadata,
    AuditSourceRef? Source);

internal sealed record AuditEventRecord(
    long Sequence,
    string EventId,
    int SchemaVersion,
    string EventType,
    string Category,
    DateTimeOffset OccurredAt,
    DateTimeOffset RecordedAt,
    string Outcome,
    string Severity,
    AuditActorRef Actor,
    IReadOnlyList<AuditActorRef> Delegation,
    AuditTargetRef? Target,
    string Action,
    string? Reason,
    JsonElement Metadata,
    AuditSourceRef Source,
    string PreviousHash,
    string Hash);

internal sealed record AuditQuery(
    string? EventType = null,
    string? Category = null,
    string? ActorId = null,
    string? ActorName = null,
    string? TargetType = null,
    string? TargetId = null,
    string? Outcome = null,
    DateTimeOffset? From = null,
    DateTimeOffset? To = null,
    long? AfterSequence = null,
    int Limit = 50);

internal sealed record AuditQueryResponse(
    IReadOnlyList<AuditEventRecord> Items,
    long? NextCursor,
    int Count);

internal sealed record AuditIntegrityReport(
    bool Valid,
    long EventsChecked,
    long FirstSequence,
    long LastSequence,
    long AnchorSequence,
    string AnchorHash,
    string? Failure,
    DateTimeOffset VerifiedAt);

internal sealed record AuditRetentionRequest(DateTimeOffset Before);

internal sealed record AuditRetentionResult(
    long DeletedCount,
    long AnchorSequence,
    string AnchorHash);

internal sealed record AuditTokenIdentity(string TokenId, string Name, string Role);

internal sealed class AuditRequestException(int statusCode, string code, string message)
    : Exception(message)
{
    public int StatusCode { get; } = statusCode;

    public string Code { get; } = code;
}

internal sealed class AuditUnavailableException : Exception
{
    public AuditUnavailableException(string message, Exception? inner = null)
        : base(message, inner)
    {
    }
}

internal sealed record AuditCanonicalEvent(
    long Sequence,
    string EventId,
    int SchemaVersion,
    string EventType,
    string Category,
    string OccurredAt,
    string RecordedAt,
    string Outcome,
    string Severity,
    string ActorType,
    string? ActorId,
    string ActorName,
    string DelegationJson,
    string? TargetType,
    string? TargetId,
    string Action,
    string? Reason,
    string MetadataJson,
    string SourceService,
    string? SourceHost,
    string? SourceClient,
    string? SourceSessionId,
    string? SourceRequestId,
    string? SourceCorrelationId,
    string? SourceRemoteAddress,
    string PreviousHash);

internal sealed record AuditStoredRow(
    long Sequence,
    string EventId,
    int SchemaVersion,
    string EventType,
    string Category,
    string OccurredAt,
    string RecordedAt,
    string Outcome,
    string Severity,
    string ActorType,
    string? ActorId,
    string ActorName,
    string DelegationJson,
    string? TargetType,
    string? TargetId,
    string Action,
    string? Reason,
    string MetadataJson,
    string SourceService,
    string? SourceHost,
    string? SourceClient,
    string? SourceSessionId,
    string? SourceRequestId,
    string? SourceCorrelationId,
    string? SourceRemoteAddress,
    string PreviousHash,
    string Hash);
