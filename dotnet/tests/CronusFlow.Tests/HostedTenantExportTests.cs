using System.IO.Compression;
using System.Text;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Export;
using CronusFlow.HostedData.Storage;
using CronusFlow.Platform;

namespace CronusFlow.Tests;

public sealed class HostedTenantExportTests : IDisposable
{
    private readonly string _root = Path.Combine(
        Path.GetTempPath(),
        "cronusflow-hosted-export-tests",
        Guid.NewGuid().ToString("N"));
    private readonly MutableTimeProvider _time = new(new DateTimeOffset(2027, 1, 2, 12, 0, 0, TimeSpan.Zero));
    private readonly byte[] _key = Enumerable.Repeat((byte)5, 32).ToArray();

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
    public async Task Export_encrypts_tenant_prefixes_and_excludes_secrets_platform_and_other_tenants()
    {
        var (storage, clock, audit) = CreateStorage();
        var projects = new FakeProvider("projects", "1");
        projects.Records.Add(new HostedTenantExportRecord(
            "project",
            "p1",
            """
            {
              "organization_id": "org_a",
              "name": "Project One",
              "secret": "top-secret",
              "vault_ref": "vault://webhooks/subscriptions/1",
              "nested": { "token": "tok-123", "safe": 1 }
            }
            """));
        projects.Records.Add(new HostedTenantExportRecord(
            "document",
            "d1",
            """{"organization_id":"org_a","title":"Quarterly report"}"""));
        projects.Records.Add(new HostedTenantExportRecord(
            "project",
            "other",
            """{"organization_id":"org_b","name":"Other Tenant"}"""));
        projects.Records.Add(new HostedTenantExportRecord(
            "job",
            "j1",
            """{"organization_id":"org_a","payload":"runtime"}"""));
        projects.Records.Add(new HostedTenantExportRecord(
            "secret",
            "s1",
            """{"organization_id":"org_a","value":"never"}"""));
        projects.Objects.Add(new HostedTenantExportObject(
            "reports/q1.pdf",
            "application/pdf",
            [1, 2, 3],
            ObjectStorageRetentionClass.Export));
        projects.Objects.Add(new HostedTenantExportObject(
            "secrets/leak.txt",
            "text/plain",
            [9, 9],
            ObjectStorageRetentionClass.Temporary));

        var platform = new FakeProvider("platform", "1");
        platform.Records.Add(new HostedTenantExportRecord(
            "account",
            "acct_a",
            """{"account_id":"acct_a","control":"plane"}"""));
        var secrets = new FakeProvider("secrets", "1");
        secrets.Records.Add(new HostedTenantExportRecord(
            "secret",
            "sec1",
            """{"organization_id":"org_a","value":"hosted-secret"}"""));

        var options = CreateOptions();
        var service = new HostedTenantExportService(
            storage,
            [projects, platform, secrets],
            options,
            audit,
            clock);
        var result = await service.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);

        Assert.Equal("sfexport", result.Format);
        Assert.Equal(1, result.FormatVersion);
        Assert.StartsWith("tenants/acct_a/org_a/exports/", result.TenantObjectKey);
        Assert.StartsWith("exports/", result.RelativeKey);
        Assert.True(result.SignedUrl.ExpiresAt <= clock.GetUtcNow().AddMinutes(5));
        Assert.True(result.SignedUrl.ExpiresAt > clock.GetUtcNow());
        Assert.DoesNotContain(result.Manifest.Stores, store =>
            store.StoreName is "platform" or "secrets");
        Assert.Single(result.Manifest.Stores);
        var storeManifest = result.Manifest.Stores[0];
        Assert.Equal("projects", storeManifest.StoreName);
        Assert.Equal(2, storeManifest.RecordCount);
        Assert.Equal(64, storeManifest.RecordsSha256.Length);
        Assert.Single(storeManifest.Objects);
        Assert.Equal("reports/q1.pdf", storeManifest.Objects[0].RelativeKey);
        Assert.Equal("tenants/acct_a/org_a/reports/q1.pdf", storeManifest.Objects[0].TenantObjectKey);
        Assert.Equal(64, result.Manifest.ContentSha256.Length);

