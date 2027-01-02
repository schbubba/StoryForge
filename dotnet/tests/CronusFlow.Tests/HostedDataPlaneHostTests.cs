using Microsoft.Data.SqlClient;
using CronusFlow.App.Web;
using CronusFlow.App.Web.Calendar;
using CronusFlow.App.Web.Email;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.App.Web.SystemApi;
using CronusFlow.Calendar;
using CronusFlow.Data.SqlServer;
using CronusFlow.Email;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Queue;
using CronusFlow.HostedData.Scope;
using CronusFlow.HostedData.Secrets;
using CronusFlow.HostedData.State;
using CronusFlow.HostedData.Storage;
using CronusFlow.Identity;
using Xunit;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedDataPlaneHostTests
{
    private static readonly byte[] TestKey = Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();

    [Fact]
    public async Task Default_off_host_opens_no_hosted_database_and_keeps_local_stores()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "cf-hosted-plane-off-" + Guid.NewGuid().ToString("N"));
        var host = await HostedDataPlaneHost.CreateAsync(new HostedDataPlaneOptions
        {
            Enabled = false,
            DataDirectory = dataDirectory,
            Environment = _ => null,
        });

        Assert.False(host.Enabled);
        Assert.Null(host.SharedIdempotency);
        Assert.Null(host.SharedRateLimit);
        Assert.Null(host.SharedOAuthStates);
        Assert.Null(host.SchedulerLocks);
        Assert.Null(host.MergeEvents);
        Assert.Null(host.RuntimeAdmission);
        Assert.Null(host.ObjectStorage);
        Assert.Null(host.SecretManager);
        Assert.Null(host.JobQueue);
        Assert.Null(host.UsageSnapshots);
        Assert.Null(host.TenantExport);
        Assert.Null(host.RequestIdempotency);
        Assert.Null(host.RequestRateLimiter);
        Assert.Empty(host.WorkerLoops);
        Assert.Empty(host.EnablementMatrix);

        var now = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var calendar = host.CreateCalendarOAuthStateStore("https://host.example/cb");
        var issued = calendar.Issue(
            "user_1",
            "org_1",
            CalendarConnectionOwnerType.Organization,
            "/calendar",
            "https://host.example/cb",
            now,
            TimeSpan.FromMinutes(5));
        Assert.False(calendar.TryConsume("state", "user_1", "org_1", now, out _));
        Assert.True(calendar.TryConsume(issued.State, "user_1", "org_1", now, out var calendarConsumed));
        Assert.Equal(CalendarConnectionOwnerType.Organization, calendarConsumed!.OwnerType);
        Assert.False(calendar.TryConsume(issued.State, "user_1", "org_1", now, out _));

        var email = host.CreateEmailOAuthStateStore();
        var options = new EmailOptions
        {
            Google = new EmailGoogleOptions
            {
                Enabled = true,
                ClientId = "test-client",
                RedirectUri = "https://host.example/api/email/connections/google/callback",
            },
        };
        var emailIssued = email.Issue(
            options,
            EmailProviderKinds.Gmail,
            "user_1",
            "org_1",
            redirectUri: options.Google.RedirectUri,
            returnRoute: "/email",
            now,
            lifetime: TimeSpan.FromMinutes(5),
            connectionName: "Work Gmail",
            accountEmail: "user@example.test");
        Assert.True(email.TryConsume(
            emailIssued.State,
            EmailProviderKinds.Gmail,
            options.Google.RedirectUri,
            "user_1",
            "org_1",
            now,
            out var consumed));
        Assert.Equal("Work Gmail", consumed!.ConnectionName);
        Assert.Equal("user@example.test", consumed.AccountLabel);
    }

    [Fact]
    public async Task Enabled_host_fails_closed_when_required_configuration_is_missing()
    {
        var dataDirectory = Path.Combine(Path.GetTempPath(), "cf-hosted-plane-config-" + Guid.NewGuid().ToString("N"));
        var environment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HostedSharedStateFlags.VariableName(HostedSharedStateFlags.Idempotency)] = "true",
        };
        var exception = await Assert.ThrowsAsync<HostedDataException>(() =>
            HostedDataPlaneHost.CreateAsync(new HostedDataPlaneOptions
            {
                Enabled = true,
                DataDirectory = dataDirectory,
                Environment = name => environment.TryGetValue(name, out var value) ? value : null,
            }));
        Assert.Equal("hosted_data_plane_configuration_invalid", exception.Code);

        var objectEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.ObjectStorage)] = "true",
        };
        var objectException = await Assert.ThrowsAsync<HostedDataException>(() =>
            HostedDataPlaneHost.CreateAsync(new HostedDataPlaneOptions
            {
                Enabled = true,
                DataDirectory = dataDirectory,
                Environment = name => objectEnvironment.TryGetValue(name, out var value) ? value : null,
            }));
        Assert.Equal("hosted_data_plane_configuration_invalid", objectException.Code);

        var exportEnvironment = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            [HostedDataPlaneOptions.ExportEncryptionKeyVariable] = Convert.ToBase64String(TestKey),
        };
        var exportOptions = new HostedDataPlaneOptions
        {
            Enabled = true,
            DataDirectory = dataDirectory,
            Environment = name => exportEnvironment.TryGetValue(name, out var value) ? value : null,
            TenantExport = new CronusFlow.HostedData.Export.HostedTenantExportOptions
            {
                Enabled = true,
                ExportEncryptionKey = TestKey,
            },
        };
        var exportException = await Assert.ThrowsAsync<HostedDataException>(() =>
            HostedDataPlaneHost.CreateAsync(exportOptions));
        Assert.Equal("hosted_data_plane_configuration_invalid", exportException.Code);
    }

    [Fact]
    public async Task Enabled_host_without_explicit_area_flags_does_not_construct_hosted_areas()
    {
        var host = await HostedDataPlaneHost.CreateAsync(new HostedDataPlaneOptions
        {
            Enabled = true,
            DataDirectory = Path.Combine(Path.GetTempPath(), "cf-hosted-plane-empty-" + Guid.NewGuid().ToString("N")),
            Environment = _ => null,
        });

        Assert.True(host.Enabled);
        Assert.Null(host.ObjectStorage);
        Assert.Null(host.SecretManager);
        Assert.Null(host.JobQueue);
        Assert.Null(host.UsageSnapshots);
        Assert.Null(host.TenantExport);
        Assert.Null(host.RequestIdempotency);
        Assert.Null(host.RequestRateLimiter);
        Assert.Empty(host.WorkerLoops);
        Assert.NotEmpty(host.EnablementMatrix);
    }

    [Phase3SqlServerFact]
    public async Task Enabled_host_wires_all_hosted_areas_and_host_paths_select_shared_stores()
    {
        await using var scope = await Phase3SqlServerTestScope.CreateAsync();
        var settings = Phase3SqlServerTestSettings.TryCreate()!;
        var dataDirectory = Path.Combine(Path.GetTempPath(), "cf-hosted-plane-live-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dataDirectory);
        try
        {
            var environment = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                [HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.ObjectStorage)] = "true",
                [HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.SecretManager)] = "true",
                [HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.JobQueue)] = "true",
                [HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.UsageSnapshots)] = "true",
                [HostedDataPlaneFlags.VariableName(HostedDataPlaneFlags.TenantExport)] = "true",
                [HostedSharedStateFlags.VariableName(HostedSharedStateFlags.Idempotency)] = "true",
                [HostedSharedStateFlags.VariableName(HostedSharedStateFlags.RateLimit)] = "true",
                [HostedSharedStateFlags.VariableName(HostedSharedStateFlags.OAuthState)] = "true",
                [HostedSharedStateFlags.VariableName(HostedSharedStateFlags.SchedulerLock)] = "true",
                [HostedSharedStateFlags.VariableName(HostedSharedStateFlags.MergeEvent)] = "true",
                [HostedSharedStateFlags.VariableName(HostedSharedStateFlags.RuntimeAdmission)] = "true",
                [HostedOAuthStateStore.CodeVerifierKeyVariable] = Convert.ToBase64String(TestKey),
                [HostedWorkerFlags.GlobalFlag] = "true",
                [HostedWorkerFlags.VariableName("usage_snapshot")] = "true",
                [HostedDataPlaneOptions.SqlServerHostVariable] = settings.Host,
                [HostedDataPlaneOptions.SqlServerPortVariable] = settings.Port.ToString(),
                [HostedDataPlaneOptions.SqlServerDatabaseVariable] = scope.Database,
                [HostedDataPlaneOptions.SqlServerUsernameVariable] = settings.Username,
                [HostedDataPlaneOptions.SqlServerPasswordVariable] = settings.Password,
                [HostedDataPlaneOptions.SqlServerTrustCertificateVariable] = "true",
            };
            Func<string, string?> read = name =>
                environment.TryGetValue(name, out var value) ? value : null;

            var host = await HostedDataPlaneHost.CreateAsync(new HostedDataPlaneOptions
            {
                Enabled = true,
                DataDirectory = dataDirectory,
                Environment = read,
                ObjectStorage = new HostedObjectStorageOptions
                {
                    Enabled = true,
                    RootDirectory = Path.Combine(dataDirectory, "objects"),
                    SigningKey = TestKey,
                    PublicBaseUrl = "https://objects.example.test",
                },
                SecretManager = new HostedSecretManagerOptions(
                    "k1",
                    new Dictionary<string, byte[]>(StringComparer.Ordinal) { ["k1"] = TestKey }),
                TenantExport = new CronusFlow.HostedData.Export.HostedTenantExportOptions
                {
                    Enabled = true,
                    ExportEncryptionKey = TestKey,
                    SourceProvider = "sqlserver",
                    SourceSchemaVersion = 1,
                },
                WorkerId = "phase3-host-test",
                InitializeSchema = true,
            });

            Assert.True(host.Enabled);
            Assert.NotNull(host.ObjectStorage);
            Assert.NotNull(host.SecretManager);
            Assert.NotNull(host.TenantExport);
            Assert.NotNull(host.UsageSnapshots);
            Assert.NotNull(host.JobQueue);
            Assert.NotNull(host.SharedIdempotency);
            Assert.NotNull(host.SharedRateLimit);
            Assert.NotNull(host.SharedOAuthStates);
            Assert.NotNull(host.SchedulerLocks);
            Assert.NotNull(host.MergeEvents);
            Assert.NotNull(host.RuntimeAdmission);
            Assert.NotNull(host.RequestIdempotency);
            Assert.NotNull(host.RequestRateLimiter);
            Assert.Contains(host.WorkerLoops, loop => loop.Loop.Name == "usage_snapshot");
            Assert.NotEmpty(host.EnablementMatrix);

            var tenant = new TenantContext
            {
                OrganizationId = "org_host_a",
                AccountId = "acct_host_a",
                PrincipalId = "user_host_a",
                PrincipalType = "customer_user",
                RequestId = "req_host_1",
            };
            using (TenantContextScope.Begin(tenant))
            {
                var key = "idem-key-12345678";
                var fingerprint = IdempotencyStore.Fingerprint("POST", "/api/runs", [1, 2, 3]);
                var begin = await host.RequestIdempotency!.BeginAsync(key, fingerprint, CancellationToken.None);
                Assert.Equal(HostedRequestIdempotencyOutcome.Claimed, begin.Outcome);
                await host.RequestIdempotency.CompleteAsync(
                    key,
                    begin.ClaimOwner,
                    new HostedIdempotentResponse(201, "application/json", "/api/runs/1", [9, 8], null),
                    CancellationToken.None);
                var replay = await host.RequestIdempotency.BeginAsync(key, fingerprint, CancellationToken.None);
                Assert.Equal(HostedRequestIdempotencyOutcome.Replayed, replay.Outcome);
                Assert.Equal(201, replay.Response!.StatusCode);
                Assert.Equal(new byte[] { 9, 8 }, replay.Response.Body);

                var httpContext = new Microsoft.AspNetCore.Http.DefaultHttpContext();
                httpContext.Request.Method = "GET";
                httpContext.Request.Path = "/api/projects";
                var decision = await host.RequestRateLimiter!.AcquireAsync(
                    httpContext.Request,
                    null,
                    new HostRateLimitOptions
                    {
                        Enabled = true,
                        RequestsPerMinute = 1,
                        ExpensiveRequestsPerMinute = 1,
                        WindowSeconds = 60,
                    },
                    DateTimeOffset.UtcNow,
                    CancellationToken.None);
                Assert.True(decision.Allowed);
                var limited = await host.RequestRateLimiter.AcquireAsync(
                    httpContext.Request,
                    null,
                    new HostRateLimitOptions
                    {
                        Enabled = true,
                        RequestsPerMinute = 1,
                        ExpensiveRequestsPerMinute = 1,
                        WindowSeconds = 60,
                    },
                    DateTimeOffset.UtcNow,
                    CancellationToken.None);
                Assert.False(limited.Allowed);
                Assert.True(limited.RetryAfterSeconds >= 1);
            }

            await Assert.ThrowsAsync<HostedDataException>(() =>
                host.RequestIdempotency!.BeginAsync(
                    "idem-key-87654321",
                    IdempotencyStore.Fingerprint("POST", "/api/runs", [4]),
                    CancellationToken.None));

            using (TenantContextScope.Begin(tenant))
            {
                var now = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
                var calendar = host.CreateCalendarOAuthStateStore("https://host.example/cb");
                var issued = calendar.Issue(
                    "user_host_a",
                    "org_host_a",
                    CalendarConnectionOwnerType.Organization,
                    "/calendar",
                    "https://host.example/cb",
                    now,
                    TimeSpan.FromMinutes(5));
                Assert.True(calendar.TryConsume(
                    issued.State,
                    "user_host_a",
                    "org_host_a",
                    now,
                    out var consumed));
                Assert.Equal(CalendarConnectionOwnerType.Organization, consumed!.OwnerType);
                Assert.False(calendar.TryConsume(
                    issued.State,
                    "user_host_a",
                    "org_host_a",
                    now,
                    out _));

                var email = host.CreateEmailOAuthStateStore();
                var options = new EmailOptions
                {
                    Google = new EmailGoogleOptions
                    {
                        Enabled = true,
                        ClientId = "test-client",
                        RedirectUri = "https://host.example/api/email/connections/google/callback",
                    },
                };
                var emailIssued = email.Issue(
                    options,
                    EmailProviderKinds.Gmail,
                    "user_host_a",
                    "org_host_a",
                    redirectUri: options.Google.RedirectUri,
                    returnRoute: "/email",
                    now,
                    lifetime: TimeSpan.FromMinutes(5),
                    connectionName: "Work Gmail",
                    accountEmail: "user@example.test");
                Assert.True(email.TryConsume(
                    emailIssued.State,
                    EmailProviderKinds.Gmail,
                    options.Google.RedirectUri,
                    "user_host_a",
                    "org_host_a",
                    now,
                    out var emailConsumed));
                Assert.Equal("Work Gmail", emailConsumed!.ConnectionName);
                Assert.Equal("user@example.test", emailConsumed.AccountLabel);
                Assert.Equal("/email", emailConsumed.ReturnRoute);
                Assert.False(email.TryConsume(
                    emailIssued.State,
                    EmailProviderKinds.Gmail,
                    options.Google.RedirectUri,
                    "user_host_a",
                    "org_host_a",
                    now,
                    out _));
            }
        }
        finally
        {
            try
            {
                Directory.Delete(dataDirectory, recursive: true);
            }
            catch (IOException)
            {
            }
        }
    }
}
