using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Calendar.Audit;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Host adapter that writes approved calendar events to the existing audit
/// trail under the calendar category. Consequential mutations preflight with
/// <see cref="Preflight"/> and call <see cref="RecordMandatory"/> with rollback.
/// </summary>
internal sealed class CalendarAuditRecorder
{
    private readonly AuditTrail? _audit;

    public CalendarAuditRecorder(AuditTrail? audit) => _audit = audit;

    public IResult? Preflight() => AuditEndpointSupport.EnsureAvailable(_audit);

    public IResult? Preflight(HttpContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        if (_audit is null)
        {
            return Unavailable(context);
        }

        try
        {
            _audit.RequireAvailable();
            return null;
        }
        catch (AuditUnavailableException)
        {
            return Unavailable(context);
        }
    }

    private static IResult Unavailable(HttpContext context) =>
        CalendarProblems.Create(
            context,
            StatusCodes.Status503ServiceUnavailable,
            "calendar.audit-unavailable",
            "Audit store unavailable",
            "The audit store is not available; the security-sensitive operation was refused.");

    public void RecordMandatoryBackground(
        CalendarAuditEvent auditEvent,
        string? actorServiceIdentityId,
        string requestId,
        IReadOnlyList<AuditActorRef>? delegation = null)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        var metadata = CalendarAuditContract.Validate(auditEvent);
        CalendarAuditContract.ValidateActor(auditEvent, "service", null, metadata);
        if (_audit is null)
        {
            throw new AuditUnavailableException("Audit is not configured.");
        }

        _audit.RequireAvailable();
        var name = string.IsNullOrWhiteSpace(actorServiceIdentityId)
            ? "calendar-worker"
            : actorServiceIdentityId.Trim();
        if (name.Length > 128)
        {
            name = name[..128];
        }

        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            auditEvent.EventType,
            CalendarAuditContract.Category,
            DateTimeOffset.UtcNow,
            "success",
            "info",
            new AuditActorRef("service", actorServiceIdentityId, name),
            delegation,
            new AuditTargetRef(auditEvent.TargetType, auditEvent.TargetId),
            auditEvent.Action,
            null,
            metadata,
            new AuditSourceRef(
                AuditService.HostProducer,
                RequestId: string.IsNullOrWhiteSpace(requestId) ? null : requestId,
                CorrelationId: string.IsNullOrWhiteSpace(requestId) ? null : requestId));
        _audit.Record(submission);
    }

    public void RecordMandatory(
        HttpContext context,
        CalendarAuditEvent auditEvent,
        Action? rollback = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(auditEvent);
        var metadata = CalendarAuditContract.Validate(auditEvent);
        var identity = RbacEndpointSupport.Identity(context);
        var actorType = identity is null
            ? "anonymous"
            : string.Equals(
                identity.PrincipalType,
                RbacPrincipal.ServiceType,
                StringComparison.Ordinal)
                ? "service"
                : "human";
        CalendarAuditContract.ValidateActor(
            auditEvent,
            actorType,
            identity?.UserId,
            metadata);
        if (_audit is null)
        {
            rollback?.Invoke();
            throw new AuditUnavailableException("Audit is not configured.");
        }

        AuditEndpointSupport.Record(
            context,
            _audit,
            auditEvent.EventType,
            CalendarAuditContract.Category,
            auditEvent.Action,
            "success",
            "info",
            auditEvent.TargetType,
            auditEvent.TargetId,
            metadata,
            rollback: rollback,
            actorType: actorType);
    }
}
