using System.Net;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Artifacts;
using CronusFlow.App.Web.Exports;
using CronusFlow.App.Web.HostedDataPlane;
using CronusFlow.App.Web.Uploads;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Core.Organizations;
using CronusFlow.Core.Projects;
using CronusFlow.Core.Users;
using CronusFlow.Core.Workflows;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Storage;
using CronusFlow.Identity;
using CronusFlow.Platform;
using Microsoft.Data.Sqlite;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedArtifactContentTests : IDisposable
{
    private static readonly byte[] SigningKey =
        Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "cronusflow-hosted-artifact-tests",
        Guid.NewGuid().ToString("N"));

    public void Dispose()
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(_root))
            {
                Directory.Delete(_root, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    [Fact]
    public async Task Hosted_artifacts_reports_documents_exports_and_revisions_round_trip_in_object_storage()
    {
        var fixture = CreateFixture();
        var project = fixture.Projects.CreateInOrganization(
            "Hosted artifacts",
            null,
            null,
            null,
            "org_artifact_a");
        var tenant = Tenant("org_artifact_a", "acct_artifact_a");
        var createdAt = new DateTimeOffset(2027, 1, 2, 0, 0, 0, TimeSpan.Zero);
        var artifactBytes = Encoding.UTF8.GetBytes("""{"title":"Hosted"}""");
        var artifactHash = Convert.ToHexString(SHA256.HashData(artifactBytes)).ToLowerInvariant();
        var revisionBytes = Encoding.UTF8.GetBytes("""{"title":"Hosted revision"}""");
        var revisionHash = Convert.ToHexString(SHA256.HashData(revisionBytes)).ToLowerInvariant();
        var reportBytes = Encoding.UTF8.GetBytes("%PDF-1.4 hosted report");
        var documentBytes = Encoding.UTF8.GetBytes("%PDF-1.4 hosted document");

        using (TenantContextScope.Begin(tenant))
        {
            var artifactPath = fixture.Store.WriteArtifactContent(
                "org_artifact_a",
                project.ProjectId,
                artifactHash,
                ".json",
                artifactBytes,
                "application/json");
            Assert.StartsWith(HostedArtifactReference.Prefix, artifactPath, StringComparison.Ordinal);
            Assert.DoesNotContain(_root, artifactPath, StringComparison.OrdinalIgnoreCase);

            fixture.Store.CreateRun(
                "run_hosted_artifact",
                Package(),
                "{}",
                null,
                null,
                project.ProjectId,
                new string('a', 64),
                "package");
            fixture.Store.Transition(
                "run_hosted_artifact",
                WorkflowRunStatuses.Succeeded,
                null,
                "run.succeeded");
            fixture.Store.AddArtifact(new WorkflowArtifactRecord(
                "run_hosted_artifact",
                "outline",
                1,
                artifactHash,
                "application/json",
                artifactPath,
                artifactBytes.LongLength,
                "step:outline#1",
                createdAt));
            var artifact = fixture.Store.ListProjectArtifacts(project.ProjectId).Single();
            var artifactContent = fixture.Artifacts.Content(
                project.ProjectId,
                artifact.ArtifactId,
                artifact.Version);
            Assert.NotNull(artifactContent);
            Assert.Equal(artifactBytes, artifactContent!.Bytes);
            fixture.Store.RecordArtifactDecision(
                project.ProjectId,
                artifact.ArtifactId,
                artifact.Version,
                "approved",
                null,
                "tester");

            var export = fixture.Exports.Create(project.ProjectId);
            Assert.NotNull(export);
            var exported = fixture.Exports.Get(export!.ExportId);
            Assert.NotNull(exported);
            Assert.Contains("Hosted artifacts", Encoding.UTF8.GetString(exported!.Bytes), StringComparison.Ordinal);
            var secondRead = fixture.Exports.Get(export.ExportId);
            Assert.NotNull(secondRead);
            var secondExport = fixture.Exports.Create(project.ProjectId);
            Assert.NotNull(secondExport);
            Assert.NotEqual(export.ExportId, secondExport!.ExportId);

            var secondProject = fixture.Projects.CreateInOrganization(
                "Hosted artifacts copy",
                null,
                null,
                null,
                "org_artifact_a");
            var secondProjectArtifactPath = fixture.Store.WriteArtifactContent(
                "org_artifact_a",
                secondProject.ProjectId,
                artifactHash,
                ".json",
                artifactBytes,
                "application/json");
            Assert.NotEqual(artifactPath, secondProjectArtifactPath);
            Assert.Equal(
                artifactBytes,
                fixture.Backend.Get("org_artifact_a", HostedArtifactReference.TryParse(
                    secondProjectArtifactPath,
                    out var secondKey) ? secondKey : throw new InvalidOperationException()));

            var revisionPath = fixture.Store.WriteArtifactContent(
                "org_artifact_a",
                project.ProjectId,
                revisionHash,
                ".json",
                revisionBytes,
                "application/json");
            fixture.Store.AddArtifactRevision(
                "rev_hosted_1",
                project.ProjectId,
                artifact.ArtifactId,
                artifact.Version,
                "Update hosted artifact",
                "tester",
                "application/json",
                revisionPath,
                revisionBytes.LongLength,
                revisionHash);
            var revision = fixture.Store.GetProjectArtifact(
                project.ProjectId,
                artifact.ArtifactId,
                artifact.Version + 1);
            Assert.NotNull(revision);
            Assert.StartsWith(
                HostedArtifactReference.Prefix,
                revision!.RelativePath,
                StringComparison.Ordinal);
            var revisionContent = fixture.Artifacts.Content(
                project.ProjectId,
                revision.ArtifactId,
                revision.Version);
            Assert.Equal(revisionBytes, revisionContent!.Bytes);

            var report = fixture.Store.AddReportGenerationArtifact(
                project.ProjectId,
                "report-hosted",
                "gen_hosted_1",
                "report",
                "application/pdf",
                "report.pdf",
                reportBytes,
                createdAt);
            Assert.StartsWith(
                HostedArtifactReference.Prefix,
                report.RelativePath,
                StringComparison.Ordinal);
            var reportContent = fixture.Artifacts.Content(
                project.ProjectId,
                "report-hosted",
                report.Version);
            Assert.Equal(reportBytes, reportContent!.Bytes);

            var document = fixture.Store.AddOrganizationDocumentVersion(
                "org_artifact_a",
                "org-report-hosted",
                "gen_hosted_2",
                "report",
                "application/pdf",
                "organization.pdf",
                documentBytes,
                createdAt);
            Assert.StartsWith(
                HostedArtifactReference.Prefix,
                document.RelativePath,
                StringComparison.Ordinal);
            var documentContent = fixture.Store.GetOrganizationDocumentContent(
                "org_artifact_a",
                "org-report-hosted",
                document.Version);
            Assert.NotNull(documentContent);
            Assert.Equal(documentBytes, documentContent!.Bytes);

            var dataDirectory = Path.GetDirectoryName(fixture.Store.DatabasePath)!;
            AssertNoLocalFiles(Path.Combine(dataDirectory, "projects", project.ProjectId, "artifacts"));
            AssertNoLocalFiles(Path.Combine(dataDirectory, "organizations", "org_artifact_a", "documents"));
            AssertNoLocalFiles(Path.Combine(dataDirectory, "exports"));

            var scope = new ObjectStorageScope("acct_artifact_a", "org_artifact_a");
            var objects = await fixture.Adapter.ListAsync(scope, null, 1000);
            Assert.NotEmpty(objects);
            Assert.Contains(objects, item => item.RelativeKey.StartsWith("projects/", StringComparison.Ordinal));
            Assert.Contains(objects, item => item.RelativeKey.StartsWith("organizations/", StringComparison.Ordinal));
            Assert.Contains(objects, item => item.RelativeKey.StartsWith("exports/", StringComparison.Ordinal));
            Assert.All(objects, item =>
            {
                Assert.StartsWith("tenants/acct_artifact_a/org_artifact_a/", item.Key, StringComparison.Ordinal);
                Assert.DoesNotContain(_root, item.Key, StringComparison.OrdinalIgnoreCase);
            });
            var usage = await fixture.Adapter.GetUsageAsync(scope);
            Assert.Equal(objects.Count, usage.ObjectCount);
            Assert.True(usage.TotalBytes > 0);
        }
    }

    [Fact]
    public async Task Hosted_artifact_storage_fails_closed_for_wrong_tenant_traversal_and_quota()
    {
        var fixture = CreateFixture(quotaBytes: 64);
        var project = fixture.Projects.CreateInOrganization(
            "Scoped artifacts",
            null,
            null,
            null,
            "org_artifact_a");
        var bytes = new byte[128];
        Array.Fill(bytes, (byte)7);
        var hash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        using (TenantContextScope.Begin(Tenant("org_artifact_b", "acct_artifact_b")))
        {
            Assert.Throws<UnauthorizedAccessException>(() =>
                fixture.Backend.Put("org_artifact_a", $"projects/{project.ProjectId}/artifacts/{hash}.bin", bytes, "application/octet-stream"));
        }

        using (TenantContextScope.Begin(Tenant("org_artifact_a", "acct_artifact_a")))
        {
            Assert.Throws<ArgumentException>(() =>
                fixture.Backend.Put("org_artifact_a", "../outside.bin", bytes, "application/octet-stream"));
            Assert.Throws<ArgumentException>(() =>
                fixture.Backend.Put("org_artifact_a", "projects/../outside.bin", bytes, "application/octet-stream"));
            var quota = Assert.Throws<HostedDataException>(() =>
                fixture.Backend.Put(
                    "org_artifact_a",
                    $"projects/{project.ProjectId}/artifacts/{hash}.bin",
                    bytes,
                    "application/octet-stream"));
            Assert.Equal("quota_exceeded", quota.Code);
        }

        var noContext = Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Backend.Put(
                "org_missing_account",
                $"projects/{project.ProjectId}/artifacts/{hash}.bin",
                bytes,
                "application/octet-stream"));
        Assert.Contains("active account", noContext.Message, StringComparison.Ordinal);
        Assert.Throws<UnauthorizedAccessException>(() =>
            fixture.Store.WriteArtifactContent(
                null,
                project.ProjectId,
                hash,
                ".bin",
                bytes,
                "application/octet-stream"));
    }

    [Fact]
    public async Task Hosted_organization_purge_removes_all_tenant_objects()
    {
        var fixture = CreateFixture();
        var scope = new ObjectStorageScope("acct_artifact_a", "org_artifact_a");
        var legacyScope = new ObjectStorageScope("acct_legacy", "org_artifact_a");
        var otherScope = new ObjectStorageScope("acct_artifact_b", "org_artifact_b");
        var bytes = Encoding.UTF8.GetBytes("purge test");
        using (TenantContextScope.Begin(Tenant("org_artifact_a", "acct_artifact_a")))
        {
            fixture.Backend.Put("org_artifact_a", "projects/p1/artifacts/one.bin", bytes, "application/octet-stream");
        }

        _ = await fixture.Adapter.PutAsync(
            new ObjectStoragePutRequest(
                legacyScope,
                "projects/p0/artifacts/legacy.bin",
                bytes,
                "application/octet-stream",
                ObjectStorageRetentionClass.Temporary),
            "purge-legacy",
            CancellationToken.None);
        _ = await fixture.Adapter.PutAsync(
            new ObjectStoragePutRequest(
                otherScope,
                "projects/p2/artifacts/two.bin",
                bytes,
                "application/octet-stream",
                ObjectStorageRetentionClass.Temporary),
            "purge-other",
            CancellationToken.None);

        var removed = await fixture.Backend.PurgeOrganizationAsync("org_artifact_a");
        Assert.Equal(2, removed);
        Assert.Empty(await fixture.Adapter.ListAsync(scope, null, 100));
        Assert.Empty(await fixture.Adapter.ListAsync(legacyScope, null, 100));
        Assert.Single(await fixture.Adapter.ListAsync(otherScope, null, 100));
    }

    [Fact]
    public async Task Organization_remove_route_purges_active_and_disabled_hosted_account_prefixes()
    {
        using var platform = new PlatformTestFixture();
        var (_, _, actor) = await platform.CreateAccountAsync(
            "acc_legacy",
            "legacy-account");
        await platform.Admin.TransitionAccountAsync(
            new AccountTransitionRequest(
                "acc_legacy",
                TenantLifecycleActions.ActivateAccount,
                actor),
            CancellationToken.None);
        await platform.Admin.CreateAccountAsync(
            new CreateCustomerAccountRequest(
                actor,
                "acc_active",
                "Active Account",
                null,
                "active-account",
                IsolationTiers.Pooled,
                "us-east-1",
                "active@example.com"),
            CancellationToken.None);
        await platform.Admin.TransitionAccountAsync(
            new AccountTransitionRequest(
                "acc_active",
                TenantLifecycleActions.ActivateAccount,
                actor),
            CancellationToken.None);

        var dataDirectory = Path.Combine(_root, "data");
        Directory.CreateDirectory(dataDirectory);
        var audit = new AuditTrail(
            new AuditService(new AuditStore(Path.Combine(dataDirectory, "audit.db"))),
            dataDirectory);
        var security = new SecurityService(
            SecurityMode.LocalOwner,
            dataDirectory,
            "127.0.0.1",
            null,
            null,
            createCertificate: false,
            audit);
        var projects = new ProjectStore(Path.Combine(dataDirectory, "runs.db"));
        var rbac = new RbacService(security.Store, projects);
        var organization = security.Store.CreateOrganization(
            "Hosted removal",
            null,
            UserIds.LocalOwner);
        var organizationId = organization.OrganizationId;

        await platform.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                actor,
                "acc_legacy",
                organizationId,
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);
        await platform.Admin.TransitionOrganizationAsync(
            new OrganizationTransitionRequest(
                "acc_legacy",
                organizationId,
                TenantLifecycleActions.DisableOrganization,
                actor),
            CancellationToken.None);
        await platform.Admin.LinkOrganizationAsync(
            new LinkOrganizationRequest(
                actor,
                "acc_active",
                organizationId,
                AccountOrganizationRelationships.Primary),
            CancellationToken.None);

        var activeLinks = await platform.Store.ListActiveOrganizationLinksAsync(
            CancellationToken.None);
        var activeLink = Assert.Single(
            activeLinks,
            link => link.OrganizationId == organizationId);
        Assert.Equal("acc_active", activeLink.AccountId);
        Assert.Equal(
            "acc_active",
            platform.Store.FindActiveAccountIdForOrganization(organizationId));
        Assert.Equal(
            ["acc_active", "acc_legacy"],
            platform.Store.ListAccountIdsForOrganization(organizationId));

        var adapter = new HostedObjectStorageAdapter(new HostedObjectStorageOptions
        {
            Enabled = true,
            RootDirectory = Path.Combine(_root, "objects"),
            SigningKey = SigningKey,
            PublicBaseUrl = "https://objects.example.test",
            DefaultQuotaBytes = 8L * 1024 * 1024,
        });
        var backend = new HostedArtifactContentBackend(
            adapter,
            platform.Store.FindActiveAccountIdForOrganization,
            platform.Store.ListAccountIdsForOrganization);
        var bytes = Encoding.UTF8.GetBytes("route purge");
        var activeScope = new ObjectStorageScope("acc_active", organizationId);
        var legacyScope = new ObjectStorageScope("acc_legacy", organizationId);
        foreach (var scope in new[] { activeScope, legacyScope })
        {
            _ = await adapter.PutAsync(
                new ObjectStoragePutRequest(
                    scope,
                    "projects/p1/artifacts/route.bin",
                    bytes,
                    "application/octet-stream",
                    ObjectStorageRetentionClass.Temporary),
                $"route-purge-{scope.AccountId}",
                CancellationToken.None);
        }

        var builder = WebApplication.CreateBuilder();
        builder.WebHost.UseUrls("http://127.0.0.1:0");
        builder.Logging.ClearProviders();
        await using var app = builder.Build();
        app.Use(async (context, next) =>
        {
            context.Items["storivara.identity"] = new AuthIdentity(
                "owner",
                ["read", "admin"],
                "session",
                "session",
                null,
                UserIds.LocalOwner,
                "Owner",
                RbacPrincipal.HumanType);
            await next(context);
        });
        RbacAccess.UseAuthorization(app, rbac, audit);
        RbacEndpoints.Map(
            app,
            security,
            rbac,
            audit,
            hostedObjectPurge: backend.PurgeOrganizationAsync);
        await app.StartAsync();

        using var client = new HttpClient { BaseAddress = new Uri(app.Urls.Single()) };
        using var response = await client.PostAsync(
            $"/api/organizations/{organizationId}/remove",
            content: null);
        var text = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, text);
        Assert.Equal(
            "removed",
            security.Store.GetOrganization(organizationId)!.Status);
        Assert.Empty(await adapter.ListAsync(activeScope, null, 100));
        Assert.Empty(await adapter.ListAsync(legacyScope, null, 100));
    }

    private HostedFixture CreateFixture(long quotaBytes = 8L * 1024 * 1024)
    {
        var dataDirectory = Path.Combine(_root, "data");
        Directory.CreateDirectory(dataDirectory);
        var adapter = new HostedObjectStorageAdapter(new HostedObjectStorageOptions
        {
            Enabled = true,
            RootDirectory = Path.Combine(_root, "objects"),
            SigningKey = SigningKey,
            PublicBaseUrl = "https://objects.example.test",
            DefaultQuotaBytes = quotaBytes,
        });
        var backend = new HostedArtifactContentBackend(
            adapter,
            organizationId => organizationId switch
            {
                "org_artifact_a" => "acct_artifact_a",
                "org_artifact_b" => "acct_artifact_b",
                _ => null,
            },
            organizationId => organizationId switch
            {
                "org_artifact_a" => ["acct_artifact_a", "acct_legacy"],
                "org_artifact_b" => ["acct_artifact_b"],
                _ => [],
            });
        var store = new WorkflowRunStore(
            Path.Combine(dataDirectory, "runs.db"),
            backend);
        var projects = new ProjectStore(store.DatabasePath);
        var uploads = new ProjectUploadStore(store.DatabasePath);
        var artifacts = new ArtifactApi(store, projects, uploads);
        var exports = new ExportService(
            projects,
            artifacts,
            new QaStore(store.DatabasePath),
            uploads,
            dataDirectory,
            backend);
        return new HostedFixture(store, projects, artifacts, exports, adapter, backend);
    }

    private static void AssertNoLocalFiles(string directory) =>
        Assert.True(
            !Directory.Exists(directory)
            || !Directory.EnumerateFiles(directory, "*", SearchOption.AllDirectories)
                .Any(file => !string.Equals(
                    Path.GetFileName(file),
                    "manifest.json",
                    StringComparison.Ordinal)),
            $"Unexpected local hosted content file under '{directory}'.");

    private static TenantContext Tenant(string organizationId, string accountId) =>
        new()
        {
            OrganizationId = organizationId,
            AccountId = accountId,
            PrincipalId = "user_artifact",
            PrincipalType = "customer_user",
            RequestId = "req_artifact",
        };

    private static WorkflowPackage Package() => new(
        "package",
        "schema",
        "artifact-test",
        "Artifact test",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

    private sealed record HostedFixture(
        WorkflowRunStore Store,
        ProjectStore Projects,
        ArtifactApi Artifacts,
        ExportService Exports,
        HostedObjectStorageAdapter Adapter,
        HostedArtifactContentBackend Backend);
}
