using System.Text.RegularExpressions;
using CronusFlow.Identity;

namespace CronusFlow.Data.SqlServer;

public sealed class CronusFlowSqlServerTenantScopeException : Exception
{
    public CronusFlowSqlServerTenantScopeException(string message, string code)
        : base(message)
    {
        Code = code;
    }

    public string Code { get; }
}

/// <summary>Verified server-side tenant scope. Client input never creates this type.</summary>
public sealed class CronusFlowSqlServerTenantScope
{
    private static readonly Regex SafeValuePattern = new(
        "^[A-Za-z0-9][A-Za-z0-9_.:@:-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private CronusFlowSqlServerTenantScope(
        string organizationId,
        string? actorUserId,
        string? accountId,
        string? principalId,
        string? requestId,
        string? jobId,
        string? supportGrantId)
    {
        OrganizationId = organizationId;
        ActorUserId = actorUserId;
        AccountId = accountId;
        PrincipalId = principalId;
        RequestId = requestId;
        JobId = jobId;
        SupportGrantId = supportGrantId;
    }

    public string OrganizationId { get; }

    public string? ActorUserId { get; }

    public string? AccountId { get; }

    public string? PrincipalId { get; }

    public string? RequestId { get; }

    public string? JobId { get; }

    public string? SupportGrantId { get; }

    public static CronusFlowSqlServerTenantScope FromTenantContext(TenantContext context)
    {
        ArgumentNullException.ThrowIfNull(context);
        return new CronusFlowSqlServerTenantScope(
            RequireValue(context.OrganizationId, nameof(context.OrganizationId)),
            RequireOptionalValue(context.PrincipalId, nameof(context.PrincipalId)),
            RequireOptionalValue(context.AccountId, nameof(context.AccountId)),
            RequireOptionalValue(context.PrincipalId, nameof(context.PrincipalId)),
            RequireOptionalValue(context.RequestId, nameof(context.RequestId)),
            RequireOptionalValue(context.JobId, nameof(context.JobId)),
            RequireOptionalValue(context.SupportGrantId, nameof(context.SupportGrantId)));
    }

    public static CronusFlowSqlServerTenantScope FromCurrentTenantContext()
    {
        var current = TenantContextScope.Current
            ?? throw new CronusFlowSqlServerTenantScopeException(
                "A verified server-side tenant context is required.",
                "tenant_scope_missing");
        return FromTenantContext(current);
    }

    public static CronusFlowSqlServerTenantScope FromVerifiedJob(
        string organizationId,
        string jobId,
        string? actorUserId = null)
    {
        return new CronusFlowSqlServerTenantScope(
            RequireValue(organizationId, nameof(organizationId)),
            RequireOptionalValue(actorUserId, nameof(actorUserId)),
            null,
            null,
            null,
            RequireValue(jobId, nameof(jobId)),
            null);
    }

    public static CronusFlowSqlServerTenantScope RequireVerified(
        CronusFlowSqlServerTenantScope? verifiedScope,
        string? clientSuppliedOrganizationId)
    {
        if (verifiedScope is null)
        {
            throw new CronusFlowSqlServerTenantScopeException(
                "A verified server-side tenant scope is required.",
                "tenant_scope_missing");
        }

        if (clientSuppliedOrganizationId is not null)
        {
            throw new CronusFlowSqlServerTenantScopeException(
                "A client-supplied tenant scope is not accepted.",
                "client_scope_rejected");
        }

        RequireValue(verifiedScope.OrganizationId, nameof(verifiedScope));
        return verifiedScope;
    }

    private static string RequireValue(string? value, string parameterName)
    {
        if (string.IsNullOrWhiteSpace(value) || !SafeValuePattern.IsMatch(value))
        {
            throw new CronusFlowSqlServerTenantScopeException(
                $"{parameterName} must be a bounded safe identifier.",
                "tenant_scope_invalid");
        }

        return value;
    }

    private static string? RequireOptionalValue(string? value, string parameterName) =>
        value is null ? null : RequireValue(value, parameterName);
}
