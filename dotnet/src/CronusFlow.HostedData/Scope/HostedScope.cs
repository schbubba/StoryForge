using System.Text.RegularExpressions;
using CronusFlow.Data;
using CronusFlow.Identity;

namespace CronusFlow.HostedData.Scope;

/// <summary>Kind of server-owned hosted scope.</summary>
public enum HostedScopeKind
{
    Tenant = 1,
    Trusted = 2,
}

/// <summary>Configuration or scope failure with a stable code.</summary>
public sealed class HostedScopeException : HostedDataException
{
    public HostedScopeException(string message, string code)
        : base(message, code)
    {
    }
}

/// <summary>
/// Explicit server-owned hosted scope. A scope is either bound to one
/// organization (tenant) or is a trusted server-owned operation that names an
/// allowlisted source and purpose. Client input never creates a scope.
/// </summary>
public sealed class HostedScope : IEquatable<HostedScope>
{
    private static readonly Regex SafeValuePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:@:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static readonly string[] ServerSources =
    [
        "hosted-route",
        "background-worker",
        "restore",
        "organization-purge",
        "recovery",
        "platform-control-plane",
        "export",
        "deletion",
    ];

    public static readonly string[] TrustedPurposes =
    [
        "restore",
        "organization-purge",
        "workforce-purge",
        "recovery",
        "background-worker",
        "platform-control-plane",
        "export",
        "deletion",
    ];

    private HostedScope(
        HostedScopeKind kind,
        string? organizationId,
        string serverSource,
        string? trustedPurpose,
        string? actorId,
        string? jobId,
        string? requestId,
        string? supportGrantId)
    {
        Kind = kind;
        OrganizationId = organizationId;
        ServerSource = serverSource;
        TrustedPurpose = trustedPurpose;
        ActorId = actorId;
        JobId = jobId;
        RequestId = requestId;
        SupportGrantId = supportGrantId;
    }

    public HostedScopeKind Kind { get; }

    public string? OrganizationId { get; }

    public string ServerSource { get; }

    public string? TrustedPurpose { get; }

    public string? ActorId { get; }

    public string? JobId { get; }

    public string? RequestId { get; }

    public string? SupportGrantId { get; }

    public bool IsTrusted => Kind == HostedScopeKind.Trusted;

    public bool IsTenant => Kind == HostedScopeKind.Tenant;

    public bool IsGlobalTrusted => IsTrusted && OrganizationId is null;

    public static HostedScope FromTenantContext(TenantContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return CreateTenant(
            context.OrganizationId,
            "hosted-route",
            context.PrincipalId,
            context.JobId,
            context.RequestId,
            context.SupportGrantId);
    }

    /// <summary>
    /// Creates a server-owned tenant scope. Callers must only pass values that
    /// came from verified tenant resolution or a server-owned job record.
    /// </summary>
    public static HostedScope CreateTenant(
        string? organizationId,
        string serverSource,
        string? actorId = null,
        string? jobId = null,
        string? requestId = null,
        string? supportGrantId = null)
    {
        return new HostedScope(
            HostedScopeKind.Tenant,
            RequireValue(organizationId, nameof(organizationId)),
            RequireSource(serverSource),
            null,
            OptionalValue(actorId, nameof(actorId)),
            OptionalValue(jobId, nameof(jobId)),
            OptionalValue(requestId, nameof(requestId)),
            OptionalValue(supportGrantId, nameof(supportGrantId)));
    }

    /// <summary>
    /// Creates a trusted server-owned scope. Trusted scope is never built from
    /// client input and always names an allowlisted purpose and source.
    /// </summary>
    public static HostedScope CreateTrusted(
        string trustedPurpose,
        string serverSource,
        string? organizationId = null,
        string? actorId = null,
        string? jobId = null,
        string? requestId = null)
    {
        var purpose = RequireChoice(trustedPurpose, nameof(trustedPurpose), TrustedPurposes);
        return new HostedScope(
            HostedScopeKind.Trusted,
            OptionalValue(organizationId, nameof(organizationId)),
            RequireSource(serverSource),
            purpose,
            OptionalValue(actorId, nameof(actorId)),
            OptionalValue(jobId, nameof(jobId)),
            OptionalValue(requestId, nameof(requestId)),
            null);
    }

