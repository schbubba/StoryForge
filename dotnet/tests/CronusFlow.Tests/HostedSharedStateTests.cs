using CronusFlow.Data.SqlServer;
using CronusFlow.HostedData;
using CronusFlow.HostedData.State;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedSharedStateTests
{
    private static readonly DateTimeOffset BaseTime =
        new(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);

    private static readonly string OAuthVerifierKey = Convert.ToBase64String(
        Enumerable.Range(1, 32).Select(value => (byte)value).ToArray());

    private static readonly Func<string, string?> SharedEnv = key =>
        key == HostedOAuthStateStore.CodeVerifierKeyVariable
            ? OAuthVerifierKey
            : HostedSharedStateFlags.Features.Any(feature =>
                string.Equals(key, HostedSharedStateFlags.VariableName(feature), StringComparison.Ordinal))
                ? "true"
                : null;

    [Fact]
    public void Shared_state_flags_are_disabled_by_default_and_require_explicit_enable()
    {
        foreach (var feature in HostedSharedStateFlags.Features)
        {
            Assert.False(HostedSharedStateFlags.IsEnabled(feature, _ => null));
            Assert.False(HostedSharedStateFlags.IsEnabled(feature, _ => "false"));
            var exception = Assert.Throws<HostedDataException>(() =>
                HostedSharedStateFlags.EnsureEnabled(feature, _ => null));
            Assert.Equal("hosted_shared_state_disabled", exception.Code);
            Assert.True(HostedSharedStateFlags.IsEnabled(
                feature,
                variable => variable == HostedSharedStateFlags.VariableName(feature) ? "true" : null));
            Assert.True(HostedSharedStateFlags.IsEnabled(
                feature,
                variable => variable == HostedSharedStateFlags.VariableName(feature) ? "1" : null));
        }

        Assert.False(HostedSharedStateFlags.IsEnabled("unknown", _ => "true"));
        Assert.False(HostedSharedStateFlags.IsEnabled("idempotency", _ => "yes"));
    }

    [Fact]
    public async Task Shared_state_stores_fail_closed_when_feature_disabled()
    {
        var options = new CronusFlowSqlServerOptions(
            "127.0.0.1",
            1433,
            "unused",
            "sa",
            "unused-password",
            encrypt: true,
            trustServerCertificate: true,
            pooling: true);
        Func<string, string?> disabled = _ => null;

        Assert.Equal("hosted_shared_state_disabled",
            Assert.Throws<HostedDataException>(() => new HostedIdempotencyStore(options, environment: disabled)).Code);
        Assert.Equal("hosted_shared_state_disabled",
            Assert.Throws<HostedDataException>(() => new HostedRateLimitStore(options, environment: disabled)).Code);
        Assert.Equal("hosted_shared_state_disabled",
            Assert.Throws<HostedDataException>(() => new HostedOAuthStateStore(options, environment: disabled)).Code);
        Assert.Equal("hosted_shared_state_disabled",
            Assert.Throws<HostedDataException>(() => new HostedSharedLeaseStore(options, environment: disabled)).Code);
        Assert.Equal("hosted_shared_state_disabled",
            Assert.Throws<HostedDataException>(() => new HostedSchedulerLockStore(options, environment: disabled)).Code);
        Assert.Equal("hosted_shared_state_disabled",
            Assert.Throws<HostedDataException>(() => new HostedMergeEventStore(options, environment: disabled)).Code);
        Assert.Equal("hosted_shared_state_disabled",
            Assert.Throws<HostedDataException>(() => new HostedRuntimeAdmissionService(options, environment: disabled)).Code);
        var schema = await Assert.ThrowsAsync<HostedDataException>(() =>
            HostedSharedStateSchema.InitializeAsync(options, environment: disabled));
        Assert.Equal("hosted_shared_state_disabled", schema.Code);
    }

    [Fact]
    public void Shared_scope_rejects_missing_client_and_unknown_trusted_scope()
    {
        var tenant = HostedSharedScope.Tenant("org_a");
        Assert.Equal("tenant", tenant.Kind);
        Assert.Equal("org_a", tenant.OrganizationId);
        Assert.False(tenant.IsTrusted);
        Assert.Equal("org_a", HostedSharedScope.RequireVerified(tenant, null).Id);

        var trusted = HostedSharedScope.ServerTrusted("scheduler");
        Assert.True(trusted.IsTrusted);
        Assert.Null(trusted.OrganizationId);

        var missing = Assert.Throws<HostedDataException>(() =>
            HostedSharedScope.RequireVerified(null, null));
        Assert.Equal("tenant_scope_missing", missing.Code);

        var client = Assert.Throws<HostedDataException>(() =>
            HostedSharedScope.RequireVerified(tenant, "org_b"));
        Assert.Equal("client_scope_rejected", client.Code);

        var unknown = Assert.Throws<HostedDataException>(() =>
            HostedSharedScope.ServerTrusted("client-supplied"));
        Assert.Equal("trusted_scope_invalid", unknown.Code);

        var invalid = Assert.Throws<HostedDataException>(() =>
            HostedSharedScope.Tenant("org a"));
        Assert.Equal("tenant_scope_invalid", invalid.Code);
    }

    [Phase3SqlServerFact]
    public async Task Idempotency_executes_once_across_hosts_replays_and_isolates_tenants()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var options = OptionsFor(scope);
        await HostedSharedStateSchema.InitializeAsync(options, environment: SharedEnv);
        await HostedSharedStateSchema.InitializeAsync(options, environment: SharedEnv);

        var orgA = HostedSharedScope.Tenant("org_a");
        var orgB = HostedSharedScope.Tenant("org_b");
        var host1 = new HostedIdempotencyStore(options, environment: SharedEnv);
        var host2 = new HostedIdempotencyStore(options, environment: SharedEnv);
        var executions = 0;

        async Task<HostedIdempotentResponse> Work(CancellationToken cancellationToken)
        {
            Interlocked.Increment(ref executions);
            await Task.Delay(120, cancellationToken);
            return new HostedIdempotentResponse(
                201,
                "application/json",
                "/api/things/1",
                System.Text.Encoding.UTF8.GetBytes("{\"id\":1}"),
                "\"v1\"");
        }

        var results = await Task.WhenAll(
            host1.ExecuteAsync(orgA, "idem_key_0001", "POST /api/things body-hash", Work),
            host2.ExecuteAsync(orgA, "idem_key_0001", "POST /api/things body-hash", Work));

        Assert.Equal(1, Volatile.Read(ref executions));
        Assert.All(results, response =>
        {
            Assert.Equal(201, response.StatusCode);
            Assert.Equal("application/json", response.ContentType);
            Assert.Equal("/api/things/1", response.Location);
            Assert.Equal("{\"id\":1}", System.Text.Encoding.UTF8.GetString(response.Body!));
            Assert.Equal("\"v1\"", response.ETag);
        });

        var restarted = new HostedIdempotencyStore(options, environment: SharedEnv);
        var replayed = await restarted.ExecuteAsync(
            orgA,
            "idem_key_0001",
            "POST /api/things body-hash",
            _ => throw new InvalidOperationException("Replayed work must not run."));
        Assert.Equal(201, replayed.StatusCode);
        Assert.Equal(1, Volatile.Read(ref executions));

        var mismatch = await Assert.ThrowsAsync<HostedDataException>(() =>
            host1.BeginAsync(orgA, "idem_key_0001", "POST /api/things other-body", BaseTime));
        Assert.Equal("idempotency_fingerprint_mismatch", mismatch.Code);

        var otherTenant = await host2.ExecuteAsync(
            orgB,
            "idem_key_0001",
            "POST /api/things body-hash",
            Work);
        Assert.Equal(201, otherTenant.StatusCode);
        Assert.Equal(2, Volatile.Read(ref executions));

        var failed = await Assert.ThrowsAsync<InvalidOperationException>(() =>
            host1.ExecuteAsync(
                orgA,
                "idem_key_0002",
                "POST /api/things fail",
                _ => throw new InvalidOperationException("boom")));
        Assert.Equal("boom", failed.Message);
        var retried = await host2.ExecuteAsync(
            orgA,
            "idem_key_0002",
            "POST /api/things fail",
            Work);
        Assert.Equal(201, retried.StatusCode);
        Assert.Equal(3, Volatile.Read(ref executions));

        var trusted = HostedSharedScope.ServerTrusted("background-worker");
        var trustedResult = await host1.ExecuteAsync(
            trusted,
            "idem_key_0003",
            "worker fingerprint",
            Work);
        Assert.Equal(201, trustedResult.StatusCode);
        Assert.Equal(4, Volatile.Read(ref executions));

        var cleaned = await restarted.CleanupExpiredAsync(orgA, DateTimeOffset.UtcNow.AddHours(25));
        Assert.True(cleaned >= 1);
        var afterExpiry = await host2.ExecuteAsync(
            orgA,
            "idem_key_0001",
            "POST /api/things body-hash",
            Work);
        Assert.Equal(201, afterExpiry.StatusCode);
        Assert.Equal(5, Volatile.Read(ref executions));
    }

    [Phase3SqlServerFact]
    public async Task Rate_limit_holds_across_hosts_and_does_not_bleed_tenants()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var options = OptionsFor(scope);
        await HostedSharedStateSchema.InitializeAsync(options, environment: SharedEnv);

        var orgA = HostedSharedScope.Tenant("org_a");
        var orgB = HostedSharedScope.Tenant("org_b");
        var host1 = new HostedRateLimitStore(options, environment: SharedEnv);
        var host2 = new HostedRateLimitStore(options, environment: SharedEnv);
        var now = BaseTime;

        var decisions = await Task.WhenAll(
            Enumerable.Range(0, 8).Select(index =>
                (index % 2 == 0 ? host1 : host2).AcquireAsync(
                    orgA,
                    "api",
                    "route:/api/runs|principal:user_1",
                    limit: 5,
                    windowSeconds: 60,
                    now)));

        Assert.Equal(5, decisions.Count(decision => decision.Allowed));
        Assert.Equal(3, decisions.Count(decision => !decision.Allowed));
        Assert.All(decisions.Where(decision => !decision.Allowed), decision =>
        {
            Assert.Equal(0, decision.Remaining);
            Assert.True(decision.RetryAfterSeconds > 0);
            Assert.True(decision.RejectedCount >= 1);
        });
        var maxRejected = decisions.Max(decision => decision.RejectedCount);
        Assert.Equal(3, maxRejected);

        var tenantB = await host2.AcquireAsync(
            orgB,
            "api",
            "route:/api/runs|principal:user_1",
            limit: 5,
            windowSeconds: 60,
            now);
        Assert.True(tenantB.Allowed);
        Assert.Equal(4, tenantB.Remaining);

        var otherRoute = await host1.AcquireAsync(
            orgA,
            "api",
            "route:/api/batches|principal:user_1",
            limit: 5,
            windowSeconds: 60,
            now);
        Assert.True(otherRoute.Allowed);
        Assert.Equal(4, otherRoute.Remaining);

        var otherJob = await host1.AcquireAsync(
            orgA,
            "job",
            "job:report-generation",
            limit: 2,
            windowSeconds: 60,
            now);
        Assert.True(otherJob.Allowed);

        var nextWindow = await host2.AcquireAsync(
            orgA,
            "api",
            "route:/api/runs|principal:user_1",
            limit: 5,
            windowSeconds: 60,
            now.AddSeconds(61));
        Assert.True(nextWindow.Allowed);
        Assert.Equal(4, nextWindow.Remaining);

        var cleaned = await host1.CleanupExpiredAsync(orgA, now.AddDays(2));
        Assert.True(cleaned >= 1);
    }

    [Phase3SqlServerFact]
    public async Task OAuth_state_is_shared_single_use_expiring_and_origin_bound()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var options = OptionsFor(scope);
        await HostedSharedStateSchema.InitializeAsync(options, environment: SharedEnv);

        var orgA = HostedSharedScope.Tenant("org_a");
        var orgB = HostedSharedScope.Tenant("org_b");
        var host1 = new HostedOAuthStateStore(options, environment: SharedEnv);
        var host2 = new HostedOAuthStateStore(options, environment: SharedEnv);
        var now = BaseTime;

        var issued = await host1.IssueAsync(
            orgA,
            "gmail",
            "user_1",
            "https://app.example/callback",
            "https://app.example",
            "/email",
            now,
            TimeSpan.FromMinutes(10));
        Assert.Equal(HostedOAuthStateStore.CodeChallenge(issued.CodeVerifier), issued.CodeChallenge);
        Assert.Equal("https://app.example", issued.CallbackOrigin);
        Assert.Equal(now.AddMinutes(10), issued.ExpiresAt);

        var wrongTenant = await Assert.ThrowsAsync<HostedDataException>(() =>
            host2.ConsumeAsync(
                orgB,
                issued.State,
                "gmail",
                "user_1",
                "https://app.example/callback",
                "https://app.example",
                now));
        Assert.Equal("oauth_state_invalid", wrongTenant.Code);

        var consumed = await host2.ConsumeAsync(
            orgA,
            issued.State,
            "gmail",
            "user_1",
            "https://app.example/callback",
            "https://app.example",
            now);
        Assert.Equal("gmail", consumed.Provider);
        Assert.Equal("user_1", consumed.UserId);
        Assert.Equal("org_a", consumed.OrganizationId);
        Assert.Equal(issued.CodeVerifier, consumed.CodeVerifier);
        Assert.Equal(issued.Nonce, consumed.Nonce);
        Assert.Equal("/email", consumed.ReturnRoute);

        var replay = await Assert.ThrowsAsync<HostedDataException>(() =>
            host1.ConsumeAsync(
                orgA,
                issued.State,
                "gmail",
                "user_1",
                "https://app.example/callback",
                "https://app.example",
                now.AddSeconds(1)));
        Assert.Equal("oauth_state_replayed", replay.Code);

        var expiring = await host1.IssueAsync(
            orgA,
            "gmail",
            "user_1",
            "https://app.example/callback",
            "https://app.example",
            "/email",
            now,
            TimeSpan.FromMinutes(10));
        var expired = await Assert.ThrowsAsync<HostedDataException>(() =>
            host2.ConsumeAsync(
                orgA,
                expiring.State,
                "gmail",
                "user_1",
                "https://app.example/callback",
                "https://app.example",
                now.AddMinutes(11)));
        Assert.Equal("oauth_state_expired", expired.Code);

        var bound = await host1.IssueAsync(
            orgA,
            "gmail",
            "user_1",
            "https://app.example/callback",
            "https://app.example",
            "/email",
            now);
        var mismatch = await Assert.ThrowsAsync<HostedDataException>(() =>
            host2.ConsumeAsync(
                orgA,
                bound.State,
                "gmail",
                "user_2",
                "https://app.example/callback",
                "https://app.example",
                now));
        Assert.Equal("oauth_state_binding_mismatch", mismatch.Code);
        var burned = await Assert.ThrowsAsync<HostedDataException>(() =>
            host1.ConsumeAsync(
                orgA,
                bound.State,
                "gmail",
                "user_1",
                "https://app.example/callback",
                "https://app.example",
                now.AddSeconds(1)));
        Assert.Equal("oauth_state_replayed", burned.Code);

        var originBound = await host1.IssueAsync(
            orgA,
            "gmail",
            "user_1",
            "https://app.example/callback",
            "https://app.example",
            "/email",
            now);
        var originMismatch = await Assert.ThrowsAsync<HostedDataException>(() =>
            host2.ConsumeAsync(
                orgA,
                originBound.State,
                "gmail",
                "user_1",
                "https://app.example/callback",
                "https://evil.example",
                now));
        Assert.Equal("oauth_state_binding_mismatch", originMismatch.Code);

        var cleaned = await host1.CleanupExpiredAsync(orgA, now.AddMinutes(11));
        Assert.True(cleaned >= 1);
    }

    [Phase3SqlServerFact]
    public async Task Scheduler_locks_are_shared_and_recover_after_expiry()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var options = OptionsFor(scope);
        await HostedSharedStateSchema.InitializeAsync(options, environment: SharedEnv);

        var orgA = HostedSharedScope.Tenant("org_a");
        var orgB = HostedSharedScope.Tenant("org_b");
        var host1 = new HostedSchedulerLockStore(options, environment: SharedEnv);
        var host2 = new HostedSchedulerLockStore(options, environment: SharedEnv);
        var now = BaseTime;

        var first = await host1.TryAcquireAsync(orgA, "run", "run_1", "host_1", now, TimeSpan.FromSeconds(30));
        Assert.NotNull(first);
        Assert.Equal("host_1", first!.OwnerId);
        Assert.Null(await host2.TryAcquireAsync(orgA, "run", "run_1", "host_2", now, TimeSpan.FromSeconds(30)));

        var otherTenant = await host2.TryAcquireAsync(orgB, "run", "run_1", "host_2", now, TimeSpan.FromSeconds(30));
        Assert.NotNull(otherTenant);

        Assert.False(await host2.ReleaseAsync(orgA, "run", "run_1", "host_2"));
        Assert.True(await host1.RenewAsync(orgA, "run", "run_1", "host_1", now.AddSeconds(10), TimeSpan.FromSeconds(30)));
        Assert.Null(await host2.TryAcquireAsync(orgA, "run", "run_1", "host_2", now.AddSeconds(25), TimeSpan.FromSeconds(30)));

        var takeover = await host2.TryAcquireAsync(orgA, "run", "run_1", "host_2", now.AddSeconds(41), TimeSpan.FromSeconds(30));
        Assert.NotNull(takeover);
        Assert.Equal("host_2", takeover!.OwnerId);
        Assert.False(await host1.RenewAsync(orgA, "run", "run_1", "host_1", now.AddSeconds(42), TimeSpan.FromSeconds(30)));
        Assert.True(await host2.ReleaseAsync(orgA, "run", "run_1", "host_2"));

        var expiring = await host1.TryAcquireAsync(orgA, "backup", "daily_1", "host_1", now, TimeSpan.FromSeconds(5));
        Assert.NotNull(expiring);
        Assert.Equal(1, await host1.RecoverExpiredAsync(orgA, now.AddSeconds(6)));
        Assert.Null(await host1.GetAsync(orgA, "backup", "daily_1"));
    }

    [Phase3SqlServerFact]
    public async Task Merge_event_state_deduplicates_across_hosts_and_recovers_expired_claim()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var options = OptionsFor(scope);
        await HostedSharedStateSchema.InitializeAsync(options, environment: SharedEnv);

        var orgA = HostedSharedScope.Tenant("org_a");
        var orgB = HostedSharedScope.Tenant("org_b");
        var host1 = new HostedMergeEventStore(options, environment: SharedEnv);
        var host2 = new HostedMergeEventStore(options, environment: SharedEnv);
        var now = BaseTime;

        var claims = await Task.WhenAll(
            Enumerable.Range(0, 5).Select(index =>
                (index % 2 == 0 ? host1 : host2).TryClaimAsync(
                    orgA,
                    "merge",
                    "event_1",
                    "host_" + index,
                    now,
                    TimeSpan.FromSeconds(30))));
        Assert.Equal(1, claims.Count(claim => claim.Outcome == HostedMergeEventOutcome.Claimed));
        Assert.Equal(4, claims.Count(claim => claim.Outcome == HostedMergeEventOutcome.InProgress));
        var owner = claims.Single(claim => claim.Outcome == HostedMergeEventOutcome.Claimed).OwnerId!;

        Assert.False(await host2.CompleteAsync(orgA, "merge", "event_1", "wrong_owner", now, "merged"));
        Assert.True(await host1.CompleteAsync(orgA, "merge", "event_1", owner, now.AddSeconds(1), "merged"));
        var duplicate = await host2.TryClaimAsync(
            orgA,
            "merge",
            "event_1",
            "host_2",
            now.AddSeconds(2),
            TimeSpan.FromSeconds(30));
        Assert.Equal(HostedMergeEventOutcome.Duplicate, duplicate.Outcome);
        Assert.Equal("completed", duplicate.State);
        Assert.Equal("merged", duplicate.ResultCode);

        var otherTenant = await host2.TryClaimAsync(
            orgB,
            "merge",
            "event_1",
            "host_2",
            now,
            TimeSpan.FromSeconds(30));
        Assert.Equal(HostedMergeEventOutcome.Claimed, otherTenant.Outcome);

        var retryable = await host1.TryClaimAsync(orgA, "merge", "event_2", "host_1", now, TimeSpan.FromSeconds(30));
        Assert.Equal(HostedMergeEventOutcome.Claimed, retryable.Outcome);
        Assert.True(await host1.FailAsync(orgA, "merge", "event_2", "host_1", now, "transient", retryable: true));
        var retried = await host2.TryClaimAsync(orgA, "merge", "event_2", "host_2", now, TimeSpan.FromSeconds(30));
        Assert.Equal(HostedMergeEventOutcome.Claimed, retried.Outcome);
        Assert.True(await host2.FailAsync(orgA, "merge", "event_2", "host_2", now, "permanent", retryable: false));
        var failedDuplicate = await host1.TryClaimAsync(orgA, "merge", "event_2", "host_1", now, TimeSpan.FromSeconds(30));
        Assert.Equal(HostedMergeEventOutcome.Duplicate, failedDuplicate.Outcome);
        Assert.Equal("failed", failedDuplicate.State);
        Assert.Equal("permanent", failedDuplicate.ResultCode);

        var expiring = await host1.TryClaimAsync(orgA, "merge", "event_3", "host_1", now, TimeSpan.FromSeconds(10));
        Assert.Equal(HostedMergeEventOutcome.Claimed, expiring.Outcome);
        var takeover = await host2.TryClaimAsync(
            orgA,
            "merge",
            "event_3",
            "host_2",
            now.AddSeconds(11),
            TimeSpan.FromSeconds(30));
        Assert.Equal(HostedMergeEventOutcome.Claimed, takeover.Outcome);
        Assert.Equal("host_2", takeover.OwnerId);

        var cleaned = await host1.CleanupCompletedAsync(orgA, now.AddDays(1));
        Assert.True(cleaned >= 1);
    }

    [Phase3SqlServerFact]
    public async Task Runtime_admission_caps_concurrency_across_hosts_and_isolates_tenants()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var options = OptionsFor(scope);
        await HostedSharedStateSchema.InitializeAsync(options, environment: SharedEnv);

        var orgA = HostedSharedScope.Tenant("org_a");
        var orgB = HostedSharedScope.Tenant("org_b");
        var service1 = new HostedRuntimeAdmissionService(options, environment: SharedEnv);
        var service2 = new HostedRuntimeAdmissionService(options, environment: SharedEnv);
        var now = BaseTime;

        var first = await service1.TryAdmitAsync(orgA, "runtime", 2, "host_1", now, TimeSpan.FromSeconds(30));
        var second = await service2.TryAdmitAsync(orgA, "runtime", 2, "host_2", now, TimeSpan.FromSeconds(30));
        Assert.NotNull(first);
        Assert.NotNull(second);
        Assert.NotEqual(first!.SlotIndex, second!.SlotIndex);
        Assert.Null(await service1.TryAdmitAsync(orgA, "runtime", 2, "host_1", now, TimeSpan.FromSeconds(30)));
        var capped = await Assert.ThrowsAsync<HostedDataException>(() =>
            service2.AdmitAsync(orgA, "runtime", 2, "host_2", now, TimeSpan.FromSeconds(30)));
        Assert.Equal("runtime_admission_cap_reached", capped.Code);
        Assert.Equal(2, await service1.GetActiveCountAsync(orgA, "runtime", now));

        var otherTenant = await service2.TryAdmitAsync(orgB, "runtime", 1, "host_2", now, TimeSpan.FromSeconds(30));
        Assert.NotNull(otherTenant);
        Assert.Equal(1, await service2.GetActiveCountAsync(orgB, "runtime", now));
        Assert.False(await service2.ReleaseAsync(orgB, first));
        Assert.True(await service1.ReleaseAsync(orgA, first));
        Assert.Equal(1, await service1.GetActiveCountAsync(orgA, "runtime", now));

        var reused = await service2.TryAdmitAsync(orgA, "runtime", 2, "host_2", now.AddSeconds(1), TimeSpan.FromSeconds(30));
        Assert.NotNull(reused);
        Assert.Equal(first.SlotIndex, reused!.SlotIndex);
        Assert.True(await service2.RenewAsync(orgA, reused, now.AddSeconds(10), TimeSpan.FromSeconds(30)));
        Assert.False(await service1.RenewAsync(orgA, reused, now.AddSeconds(50), TimeSpan.FromSeconds(30)));

        Assert.Equal(2, await service1.RecoverExpiredAsync(orgA, "runtime", now.AddSeconds(45)));
        Assert.Equal(0, await service1.GetActiveCountAsync(orgA, "runtime", now.AddSeconds(45)));
        Assert.Equal(0, await service2.GetActiveCountAsync(orgB, "runtime", now.AddSeconds(45)));
        Assert.Equal(1, await service2.RecoverExpiredAsync(orgB, "runtime", now.AddSeconds(45)));

        var missing = await Assert.ThrowsAsync<HostedDataException>(() =>
            service1.TryAdmitAsync(null!, "runtime", 1, "host_1", now, TimeSpan.FromSeconds(30)));
        Assert.Equal("tenant_scope_missing", missing.Code);
        var client = Assert.Throws<HostedDataException>(() =>
            HostedSharedScope.RequireVerified(orgA, "org_b"));
        Assert.Equal("client_scope_rejected", client.Code);
    }

    private static CronusFlowSqlServerOptions OptionsFor(Phase3SqlServerTestScope scope)
    {
        var settings = Phase3SqlServerTestSettings.TryCreate()
            ?? throw new InvalidOperationException("SQL Server test settings are not configured.");
        return new CronusFlowSqlServerOptions(
            settings.Host,
            settings.Port,
            scope.Database,
            settings.Username,
            settings.Password,
            encrypt: true,
            trustServerCertificate: true,
            pooling: true,
            maxPoolSize: 40,
            connectTimeoutSeconds: 5,
            commandTimeoutSeconds: 30,
            applicationName: "phase3-shared-state");
    }
}
