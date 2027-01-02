using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text.Json;
using CronusFlow.HostedData.Storage;
using CronusFlow.Platform;

namespace CronusFlow.HostedData.Export;

/// <summary>
/// Hosted per-tenant `.sfexport` v1 export/restore service. Exports are
/// encrypted with AES-256-GCM and written to tenant-prefixed object storage
/// with a short-lived signed download URL. Restore verifies every manifest hash,
/// decrypts only into an isolated staging directory, requires empty target
/// stores, stages providers before commit and is retry-safe through a durable
/// restore receipt.
/// </summary>
public sealed class HostedTenantExportService
{
    private const string ReceivePrefix = "restore-receipts/";

    private readonly IHostedObjectStorage _storage;
    private readonly IReadOnlyDictionary<string, IHostedTenantExportProvider> _providers;
    private readonly HostedTenantExportOptions _options;
    private readonly IHostedExportAuditSink _audit;
    private readonly TimeProvider _time;
    private readonly ConcurrentDictionary<string, ExportJobState> _jobs = new(StringComparer.Ordinal);
    private readonly ConcurrentDictionary<string, RestoreReceipt> _receipts = new(StringComparer.Ordinal);

    public HostedTenantExportService(
        IHostedObjectStorage storage,
        IEnumerable<IHostedTenantExportProvider> providers,
        HostedTenantExportOptions options,
        IHostedExportAuditSink? audit = null,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(storage);
        ArgumentNullException.ThrowIfNull(providers);
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            throw new HostedDataException(
                $"Hosted tenant export is disabled by feature flag {HostedTenantExportOptions.EnableEnvironmentVariable}.",
                "hosted_export_disabled");
        }

        options.Validate();
        _storage = storage;
        _options = options;
        _audit = audit ?? new InMemoryHostedExportAuditSink();
        _time = time ?? TimeProvider.System;
        var map = new Dictionary<string, IHostedTenantExportProvider>(StringComparer.Ordinal);
        foreach (var provider in providers)
        {
            ArgumentNullException.ThrowIfNull(provider);
            if (string.IsNullOrWhiteSpace(provider.StoreName)
                || provider.StoreName.Length > 128
                || provider.StoreName.Any(char.IsControl))
            {
                throw new HostedDataException(
                    "Export provider store name is not valid.",
                    "hosted_export_configuration_invalid");
            }

            if (string.IsNullOrWhiteSpace(provider.SchemaVersion) || provider.SchemaVersion.Any(char.IsControl))
            {
                throw new HostedDataException(
                    "Export provider schema version is not valid.",
                    "hosted_export_configuration_invalid");
            }

            if (!map.TryAdd(provider.StoreName, provider))
            {
                throw new HostedDataException(
                    "Export provider store names must be unique.",
                    "hosted_export_configuration_invalid");
            }
        }

