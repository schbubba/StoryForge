using System.Security.Cryptography;
using System.Text;
using CronusFlow.App.Web.Uploads;
using CronusFlow.Conductor.Projects;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Storage;
using CronusFlow.Identity;
using CronusFlow.Platform;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;

namespace CronusFlow.Tests;

[Collection("EfCorePersistenceSequential")]
public sealed class HostedUploadHostTests : IDisposable
{
    private static readonly byte[] SigningKey =
        Enumerable.Range(1, 32).Select(value => (byte)value).ToArray();

    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "cronusflow-hosted-upload-tests",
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
    public async Task Hosted_upload_round_trips_through_object_storage_without_local_files()
    {
        var fixture = CreateHostedFixture();
        var project = fixture.Projects.CreateInOrganization(
            "Hosted uploads",
            null,
            null,
            null,
            "org_upload_a");
        var bytes = Encoding.UTF8.GetBytes("# Hosted brief\n");
        var artifactId = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var tenant = Tenant("org_upload_a", "acct_upload_a");
        var now = DateTimeOffset.UtcNow;

        using (TenantContextScope.Begin(tenant))
        {
            var stored = fixture.Service.Store(
                project.ProjectId,
                Form(bytes, "brief.md", "text/markdown"));
            Assert.NotNull(stored);
            Assert.Equal(artifactId, stored!.ArtifactId);
            Assert.Equal(bytes.LongLength, stored.SizeBytes);
            Assert.Equal("text/markdown", stored.ContentType);

            var read = fixture.Service.Get(project.ProjectId, artifactId);
            Assert.NotNull(read);
            Assert.Equal(bytes, read!.Bytes);
            Assert.Equal("brief.md", read.FileName);

            var record = Assert.Single(fixture.Uploads.List(project.ProjectId));
            Assert.StartsWith(HostedUploadObjectReference.Prefix, record.RelativePath);
            Assert.Equal(
                HostedUploadObjectReference.Create(project.ProjectId, artifactId, ".md").Format(),
                record.RelativePath);
            Assert.DoesNotContain(_root, record.RelativePath, StringComparison.OrdinalIgnoreCase);
            Assert.Null(ProjectUploadStore.ResolvePath(fixture.Store.DatabasePath, record));

            var localDirectory = Path.Combine(
                Path.GetDirectoryName(fixture.Store.DatabasePath)!,
                "projects",
                project.ProjectId,
                "uploads");
            Assert.False(Directory.Exists(localDirectory));

            var scope = new ObjectStorageScope("acct_upload_a", "org_upload_a");
            var usage = await fixture.Adapter.GetUsageAsync(scope);
            Assert.Equal(1, usage.ObjectCount);
            Assert.Equal(bytes.LongLength, usage.TotalBytes);

            var signed = await fixture.Service.GetSignedUrlAsync(
                project.ProjectId,
                artifactId,
                now,
                TimeSpan.FromMinutes(5));
            Assert.NotNull(signed);
            Assert.StartsWith("https://objects.example.test/objects/", signed!.Url);
            Assert.DoesNotContain(_root, signed.Url, StringComparison.OrdinalIgnoreCase);
            Assert.Equal("acct_upload_a", signed.AccountId);
            Assert.Equal("org_upload_a", signed.OrganizationId);

            var signedRead = await fixture.Adapter.ReadSignedUrlAsync(signed.Url, scope, now);
            Assert.NotNull(signedRead);
            Assert.Equal(bytes, signedRead!.Content);
            Assert.Null(await fixture.Adapter.ReadSignedUrlAsync(
                signed.Url,
                scope,
                now.AddMinutes(6)));

            var wrongTenant = new ObjectStorageScope("acct_upload_b", "org_upload_b");
            var mismatch = await Assert.ThrowsAsync<HostedDataException>(() =>
                fixture.Adapter.ReadSignedUrlAsync(signed.Url, wrongTenant, now));
            Assert.Equal("signed_url_tenant_mismatch", mismatch.Code);

            var storedKey = $"tenants/acct_upload_a/org_upload_a/uploads/{project.ProjectId}/{artifactId}.md";
            var listed = await fixture.Adapter.ListAsync(scope, "uploads");
            Assert.Single(listed);
            Assert.Equal(storedKey, listed[0].Key);
            Assert.False(listed[0].Key.Contains(_root, StringComparison.OrdinalIgnoreCase));
        }
    }

    [Fact]
    public void Hosted_upload_requires_verified_matching_tenant_context()
    {
        var fixture = CreateHostedFixture();
        var project = fixture.Projects.CreateInOrganization(
            "Tenant uploads",
            null,
            null,
            null,
            "org_upload_a");
        var bytes = Encoding.UTF8.GetBytes("# Brief\n");

        var missing = Assert.Throws<UploadRejectedException>(() =>
            fixture.Service.Store(project.ProjectId, Form(bytes, "brief.md", "text/markdown")));
        Assert.Equal(403, missing.StatusCode);

        using (TenantContextScope.Begin(Tenant("org_upload_b", "acct_upload_b")))
        {
            var wrong = Assert.Throws<UploadRejectedException>(() =>
                fixture.Service.Store(project.ProjectId, Form(bytes, "brief.md", "text/markdown")));
            Assert.Equal(403, wrong.StatusCode);
        }

        Assert.Empty(fixture.Uploads.List(project.ProjectId));
    }