        var scope = new ObjectStorageScope("acct_a", "org_a");
        var stored = await storage.GetAsync(scope, result.RelativeKey, CancellationToken.None);
        Assert.NotNull(stored);
        var envelopeText = Encoding.UTF8.GetString(stored!.Content);
        Assert.Contains("AES-256-GCM", envelopeText);
        Assert.DoesNotContain("Project One", envelopeText);
        Assert.DoesNotContain("top-secret", envelopeText);
        Assert.DoesNotContain("vault://", envelopeText);
        Assert.DoesNotContain("Other Tenant", envelopeText);

        var signedRead = await storage.ReadSignedUrlAsync(
            result.SignedUrl.Url,
            clock.GetUtcNow(),
            CancellationToken.None);
        Assert.NotNull(signedRead);
        Assert.Null(await storage.ReadSignedUrlAsync(
            result.SignedUrl.Url,
            clock.GetUtcNow().AddMinutes(6),
            CancellationToken.None));

        var plainZip = HostedExportPackageCodec.Decrypt(stored.Content, _key);
        var staging = Path.Combine(_root, "verify-staging");
        var verified = await HostedExportPackageCodec.ExtractAndVerifyAsync(
            plainZip,
            "acct_a",
            "org_a",
            options,
            staging,
            CancellationToken.None);
        var records = verified.Stores.Single().Records;
        Assert.Equal(2, records.Count);
        Assert.DoesNotContain(records, record => record.RecordId is "other" or "j1" or "s1");
        foreach (var record in records)
        {
            Assert.DoesNotContain("top-secret", record.PayloadJson);
            Assert.DoesNotContain("tok-123", record.PayloadJson);
            Assert.DoesNotContain("vault://", record.PayloadJson);
            Assert.DoesNotContain("Other Tenant", record.PayloadJson);
        }

