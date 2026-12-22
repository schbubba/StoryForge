using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Host adapter that writes approved operations events to the existing audit
/// trail under the operations category. Consequential mutations preflight with
/// <see cref="Preflight"/> and call <see cref="RecordMandatory"/> with rollback.
/// </summary>
internal sealed class OperationsAuditRecorder
{
    private readonly AuditTrail? _audit;

    public OperationsAuditRecorder(AuditTrail? audit) => _audit = audit;

    public IResult? Preflight() => AuditEndpointSupport.EnsureAvailable(_audit);

    public void EnsureAvailable()
    {
        if (_audit is null)
        {
            throw new AuditUnavailableException("Audit is not configured.");
        }

        _audit.RequireAvailable();
    }

    /// <summary>Records a background operations event when audit is configured.</summary>
    public void RecordBestEffort(
        OperationsAuditEvent auditEvent,
        string actorType,
        string? actorUserId,
        string? actorName,
        string requestId)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        var metadata = OperationsAuditContract.Validate(auditEvent);
        OperationsAuditContract.ValidateActor(
            auditEvent,
            actorType,
            actorUserId,
            metadata);
        if (_audit is null || !_audit.Enabled)
        {
            return;
        }

        var type = actorType is "human" or "service" ? actorType : "service";
        var name = string.IsNullOrWhiteSpace(actorName) ? type : actorName.Trim();
        if (name.Length > 128)
        {
            name = name[..128];
        }

        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            auditEvent.EventType,
            OperationsAuditContract.Category,
            DateTimeOffset.UtcNow,
            "success",
            "info",
            new AuditActorRef(type, actorUserId, name),
            null,
            new AuditTargetRef(auditEvent.TargetType, auditEvent.TargetId),
            auditEvent.Action,
            null,
            metadata,
            new AuditSourceRef(
                AuditService.HostProducer,
                RequestId: string.IsNullOrWhiteSpace(requestId) ? null : requestId,
                CorrelationId: string.IsNullOrWhiteSpace(requestId) ? null : requestId));
        _audit.RecordBestEffort(submission);
    }

    public void RecordMandatoryBackground(
        OperationsAuditEvent auditEvent,
        string? actorServiceIdentityId,
        string requestId,
        IReadOnlyList<AuditActorRef>? delegation = null)
    {
        ArgumentNullException.ThrowIfNull(auditEvent);
        var metadata = OperationsAuditContract.Validate(auditEvent);
        OperationsAuditContract.ValidateActor(auditEvent, "service", null, metadata);
        if (_audit is null)
        {
            throw new AuditUnavailableException("Audit is not configured.");
        }

        _audit.RequireAvailable();
        var name = string.IsNullOrWhiteSpace(actorServiceIdentityId)
            ? "automation"
            : actorServiceIdentityId.Trim();
        if (name.Length > 128)
        {
            name = name[..128];
        }

        var submission = new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            auditEvent.EventType,
            OperationsAuditContract.Category,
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
        OperationsAuditEvent auditEvent,
        Action? rollback = null)
    {
        ArgumentNullException.ThrowIfNull(context);
        ArgumentNullException.ThrowIfNull(auditEvent);
        var metadata = OperationsAuditContract.Validate(auditEvent);
        var identity = RbacEndpointSupport.Identity(context);
        var actorType = identity is null
            ? "anonymous"
            : string.Equals(
                identity.PrincipalType,
                RbacPrincipal.ServiceType,
                StringComparison.Ordinal)
                ? "service"
                : "human";
        OperationsAuditContract.ValidateActor(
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
            OperationsAuditContract.Category,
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