    [Fact]
    public void Hosted_upload_store_rejects_raw_paths_and_traversal_references()
    {
        var fixture = CreateHostedFixture();
        var project = fixture.Projects.Create("Injection", null);
        var artifactId = new string('a', 64);

        foreach (var path in new[]
                 {
                     "../escape.md",
                     "C:\\escape.md",
                     "/absolute/escape.md",
                     "hosted-object:uploads/../escape.md",
                     "hosted-object:uploads/p/../../escape.md",
                     "hosted-object:uploads/project/" + artifactId + ".md/extra",
                     "hosted-object:/uploads/project/" + artifactId + ".md",
                 })
        {
            Assert.Throws<ArgumentException>(() => fixture.Uploads.Add(
                new ProjectUploadRecord(
                    project.ProjectId,
                    artifactId,
                    "escape.md",
                    "text/markdown",
                    1,
                    path,
                    DateTimeOffset.UtcNow)));
        }

        var valid = HostedUploadObjectReference.Create(project.ProjectId, artifactId, ".md");
        fixture.Uploads.Add(new ProjectUploadRecord(
            project.ProjectId,
            artifactId,
            "brief.md",
            "text/markdown",
            1,
            valid.Format(),
            DateTimeOffset.UtcNow));
        var record = fixture.Uploads.Get(project.ProjectId, artifactId);
        Assert.NotNull(record);
        Assert.Null(ProjectUploadStore.ResolvePath(fixture.Store.DatabasePath, record!));
    }

    [Fact]
    public async Task Self_hosted_upload_keeps_local_file_behavior_when_backend_is_null()
    {
        var dataDirectory = Path.Combine(_root, "self-hosted");
        Directory.CreateDirectory(dataDirectory);
        var store = new WorkflowRunStore(Path.Combine(dataDirectory, "runs.db"));
        var projects = new ProjectStore(store.DatabasePath);
        var project = projects.Create("Self-hosted uploads", null);
        var uploads = new ProjectUploadStore(store.DatabasePath);
        var service = new UploadService(projects, store.DatabasePath, uploads);
        var bytes = Encoding.UTF8.GetBytes("# Local brief\n");
        var artifactId = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

        Assert.False(uploads.UsesHostedContent);
        Assert.False(service.UsesHostedContent);
        var stored = service.Store(
            project.ProjectId,
            Form(bytes, "brief.md", "text/markdown"));
        Assert.NotNull(stored);
        Assert.Equal(artifactId, stored!.ArtifactId);

        var record = Assert.Single(uploads.List(project.ProjectId));
        Assert.StartsWith("projects/", record.RelativePath, StringComparison.Ordinal);
        var path = ProjectUploadStore.ResolvePath(store.DatabasePath, record);
        Assert.NotNull(path);
        Assert.True(File.Exists(path));
        Assert.Equal(bytes, File.ReadAllBytes(path!));
        Assert.Equal(bytes, service.Get(project.ProjectId, artifactId)!.Bytes);
        Assert.Null(await service.GetSignedUrlAsync(
            project.ProjectId,
            artifactId,
            DateTimeOffset.UtcNow));
    }

    private HostedFixture CreateHostedFixture()
    {
        var dataDirectory = Path.Combine(_root, "data");
        Directory.CreateDirectory(dataDirectory);
        var store = new WorkflowRunStore(Path.Combine(dataDirectory, "runs.db"));
        var projects = new ProjectStore(store.DatabasePath);
        var adapter = new HostedObjectStorageAdapter(new HostedObjectStorageOptions
        {
            Enabled = true,
            RootDirectory = Path.Combine(_root, "objects"),
            SigningKey = SigningKey,
            PublicBaseUrl = "https://objects.example.test",
            DefaultQuotaBytes = 8L * 1024 * 1024,
        });
        var backend = new HostedUploadContentBackend(adapter);
        var uploads = new ProjectUploadStore(store.DatabasePath, backend);
        var service = new UploadService(
            projects,
            store.DatabasePath,
            uploads,
            UploadService.DefaultMaxUploadBytes,
            backend);
        return new HostedFixture(store, projects, adapter, uploads, service);
    }

    private static TenantContext Tenant(string organizationId, string accountId) =>
        new()
        {
            OrganizationId = organizationId,
            AccountId = accountId,
            PrincipalId = "user_upload",
            PrincipalType = "customer_user",
            RequestId = "req_upload",
        };

    private static FormFile Form(byte[] bytes, string fileName, string contentType) =>
        new(new MemoryStream(bytes), 0, bytes.Length, "file", fileName)
        {
            Headers = new HeaderDictionary(),
            ContentType = contentType,
        };

    private sealed record HostedFixture(
        WorkflowRunStore Store,
        ProjectStore Projects,
        HostedObjectStorageAdapter Adapter,
        ProjectUploadStore Uploads,
        UploadService Service);
}