        Assert.Equal([1, 2, 3], verified.Stores.Single().Objects.Single().Content);
        Assert.Contains(audit.Events, item => item.Action == "tenant_export.requested");
        Assert.Contains(audit.Events, item => item.Action == "tenant_export.completed");
    }

    [Fact]
    public async Task Tampered_or_missing_content_fails_verification()
    {
        var (storage, clock, audit) = CreateStorage();
        var options = CreateOptions();
        var provider = new FakeProvider("projects", "1");
        provider.Records.Add(new HostedTenantExportRecord(
            "project",
            "p1",
            """{"organization_id":"org_a","name":"Project"}"""));
        provider.Objects.Add(new HostedTenantExportObject(
            "reports/q1.pdf",
            "application/pdf",
            [1, 2, 3],
            ObjectStorageRetentionClass.Export));
        var service = new HostedTenantExportService(storage, [provider], options, audit, clock);
        var result = await service.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);
        var scope = new ObjectStorageScope("acct_a", "org_a");

        var valid = await storage.GetAsync(scope, result.RelativeKey, CancellationToken.None);
        Assert.NotNull(valid);
        var plainZip = HostedExportPackageCodec.Decrypt(valid!.Content, _key);
        var tamperedRecords = RewriteZip(plainZip, archive =>
        {
            ReplaceEntry(archive, "stores/0000.json", Encoding.UTF8.GetBytes("[]"));
        });
        await PutReplacementAsync(storage, scope, result.RelativeKey, tamperedRecords, "tamper-store-1234");
        var tamperedError = await Assert.ThrowsAsync<HostedDataException>(() =>
            service.RestoreAsync(
                new HostedTenantRestoreRequest("acct_a", "org_a", result.RelativeKey),
                CancellationToken.None));
        Assert.Equal("export_tampered", tamperedError.Code);

        var missingObject = RewriteZip(plainZip, archive =>
        {
            archive.GetEntry("objects/0000.bin")?.Delete();
        });
        await PutReplacementAsync(storage, scope, result.RelativeKey, missingObject, "tamper-missing-1234");
        var missingError = await Assert.ThrowsAsync<HostedDataException>(() =>
            service.RestoreAsync(
                new HostedTenantRestoreRequest("acct_a", "org_a", result.RelativeKey),
                CancellationToken.None));
        Assert.Equal("export_tampered", missingError.Code);

        await storage.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                result.RelativeKey,
                Encoding.UTF8.GetBytes("not an encrypted package"),
                HostedTenantExportFormat.MediaType,
                ObjectStorageRetentionClass.Export,
                ExpiresAt: clock.GetUtcNow().AddHours(1)),
            "tamper-garbage-1234",
            CancellationToken.None);
        var decryptError = await Assert.ThrowsAsync<HostedDataException>(() =>
            service.RestoreAsync(
                new HostedTenantRestoreRequest("acct_a", "org_a", result.RelativeKey),
                CancellationToken.None));
        Assert.Equal("export_decryption_failed", decryptError.Code);
        Assert.Contains(audit.Events, item =>
            item.Action == "tenant_restore.failed" && item.Reason == "export_decryption_failed");
    }

    [Fact]
    public async Task Restore_is_idempotent_and_rejects_partial_overwrite_incompatible_schema_and_wrong_tenant()
    {
        var (storage, clock, audit) = CreateStorage();
        var options = CreateOptions();
        var provider = new FakeProvider("projects", "1");
        provider.Records.Add(new HostedTenantExportRecord(
            "project",
            "p1",
            """{"organization_id":"org_a","name":"Project"}"""));
        provider.Objects.Add(new HostedTenantExportObject(
            "reports/q1.pdf",
            "application/pdf",
            [1, 2, 3],
            ObjectStorageRetentionClass.Export));
        var exportService = new HostedTenantExportService(storage, [provider], options, audit, clock);
        var exported = await exportService.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);

        var target = new FakeProvider("projects", "1");
        var restoreService = new HostedTenantExportService(storage, [target], options, audit, clock);
        var restored = await restoreService.RestoreAsync(
            new HostedTenantRestoreRequest("acct_a", "org_a", exported.RelativeKey, "restore-key-1234"),
            CancellationToken.None);
        Assert.True(restored.Restored);
        Assert.False(restored.IdempotentReplay);
        Assert.Equal(1, restored.StoresRestored);
        Assert.Equal(1, restored.RecordsRestored);
        Assert.Equal(1, restored.ObjectsRestored);
        Assert.Equal(64, restored.ManifestHash.Length);
        Assert.Equal(1, target.Commits);
        var restoredObject = await storage.GetAsync(
            new ObjectStorageScope("acct_a", "org_a"),
            "reports/q1.pdf",
            CancellationToken.None);
        Assert.NotNull(restoredObject);
        Assert.Equal([1, 2, 3], restoredObject!.Content);

        var replay = await restoreService.RestoreAsync(
            new HostedTenantRestoreRequest("acct_a", "org_a", exported.RelativeKey, "restore-key-1234"),
            CancellationToken.None);
        Assert.False(replay.Restored);
        Assert.True(replay.IdempotentReplay);
        Assert.Equal(1, target.Commits);

        // Partial overwrite: target already has content for a different export.
        var secondExport = await exportService.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);
        var nonEmptyTarget = new FakeProvider("projects", "1") { TargetEmpty = false };
        var partialService = new HostedTenantExportService(storage, [nonEmptyTarget], options, audit, clock);
        var partialError = await Assert.ThrowsAsync<HostedDataException>(() =>
            partialService.RestoreAsync(
                new HostedTenantRestoreRequest("acct_a", "org_a", secondExport.RelativeKey),
                CancellationToken.None));
        Assert.Equal("restore_partial_overwrite", partialError.Code);

        // Incompatible provider schema.
        var thirdExport = await exportService.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);
        var incompatible = new FakeProvider("projects", "2");
        var incompatibleService = new HostedTenantExportService(storage, [incompatible], options, audit, clock);
        var schemaError = await Assert.ThrowsAsync<HostedDataException>(() =>
            incompatibleService.RestoreAsync(
                new HostedTenantRestoreRequest("acct_a", "org_a", thirdExport.RelativeKey),
                CancellationToken.None));
        Assert.Equal("restore_schema_incompatible", schemaError.Code);

        // Existing target object at the exported object key refuses partial overwrite.
        var fourthExport = await exportService.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);
        var freshForObject = new FakeProvider("projects", "1");
        await storage.PutAsync(
            new ObjectStoragePutRequest(
                new ObjectStorageScope("acct_a", "org_a"),
                "reports/q1.pdf",
                [7, 7, 7],
                "application/pdf",
                ObjectStorageRetentionClass.Export),
            "pre-existing-object-1234",
            CancellationToken.None);
        var objectConflictService = new HostedTenantExportService(storage, [freshForObject], options, audit, clock);
        var objectError = await Assert.ThrowsAsync<HostedDataException>(() =>
            objectConflictService.RestoreAsync(
                new HostedTenantRestoreRequest("acct_a", "org_a", fourthExport.RelativeKey),
                CancellationToken.None));
        Assert.Equal("restore_partial_overwrite", objectError.Code);

        // Cross-tenant restore: copy the package to another tenant's prefix.
        var fifthExport = await exportService.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);
        var packageRead = await storage.GetAsync(
            new ObjectStorageScope("acct_a", "org_a"),
            fifthExport.RelativeKey,
            CancellationToken.None);
        Assert.NotNull(packageRead);
        var otherScope = new ObjectStorageScope("acct_b", "org_b");
        await storage.PutAsync(
            new ObjectStoragePutRequest(
                otherScope,
                fifthExport.RelativeKey,
                packageRead!.Content,
                HostedTenantExportFormat.MediaType,
                ObjectStorageRetentionClass.Export,
                ExpiresAt: clock.GetUtcNow().AddHours(1)),
            "cross-tenant-copy-1234",
            CancellationToken.None);
        var otherTarget = new FakeProvider("projects", "1");
        var otherService = new HostedTenantExportService(storage, [otherTarget], options, audit, clock);
        var tenantError = await Assert.ThrowsAsync<HostedDataException>(() =>
            otherService.RestoreAsync(
                new HostedTenantRestoreRequest("acct_b", "org_b", fifthExport.RelativeKey),
                CancellationToken.None));
        Assert.Equal("restore_tenant_mismatch", tenantError.Code);
        Assert.Contains(audit.Events, item => item.Action == "tenant_restore.completed");
    }

    [Fact]
    public async Task Export_jobs_cancel_expire_and_clean_up_signed_urls()
    {
        var (storage, clock, audit) = CreateStorage();
        var options = CreateOptions();
        var provider = new FakeProvider("projects", "1");
        provider.Records.Add(new HostedTenantExportRecord(
            "project",
            "p1",
            """{"organization_id":"org_a","name":"Project"}"""));
        var service = new HostedTenantExportService(storage, [provider], options, audit, clock);
        var exported = await service.ExportAsync(
            new HostedTenantExportRequest(
                "acct_a",
                "org_a",
                Lifetime: TimeSpan.FromMinutes(10),
                DownloadLifetime: TimeSpan.FromMinutes(5)),
            CancellationToken.None);
        var ready = await service.GetJobAsync(exported.ExportId, CancellationToken.None);
        Assert.NotNull(ready);
        Assert.Equal("ready", ready!.State);

        _time.Advance(TimeSpan.FromMinutes(11));
        var cleaned = await service.CleanupExpiredAsync(_time.GetUtcNow(), CancellationToken.None);
        Assert.Equal(1, cleaned);
        Assert.Null(await storage.GetMetadataAsync(
            new ObjectStorageScope("acct_a", "org_a"),
            exported.RelativeKey,
            CancellationToken.None));
        var expired = await service.GetJobAsync(exported.ExportId, CancellationToken.None);
        Assert.Equal("expired", expired!.State);
        Assert.Equal("export_expired", expired.ErrorCode);
        Assert.Contains(audit.Events, item => item.Action == "tenant_export.expired");

        var cancelledExport = await service.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);
        Assert.True(await service.CancelAsync(cancelledExport.ExportId, CancellationToken.None));
        Assert.Null(await storage.GetMetadataAsync(
            new ObjectStorageScope("acct_a", "org_a"),
            cancelledExport.RelativeKey,
            CancellationToken.None));
        var cancelled = await service.GetJobAsync(cancelledExport.ExportId, CancellationToken.None);
        Assert.Equal("cancelled", cancelled!.State);
        Assert.Contains(audit.Events, item => item.Action == "tenant_export.cancelled");
        Assert.False(await service.CancelAsync("exp_unknown", CancellationToken.None));
    }

    [Fact]
    public async Task Export_service_is_disabled_by_default_and_requires_encryption_key()
    {
        var (storage, clock, _) = CreateStorage();
        Assert.False(HostedTenantExportOptions.IsEnabled(_ => null));
        Assert.True(HostedTenantExportOptions.IsEnabled(_ => "true"));
        await Assert.ThrowsAsync<HostedDataException>(() =>
        {
            _ = new HostedTenantExportService(
                storage,
                [],
                new HostedTenantExportOptions
                {
                    ExportEncryptionKey = _key,
                },
                time: clock);
            return Task.CompletedTask;
        });
        await Assert.ThrowsAsync<HostedDataException>(() =>
        {
            _ = new HostedTenantExportService(
                storage,
                [],
                new HostedTenantExportOptions
                {
                    Enabled = true,
                    ExportEncryptionKey = new byte[16],
                },
                time: clock);
            return Task.CompletedTask;
        });
    }

    [Fact]
    public async Task Restore_commit_failure_rolls_back_providers_and_objects_and_retries_safely()
    {
        var (storage, clock, audit) = CreateStorage();
        var options = CreateOptions();
        var projects = new FakeProvider("projects", "1");
        projects.Records.Add(new HostedTenantExportRecord(
            "project",
            "p1",
            """{"organization_id":"org_a","name":"Project"}"""));
        projects.Objects.Add(new HostedTenantExportObject(
            "reports/q1.pdf",
            "application/pdf",
            [1, 2, 3],
            ObjectStorageRetentionClass.Export));
        var documents = new FakeProvider("documents", "1");
        documents.Records.Add(new HostedTenantExportRecord(
            "document",
            "d1",
            """{"organization_id":"org_a","title":"Report"}"""));
        var exportService = new HostedTenantExportService(
            storage,
            [projects, documents],
            options,
            audit,
            clock);
        var exported = await exportService.ExportAsync(
            new HostedTenantExportRequest("acct_a", "org_a"),
            CancellationToken.None);

        var targetProjects = new FakeProvider("projects", "1") { FailCommit = true };
        var targetDocuments = new FakeProvider("documents", "1");
        var restoreService = new HostedTenantExportService(
            storage,
            [targetProjects, targetDocuments],
            options,
            audit,
            clock);
        await Assert.ThrowsAnyAsync<Exception>(() => restoreService.RestoreAsync(
            new HostedTenantRestoreRequest("acct_a", "org_a", exported.RelativeKey),
            CancellationToken.None));

        Assert.Null(await storage.GetMetadataAsync(
            new ObjectStorageScope("acct_a", "org_a"),
            "reports/q1.pdf",
            CancellationToken.None));
        Assert.Equal(1, targetDocuments.Commits);
        Assert.Equal(1, targetDocuments.Rollbacks);
        Assert.True(targetDocuments.TargetEmpty);
        Assert.Equal(0, targetProjects.Commits);

        targetProjects.FailCommit = false;
        var retried = await restoreService.RestoreAsync(
            new HostedTenantRestoreRequest("acct_a", "org_a", exported.RelativeKey),
            CancellationToken.None);
        Assert.True(retried.Restored);
        Assert.Equal(1, retried.ObjectsRestored);
        var restoredObject = await storage.GetAsync(
            new ObjectStorageScope("acct_a", "org_a"),
            "reports/q1.pdf",
            CancellationToken.None);
        Assert.NotNull(restoredObject);
        Assert.Equal([1, 2, 3], restoredObject!.Content);
    }

    private (HostedObjectStorageAdapter Storage, MutableTimeProvider Clock, InMemoryHostedExportAuditSink Audit)
        CreateStorage()
    {
        var storage = new HostedObjectStorageAdapter(
            new HostedObjectStorageOptions
            {
                Enabled = true,
                RootDirectory = _root,
                SigningKey = Enumerable.Repeat((byte)11, 32).ToArray(),
                PublicBaseUrl = "https://objects.example.test",
                DefaultQuotaBytes = 16L * 1024 * 1024,
                MaxObjectBytes = 8L * 1024 * 1024,
            },
            _time);
        return (storage, _time, new InMemoryHostedExportAuditSink());
    }

    private HostedTenantExportOptions CreateOptions() =>
        new()
        {
            Enabled = true,
            ExportEncryptionKey = _key,
            ExportLifetime = TimeSpan.FromHours(1),
            DownloadUrlLifetime = TimeSpan.FromMinutes(5),
        };

    private async Task PutReplacementAsync(
        HostedObjectStorageAdapter storage,
        ObjectStorageScope scope,
        string relativeKey,
        byte[] plainZip,
        string idempotencyKey)
    {
        var envelope = HostedExportPackageCodec.Encrypt(plainZip, _key);
        await storage.PutAsync(
            new ObjectStoragePutRequest(
                scope,
                relativeKey,
                envelope,
                HostedTenantExportFormat.MediaType,
                ObjectStorageRetentionClass.Export,
                ExpiresAt: _time.GetUtcNow().AddHours(1)),
            idempotencyKey,
            CancellationToken.None);
    }

    private static byte[] RewriteZip(byte[] zip, Action<ZipArchive> mutate)
    {
        using var stream = new MemoryStream();
        stream.Write(zip, 0, zip.Length);
        stream.Position = 0;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Update, leaveOpen: true))
        {
            mutate(archive);
        }

        return stream.ToArray();
    }

    private static void ReplaceEntry(ZipArchive archive, string name, byte[] content)
    {
        archive.GetEntry(name)?.Delete();
        var entry = archive.CreateEntry(name);
        using var output = entry.Open();
        output.Write(content, 0, content.Length);
    }

    private sealed class FakeProvider : IHostedTenantExportProvider
    {
        public FakeProvider(string storeName, string schemaVersion)
        {
            StoreName = storeName;
            SchemaVersion = schemaVersion;
        }

        public string StoreName { get; }

        public string SchemaVersion { get; }

        public List<HostedTenantExportRecord> Records { get; } = [];

        public List<HostedTenantExportObject> Objects { get; } = [];

        public bool TargetEmpty { get; set; } = true;

        public bool PartialContent { get; set; }

        public bool FailCommit { get; set; }

        public int Commits { get; private set; }

        public int Rollbacks { get; private set; }

        public List<HostedTenantExportStoreSnapshot> Committed { get; } = [];

        public Task<HostedTenantExportStoreSnapshot> ExportAsync(
            string accountId,
            string organizationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HostedTenantExportStoreSnapshot(
                StoreName,
                SchemaVersion,
                Records.ToArray(),
                Objects.ToArray()));
        }

        public Task<HostedTenantRestoreTargetInspection> InspectRestoreTargetAsync(
            string accountId,
            string organizationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult(new HostedTenantRestoreTargetInspection(TargetEmpty, PartialContent));
        }

        public Task<IHostedTenantRestoreStaging> StageRestoreAsync(
            HostedTenantExportStoreSnapshot snapshot,
            string accountId,
            string organizationId,
            CancellationToken cancellationToken)
        {
            cancellationToken.ThrowIfCancellationRequested();
            return Task.FromResult<IHostedTenantRestoreStaging>(new Staging(this, snapshot));
        }

        private sealed class Staging : IHostedTenantRestoreStaging
        {
            private readonly FakeProvider _owner;
            private readonly HostedTenantExportStoreSnapshot _snapshot;

            public Staging(FakeProvider owner, HostedTenantExportStoreSnapshot snapshot)
            {
                _owner = owner;
                _snapshot = snapshot;
            }

            public Task CommitAsync(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                if (_owner.FailCommit)
                {
                    throw new HostedDataException("Simulated provider commit failure.", "restore_commit_failed");
                }

                _owner.Commits++;
                _owner.Committed.Add(_snapshot);
                _owner.TargetEmpty = false;
                return Task.CompletedTask;
            }

            public Task RollbackAsync(CancellationToken cancellationToken)
            {
                cancellationToken.ThrowIfCancellationRequested();
                _owner.Rollbacks++;
                _owner.TargetEmpty = true;
                return Task.CompletedTask;
            }

            public ValueTask DisposeAsync() => ValueTask.CompletedTask;
        }
    }

    private sealed class MutableTimeProvider : TimeProvider
    {
        private DateTimeOffset _now;

        public MutableTimeProvider(DateTimeOffset now) => _now = now;

        public override DateTimeOffset GetUtcNow() => _now;

        public void Advance(TimeSpan delta) => _now = _now.Add(delta);
    }
}
