using System.Collections.Concurrent;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CronusFlow.Platform;

namespace CronusFlow.HostedData.Storage;

/// <summary>
/// Hosted object-storage adapter behind the Phase 1 <see cref="IObjectStorage"/>
/// contract. Objects are stored under tenant-prefixed opaque keys with metadata
/// sidecars, tenant-bound signed download URLs and per-tenant quota checks.
/// No raw filesystem path is ever returned or written to diagnostics.
/// </summary>
public sealed class HostedObjectStorageAdapter : IHostedObjectStorage, IHostedTenantBoundSignedUrls
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web);

    private readonly HostedObjectStorageOptions _options;
    private readonly TimeProvider _time;
    private readonly string _root;
    private readonly string _contentRoot;
    private readonly string _metadataRoot;
    private readonly string _idempotencyRoot;
    private readonly string _tempRoot;
    private readonly string _lockRoot;
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _locks = new(StringComparer.Ordinal);

    public HostedObjectStorageAdapter(
        HostedObjectStorageOptions options,
        TimeProvider? time = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        if (!options.Enabled)
        {
            throw new HostedDataException(
                $"Hosted object storage is disabled by feature flag {HostedObjectStorageOptions.EnableEnvironmentVariable}.",
                "hosted_object_storage_disabled");
        }

        options.Validate();
        _options = options;
        _time = time ?? TimeProvider.System;
        _root = Path.GetFullPath(options.RootDirectory);
        _contentRoot = Path.Combine(_root, "content");
        _metadataRoot = Path.Combine(_root, "metadata");
        _idempotencyRoot = Path.Combine(_root, "idempotency");
        _tempRoot = Path.Combine(_root, "tmp");
        _lockRoot = Path.Combine(_root, "locks");
        Directory.CreateDirectory(_contentRoot);
        Directory.CreateDirectory(_metadataRoot);
        Directory.CreateDirectory(_idempotencyRoot);
        Directory.CreateDirectory(_tempRoot);
        Directory.CreateDirectory(_lockRoot);
    }

    public long DefaultQuotaBytes => _options.DefaultQuotaBytes;

    public long GetQuotaBytes(ObjectStorageScope scope)
    {
        RequireScope(scope);
        var key = HostedObjectStorageKeyRules.QuotaKey(scope.AccountId, scope.OrganizationId);
        return _options.QuotaOverrides.TryGetValue(key, out var quota)
            ? quota
            : _options.DefaultQuotaBytes;
    }

    public async Task<ObjectStorageObject> PutAsync(
        ObjectStoragePutRequest request,
        string idempotencyKey,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(request);
        var key = ObjectStorageContract.ValidatePutRequest(request, idempotencyKey);
        var scope = request.Scope;
        RequireScope(scope);
        var relativeKey = PlatformRules.RequireRelativeObjectKey(request.RelativeKey);
        HostedObjectStorageKeyRules.RequireNoSecretMarkers(relativeKey, request.Metadata);
        if (request.Content.LongLength > _options.MaxObjectBytes)
        {
            throw new HostedDataException(
                "Object content exceeds the hosted object size limit.",
                "object_too_large");
        }

        var now = _time.GetUtcNow();
        if (request.ExpiresAt is not null && request.ExpiresAt <= now)
        {
            throw new HostedDataException(
                "Object expiry must be in the future.",
                "object_expired");
        }

        var contentBytes = request.Content;
        var sha256 = Convert.ToHexString(SHA256.HashData(contentBytes)).ToLowerInvariant();
        var fingerprint = ComputeFingerprint(request, sha256);
        var idempotencyPath = IdempotencyPath(scope, key);
        await using var tenantLock = await AcquireTenantWriteLockAsync(scope, cancellationToken)
            .ConfigureAwait(false);
        var idempotencyLock = LockFor($"idem|{scope.AccountId}|{scope.OrganizationId}|{key}");
        await idempotencyLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            if (File.Exists(idempotencyPath))
            {
                var existing = await ReadIdempotencyAsync(idempotencyPath, cancellationToken)
                    .ConfigureAwait(false);
                if (existing is not null)
                {
                    if (!string.Equals(existing.Fingerprint, fingerprint, StringComparison.Ordinal))
                    {
                        throw new HostedDataException(
                            "The object storage idempotency key was used for a different request.",
                            "idempotency_conflict");
                    }

                    var replay = await GetMetadataInternalAsync(scope, existing.RelativeKey, now, cancellationToken)
                        .ConfigureAwait(false);
                    if (replay is not null)
                    {
                        return replay;
                    }
                }

                File.Delete(idempotencyPath);
            }

            var objectLock = LockFor($"obj|{scope.AccountId}|{scope.OrganizationId}|{relativeKey}");
            await objectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
            try
            {
                var existingInfo = await GetMetadataInternalAsync(scope, relativeKey, now, cancellationToken)
                    .ConfigureAwait(false);
                var usage = await GetUsageInternalAsync(scope, excludeRelativeKey: relativeKey, now, cancellationToken)
                    .ConfigureAwait(false);
                var quota = GetQuotaBytes(scope);
                var newBytes = usage.TotalBytes + contentBytes.LongLength;
                if (newBytes > quota)
                {
                    throw new HostedDataException(
                        "The tenant object storage quota would be exceeded.",
                        "quota_exceeded");
                }

                var objectCount = usage.ObjectCount + (existingInfo is null ? 1 : 0);
                if (objectCount > _options.MaxObjectsPerTenant)
                {
                    throw new HostedDataException(
                        "The tenant object count limit would be exceeded.",
                        "object_count_limit");
                }

                var stored = new StoredObjectMetadata
                {
                    ScopeAccountId = scope.AccountId,
                    ScopeOrganizationId = scope.OrganizationId,
                    RelativeKey = relativeKey,
                    Key = ObjectStorageContract.BuildKey(scope, relativeKey),
                    SizeBytes = contentBytes.LongLength,
                    Sha256 = sha256,
                    ContentType = request.ContentType,
                    RetentionClass = (int)request.RetentionClass,
                    CreatedAt = now,
                    ExpiresAt = request.ExpiresAt,
                    Metadata = request.Metadata is null
                        ? null
                        : new Dictionary<string, string>(request.Metadata, StringComparer.Ordinal),
                };

                var contentPath = ContentPath(scope, relativeKey);
                var metadataPath = MetadataPath(scope, relativeKey);
                Directory.CreateDirectory(Path.GetDirectoryName(contentPath)!);
                Directory.CreateDirectory(Path.GetDirectoryName(metadataPath)!);
                var contentTemp = TempPath();
                var metadataTemp = TempPath();
                try
                {
                    await File.WriteAllBytesAsync(contentTemp, contentBytes, cancellationToken)
                        .ConfigureAwait(false);
                    await File.WriteAllBytesAsync(
                            metadataTemp,
                            JsonSerializer.SerializeToUtf8Bytes(stored, Json),
                            cancellationToken)
                        .ConfigureAwait(false);
                    File.Move(contentTemp, contentPath, overwrite: true);
                    File.Move(metadataTemp, metadataPath, overwrite: true);
                }
                finally
                {
                    TryDeleteFile(contentTemp);
                    TryDeleteFile(metadataTemp);
                }

                var idempotencyRecord = new IdempotencyRecord
                {
                    Fingerprint = fingerprint,
                    RelativeKey = relativeKey,
                    CreatedAt = now,
                };
                Directory.CreateDirectory(Path.GetDirectoryName(idempotencyPath)!);
                var idemTemp = TempPath();
                try
                {
                    await File.WriteAllBytesAsync(
                            idemTemp,
                            JsonSerializer.SerializeToUtf8Bytes(idempotencyRecord, Json),
                            cancellationToken)
                        .ConfigureAwait(false);
                    File.Move(idemTemp, idempotencyPath, overwrite: true);
                }
                finally
                {
                    TryDeleteFile(idemTemp);
                }

                return ToObject(stored);
            }
            finally
            {
                objectLock.Release();
            }
        }
        finally
        {
            idempotencyLock.Release();
        }
    }

    public async Task<ObjectStorageObject?> GetMetadataAsync(
        ObjectStorageScope scope,
        string relativeKey,
        CancellationToken cancellationToken)
    {
        RequireScope(scope);
        var key = PlatformRules.RequireRelativeObjectKey(relativeKey);
        return await GetMetadataInternalAsync(scope, key, _time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<ObjectStorageRead?> GetAsync(
        ObjectStorageScope scope,
        string relativeKey,
        CancellationToken cancellationToken)
    {
        RequireScope(scope);
        var key = PlatformRules.RequireRelativeObjectKey(relativeKey);
        var metadata = await GetMetadataInternalAsync(scope, key, _time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        if (metadata is null)
        {
            return null;
        }

        var contentPath = ContentPath(scope, key);
        if (!File.Exists(contentPath))
        {
            return null;
        }

        var content = await File.ReadAllBytesAsync(contentPath, cancellationToken).ConfigureAwait(false);
        if (content.LongLength != metadata.SizeBytes
            || !string.Equals(
                Convert.ToHexString(SHA256.HashData(content)).ToLowerInvariant(),
                metadata.Sha256,
                StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "Stored object content failed integrity verification.",
                "object_corrupt");
        }

        return new ObjectStorageRead(metadata, content);
    }

    public async Task<HostedObjectStream?> OpenReadAsync(
        ObjectStorageScope scope,
        string relativeKey,
        long? rangeStart = null,
        CancellationToken cancellationToken = default)
    {
        RequireScope(scope);
        var key = PlatformRules.RequireRelativeObjectKey(relativeKey);
        var metadata = await GetMetadataInternalAsync(scope, key, _time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
        if (metadata is null)
        {
            return null;
        }

        if (rangeStart is not null
            && (rangeStart < 0 || (metadata.SizeBytes > 0 && rangeStart >= metadata.SizeBytes)
                || (metadata.SizeBytes == 0 && rangeStart != 0)))
        {
            throw new HostedDataException("Object read range is not valid.", "range_invalid");
        }

        var contentPath = ContentPath(scope, key);
        if (!File.Exists(contentPath))
        {
            return null;
        }

        var stream = new FileStream(
            contentPath,
            FileMode.Open,
            FileAccess.Read,
            FileShare.Read,
            bufferSize: 81920,
            useAsync: true);
        try
        {
            if (rangeStart is not null && rangeStart.Value > 0)
            {
                stream.Seek(rangeStart.Value, SeekOrigin.Begin);
            }

            return new HostedObjectStream(metadata, stream, rangeStart);
        }
        catch
        {
            await stream.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    public async Task<HostedSignedUrl> CreateDownloadUrlAsync(
        ObjectStorageScope scope,
        string relativeKey,
        DateTimeOffset now,
        TimeSpan lifetime,
        CancellationToken cancellationToken = default)
    {
        RequireScope(scope);
        var key = PlatformRules.RequireRelativeObjectKey(relativeKey);
        if (lifetime <= TimeSpan.Zero || lifetime > _options.MaxSignedUrlLifetime)
        {
            throw new HostedDataException(
                "Signed URL lifetime is outside the allowed range.",
                "signed_url_lifetime_invalid");
        }

        var metadata = await GetMetadataInternalAsync(scope, key, now, cancellationToken)
            .ConfigureAwait(false)
            ?? throw new HostedDataException("The object was not found.", "object_not_found");
        var expiresAt = now.Add(lifetime);
        if (metadata.ExpiresAt is not null && expiresAt > metadata.ExpiresAt.Value)
        {
            expiresAt = metadata.ExpiresAt.Value;
        }

        if (expiresAt <= now)
        {
            throw new HostedDataException("The object has expired.", "object_expired");
        }

        var issuedUnix = now.ToUnixTimeSeconds();
        var expiresUnix = expiresAt.ToUnixTimeSeconds();
        if (expiresUnix <= issuedUnix)
        {
            expiresUnix = issuedUnix + 1;
        }

        var nonce = Convert.ToHexString(RandomNumberGenerator.GetBytes(8)).ToLowerInvariant();
        var payload = string.Join(
            '|',
            scope.AccountId,
            scope.OrganizationId,
            key,
            issuedUnix.ToString(System.Globalization.CultureInfo.InvariantCulture),
            expiresUnix.ToString(System.Globalization.CultureInfo.InvariantCulture),
            nonce);
        var payloadBytes = Encoding.UTF8.GetBytes(payload);
        var payloadToken = Base64UrlEncode(payloadBytes);
        var signature = Base64UrlEncode(HMACSHA256.HashData(_options.SigningKey, payloadBytes));
        var url = $"{_options.PublicBaseUrl.TrimEnd('/')}/objects/{payloadToken}.{signature}";
        var issuedAt = DateTimeOffset.FromUnixTimeSeconds(issuedUnix);
        return new HostedSignedUrl(
            url,
            scope.AccountId,
            scope.OrganizationId,
            key,
            issuedAt,
            DateTimeOffset.FromUnixTimeSeconds(expiresUnix));
    }

    public async Task<ObjectStorageRead?> ReadSignedUrlAsync(
        string signedUrl,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        if (!TryParseSignedUrl(signedUrl, now, out var scope, out var relativeKey))
        {
            return null;
        }

        return await GetAsync(scope, relativeKey, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>
    /// Verifies a signed URL only for the server-verified caller tenant. A URL
    /// issued for another account or organization is rejected even when its
    /// signature is valid and unexpired.
    /// </summary>
    public async Task<ObjectStorageRead?> ReadSignedUrlAsync(
        string signedUrl,
        ObjectStorageScope callerScope,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        RequireScope(callerScope);
        if (!TryParseSignedUrl(signedUrl, now, out var scope, out var relativeKey))
        {
            return null;
        }

        if (!string.Equals(scope.AccountId, callerScope.AccountId, StringComparison.Ordinal)
            || !string.Equals(scope.OrganizationId, callerScope.OrganizationId, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The signed URL is not valid for the caller tenant.",
                "signed_url_tenant_mismatch");
        }

        return await GetAsync(scope, relativeKey, cancellationToken).ConfigureAwait(false);
    }

    public async Task<HostedStorageUsage> GetUsageAsync(
        ObjectStorageScope scope,
        CancellationToken cancellationToken = default)
    {
        RequireScope(scope);
        return await GetUsageInternalAsync(scope, excludeRelativeKey: null, _time.GetUtcNow(), cancellationToken)
            .ConfigureAwait(false);
    }

    public async Task<IReadOnlyList<ObjectStorageObject>> ListAsync(
        ObjectStorageScope scope,
        string? relativePrefix = null,
        int limit = 1000,
        CancellationToken cancellationToken = default)
    {
        RequireScope(scope);
        if (limit is < 1 or > 10_000)
        {
            throw new ArgumentOutOfRangeException(nameof(limit));
        }

        var prefix = relativePrefix is null
            ? null
            : PlatformRules.RequireRelativeObjectKey(relativePrefix);
        var now = _time.GetUtcNow();
        var tenantRoot = TenantContentDirectory(scope);
        if (!Directory.Exists(tenantRoot))
        {
            return [];
        }

        var results = new List<ObjectStorageObject>();
        foreach (var file in Directory.EnumerateFiles(tenantRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var key = Path.GetRelativePath(tenantRoot, file).Replace('\\', '/');
            if (prefix is not null
                && !(key.Equals(prefix, StringComparison.Ordinal)
                    || key.StartsWith(prefix + "/", StringComparison.Ordinal)))
            {
                continue;
            }

            var metadata = await GetMetadataInternalAsync(scope, key, now, cancellationToken)
                .ConfigureAwait(false);
            if (metadata is not null)
            {
                results.Add(metadata);
            }
        }

        return results
            .OrderBy(item => item.RelativeKey, StringComparer.Ordinal)
            .Take(limit)
            .ToArray();
    }

    public async Task<bool> DeleteAsync(
        ObjectStorageScope scope,
        string relativeKey,
        CancellationToken cancellationToken)
    {
        RequireScope(scope);
        var key = PlatformRules.RequireRelativeObjectKey(relativeKey);
        cancellationToken.ThrowIfCancellationRequested();
        await using var tenantLock = await AcquireTenantWriteLockAsync(scope, cancellationToken)
            .ConfigureAwait(false);
        var objectLock = LockFor($"obj|{scope.AccountId}|{scope.OrganizationId}|{key}");
        await objectLock.WaitAsync(cancellationToken).ConfigureAwait(false);
        try
        {
            var contentPath = ContentPath(scope, key);
            var metadataPath = MetadataPath(scope, key);
            var existed = File.Exists(contentPath) || File.Exists(metadataPath);
            TryDeleteFile(contentPath);
            TryDeleteFile(metadataPath);

            // Delete idempotency claims for this object so a later Put with the
            // same key is a new request instead of a stale replay/conflict.
            var idempotencyRoot = TenantIdempotencyDirectory(scope);
            if (Directory.Exists(idempotencyRoot))
            {
                foreach (var file in Directory.EnumerateFiles(idempotencyRoot, "*.json", SearchOption.TopDirectoryOnly))
                {
                    try
                    {
                        var record = await ReadIdempotencyAsync(file, cancellationToken).ConfigureAwait(false);
                        if (record is not null
                            && string.Equals(record.RelativeKey, key, StringComparison.Ordinal))
                        {
                            TryDeleteFile(file);
                        }
                    }
                    catch (IOException)
                    {
                    }
                }
            }

            await Task.CompletedTask.ConfigureAwait(false);
            return existed;
        }
        finally
        {
            objectLock.Release();
        }
    }

    public async Task<int> DeleteTenantAsync(
        ObjectStorageScope scope,
        CancellationToken cancellationToken = default)
    {
        RequireScope(scope);
        cancellationToken.ThrowIfCancellationRequested();
        await using var tenantLock = await AcquireTenantWriteLockAsync(scope, cancellationToken)
            .ConfigureAwait(false);
        var removed = 0;
        var tenantRoot = TenantContentDirectory(scope);
        if (Directory.Exists(tenantRoot))
        {
            removed = Directory.EnumerateFiles(tenantRoot, "*", SearchOption.AllDirectories).Count();
            Directory.Delete(tenantRoot, recursive: true);
        }

        var metadataRoot = TenantMetadataDirectory(scope);
        if (Directory.Exists(metadataRoot))
        {
            Directory.Delete(metadataRoot, recursive: true);
        }

        var idempotencyRoot = TenantIdempotencyDirectory(scope);
        if (Directory.Exists(idempotencyRoot))
        {
            Directory.Delete(idempotencyRoot, recursive: true);
        }

        await Task.CompletedTask.ConfigureAwait(false);
        return removed;
    }

    /// <summary>
    /// Verifies the signature and lifetime of a signed object URL and returns
    /// the tenant scope bound into it. Used by host middleware to select the
    /// tenant before the object route runs; the route still re-checks caller scope.
    /// </summary>
    public bool TryResolveSignedUrlScope(
        string signedUrl,
        DateTimeOffset now,
        out ObjectStorageScope scope)
    {
        if (TryParseSignedUrl(signedUrl, now, out scope, out _))
        {
            return true;
        }

        scope = null!;
        return false;
    }

    private bool TryParseSignedUrl(
        string signedUrl,
        DateTimeOffset now,
        out ObjectStorageScope scope,
        out string relativeKey)
    {
        scope = null!;
        relativeKey = string.Empty;
        if (string.IsNullOrWhiteSpace(signedUrl) || signedUrl.Length > 4096)
        {
            return false;
        }

        if (!Uri.TryCreate(signedUrl, UriKind.Absolute, out var uri)
            || (uri.Scheme != Uri.UriSchemeHttps && uri.Scheme != Uri.UriSchemeHttp))
        {
            return false;
        }

        var path = uri.AbsolutePath;
        var marker = "/objects/";
        var index = path.LastIndexOf(marker, StringComparison.Ordinal);
        if (index < 0)
        {
            return false;
        }

        var token = path[(index + marker.Length)..];
        var separator = token.IndexOf('.');
        if (separator <= 0 || separator != token.LastIndexOf('.') || separator == token.Length - 1)
        {
            return false;
        }

        byte[] payloadBytes;
        byte[] signature;
        try
        {
            payloadBytes = Base64UrlDecode(token[..separator]);
            signature = Base64UrlDecode(token[(separator + 1)..]);
        }
        catch (FormatException)
        {
            return false;
        }

        var expected = HMACSHA256.HashData(_options.SigningKey, payloadBytes);
        if (signature.Length != expected.Length
            || !CryptographicOperations.FixedTimeEquals(signature, expected))
        {
            return false;
        }

        string payload;
        try
        {
            payload = Encoding.UTF8.GetString(payloadBytes);
        }
        catch (DecoderFallbackException)
        {
            return false;
        }

        var parts = payload.Split('|');
        if (parts.Length != 6)
        {
            return false;
        }

        if (!long.TryParse(parts[3], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var issuedUnix)
            || !long.TryParse(parts[4], System.Globalization.NumberStyles.Integer, System.Globalization.CultureInfo.InvariantCulture, out var expiresUnix))
        {
            return false;
        }

        var issued = DateTimeOffset.FromUnixTimeSeconds(issuedUnix);
        var expires = DateTimeOffset.FromUnixTimeSeconds(expiresUnix);
        if (expires <= now || issued > now.AddMinutes(5))
        {
            return false;
        }

        try
        {
            scope = new ObjectStorageScope(
                PlatformRules.RequireId(parts[0], nameof(parts)),
                PlatformRules.RequireId(parts[1], nameof(parts)));
            relativeKey = PlatformRules.RequireRelativeObjectKey(parts[2]);
        }
        catch (PlatformValidationException)
        {
            return false;
        }

        return true;
    }

    private async Task<ObjectStorageObject?> GetMetadataInternalAsync(
        ObjectStorageScope scope,
        string relativeKey,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var metadataPath = MetadataPath(scope, relativeKey);
        if (!File.Exists(metadataPath))
        {
            return null;
        }

        StoredObjectMetadata stored;
        try
        {
            var bytes = await File.ReadAllBytesAsync(metadataPath, cancellationToken).ConfigureAwait(false);
            stored = JsonSerializer.Deserialize<StoredObjectMetadata>(bytes, Json)
                ?? throw new JsonException("Metadata is empty.");
        }
        catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
        {
            throw new HostedDataException(
                "Stored object metadata is not valid.",
                "object_metadata_invalid");
        }

        if (!string.Equals(stored.ScopeAccountId, scope.AccountId, StringComparison.Ordinal)
            || !string.Equals(stored.ScopeOrganizationId, scope.OrganizationId, StringComparison.Ordinal)
            || !string.Equals(stored.RelativeKey, relativeKey, StringComparison.Ordinal)
            || !string.Equals(
                stored.Key,
                ObjectStorageContract.BuildKey(scope, relativeKey),
                StringComparison.Ordinal)
            || stored.SizeBytes < 0
            || string.IsNullOrWhiteSpace(stored.Sha256))
        {
            throw new HostedDataException(
                "Stored object metadata does not match its tenant scope.",
                "object_metadata_invalid");
        }

        if (stored.ExpiresAt is not null && stored.ExpiresAt <= now)
        {
            TryDeleteFile(metadataPath);
            TryDeleteFile(ContentPath(scope, relativeKey));
            return null;
        }

        return ToObject(stored);
    }

    private async Task<HostedStorageUsage> GetUsageInternalAsync(
        ObjectStorageScope scope,
        string? excludeRelativeKey,
        DateTimeOffset now,
        CancellationToken cancellationToken)
    {
        var tenantRoot = TenantContentDirectory(scope);
        if (!Directory.Exists(tenantRoot))
        {
            return new HostedStorageUsage(scope.AccountId, scope.OrganizationId, 0, 0);
        }

        var count = 0;
        long total = 0;
        foreach (var file in Directory.EnumerateFiles(tenantRoot, "*", SearchOption.AllDirectories))
        {
            cancellationToken.ThrowIfCancellationRequested();
            var relativeKey = Path.GetRelativePath(tenantRoot, file).Replace('\\', '/');
            if (excludeRelativeKey is not null
                && string.Equals(relativeKey, excludeRelativeKey, StringComparison.Ordinal))
            {
                continue;
            }

            var metadata = await GetMetadataInternalAsync(scope, relativeKey, now, cancellationToken)
                .ConfigureAwait(false);
            if (metadata is null)
            {
                continue;
            }

            count++;
            total += metadata.SizeBytes;
        }

        return new HostedStorageUsage(scope.AccountId, scope.OrganizationId, count, total);
    }

    private static string ComputeFingerprint(ObjectStoragePutRequest request, string sha256)
    {
        var builder = new StringBuilder();
        builder.Append(request.RelativeKey).Append('\n')
            .Append(sha256).Append('\n')
            .Append(request.ContentType).Append('\n')
            .Append((int)request.RetentionClass).Append('\n')
            .Append(request.ExpiresAt?.ToUniversalTime().ToString("O", System.Globalization.CultureInfo.InvariantCulture) ?? "-")
            .Append('\n');
        if (request.Metadata is not null)
        {
            foreach (var pair in request.Metadata.OrderBy(item => item.Key, StringComparer.Ordinal))
            {
                builder.Append(pair.Key).Append('=').Append(pair.Value).Append('\n');
            }
        }

        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(builder.ToString())))
            .ToLowerInvariant();
    }

    private async Task<IdempotencyRecord?> ReadIdempotencyAsync(
        string path,
        CancellationToken cancellationToken)
    {
        try
        {
            var bytes = await File.ReadAllBytesAsync(path, cancellationToken).ConfigureAwait(false);
            return JsonSerializer.Deserialize<IdempotencyRecord>(bytes, Json);
        }
        catch (JsonException)
        {
            return null;
        }
        catch (IOException)
        {
            return null;
        }
    }

    private static ObjectStorageObject ToObject(StoredObjectMetadata stored) =>
        new(
            stored.ScopeAccountId,
            stored.ScopeOrganizationId,
            stored.RelativeKey,
            stored.Key,
            stored.SizeBytes,
            stored.Sha256,
            stored.ContentType,
            (ObjectStorageRetentionClass)stored.RetentionClass,
            stored.CreatedAt,
            stored.ExpiresAt,
            stored.Metadata is null
                ? new Dictionary<string, string>(StringComparer.Ordinal)
                : new Dictionary<string, string>(stored.Metadata, StringComparer.Ordinal));

    private static void RequireScope(ObjectStorageScope scope)
    {
        PlatformRules.RequireObjectStorageScope(scope);
    }

    private string ContentPath(ObjectStorageScope scope, string relativeKey) =>
        SafeUnderRoot(Path.Combine(
            TenantContentDirectory(scope),
            relativeKey.Replace('/', Path.DirectorySeparatorChar)));

    private string MetadataPath(ObjectStorageScope scope, string relativeKey) =>
        SafeUnderRoot(Path.Combine(
            TenantMetadataDirectory(scope),
            (relativeKey + ".json").Replace('/', Path.DirectorySeparatorChar)));

    private string IdempotencyPath(ObjectStorageScope scope, string idempotencyKey) =>
        SafeUnderRoot(Path.Combine(
            TenantIdempotencyDirectory(scope),
            HostedObjectStorageKeyRules.ComputeHash(idempotencyKey) + ".json"));

    private string TenantContentDirectory(ObjectStorageScope scope) =>
        SafeUnderRoot(Path.Combine(_contentRoot, "tenants", scope.AccountId, scope.OrganizationId));

    private string TenantMetadataDirectory(ObjectStorageScope scope) =>
        SafeUnderRoot(Path.Combine(_metadataRoot, "tenants", scope.AccountId, scope.OrganizationId, "objects"));

    private string TenantIdempotencyDirectory(ObjectStorageScope scope) =>
        SafeUnderRoot(Path.Combine(_idempotencyRoot, "tenants", scope.AccountId, scope.OrganizationId));

    private string TempPath() => Path.Combine(_tempRoot, $"obj_{Guid.NewGuid():N}.tmp");

    private string SafeUnderRoot(string path)
    {
        var full = Path.GetFullPath(path);
        var rootWithSeparator = _root.EndsWith(Path.DirectorySeparatorChar)
            ? _root
            : _root + Path.DirectorySeparatorChar;
        if (!full.StartsWith(rootWithSeparator, StringComparison.OrdinalIgnoreCase)
            && !string.Equals(full, _root, StringComparison.OrdinalIgnoreCase))
        {
            throw new HostedDataException(
                "Object key escapes the hosted storage root.",
                "object_key_traversal");
        }

        return full;
    }

    private SemaphoreSlim LockFor(string key) =>
        _locks.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));

    private async Task<IAsyncDisposable> AcquireTenantWriteLockAsync(
        ObjectStorageScope scope,
        CancellationToken cancellationToken)
    {
        var lockKey = $"tenant|{scope.AccountId}|{scope.OrganizationId}";
        var gate = LockFor(lockKey);
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        FileStream? fileLock = null;
        try
        {
            var path = Path.Combine(
                _lockRoot,
                $"tenant-{HostedObjectStorageKeyRules.ComputeHash(HostedObjectStorageKeyRules.QuotaKey(
                    scope.AccountId, scope.OrganizationId))[..32]}.lock");
            var deadline = DateTimeOffset.UtcNow.AddSeconds(10);
            while (fileLock is null)
            {
                cancellationToken.ThrowIfCancellationRequested();
                try
                {
                    fileLock = new FileStream(
                        path,
                        FileMode.OpenOrCreate,
                        FileAccess.ReadWrite,
                        FileShare.None,
                        bufferSize: 1,
                        useAsync: true);
                }
                catch (IOException)
                {
                    if (DateTimeOffset.UtcNow >= deadline)
                    {
                        throw new HostedDataException(
                            "The tenant object storage lock could not be acquired.",
                            "object_storage_busy");
                    }

                    await Task.Delay(25, cancellationToken).ConfigureAwait(false);
                }
            }

            return new TenantWriteLock(fileLock, gate);
        }
        catch
        {
            fileLock?.Dispose();
            gate.Release();
            throw;
        }
    }

    private sealed class TenantWriteLock : IAsyncDisposable
    {
        private readonly FileStream _fileLock;
        private readonly SemaphoreSlim _gate;
        private int _disposed;

        public TenantWriteLock(FileStream fileLock, SemaphoreSlim gate)
        {
            _fileLock = fileLock;
            _gate = gate;
        }

        public ValueTask DisposeAsync()
        {
            if (Interlocked.Exchange(ref _disposed, 1) == 0)
            {
                try
                {
                    _fileLock.Dispose();
                }
                finally
                {
                    _gate.Release();
                }
            }

            return ValueTask.CompletedTask;
        }
    }

    private static void TryDeleteFile(string path)
    {
        try
        {
            if (File.Exists(path))
            {
                File.Delete(path);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string Base64UrlEncode(byte[] bytes) =>
        Convert.ToBase64String(bytes).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    private static byte[] Base64UrlDecode(string value)
    {
        var padded = value.Replace('-', '+').Replace('_', '/');
        padded = (padded.Length % 4) switch
        {
            0 => padded,
            2 => padded + "==",
            3 => padded + "=",
            _ => throw new FormatException("Invalid base64url length."),
        };
        return Convert.FromBase64String(padded);
    }

    private sealed class StoredObjectMetadata
    {
        public string ScopeAccountId { get; set; } = string.Empty;
        public string ScopeOrganizationId { get; set; } = string.Empty;
        public string RelativeKey { get; set; } = string.Empty;
        public string Key { get; set; } = string.Empty;
        public long SizeBytes { get; set; }
        public string Sha256 { get; set; } = string.Empty;
        public string ContentType { get; set; } = string.Empty;
        public int RetentionClass { get; set; }
        public DateTimeOffset CreatedAt { get; set; }
        public DateTimeOffset? ExpiresAt { get; set; }
        public Dictionary<string, string>? Metadata { get; set; }
    }

    private sealed class IdempotencyRecord
    {
        public string Fingerprint { get; set; } = string.Empty;
        public string RelativeKey { get; set; } = string.Empty;
        public DateTimeOffset CreatedAt { get; set; }
    }
}
