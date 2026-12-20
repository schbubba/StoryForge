using System.Security.Cryptography;
using System.Text.Json;

namespace StoryForge.App.Audit;

internal sealed partial class AuditStore
{
    internal static AuditEventSubmission NormalizeForSpool(
        AuditEventSubmission submission,
        string producerService)
    {
        var normalized = NormalizeSubmission(submission, producerService);
        return new AuditEventSubmission(
            normalized.SchemaVersion,
            normalized.EventId,
            normalized.EventType,
            normalized.Category,
            submission.OccurredAt,
            normalized.Outcome,
            normalized.Severity,
            new AuditActorRef(
                normalized.ActorType,
                normalized.ActorId,
                normalized.ActorName),
            JsonSerializer.Deserialize<List<AuditActorRef>>(
                normalized.DelegationJson,
                AuditContract.Json),
            normalized.TargetType is null
                ? null
                : new AuditTargetRef(normalized.TargetType, normalized.TargetId),
            normalized.Action,
            normalized.Reason,
            AuditRedaction.ParseMetadata(normalized.MetadataJson),
            new AuditSourceRef(
                normalized.SourceService,
                normalized.SourceHost,
                normalized.SourceClient,
                normalized.SourceSessionId,
                normalized.SourceRequestId,
                normalized.SourceCorrelationId,
                normalized.SourceRemoteAddress));
    }

    private static NormalizedSubmission NormalizeSubmission(
        AuditEventSubmission submission,
        string producerService)
    {
        ArgumentNullException.ThrowIfNull(submission);
        if (submission.SchemaVersion != AuditContract.SchemaVersion)
        {
            throw new AuditRequestException(
                400,
                "unsupported_schema_version",
                $"schemaVersion must be {AuditContract.SchemaVersion}.");
        }

        if (submission.OccurredAt == default)
        {
            throw new AuditRequestException(
                400,
                "invalid_event",
                "The field 'occurredAt' is required.");
        }

        if (submission.OccurredAt > DateTimeOffset.UtcNow.AddMinutes(5))
        {
            throw new AuditRequestException(
                400,
                "invalid_event",
                "The field 'occurredAt' cannot be in the future.");
        }

        var eventType = Required(
            submission.EventType,
            100,
            "eventType",
            "^[a-z][a-z0-9_]*(\\.[a-z0-9_]+)+$");
        var category = Required(submission.Category, 64, "category", null);
        if (!AuditContract.Categories.Contains(category, StringComparer.Ordinal))
        {
            throw new AuditRequestException(
                400,
                "invalid_category",
                $"Unknown audit category '{category}'.");
        }

        var outcome = Required(submission.Outcome, 32, "outcome", null);
        if (!AuditContract.Outcomes.Contains(outcome, StringComparer.Ordinal))
        {
            throw new AuditRequestException(
                400,
                "invalid_outcome",
                $"Unknown audit outcome '{outcome}'.");
        }

        var severity = Required(submission.Severity, 32, "severity", null);
        if (!AuditContract.Severities.Contains(severity, StringComparer.Ordinal))
        {
            throw new AuditRequestException(
                400,
                "invalid_severity",
                $"Unknown audit severity '{severity}'.");
        }

        if (submission.Actor is null)
        {
            throw new AuditRequestException(
                400,
                "invalid_actor",
                "An audit actor is required.");
        }

        var actorType = Required(submission.Actor.Type, 32, "actor.type", null);
        if (!AuditContract.ActorTypes.Contains(actorType, StringComparer.Ordinal))
        {
            throw new AuditRequestException(
                400,
                "invalid_actor",
                $"Unknown actor type '{actorType}'.");
        }

        var actorName = Required(submission.Actor.Name, 128, "actor.name", null);
        var actorId = Optional(submission.Actor.Id, 128, "actor.id");
        var action = Required(submission.Action, 100, "action", null);
        var reason = Optional(submission.Reason, 200, "reason");
        var delegation = new List<AuditActorRef>();
        if (submission.Delegation is not null)
        {
            if (submission.Delegation.Count > 8)
            {
                throw new AuditRequestException(
                    400,
                    "invalid_delegation",
                    "A delegation chain can have at most 8 actors.");
            }

            foreach (var item in submission.Delegation)
            {
                if (item is null)
                {
                    continue;
                }

                var type = Required(item.Type, 32, "delegation.type", null);
                if (!AuditContract.ActorTypes.Contains(type, StringComparer.Ordinal))
                {
                    throw new AuditRequestException(
                        400,
                        "invalid_delegation",
                        $"Unknown delegation actor type '{type}'.");
                }

                delegation.Add(new AuditActorRef(
                    type,
                    Optional(item.Id, 128, "delegation.id"),
                    Required(item.Name, 128, "delegation.name", null)));
            }
        }

        string? targetType = null;
        string? targetId = null;
        if (submission.Target is not null)
        {
            targetType = Required(submission.Target.Type, 64, "target.type", null);
            targetId = Optional(submission.Target.Id, 200, "target.id");
        }

        var metadataJson = AuditRedaction.NormalizeMetadata(submission.Metadata);
        var eventId = Optional(submission.EventId, 64, "eventId");
        if (eventId is null)
        {
            eventId = "aud_" + Convert.ToHexString(RandomNumberGenerator.GetBytes(16))
                .ToLowerInvariant();
        }
        else if (!System.Text.RegularExpressions.Regex.IsMatch(
                     eventId,
                     "^[A-Za-z0-9_.:-]+$"))
        {
            throw new AuditRequestException(
                400,
                "invalid_event_id",
                "eventId has an unsupported character.");
        }

        var source = submission.Source ?? new AuditSourceRef(producerService);
        var sourceService = Required(source.Service, 64, "source.service", null);
        if (!string.Equals(sourceService, producerService, StringComparison.Ordinal))
        {
            throw new AuditRequestException(
                403,
                "invalid_producer",
                $"This token cannot submit events for producer '{sourceService}'.");
        }

        return new NormalizedSubmission(
            eventId,
            submission.SchemaVersion,
            eventType,
            category,
            Format(submission.OccurredAt),
            outcome,
            severity,
            actorType,
            actorId,
            actorName,
            JsonSerializer.Serialize(delegation, AuditContract.Json),
            targetType,
            targetId,
            action,
            reason,
            metadataJson,
            sourceService,
            Optional(source.Host, 200, "source.host"),
            Optional(source.Client, 128, "source.client"),
            Optional(source.SessionId, 128, "source.sessionId"),
            Optional(source.RequestId, 128, "source.requestId"),
            Optional(source.CorrelationId, 128, "source.correlationId"),
            Optional(source.RemoteAddress, 128, "source.remoteAddress"),
            Format(DateTimeOffset.UtcNow));
    }

