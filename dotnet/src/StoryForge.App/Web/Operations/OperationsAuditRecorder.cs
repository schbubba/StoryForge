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