    public static HostedScope FromDataScope(
        DataScope? dataScope,
        TrustedDataScopeSource? trustedSource = null)
    {
        ArgumentNullException.ThrowIfNull(dataScope);
        DataScopeGuard.ValidateScope(dataScope);
        if (dataScope.IsTrusted)
        {
            if (trustedSource is null
                || !string.Equals(trustedSource.SourceName, dataScope.TrustedSourceName, StringComparison.Ordinal))
            {
                throw new HostedScopeException(
                    "A trusted data scope must come from the host-owned trusted source.",
                    "trusted_scope_unverified");
            }

            return CreateTrusted(
                dataScope.TrustedScopeName!,
                MapTrustedSource(dataScope.TrustedScopeName!),
                dataScope.OrganizationId);
        }

        return CreateTenant(dataScope.OrganizationId, "hosted-route");
    }

    public DataScope ToDataScope(TrustedDataScopeSource? trustedSource = null)
    {
        if (IsTenant)
        {
            return DataScope.ForOrganization(OrganizationId!);
        }

        if (OrganizationId is not null)
        {
            if (trustedSource is null)
            {
                throw new HostedScopeException(
                    "A trusted data scope requires the host-owned trusted source.",
                    "trusted_scope_unverified");
            }

            _ = trustedSource.CreateScope(
                MapDataScopePurpose(TrustedPurpose!),
                OrganizationId);
            return DataScope.ForOrganization(OrganizationId);
        }

        if (trustedSource is null)
        {
            throw new HostedScopeException(
                "A global trusted data scope requires the host-owned trusted source.",
                "trusted_scope_unverified");
        }

        return trustedSource.CreateScope(MapDataScopePurpose(TrustedPurpose!));
    }

    public bool Equals(HostedScope? other) =>
        other is not null
        && Kind == other.Kind
        && string.Equals(OrganizationId, other.OrganizationId, StringComparison.Ordinal)
        && string.Equals(ServerSource, other.ServerSource, StringComparison.Ordinal)
        && string.Equals(TrustedPurpose, other.TrustedPurpose, StringComparison.Ordinal)
        && string.Equals(ActorId, other.ActorId, StringComparison.Ordinal)
        && string.Equals(JobId, other.JobId, StringComparison.Ordinal)
        && string.Equals(RequestId, other.RequestId, StringComparison.Ordinal)
        && string.Equals(SupportGrantId, other.SupportGrantId, StringComparison.Ordinal);

    public override bool Equals(object? obj) => Equals(obj as HostedScope);

    public override int GetHashCode() =>
        HashCode.Combine(Kind, OrganizationId, ServerSource, TrustedPurpose, ActorId, JobId, RequestId);

    private static string MapTrustedSource(string purpose) => purpose switch
    {
        "platform-control-plane" => "platform-control-plane",
        "restore" => "restore",
        "organization-purge" or "workforce-purge" => "organization-purge",
        "recovery" => "recovery",
        "background-worker" => "background-worker",
        _ => "background-worker",
    };

    private static string MapDataScopePurpose(string purpose) => purpose switch
    {
        "platform-control-plane" => "platform-control-plane",
        "restore" => "restore",
        "organization-purge" => "organization-purge",
        "workforce-purge" => "workforce-purge",
        "recovery" => "recovery",
        "background-worker" => "background-worker",
        "export" => "restore",
        "deletion" => "organization-purge",
        _ => "background-worker",
    };