    private static bool SamePayload(
        AuditStoredRow existing,
        NormalizedSubmission normalized) =>
        existing.SchemaVersion == normalized.SchemaVersion
        && existing.EventType == normalized.EventType
        && existing.Category == normalized.Category
        && existing.OccurredAt == normalized.OccurredAt
        && existing.Outcome == normalized.Outcome
        && existing.Severity == normalized.Severity
        && existing.ActorType == normalized.ActorType
        && existing.ActorId == normalized.ActorId
        && existing.ActorName == normalized.ActorName
        && existing.DelegationJson == normalized.DelegationJson
        && existing.TargetType == normalized.TargetType
        && existing.TargetId == normalized.TargetId
        && existing.Action == normalized.Action
        && existing.Reason == normalized.Reason
        && existing.MetadataJson == normalized.MetadataJson
        && existing.SourceService == normalized.SourceService
        && existing.SourceHost == normalized.SourceHost
        && existing.SourceClient == normalized.SourceClient
        && existing.SourceSessionId == normalized.SourceSessionId
        && existing.SourceRequestId == normalized.SourceRequestId
        && existing.SourceCorrelationId == normalized.SourceCorrelationId
        && existing.SourceRemoteAddress == normalized.SourceRemoteAddress;

    private static string Required(
        string? value,
        int maxLength,
        string field,
        string? pattern)
    {
        var text = Optional(value, maxLength, field);
        if (text is null)
        {
            throw new AuditRequestException(
                400,
                "invalid_event",
                $"The field '{field}' is required.");
        }

        if (pattern is not null
            && !System.Text.RegularExpressions.Regex.IsMatch(text, pattern))
        {
            throw new AuditRequestException(
                400,
                "invalid_event",
                $"The field '{field}' has an unsupported format.");
        }

        return text;
    }

    private static string? Optional(string? value, int maxLength, string field)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length > maxLength)
        {
            throw new AuditRequestException(
                400,
                "invalid_event",
                $"The field '{field}' is longer than {maxLength} characters.");
        }

        return text;
    }

    private sealed record NormalizedSubmission(
        string EventId,
        int SchemaVersion,
        string EventType,
        string Category,
        string OccurredAt,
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
        string RecordedAt);
}
