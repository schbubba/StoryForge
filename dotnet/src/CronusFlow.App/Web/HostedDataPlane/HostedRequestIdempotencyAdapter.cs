using CronusFlow.HostedData;
using CronusFlow.HostedData.State;
using CronusFlow.Identity;

namespace CronusFlow.App.Web.HostedDataPlane;

internal enum HostedRequestIdempotencyOutcome
{
    Claimed = 1,
    Replayed = 2,
    InProgress = 3,
}

internal sealed record HostedRequestIdempotencyStart(
    HostedRequestIdempotencyOutcome Outcome,
    string ClaimOwner,
    HostedIdempotentResponse? Response);

/// <summary>
/// Narrow host seam for shared request idempotency. The existing process-local
/// store stays in use unless the hosted shared-state feature is explicitly
/// enabled. Every operation requires a verified server-owned tenant scope.
/// </summary>
internal interface IHostedRequestIdempotency
{
    Task<HostedRequestIdempotencyStart> BeginAsync(
        string key,
        string fingerprint,
        CancellationToken cancellationToken);

    Task CompleteAsync(
        string key,
        string claimOwner,
        HostedIdempotentResponse response,
        CancellationToken cancellationToken);

    Task AbortAsync(string key, string claimOwner, CancellationToken cancellationToken);
}

internal sealed class HostedRequestIdempotencyAdapter : IHostedRequestIdempotency
{
    private readonly HostedIdempotencyStore _store;
    private readonly Func<DateTimeOffset> _clock;
    private readonly Func<HostedSharedScope> _scope;

    public HostedRequestIdempotencyAdapter(
        HostedIdempotencyStore store,
        TimeProvider? time = null,
        Func<HostedSharedScope>? scope = null)
    {
        _store = store ?? throw new ArgumentNullException(nameof(store));
        var provider = time ?? TimeProvider.System;
        _clock = () => provider.GetUtcNow();
        _scope = scope ?? ResolveTenantScope;
    }

    public async Task<HostedRequestIdempotencyStart> BeginAsync(
        string key,
        string fingerprint,
        CancellationToken cancellationToken)
    {
        var begin = await _store.BeginAsync(
                _scope(),
                key,
                fingerprint,
                _clock(),
                cancellationToken: cancellationToken)
            .ConfigureAwait(false);
        var outcome = begin.Outcome switch
        {
            HostedIdempotencyBeginOutcome.Claimed => HostedRequestIdempotencyOutcome.Claimed,
            HostedIdempotencyBeginOutcome.Replayed => HostedRequestIdempotencyOutcome.Replayed,
            _ => HostedRequestIdempotencyOutcome.InProgress,
        };
        return new HostedRequestIdempotencyStart(outcome, begin.ClaimOwner, begin.Response);
    }

    public Task CompleteAsync(
        string key,
        string claimOwner,
        HostedIdempotentResponse response,
        CancellationToken cancellationToken) =>
        _store.CompleteAsync(
            _scope(),
            key,
            claimOwner,
            response,
            _clock(),
            cancellationToken: cancellationToken);

    public Task AbortAsync(string key, string claimOwner, CancellationToken cancellationToken) =>
        _store.AbortAsync(_scope(), key, claimOwner, cancellationToken);

    private static HostedSharedScope ResolveTenantScope()
    {
        var context = TenantContextScope.Current;
        if (context is null || string.IsNullOrWhiteSpace(context.OrganizationId))
        {
            throw new HostedDataException(
                "Hosted request idempotency requires a verified tenant context.",
                "tenant_scope_missing");
        }

        return HostedSharedScope.Tenant(context.OrganizationId);
    }
}