        _providers = map;
    }

    public static bool IsEnabled(Func<string, string?>? environment = null) =>
        HostedTenantExportOptions.IsEnabled(environment);

    public async Task<HostedTenantExportResult> ExportAsync(
        HostedTenantExportRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var organizationId = PlatformRules.RequireId(request.OrganizationId, nameof(request.OrganizationId));
        var exportId = request.ExportId is null
            ? PlatformRules.NewId("exp")
            : RequireSafeExportId(request.ExportId);
        var lifetime = request.Lifetime ?? _options.ExportLifetime;
        var downloadLifetime = request.DownloadLifetime ?? _options.DownloadUrlLifetime;
        if (lifetime <= TimeSpan.Zero || lifetime > _options.ExportLifetime)
        {
            throw new HostedDataException(
                "The export lifetime is outside the allowed range.",
                "export_lifetime_invalid");
        }

        if (downloadLifetime <= TimeSpan.Zero
            || downloadLifetime > _options.DownloadUrlLifetime
            || downloadLifetime > lifetime)
        {
            throw new HostedDataException(
                "The export download URL lifetime is outside the allowed range.",
                "export_lifetime_invalid");
        }

        var now = _time.GetUtcNow();
        var job = new ExportJobState(exportId, accountId, organizationId, now);
        if (!_jobs.TryAdd(exportId, job))
        {
            throw new HostedDataException(
                "An export with this id already exists.",
                "export_exists");
        }

        var scope = new ObjectStorageScope(accountId, organizationId);
        var relativeKey = $"exports/{exportId}{HostedTenantExportFormat.FileExtension}";
        var objectWritten = false;
        await RecordAuditAsync(
                "tenant_export.requested",
                "requested",
                accountId,
                organizationId,
                exportId,
                reason: null,
                cancellationToken)
            .ConfigureAwait(false);
        try
        {
            var snapshots = new List<HostedTenantExportStoreSnapshot>();
            foreach (var provider in _providers.Values
                         .Where(item => !IsExcludedStore(item.StoreName))
                         .OrderBy(item => item.StoreName, StringComparer.Ordinal))
            {
                cancellationToken.ThrowIfCancellationRequested();
                EnsureNotCancelled(job);
                var snapshot = await provider.ExportAsync(accountId, organizationId, cancellationToken)
                    .ConfigureAwait(false);
                if (snapshot is null
                    || !string.Equals(snapshot.StoreName, provider.StoreName, StringComparison.Ordinal)
                    || !string.Equals(snapshot.SchemaVersion, provider.SchemaVersion, StringComparison.Ordinal)
                    || snapshot.Records is null
                    || snapshot.Objects is null)
                {
                    throw new HostedDataException(
                        "The export provider returned an invalid snapshot.",
                        "export_provider_invalid");
                }

                snapshots.Add(snapshot);
            }

            var sanitized = HostedExportPackageCodec.Sanitize(
                snapshots,
                accountId,
                organizationId,
                _options);
            var (plainZip, manifest) = HostedExportPackageCodec.BuildPackage(
                exportId,
                now,
                accountId,
                organizationId,
                _options.SourceProvider,
                _options.SourceSchemaVersion,
                _options.EncryptionKeyReference,
                sanitized);
            if (plainZip.LongLength > _options.MaxPackageBytes)
            {
                throw new HostedDataException(
                    "The export package exceeds the configured size limit.",
                    "export_too_large");
            }

            EnsureNotCancelled(job);
            var envelope = HostedExportPackageCodec.Encrypt(plainZip, _options.ExportEncryptionKey);
            var packageSha256 = Convert.ToHexString(SHA256.HashData(envelope)).ToLowerInvariant();
            var expiresAt = now.Add(lifetime);
            var metadata = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["export_id"] = exportId,
                ["format"] = HostedTenantExportFormat.FormatName,
                ["format_version"] = HostedTenantExportFormat.FormatVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["source_provider"] = _options.SourceProvider,
                ["source_schema_version"] = _options.SourceSchemaVersion.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["created_at"] = now.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["expires_at"] = expiresAt.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture),
                ["record_count"] = manifest.TotalRecords.ToString(System.Globalization.CultureInfo.InvariantCulture),
                ["object_count"] = manifest.TotalObjects.ToString(System.Globalization.CultureInfo.InvariantCulture),
            };
            EnsureNotCancelled(job);
            var stored = await _storage.PutAsync(
                    new ObjectStoragePutRequest(
                        scope,
                        relativeKey,
                        envelope,
                        HostedTenantExportFormat.MediaType,
                        ObjectStorageRetentionClass.Export,
                        ExpiresAt: expiresAt,
                        Metadata: metadata),
                    $"export:{exportId}:{manifest.ContentSha256[..16]}",
                    cancellationToken)
                .ConfigureAwait(false);
            objectWritten = true;
            EnsureNotCancelled(job);
            var signedUrl = await _storage.CreateDownloadUrlAsync(
                    scope,
                    relativeKey,
                    now,
                    downloadLifetime,
                    cancellationToken)
                .ConfigureAwait(false);
            EnsureNotCancelled(job);
            job.MarkReady(relativeKey, expiresAt);
            await RecordAuditAsync(
                    "tenant_export.completed",
                    "succeeded",
                    accountId,
                    organizationId,
                    exportId,
                    reason: null,
                    cancellationToken)
                .ConfigureAwait(false);
            return new HostedTenantExportResult(
                exportId,
                HostedTenantExportFormat.FormatName,
                HostedTenantExportFormat.FormatVersion,
                accountId,
                organizationId,
                relativeKey,
                stored.Key,
                envelope.LongLength,
                packageSha256,
                _options.EncryptionKeyReference,
                now,
                expiresAt,
                signedUrl,
                manifest);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            if (objectWritten)
            {
                await TryDeleteObjectAsync(scope, relativeKey).ConfigureAwait(false);
            }

            job.MarkFailed("export_cancelled");
            await RecordAuditAsync(
                    "tenant_export.failed",
                    "failed",
                    accountId,
                    organizationId,
                    exportId,
                    "export_cancelled",
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        catch (HostedDataException exception)
        {
            if (objectWritten)
            {
                await TryDeleteObjectAsync(scope, relativeKey).ConfigureAwait(false);
            }

            job.MarkFailed(exception.Code);
            await RecordAuditAsync(
                    "tenant_export.failed",
                    "failed",
                    accountId,
                    organizationId,
                    exportId,
                    exception.Code,
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        catch (Exception)
        {
            if (objectWritten)
            {
                await TryDeleteObjectAsync(scope, relativeKey).ConfigureAwait(false);
            }

            job.MarkFailed("tenant_export_failed");
            await RecordAuditAsync(
                    "tenant_export.failed",
                    "failed",
                    accountId,
                    organizationId,
                    exportId,
                    "tenant_export_failed",
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw new HostedDataException(
                "The tenant export job failed.",
                "tenant_export_failed");
        }
    }

    public async Task<bool> CancelAsync(string exportId, CancellationToken cancellationToken = default)
    {
        var id = RequireSafeExportId(exportId);
        if (!_jobs.TryGetValue(id, out var job))
        {
            return false;
        }

        var snapshot = job.RequestCancel();
        if (snapshot is null)
        {
            return true;
        }

        if (snapshot.RelativeObjectKey is not null)
        {
            await TryDeleteObjectAsync(
                    new ObjectStorageScope(snapshot.AccountId, snapshot.OrganizationId),
                    snapshot.RelativeObjectKey)
                .ConfigureAwait(false);
        }

        await RecordAuditAsync(
                "tenant_export.cancelled",
                "cancelled",
                snapshot.AccountId,
                snapshot.OrganizationId,
                id,
                "export_cancelled",
                cancellationToken)
            .ConfigureAwait(false);
        return true;
    }

    public async Task<int> CleanupExpiredAsync(
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var expired = 0;
        foreach (var pair in _jobs)
        {
            var job = pair.Value;
            if (!job.TryMarkExpired(now, out var snapshot) || snapshot is null)
            {
                continue;
            }

            if (snapshot.RelativeObjectKey is not null)
            {
                await TryDeleteObjectAsync(
                        new ObjectStorageScope(snapshot.AccountId, snapshot.OrganizationId),
                        snapshot.RelativeObjectKey)
                    .ConfigureAwait(false);
            }

            expired++;
            await RecordAuditAsync(
                    "tenant_export.expired",
                    "expired",
                    snapshot.AccountId,
                    snapshot.OrganizationId,
                    pair.Key,
                    "export_expired",
                    cancellationToken)
                .ConfigureAwait(false);
        }

        return expired;
    }

    public Task<HostedTenantExportJob?> GetJobAsync(
        string exportId,
        CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (!_jobs.TryGetValue(exportId, out var job))
        {
            return Task.FromResult<HostedTenantExportJob?>(null);
        }

        return Task.FromResult<HostedTenantExportJob?>(job.Snapshot());
    }

    public async Task<HostedTenantRestoreResult> RestoreAsync(
        HostedTenantRestoreRequest request,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(request);
        var accountId = PlatformRules.RequireId(request.AccountId, nameof(request.AccountId));
        var organizationId = PlatformRules.RequireId(request.OrganizationId, nameof(request.OrganizationId));
        string relativeObjectKey;
        try
        {
            relativeObjectKey = PlatformRules.RequireRelativeObjectKey(request.RelativeObjectKey);
        }
        catch (PlatformValidationException)
        {
            throw new HostedDataException(
                "The export object key is not valid.",
                "restore_object_key_invalid");
        }

        if (!relativeObjectKey.StartsWith("exports/", StringComparison.Ordinal)
            || !relativeObjectKey.EndsWith(HostedTenantExportFormat.FileExtension, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "Only export objects can be restored.",
                "restore_object_key_invalid");
        }

        if (request.IdempotencyKey is not null)
        {
            try
            {
                _ = PlatformRules.RequireIdempotencyKey(request.IdempotencyKey);
            }
            catch (PlatformValidationException)
            {
                throw new HostedDataException(
                    "The restore idempotency key is not valid.",
                    "restore_idempotency_invalid");
            }
        }

        var scope = new ObjectStorageScope(accountId, organizationId);
        var auditExportId = ExtractExportId(relativeObjectKey);
        await RecordAuditAsync(
                "tenant_restore.requested",
                "requested",
                accountId,
                organizationId,
                auditExportId,
                reason: null,
                cancellationToken)
            .ConfigureAwait(false);
        string stagingRoot = string.Empty;
        var stagings = new List<IHostedTenantRestoreStaging>();
        var committedStagings = new List<IHostedTenantRestoreStaging>();
        var writtenObjectKeys = new List<string>();
        var actualExportId = auditExportId;
        try
        {
            var stored = await _storage.GetAsync(scope, relativeObjectKey, cancellationToken)
                .ConfigureAwait(false)
                ?? throw new HostedDataException(
                    "The export package was not found.",
                    "export_not_found");
            var plainZip = HostedExportPackageCodec.Decrypt(
                stored.Content,
                _options.ExportEncryptionKey);
            stagingRoot = Path.Combine(
                Path.GetTempPath(),
                "cronusflow-sfexport-staging",
                Guid.NewGuid().ToString("N"));
            var verified = await HostedExportPackageCodec.ExtractAndVerifyAsync(
                    plainZip,
                    accountId,
                    organizationId,
                    _options,
                    stagingRoot,
                    cancellationToken)
                .ConfigureAwait(false);
            var manifest = verified.Manifest;
            actualExportId = RequireSafeExportId(manifest.ExportId);
            var manifestHash = verified.ManifestHash;

            var receiptKey = $"{accountId}|{organizationId}|{actualExportId}";
            var durableReceiptRelativeKey = $"{ReceivePrefix}{actualExportId}.json";
            var existingReceipt = await ReadReceiptAsync(
                    scope,
                    durableReceiptRelativeKey,
                    cancellationToken)
                .ConfigureAwait(false);
            if (existingReceipt is null && _receipts.TryGetValue(receiptKey, out var inMemoryReceipt))
            {
                existingReceipt = inMemoryReceipt;
            }

            if (existingReceipt is not null)
            {
                if (!string.Equals(existingReceipt.ManifestHash, manifestHash, StringComparison.Ordinal))
                {
                    throw new HostedDataException(
                        "A different export with this id was already restored.",
                        "restore_conflict");
                }

                await RecordAuditAsync(
                        "tenant_restore.completed",
                        "succeeded",
                        accountId,
                        organizationId,
                        actualExportId,
                        "idempotent_replay",
                        cancellationToken)
                    .ConfigureAwait(false);
                return new HostedTenantRestoreResult(
                    false,
                    true,
                    actualExportId,
                    accountId,
                    organizationId,
                    manifest.Stores.Count,
                    manifest.TotalRecords,
                    manifest.TotalObjects,
                    manifestHash);
            }

            var storeSnapshots = verified.Stores
                .OrderBy(item => item.StoreName, StringComparer.Ordinal)
                .ToArray();
            if (storeSnapshots.Length != manifest.Stores.Count)
            {
                throw new HostedDataException(
                    "The export stores are not valid.",
                    "export_manifest_invalid");
            }

            foreach (var snapshot in storeSnapshots)
            {
                if (IsExcludedStore(snapshot.StoreName))
                {
                    throw new HostedDataException(
                        "Excluded platform or secret stores cannot be restored.",
                        "restore_excluded_store");
                }

                if (!_providers.TryGetValue(snapshot.StoreName, out var provider))
                {
                    throw new HostedDataException(
                        "The export requires a store provider that is not registered.",
                        "restore_provider_missing");
                }

                if (!string.Equals(provider.SchemaVersion, snapshot.SchemaVersion, StringComparison.Ordinal))
                {
                    throw new HostedDataException(
                        "The export store schema is not compatible with this build.",
                        "restore_schema_incompatible");
                }
            }

            foreach (var snapshot in storeSnapshots)
            {
                var provider = _providers[snapshot.StoreName];
                var inspection = await provider
                    .InspectRestoreTargetAsync(accountId, organizationId, cancellationToken)
                    .ConfigureAwait(false);
                if (inspection.HasPartialContent || !inspection.IsEmpty)
                {
                    throw new HostedDataException(
                        "The restore target is not empty; partial overwrite is refused.",
                        "restore_partial_overwrite");
                }
            }

            foreach (var item in storeSnapshots.SelectMany(store => store.Objects))
            {
                var existingObject = await _storage
                    .GetMetadataAsync(scope, item.RelativeKey, cancellationToken)
                    .ConfigureAwait(false);
                if (existingObject is not null)
                {
                    throw new HostedDataException(
                        "The restore target contains an object with the same key; partial overwrite is refused.",
                        "restore_partial_overwrite");
                }
            }

            foreach (var snapshot in storeSnapshots)
            {
                cancellationToken.ThrowIfCancellationRequested();
                var provider = _providers[snapshot.StoreName];
                var staging = await provider
                    .StageRestoreAsync(snapshot, accountId, organizationId, cancellationToken)
                    .ConfigureAwait(false);
                if (staging is null)
                {
                    throw new HostedDataException(
                        "The restore provider returned no staging handle.",
                        "restore_staging_failed");
                }

                stagings.Add(staging);
            }

            try
            {
                // Object content is written before providers commit. If any object
                // write or provider commit fails, every written object is removed
                // and every committed/staged provider is rolled back so a retry
                // does not hit a half-restored target.
                var restoredObjects = 0;
                foreach (var item in storeSnapshots
                             .SelectMany(store => store.Objects)
                             .OrderBy(value => value.RelativeKey, StringComparer.Ordinal))
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    var contentSha = Convert.ToHexString(SHA256.HashData(item.Content ?? []))
                        .ToLowerInvariant();
                    await _storage.PutAsync(
                            new ObjectStoragePutRequest(
                                scope,
                                item.RelativeKey,
                                item.Content ?? [],
                                item.ContentType,
                                item.RetentionClass),
                            $"restore:{HostedObjectStorageKeyRules.ComputeHash(
                                $"{manifest.ExportId}|{item.RelativeKey}|{contentSha}")[..48]}",
                            cancellationToken)
                        .ConfigureAwait(false);
                    writtenObjectKeys.Add(item.RelativeKey);
                    restoredObjects++;
                }

                foreach (var staging in stagings)
                {
                    cancellationToken.ThrowIfCancellationRequested();
                    await staging.CommitAsync(cancellationToken).ConfigureAwait(false);
                    committedStagings.Add(staging);
                }

                var receipt = new RestoreReceipt(
                    manifest.ExportId,
                    manifestHash,
                    accountId,
                    organizationId,
                    _time.GetUtcNow());
                _receipts[receiptKey] = receipt;
                await WriteReceiptAsync(scope, durableReceiptRelativeKey, receipt, cancellationToken)
                    .ConfigureAwait(false);
                _ = restoredObjects;
            }
            catch
            {
                await CompensateRestoreAsync(
                        committedStagings,
                        writtenObjectKeys,
                        scope)
                    .ConfigureAwait(false);
                throw;
            }
            await RecordAuditAsync(
                    "tenant_restore.completed",
                    "succeeded",
                    accountId,
                    organizationId,
                    actualExportId,
                    reason: null,
                    cancellationToken)
                .ConfigureAwait(false);
            return new HostedTenantRestoreResult(
                true,
                false,
                actualExportId,
                accountId,
                organizationId,
                storeSnapshots.Length,
                manifest.TotalRecords,
                manifest.TotalObjects,
                manifestHash);
        }
        catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
        {
            await RecordAuditAsync(
                    "tenant_restore.failed",
                    "failed",
                    accountId,
                    organizationId,
                    actualExportId,
                    "restore_cancelled",
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        catch (HostedDataException exception)
        {
            await RecordAuditAsync(
                    "tenant_restore.failed",
                    "failed",
                    accountId,
                    organizationId,
                    actualExportId,
                    exception.Code,
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw;
        }
        catch (Exception)
        {
            await RecordAuditAsync(
                    "tenant_restore.failed",
                    "failed",
                    accountId,
                    organizationId,
                    actualExportId,
                    "tenant_restore_failed",
                    CancellationToken.None)
                .ConfigureAwait(false);
            throw new HostedDataException(
                "The tenant restore job failed.",
                "tenant_restore_failed");
        }
        finally
        {
            foreach (var staging in stagings)
            {
                try
                {
                    await staging.DisposeAsync().ConfigureAwait(false);
                }
                catch
                {
                    // Disposal after commit/rollback must not hide the restore result.
                }
            }

            if (!string.IsNullOrEmpty(stagingRoot))
            {
                TryDeleteDirectory(stagingRoot);
            }
        }
    }

    private async Task CompensateRestoreAsync(
        List<IHostedTenantRestoreStaging> committedStagings,
        List<string> writtenObjectKeys,
        ObjectStorageScope scope)
    {
        for (var index = committedStagings.Count - 1; index >= 0; index--)
        {
            try
            {
                await committedStagings[index]
                    .RollbackAsync(CancellationToken.None)
                    .ConfigureAwait(false);
            }
            catch
            {
                // Best-effort compensation; the original failure is more useful.
            }
        }

        for (var index = writtenObjectKeys.Count - 1; index >= 0; index--)
        {
            await TryDeleteObjectAsync(scope, writtenObjectKeys[index]).ConfigureAwait(false);
        }
    }

    private async Task<RestoreReceipt?> ReadReceiptAsync(
        ObjectStorageScope scope,
        string relativeKey,
        CancellationToken cancellationToken)
    {
        var read = await _storage.GetAsync(scope, relativeKey, cancellationToken).ConfigureAwait(false);
        if (read is null)
        {
            return null;
        }

        try
        {
            var receipt = JsonSerializer.Deserialize<RestoreReceipt>(read.Content);
            if (receipt is null
                || !string.Equals(receipt.AccountId, scope.AccountId, StringComparison.Ordinal)
                || !string.Equals(receipt.OrganizationId, scope.OrganizationId, StringComparison.Ordinal))
            {
                throw new HostedDataException(
                    "The restore receipt does not match this tenant.",
                    "restore_receipt_invalid");
            }

            return receipt;
        }
        catch (JsonException)
        {
            throw new HostedDataException(
                "The restore receipt is not valid.",
                "restore_receipt_invalid");
        }
    }

    private async Task WriteReceiptAsync(
        ObjectStorageScope scope,
        string relativeKey,
        RestoreReceipt receipt,
        CancellationToken cancellationToken)
    {
        var content = JsonSerializer.SerializeToUtf8Bytes(receipt);
        await _storage.PutAsync(
                new ObjectStoragePutRequest(
                    scope,
                    relativeKey,
                    content,
                    "application/json",
                    ObjectStorageRetentionClass.Temporary,
                    ExpiresAt: _time.GetUtcNow().AddDays(30),
                    Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["receipt_kind"] = "restore",
                        ["manifest_hash"] = receipt.ManifestHash,
                    }),
                $"receipt:{receipt.ManifestHash[..32]}",
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task RecordAuditAsync(
        string action,
        string outcome,
        string accountId,
        string organizationId,
        string exportId,
        string? reason,
        CancellationToken cancellationToken)
    {
        await _audit.RecordAsync(
                new HostedExportAuditEvent(
                    $"aud_{Guid.NewGuid():N}",
                    _time.GetUtcNow(),
                    action,
                    outcome,
                    accountId,
                    organizationId,
                    exportId,
                    reason),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task TryDeleteObjectAsync(ObjectStorageScope scope, string relativeKey)
    {
        try
        {
            await _storage.DeleteAsync(scope, relativeKey, CancellationToken.None).ConfigureAwait(false);
        }
        catch (HostedDataException)
        {
        }
        catch (IOException)
        {
        }
    }

    private bool IsExcludedStore(string storeName)
    {
        var normalized = storeName.Trim().ToLowerInvariant();
        return _options.ExcludedStoreNames
            .Select(item => item.Trim().ToLowerInvariant())
            .Any(item => normalized == item || normalized.Contains(item, StringComparison.Ordinal));
    }

    private static string RequireSafeExportId(string? value)
    {
        if (string.IsNullOrWhiteSpace(value)
            || value.Length > 128
            || !value.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-'))
        {
            throw new HostedDataException("Export id is not valid.", "export_id_invalid");
        }

        return value;
    }

    private static string ExtractExportId(string relativeKey)
    {
        var fileName = relativeKey[(relativeKey.LastIndexOf('/') + 1)..];
        if (fileName.EndsWith(HostedTenantExportFormat.FileExtension, StringComparison.Ordinal))
        {
            fileName = fileName[..^HostedTenantExportFormat.FileExtension.Length];
        }

        return fileName.Length > 0 && fileName.Length <= 128
            && fileName.All(character =>
                char.IsAsciiLetterOrDigit(character) || character is '_' or '.' or '-')
            ? fileName
            : "unknown";
    }

    private static void EnsureNotCancelled(ExportJobState job)
    {
        if (job.IsCancelRequested)
        {
            throw new HostedDataException("The export job was cancelled.", "export_cancelled");
        }
    }

    private static void TryDeleteDirectory(string path)
    {
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, recursive: true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private sealed record RestoreReceipt(
        string ExportId,
        string ManifestHash,
        string AccountId,
        string OrganizationId,
        DateTimeOffset RestoredAt);

    private sealed class ExportJobState
    {
        private readonly object _sync = new();
        private string _state = "running";
        private string? _relativeObjectKey;
        private DateTimeOffset? _expiresAt;
        private string? _errorCode;
        private bool _cancelRequested;

        public ExportJobState(
            string exportId,
            string accountId,
            string organizationId,
            DateTimeOffset createdAt)
        {
            ExportId = exportId;
            AccountId = accountId;
            OrganizationId = organizationId;
            CreatedAt = createdAt;
        }

        public string ExportId { get; }

        public string AccountId { get; }

        public string OrganizationId { get; }

        public DateTimeOffset CreatedAt { get; }

        public bool IsCancelRequested
        {
            get
            {
                lock (_sync)
                {
                    return _cancelRequested;
                }
            }
        }

        public void MarkReady(string relativeObjectKey, DateTimeOffset expiresAt)
        {
            lock (_sync)
            {
                _relativeObjectKey = relativeObjectKey;
                _expiresAt = expiresAt;
                if (!_cancelRequested)
                {
                    _state = "ready";
                }
            }
        }

        public void MarkFailed(string errorCode)
        {
            lock (_sync)
            {
                if (_state == "cancelled")
                {
                    return;
                }

                _errorCode = errorCode;
                _state = _cancelRequested ? "cancelled" : "failed";
            }
        }

        public JobSnapshot? RequestCancel()
        {
            lock (_sync)
            {
                if (_state == "cancelled")
                {
                    return null;
                }

                _cancelRequested = true;
                _state = "cancelled";
                _errorCode = "export_cancelled";
                return new JobSnapshot(AccountId, OrganizationId, _relativeObjectKey);
            }
        }

        public bool TryMarkExpired(DateTimeOffset now, out JobSnapshot? snapshot)
        {
            lock (_sync)
            {
                if (_state != "ready" || _expiresAt is null || _expiresAt > now)
                {
                    snapshot = null;
                    return false;
                }

                _state = "expired";
                _errorCode = "export_expired";
                snapshot = new JobSnapshot(AccountId, OrganizationId, _relativeObjectKey);
                return true;
            }
        }

        public HostedTenantExportJob Snapshot()
        {
            lock (_sync)
            {
                return new HostedTenantExportJob(
                    ExportId,
                    AccountId,
                    OrganizationId,
                    _state,
                    CreatedAt,
                    _expiresAt,
                    _relativeObjectKey,
                    _errorCode);
            }
        }

        public sealed record JobSnapshot(
            string AccountId,
            string OrganizationId,
            string? RelativeObjectKey);
    }
}
