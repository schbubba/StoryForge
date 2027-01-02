namespace CronusFlow.HostedData.Secrets;

/// <summary>Audit record for a hosted secret operation. It never contains secret values.</summary>
public sealed record HostedSecretAuditEvent(
    string EventId,
    DateTimeOffset OccurredAt,
    string OrganizationId,
    string SecretName,
    string Action,
    string Outcome,
    string? ActorId,
    string? ReasonCode);

public static class HostedSecretAuditActions
{
    public const string Put = "secret.put";
    public const string Rotate = "secret.rotate";
    public const string Reactivate = "secret.reactivate";
    public const string Revoke = "secret.revoke";
    public const string Resolve = "secret.resolve";
    public const string Metadata = "secret.metadata";
    public const string List = "secret.list";
    public const string ExportAttempt = "secret.export_excluded";
}

public static class HostedSecretAuditOutcomes
{
    public const string Succeeded = "succeeded";
    public const string Failed = "failed";
    public const string Denied = "denied";
}

/// <summary>Optional external audit sink in addition to the managed audit table.</summary>
public interface IHostedSecretAuditSink
{
    Task RecordAsync(HostedSecretAuditEvent audit, CancellationToken cancellationToken = default);
}

/// <summary>Metadata returned by secret operations. It intentionally has no value field.</summary>
public sealed record HostedSecretAuditView(
    string EventId,
    DateTimeOffset OccurredAt,
    string OrganizationId,
    string SecretName,
    string Action,
    string Outcome,
    string? ActorId,
    string? ReasonCode);