    private static string RequireSource(string? source)
    {
        if (string.IsNullOrWhiteSpace(source))
        {
            throw new HostedScopeException("A server-owned scope source is required.", "scope_source_missing");
        }

        var normalized = source.Trim();
        if (!ServerSources.Contains(normalized, StringComparer.Ordinal))
        {
            throw new HostedScopeException("The scope source is not an allowlisted server source.", "scope_source_invalid");
        }

        return normalized;
    }

    private static string RequireChoice(string? value, string parameter, string[] allowed)
    {
        if (string.IsNullOrWhiteSpace(value) || !allowed.Contains(value, StringComparer.Ordinal))
        {
            throw new HostedScopeException(
                $"{parameter} must be an allowlisted server-owned value.",
                "scope_purpose_invalid");
        }

        return value;
    }

    internal static string RequireValue(string? value, string parameter)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafeValuePattern.IsMatch(value.Trim()))
        {
            throw new HostedScopeException(
                $"{parameter} must be a bounded safe identifier.",
                "scope_invalid");
        }

        return value.Trim();
    }

    internal static string? OptionalValue(string? value, string parameter) =>
        value is null ? null : RequireValue(value, parameter);
}

/// <summary>Scope enforcement entry points for hosted repositories and workers.</summary>
public static class HostedScopeGuard
{
    /// <summary>
    /// Requires a verified scope for one organization and rejects every
    /// client-supplied organization value. Wrong organizations fail closed.
    /// </summary>
    public static HostedScope RequireOrganization(
        HostedScope? verifiedScope,
        string? expectedOrganizationId,
        string? clientSuppliedOrganizationId = null)
    {
        if (clientSuppliedOrganizationId is not null)
        {
            throw new HostedScopeException(
                "A client-supplied tenant scope is not accepted.",
                "client_scope_rejected");
        }

        if (verifiedScope is null)
        {
            throw new HostedScopeException(
                "An explicit server-owned hosted scope is required.",
                "tenant_scope_missing");
        }

        var expected = HostedScope.RequireValue(expectedOrganizationId, nameof(expectedOrganizationId));
        if (verifiedScope.IsTenant)
        {
            if (!string.Equals(verifiedScope.OrganizationId, expected, StringComparison.Ordinal))
            {
                throw new HostedScopeException(
                    "The verified hosted scope does not match the requested organization.",
                    "tenant_scope_mismatch");
            }

            return verifiedScope;
        }

        if (verifiedScope.OrganizationId is not null
            && !string.Equals(verifiedScope.OrganizationId, expected, StringComparison.Ordinal))
        {
            throw new HostedScopeException(
                "The trusted hosted scope is bound to a different organization.",
                "tenant_scope_mismatch");
        }

        return verifiedScope;
    }

    public static HostedScope RequireTrusted(
        HostedScope? verifiedScope,
        string? requiredPurpose = null)
    {
        if (verifiedScope is null || !verifiedScope.IsTrusted)
        {
            throw new HostedScopeException(
                "A server-owned trusted scope is required.",
                "trusted_scope_missing");
        }

        if (requiredPurpose is not null
            && !string.Equals(verifiedScope.TrustedPurpose, requiredPurpose, StringComparison.Ordinal))
        {
            throw new HostedScopeException(
                "The trusted scope purpose does not permit this operation.",
                "trusted_scope_purpose_denied");
        }

        return verifiedScope;
    }

    public static HostedScope RequireTenant(HostedScope? verifiedScope)
    {
        if (verifiedScope is null || !verifiedScope.IsTenant)
        {
            throw new HostedScopeException(
                "A tenant-bound hosted scope is required.",
                "tenant_scope_missing");
        }

        return verifiedScope;
    }

    /// <summary>
    /// Validates a DataScope against the expected organization without
    /// trusting an ambient or mismatched scope.
    /// </summary>
    public static void RequireDataScope(DataScope? scope, string? organizationId)
    {
        try
        {
            DataScopeGuard.ValidateOrganizationScope(scope, organizationId!);
        }
        catch (DataScopeException exception)
        {
            throw new HostedScopeException(exception.Message, "data_scope_rejected");
        }
    }
}
