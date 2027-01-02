using System.Text;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Storage;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

public sealed class HostedObjectStorageTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "cronusflow-hosted-storage-tests",
        Guid.NewGuid().ToString("N"));
    private readonly MutableTimeProvider _time = new(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero));

    public void Dispose()
    {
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
    public async Task Round_trips_artifacts_documents_reports_uploads_and_exports()
    {
        var adapter = CreateAdapter();
        var scope = new ObjectStorageScope("acct_a", "org_a");
        var cases = new[]
        {
            ("artifacts/a.txt", "text/plain", "artifact"),
            ("documents/d.md", "text/markdown", "document"),
            ("reports/r.json", "application/json", "report"),
            ("uploads/u.bin", "application/octet-stream", "upload"),
            ("exports/e.sfexport", "application/vnd.cronusflow.sfexport", "export"),
        };
        foreach (var (key, contentType, body) in cases)
        {
            var stored = await adapter.PutAsync(
                new ObjectStoragePutRequest(
                    scope,
                    key,
                    Encoding.UTF8.GetBytes(body),
                    contentType,
                    ObjectStorageRetentionClass.Temporary,
                    Metadata: new Dictionary<string, string> { ["kind"] = body }),
                $"idem-{body}-1234",
                CancellationToken.None);
            Assert.Equal($"tenants/acct_a/org_a/{key}", stored.Key);
            Assert.Equal((long)body.Length, stored.SizeBytes);
            Assert.False(stored.Key.Contains(_root, StringComparison.OrdinalIgnoreCase));

            var metadata = await adapter.GetMetadataAsync(scope, key, CancellationToken.None);
            Assert.NotNull(metadata);
            Assert.Equal(stored.Sha256, metadata!.Sha256);

            var read = await adapter.GetAsync(scope, key, CancellationToken.None);
            Assert.NotNull(read);
            Assert.Equal(body, Encoding.UTF8.GetString(read!.Content));

            await using var stream = await adapter.OpenReadAsync(scope, key, rangeStart: 2, CancellationToken.None);
            Assert.NotNull(stream);
            using var reader = new StreamReader(stream!.Content, Encoding.UTF8);
            Assert.Equal(body[2..], await reader.ReadToEndAsync());
        }

        var listed = await adapter.ListAsync(scope, "reports", 100, CancellationToken.None);
        Assert.Single(listed);
        Assert.Equal("reports/r.json", listed[0].RelativeKey);

        var usage = await adapter.GetUsageAsync(scope, CancellationToken.None);
        Assert.Equal(5, usage.ObjectCount);
        Assert.Equal(cases.Sum(item => (long)item.Item3.Length), usage.TotalBytes);

        var deleted = await adapter.DeleteAsync(scope, "artifacts/a.txt", CancellationToken.None);
        Assert.True(deleted);
        Assert.Null(await adapter.GetAsync(scope, "artifacts/a.txt", CancellationToken.None));
    }

    [Fact]
    public async Task Refuses_path_traversal_wrong_tenant_and_secret_objects()
    {
        var adapter = CreateAdapter();
        var scope = new ObjectStorageScope("acct_a", "org_a");
        foreach (var key in new[] { "../escape.txt", "/absolute.txt", "a//b.txt", "a\\b.txt", "a/../b.txt" })
        {
            await Assert.ThrowsAnyAsync<Exception>(() => adapter.PutAsync(
                new ObjectStoragePutRequest(
                    scope,
                    key,
                    [1],
                    "text/plain",
                    ObjectStorageRetentionClass.Temporary),
                "idem-traversal-1234",
                CancellationToken.None));
        }

        await Assert.ThrowsAsync<HostedDataException>(() => adapter.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "secrets/api.txt",
                [1],
                "text/plain",
                ObjectStorageRetentionClass.Temporary),
            "idem-secret-1234",
            CancellationToken.None));

        await adapter.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "artifacts/a.txt",
                [1, 2, 3],
                "text/plain",
                ObjectStorageRetentionClass.Temporary),
            "idem-owner-1234",
            CancellationToken.None);
        Assert.Null(await adapter.GetAsync(
            new ObjectStorageScope("acct_a", "org_b"),
            "artifacts/a.txt",
            CancellationToken.None));
        Assert.Null(await adapter.GetAsync(
            new ObjectStorageScope("acct_b", "org_a"),
            "artifacts/a.txt",
            CancellationToken.None));

        var signed = await adapter.CreateDownloadUrlAsync(
            scope,
            "artifacts/a.txt",
            _time.GetUtcNow(),
            TimeSpan.FromMinutes(5),
            CancellationToken.None);
        Assert.False(signed.Url.Contains(_root, StringComparison.OrdinalIgnoreCase));
        Assert.StartsWith("https://objects.example.test/objects/", signed.Url);
        Assert.Equal(scope.AccountId, signed.AccountId);
        Assert.Equal(scope.OrganizationId, signed.OrganizationId);
        Assert.Equal("artifacts/a.txt", signed.RelativeKey);

        var tampered = signed.Url[..^2] + (signed.Url[^1] == 'A' ? "BB" : "AA");
        Assert.Null(await adapter.ReadSignedUrlAsync(tampered, _time.GetUtcNow(), CancellationToken.None));
        Assert.Null(await adapter.ReadSignedUrlAsync(
            signed.Url,
            _time.GetUtcNow().AddMinutes(6),
            CancellationToken.None));

        var read = await adapter.ReadSignedUrlAsync(signed.Url, _time.GetUtcNow(), CancellationToken.None);
        Assert.NotNull(read);
        Assert.Equal([1, 2, 3], read!.Content);
    }

    [Fact]
    public async Task Enforces_quota_object_limit_and_idempotency_claims()
    {
        var adapter = new HostedObjectStorageAdapter(
            new HostedObjectStorageOptions
            {
                Enabled = true,
                RootDirectory = _root,
                SigningKey = Enumerable.Repeat((byte)7, 32).ToArray(),
                PublicBaseUrl = "https://objects.example.test",
                DefaultQuotaBytes = 100,
                MaxObjectBytes = 64,
                MaxObjectsPerTenant = 2,
            },
            _time);
        var scope = new ObjectStorageScope("acct_a", "org_a");
        var request = new ObjectStoragePutRequest(
            scope,
            "artifacts/a.txt",
            Encoding.UTF8.GetBytes(new string('a', 60)),
            "text/plain",
            ObjectStorageRetentionClass.Temporary);
        var first = await adapter.PutAsync(request, "idem-quota-1234", CancellationToken.None);
        var replay = await adapter.PutAsync(request, "idem-quota-1234", CancellationToken.None);
        Assert.Equal(first.Sha256, replay.Sha256);
        await Assert.ThrowsAsync<HostedDataException>(() => adapter.PutAsync(
            request with { Content = Encoding.UTF8.GetBytes(new string('b', 60)) },
            "idem-quota-1234",
            CancellationToken.None));

        var second = await adapter.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "artifacts/b.txt",
                [1, 2, 3],
                "text/plain",
                ObjectStorageRetentionClass.Temporary),
            "idem-second-1234",
            CancellationToken.None);
        Assert.Equal(3, second.SizeBytes);
        var quota = await Assert.ThrowsAsync<HostedDataException>(() => adapter.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "artifacts/c.txt",
                [4],
                "text/plain",
                ObjectStorageRetentionClass.Temporary),
            "idem-third-1234",
            CancellationToken.None));
        Assert.Contains(quota.Code, new[] { "quota_exceeded", "object_count_limit" });

        await Assert.ThrowsAsync<HostedDataException>(() => adapter.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "artifacts/d.txt",
                Enumerable.Repeat((byte)1, 65).ToArray(),
                "text/plain",
                ObjectStorageRetentionClass.Temporary),
            "idem-large-1234",
            CancellationToken.None));
    }

    [Fact]
    public async Task Expires_objects_and_deletes_tenant_content()
    {
        var adapter = CreateAdapter();
        var scope = new ObjectStorageScope("acct_a", "org_a");
        await adapter.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "artifacts/a.txt",
                [1, 2, 3],
                "text/plain",
                ObjectStorageRetentionClass.Temporary,
                ExpiresAt: _time.GetUtcNow().AddMinutes(5)),
            "idem-expiry-1234",
            CancellationToken.None);
        Assert.NotNull(await adapter.GetAsync(scope, "artifacts/a.txt", CancellationToken.None));
        _time.Advance(TimeSpan.FromMinutes(6));
        Assert.Null(await adapter.GetAsync(scope, "artifacts/a.txt", CancellationToken.None));
        Assert.Null(await adapter.GetMetadataAsync(scope, "artifacts/a.txt", CancellationToken.None));

        await adapter.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "artifacts/b.txt",
                [4, 5],
                "text/plain",
                ObjectStorageRetentionClass.Temporary),
            "idem-delete-1234",
            CancellationToken.None);
        var removed = await adapter.DeleteTenantAsync(scope, CancellationToken.None);
        Assert.Equal(1, removed);
        Assert.Equal(0, (await adapter.GetUsageAsync(scope, CancellationToken.None)).ObjectCount);
    }

    [Fact]
    public async Task Feature_flag_is_disabled_by_default()
    {
        Assert.False(HostedObjectStorageOptions.IsEnabled(_ => null));
        Assert.True(HostedObjectStorageOptions.IsEnabled(_ => "true"));
        await Assert.ThrowsAsync<HostedDataException>(() =>
        {
            _ = new HostedObjectStorageAdapter(new HostedObjectStorageOptions
            {
                RootDirectory = _root,
                SigningKey = new byte[32],
            });
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Signed_url_caller_is_tenant_bound_and_delete_clears_idempotency()
    {
        var adapter = CreateAdapter();
        var scope = new ObjectStorageScope("acct_a", "org_a");
        await adapter.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "artifacts/a.txt",
                Encoding.UTF8.GetBytes("first"),
                "text/plain",
                ObjectStorageRetentionClass.Temporary),
            "idem-reuse-delete",
            CancellationToken.None);
        var signed = await adapter.CreateDownloadUrlAsync(
            scope,
            "artifacts/a.txt",
            _time.GetUtcNow(),
            TimeSpan.FromMinutes(5),
            CancellationToken.None);

        var ownRead = await adapter.ReadSignedUrlAsync(
            signed.Url,
            scope,
            _time.GetUtcNow(),
            CancellationToken.None);
        Assert.NotNull(ownRead);
        Assert.Equal("first", Encoding.UTF8.GetString(ownRead!.Content));

        var crossTenant = await Assert.ThrowsAsync<HostedDataException>(() =>
            adapter.ReadSignedUrlAsync(
                signed.Url,
                new ObjectStorageScope("acct_a", "org_b"),
                _time.GetUtcNow(),
                CancellationToken.None));
        Assert.Equal("signed_url_tenant_mismatch", crossTenant.Code);

        Assert.True(await adapter.DeleteAsync(scope, "artifacts/a.txt", CancellationToken.None));
        var replacement = await adapter.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                "artifacts/a.txt",
                Encoding.UTF8.GetBytes("second"),
                "text/plain",
                ObjectStorageRetentionClass.Temporary),
            "idem-reuse-delete",
            CancellationToken.None);
        Assert.Equal("second", Encoding.UTF8.GetString((await adapter.GetAsync(scope, "artifacts/a.txt", CancellationToken.None))!.Content));
        Assert.Equal(64, replacement.Sha256.Length);
    }

    [Fact]
    public async Task Concurrent_adapter_instances_share_quota_locking()
    {
        var options = new HostedObjectStorageOptions
        {
            Enabled = true,
            RootDirectory = _root,
            SigningKey = Enumerable.Repeat((byte)7, 32).ToArray(),
            PublicBaseUrl = "https://objects.example.test",
            DefaultQuotaBytes = 100,
            MaxObjectBytes = 64,
            MaxObjectsPerTenant = 10,
        };
        var first = new HostedObjectStorageAdapter(options, _time);
        var second = new HostedObjectStorageAdapter(options, _time);
        var scope = new ObjectStorageScope("acct_a", "org_quota");
        var payload = Encoding.UTF8.GetBytes(new string('x', 60));
        var results = await Task.WhenAll(
            PutAsync(first, "artifacts/a.txt", "idem-quota-a-1234"),
            PutAsync(second, "artifacts/b.txt", "idem-quota-b-1234"));
        Assert.Equal(1, results.Count(result => result));
        Assert.Equal(1, (await first.GetUsageAsync(scope, CancellationToken.None)).ObjectCount);
        Assert.True((await first.GetUsageAsync(scope, CancellationToken.None)).TotalBytes <= 100);

        async Task<bool> PutAsync(HostedObjectStorageAdapter adapter, string key, string idempotencyKey)
        {
            try
            {
                await adapter.PutAsync(
                    new ObjectStoragePutRequest(
                        scope,
                        key,
                        payload,
                        "text/plain",
                        ObjectStorageRetentionClass.Temporary),
                    idempotencyKey,
                    CancellationToken.None);
                return true;
            }
            catch (HostedDataException exception) when (exception.Code == "quota_exceeded")
            {
                return false;
            }
        }
    }

    private HostedObjectStorageAdapter CreateAdapter() =>
        new(
            new HostedObjectStorageOptions
            {
                Enabled = true,
                RootDirectory = _root,
                SigningKey = Enumerable.Repeat((byte)9, 32).ToArray(),
                PublicBaseUrl = "https://objects.example.test",
                DefaultQuotaBytes = 1024 * 1024,
                MaxObjectBytes = 1024 * 1024,
            },
            _time);

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public MutableTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}
