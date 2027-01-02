using CronusFlow.App.Security;
using CronusFlow.HostedData;
using CronusFlow.HostedData.State;
using CronusFlow.Identity;
using Microsoft.AspNetCore.Http;

namespace CronusFlow.App.Web.HostedDataPlane;

internal interface IHostedRequestRateLimiter
{
    Task<HostRateLimitDecision> AcquireAsync(
        HttpRequest request,
        AuthIdentity? identity,
        HostRateLimitOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken);
}

/// <summary>
/// Host adapter that sends host API rate-limit decisions to the shared SQL
/// Server store when the hosted rate-limit feature is explicitly enabled.
/// Tenant context selects a tenant bucket; host-level and anonymous traffic
/// uses a closed server-owned trusted admission bucket.
/// </summary>
internal sealed class HostedRequestRateLimitAdapter : IHostedRequestRateLimiter
{
    private readonly HostedRateLimitStore _store;
    private readonly Func<HostedSharedScope> _scope;

    public HostedRequestRateLimitAdapter(
        HostedRateLimitStore store,
        Func<HostedSharedScope>? scope = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        _scope = scope ?? ResolveScope;
    }

    public Task<HostRateLimitDecision> AcquireAsync(
        HttpRequest request,
        AuthIdentity? identity,
        HostRateLimitOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken) =>
        AcquireCoreAsync(request, identity, options, now, cancellationToken);

    private async Task<HostRateLimitDecision> AcquireCoreAsync(
        HttpRequest request,
        AuthIdentity? identity,
        HostRateLimitOptions options,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled || HostApiRateLimiter.IsExempt(request))
        {
            return new HostRateLimitDecision(
                true, false, "exempt", 0, 0, 0, false);
        }

        var expensive = HostApiRateLimiter.IsExpensiveRequest(request);
        var policy = expensive ? "expensive" : "api";
        var limit = expensive
            ? options.ExpensiveRequestsPerMinute
            : options.RequestsPerMinute;
        var partition = HostApiRateLimiter.PrincipalKey(request, identity);
        var decision = await _store.AcquireAsync(
                _scope(),
                policy,
                partition,
                limit,
                options.WindowSeconds,
                now,
                cancellationToken)
            .ConfigureAwait(false);
        var shouldAudit = !decision.Allowed
            && decision.RejectedCount == options.AuditAfterRejections;
        return new HostRateLimitDecision(
            decision.Allowed,
            expensive,
            policy,
            decision.Limit,
            decision.RetryAfterSeconds,
            decision.RejectedCount,
            shouldAudit);
    }

    private static HostedSharedScope ResolveScope()
    {
        var context = TenantContextScope.Current;
        if (context is not null && !string.IsNullOrWhiteSpace(context.OrganizationId))
        {
            return HostedSharedScope.Tenant(context.OrganizationId);
        }

        return HostedSharedScope.ServerTrusted("runtime-admission");
    }
}
