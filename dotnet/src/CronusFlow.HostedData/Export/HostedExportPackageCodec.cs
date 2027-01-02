using System.IO.Compression;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using CronusFlow.HostedData.Storage;
using CronusFlow.Platform;

namespace CronusFlow.HostedData.Export;

internal sealed record VerifiedExportPackage(
    HostedExportManifest Manifest,
    string ManifestHash,
    IReadOnlyList<HostedTenantExportStoreSnapshot> Stores,
    string StagingDirectory);

internal static class HostedExportPackageCodec
{
    private static readonly JsonSerializerOptions Json = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private static readonly JsonSerializerOptions ManifestJson = new(JsonSerializerDefaults.Web)
    {
        WriteIndented = false,
    };

    private static readonly string[] SensitivePropertyMarkers =
    [
        "secret",
        "password",
        "passwd",
        "credential",
        "privatekey",
        "apikey",
        "accesstoken",
        "refreshtoken",
        "token",
        "authorization",
        "cookie",
        "encryptionkey",
    ];

    private static readonly string[] RuntimeRecordMarkers =
    [
        "secret",
        "credential",
        "oauthstate",
        "idempotency",
        "ratelimit",
        "lease",
        "outbox",
        "session",
        "runtimeadmission",
        "mergestate",
        "lock",
    ];

    public static IReadOnlyList<HostedTenantExportStoreSnapshot> Sanitize(
        IReadOnlyList<HostedTenantExportStoreSnapshot> stores,
        string accountId,
        string organizationId,
        HostedTenantExportOptions options)
    {
        var result = new List<HostedTenantExportStoreSnapshot>(stores.Count);
        foreach (var store in stores)
        {
            var records = new List<HostedTenantExportRecord>();
            foreach (var record in store.Records ?? [])
            {
                if (IsRuntimeRecordType(record.RecordType, options)
                    || string.IsNullOrWhiteSpace(record.RecordId)
                    || record.RecordId.Length > 256
                    || string.IsNullOrWhiteSpace(record.RecordType)
                    || record.RecordType.Length > 128)
                {
                    continue;
                }

                if (!TrySanitizePayload(
                        record.PayloadJson,
                        accountId,
                        organizationId,
                        out var sanitizedPayload))
                {
                    continue;
                }

                records.Add(record with { PayloadJson = sanitizedPayload });
            }

            var objects = new List<HostedTenantExportObject>();
            foreach (var item in store.Objects ?? [])
            {
                if (string.IsNullOrWhiteSpace(item.RelativeKey)
                    || string.IsNullOrWhiteSpace(item.ContentType)
                    || item.ContentType.Length > ObjectStorageContract.MaxContentTypeLength
                    || item.ContentType.Any(char.IsControl)
                    || !item.ContentType.Contains('/', StringComparison.Ordinal))
                {
                    throw new HostedDataException(
                        "Export object metadata is not valid.",
                        "export_object_invalid");
                }

                string relativeKey;
                try
                {
                    relativeKey = PlatformRules.RequireRelativeObjectKey(item.RelativeKey);
                }
                catch (PlatformValidationException)
                {
                    throw new HostedDataException(
                        "Export object key is not valid.",
                        "export_object_invalid");
                }

                if (relativeKey.Split('/').Any(HostedObjectStorageKeyRules.ContainsSecretMarker))
                {
                    continue;
                }

                objects.Add(item with { RelativeKey = relativeKey });
            }

            var orderedRecords = records
                .OrderBy(item => item.RecordType, StringComparer.Ordinal)
                .ThenBy(item => item.RecordId, StringComparer.Ordinal)
                .ThenBy(item => item.PayloadJson, StringComparer.Ordinal)
                .ToArray();
            if (orderedRecords.Length > options.MaxRecordsPerStore)
            {
                throw new HostedDataException(
                    "The export store exceeds the record limit.",
                    "export_record_limit_exceeded");
            }

            var orderedObjects = objects
                .OrderBy(item => item.RelativeKey, StringComparer.Ordinal)
                .ToArray();
            result.Add(new HostedTenantExportStoreSnapshot(
                store.StoreName,
                store.SchemaVersion,
                orderedRecords,
                orderedObjects));
        }

        if (result.Sum(store => store.Objects.Count) > options.MaxObjectsPerExport)
        {
            throw new HostedDataException(
                "The export exceeds the object limit.",
                "export_object_limit_exceeded");
        }

        return result;
    }

    public static (byte[] PlainZip, HostedExportManifest Manifest) BuildPackage(
        string exportId,
        DateTimeOffset generatedAt,
        string accountId,
        string organizationId,
        string sourceProvider,
        int sourceSchemaVersion,
        string encryptionKeyReference,
        IReadOnlyList<HostedTenantExportStoreSnapshot> stores)
    {
        using var stream = new MemoryStream();
        var storeManifests = new List<HostedExportStoreManifest>();
        var objectIndex = 0;
        HostedExportManifest manifest;
        using (var archive = new ZipArchive(stream, ZipArchiveMode.Create, leaveOpen: true))
        {
            var storeIndex = 0;
            foreach (var store in stores.OrderBy(item => item.StoreName, StringComparer.Ordinal))
            {
                var recordsBytes = JsonSerializer.SerializeToUtf8Bytes(store.Records, Json);
                var recordsHash = Sha256(recordsBytes);
                var storeEntryName = $"stores/{storeIndex:D4}.json";
                WriteEntry(archive, storeEntryName, recordsBytes);
                var objectManifests = new List<HostedExportObjectManifest>();
                foreach (var item in store.Objects.OrderBy(item => item.RelativeKey, StringComparer.Ordinal))
                {
                    var content = item.Content ?? [];
                    var entryName = $"objects/{objectIndex:D4}.bin";
                    WriteEntry(archive, entryName, content);
                    objectManifests.Add(new HostedExportObjectManifest(
                        item.RelativeKey,
                        ObjectStorageContract.BuildKey(
                            new ObjectStorageScope(accountId, organizationId),
                            item.RelativeKey),
                        item.ContentType,
                        content.LongLength,
                        Sha256(content),
                        entryName,
                        item.RetentionClass));
                    objectIndex++;
                }

                storeManifests.Add(new HostedExportStoreManifest(
                    store.StoreName,
                    store.SchemaVersion,
                    store.Records.Count,
                    recordsHash,
                    objectManifests));
                storeIndex++;
            }

            manifest = new HostedExportManifest(
                HostedTenantExportFormat.FormatName,
                HostedTenantExportFormat.FormatVersion,
                exportId,
                generatedAt,
                accountId,
                organizationId,
                sourceProvider,
                sourceSchemaVersion,
                storeManifests,
                storeManifests.Sum(item => item.RecordCount),
                objectIndex,
                ComputeContentHash(storeManifests));
            WriteEntry(archive, "manifest.json", JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson));
        }

        return (stream.ToArray(), manifest);
    }

    public static string ComputeManifestHash(HostedExportManifest manifest) =>
        Sha256(JsonSerializer.SerializeToUtf8Bytes(manifest, ManifestJson));

    public static byte[] Encrypt(byte[] plaintext, byte[] hostKey)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        var nonce = RandomNumberGenerator.GetBytes(12);
        var key = DeriveKey(hostKey, salt);
        try
        {
            var ciphertext = new byte[plaintext.Length];
            var tag = new byte[16];
            using (var aes = new AesGcm(key, 16))
            {
                aes.Encrypt(nonce, plaintext, ciphertext, tag, "cronusflow-sfexport-v1"u8);
            }

            var envelope = new ExportEnvelope
            {
                Format = HostedTenantExportFormat.FormatName,
                FormatVersion = HostedTenantExportFormat.FormatVersion,
                Algorithm = "AES-256-GCM",
                Salt = Convert.ToBase64String(salt),
                Nonce = Convert.ToBase64String(nonce),
                Ciphertext = Convert.ToBase64String(ciphertext),
                Tag = Convert.ToBase64String(tag),
            };
            return JsonSerializer.SerializeToUtf8Bytes(envelope, Json);
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static byte[] Decrypt(byte[] envelopeBytes, byte[] hostKey)
    {
        ExportEnvelope? envelope;
        try
        {
            envelope = JsonSerializer.Deserialize<ExportEnvelope>(envelopeBytes, Json);
        }
        catch (JsonException)
        {
            throw new HostedDataException(
                "The export package could not be decrypted or failed integrity verification.",
                "export_decryption_failed");
        }

        if (envelope is null
            || envelope.Format != HostedTenantExportFormat.FormatName
            || envelope.FormatVersion != HostedTenantExportFormat.FormatVersion
            || envelope.Algorithm != "AES-256-GCM")
        {
            throw new HostedDataException(
                "The export package could not be decrypted or failed integrity verification.",
                "export_decryption_failed");
        }

        byte[] salt;
        byte[] nonce;
        byte[] ciphertext;
        byte[] tag;
        try
        {
            salt = Convert.FromBase64String(envelope.Salt);
            nonce = Convert.FromBase64String(envelope.Nonce);
            ciphertext = Convert.FromBase64String(envelope.Ciphertext);
            tag = Convert.FromBase64String(envelope.Tag);
        }
        catch (FormatException)
        {
            throw new HostedDataException(
                "The export package could not be decrypted or failed integrity verification.",
                "export_decryption_failed");
        }

        if (salt.Length < 8 || salt.Length > 64 || nonce.Length != 12 || tag.Length != 16)
        {
            throw new HostedDataException(
                "The export package could not be decrypted or failed integrity verification.",
                "export_decryption_failed");
        }

        var key = DeriveKey(hostKey, salt);
        try
        {
            var plaintext = new byte[ciphertext.Length];
            using var aes = new AesGcm(key, 16);
            aes.Decrypt(nonce, ciphertext, tag, plaintext, "cronusflow-sfexport-v1"u8);
            return plaintext;
        }
        catch (CryptographicException)
        {
            throw new HostedDataException(
                "The export package could not be decrypted or failed integrity verification.",
                "export_decryption_failed");
        }
        finally
        {
            CryptographicOperations.ZeroMemory(key);
        }
    }

    public static async Task<VerifiedExportPackage> ExtractAndVerifyAsync(
        byte[] plainZipBytes,
        string expectedAccountId,
        string expectedOrganizationId,
        HostedTenantExportOptions options,
        string stagingRoot,
        CancellationToken cancellationToken)
    {
        Directory.CreateDirectory(stagingRoot);
        var packagePath = Path.Combine(stagingRoot, "package.sfexport.zip");
        await File.WriteAllBytesAsync(packagePath, plainZipBytes, cancellationToken).ConfigureAwait(false);
        var extractionRoot = Path.Combine(stagingRoot, "extracted");
        Directory.CreateDirectory(extractionRoot);

        HostedExportManifest manifest;
        var expectedEntries = new HashSet<string>(StringComparer.Ordinal) { "manifest.json" };
        try
        {
            using var archive = ZipFile.OpenRead(packagePath);
            var manifestEntry = archive.GetEntry("manifest.json")
                ?? throw new HostedDataException(
                    "The export manifest is missing.",
                    "export_manifest_invalid");
            await using (var manifestStream = manifestEntry.Open())
            {
                manifest = await JsonSerializer.DeserializeAsync<HostedExportManifest>(
                        manifestStream,
                        ManifestJson,
                        cancellationToken)
                    .ConfigureAwait(false)
                    ?? throw new HostedDataException(
                        "The export manifest is not valid.",
                        "export_manifest_invalid");
            }

            if (manifest.Format != HostedTenantExportFormat.FormatName
                || manifest.FormatVersion != HostedTenantExportFormat.FormatVersion
                || string.IsNullOrWhiteSpace(manifest.ExportId)
                || manifest.Stores is null)
            {
                throw new HostedDataException(
                    "The export manifest format is not supported.",
                    "export_manifest_invalid");
            }

            if (!string.Equals(manifest.AccountId, expectedAccountId, StringComparison.Ordinal)
                || !string.Equals(manifest.OrganizationId, expectedOrganizationId, StringComparison.Ordinal))
            {
                throw new HostedDataException(
                    "The export does not belong to this tenant.",
                    "restore_tenant_mismatch");
            }

            if (manifest.Stores.Count == 0
                || manifest.Stores.Select(item => item.StoreName).Distinct(StringComparer.Ordinal).Count()
                    != manifest.Stores.Count)
            {
                throw new HostedDataException(
                    "The export manifest stores are not valid.",
                    "export_manifest_invalid");
            }

            if (manifest.Stores.Any(item => string.IsNullOrWhiteSpace(item.StoreName)
                || string.IsNullOrWhiteSpace(item.SchemaVersion)
                || item.Objects is null))
            {
                throw new HostedDataException(
                    "The export manifest stores are not valid.",
                    "export_manifest_invalid");
            }

            if (manifest.TotalRecords != manifest.Stores.Sum(item => item.RecordCount)
                || manifest.TotalObjects != manifest.Stores.Sum(item => item.Objects.Count))
            {
                throw new HostedDataException(
                    "The export manifest counts are not consistent.",
                    "export_manifest_invalid");
            }

            if (ComputeContentHash(manifest.Stores) != manifest.ContentSha256)
            {
                throw new HostedDataException(
                    "The export content hash does not match the manifest.",
                    "export_tampered");
            }

            var snapshots = new List<HostedTenantExportStoreSnapshot>(manifest.Stores.Count);
            var storeIndex = 0;
            foreach (var store in manifest.Stores.OrderBy(item => item.StoreName, StringComparer.Ordinal))
            {
                var recordsEntryName = $"stores/{storeIndex:D4}.json";
                expectedEntries.Add(recordsEntryName);
                var recordsBytes = await ReadEntryAsync(
                        archive,
                        recordsEntryName,
                        extractionRoot,
                        cancellationToken)
                    .ConfigureAwait(false);
                if (Sha256(recordsBytes) != store.RecordsSha256)
                {
                    throw new HostedDataException(
                        "Export store checksum verification failed.",
                        "export_tampered");
                }

                List<HostedTenantExportRecord> records;
                try
                {
                    records = JsonSerializer.Deserialize<List<HostedTenantExportRecord>>(recordsBytes, Json)
                        ?? [];
                }
                catch (JsonException)
                {
                    throw new HostedDataException(
                        "Export store records are not valid.",
                        "export_tampered");
                }

                if (records.Count != store.RecordCount)
                {
                    throw new HostedDataException(
                        "Export store record count does not match the manifest.",
                        "export_tampered");
                }

                var objects = new List<HostedTenantExportObject>();
                foreach (var objectManifest in store.Objects)
                {
                    if (!IsSafeEntryName(objectManifest.EntryName))
                    {
                        throw new HostedDataException(
                            "Export object entry name is not valid.",
                            "export_tampered");
                    }

                    expectedEntries.Add(objectManifest.EntryName);
                    var content = await ReadEntryAsync(
                            archive,
                            objectManifest.EntryName,
                            extractionRoot,
                            cancellationToken)
                        .ConfigureAwait(false);
                    if (content.LongLength != objectManifest.SizeBytes
                        || Sha256(content) != objectManifest.Sha256)
                    {
                        throw new HostedDataException(
                            "Export object checksum verification failed.",
                            "export_tampered");
                    }

                    string relativeKey;
                    try
                    {
                        relativeKey = PlatformRules.RequireRelativeObjectKey(objectManifest.RelativeKey);
                    }
                    catch (PlatformValidationException)
                    {
                        throw new HostedDataException(
                            "Export object key is not valid.",
                            "export_manifest_invalid");
                    }

                    if (relativeKey.Split('/').Any(HostedObjectStorageKeyRules.ContainsSecretMarker))
                    {
                        throw new HostedDataException(
                            "Secrets cannot be restored from an export.",
                            "restore_secret_rejected");
                    }

                    var expectedTenantKey = ObjectStorageContract.BuildKey(
                        new ObjectStorageScope(expectedAccountId, expectedOrganizationId),
                        relativeKey);
                    if (!string.Equals(objectManifest.TenantObjectKey, expectedTenantKey, StringComparison.Ordinal))
                    {
                        throw new HostedDataException(
                            "Export object is not bound to this tenant prefix.",
                            "restore_tenant_mismatch");
                    }

                    if (string.IsNullOrWhiteSpace(objectManifest.ContentType)
                        || objectManifest.ContentType.Length > ObjectStorageContract.MaxContentTypeLength
                        || objectManifest.ContentType.Any(char.IsControl)
                        || !objectManifest.ContentType.Contains('/', StringComparison.Ordinal))
                    {
                        throw new HostedDataException(
                            "Export object content type is not valid.",
                            "export_manifest_invalid");
                    }

                    objects.Add(new HostedTenantExportObject(
                        relativeKey,
                        objectManifest.ContentType,
                        content,
                        objectManifest.RetentionClass));
                }

                snapshots.Add(new HostedTenantExportStoreSnapshot(
                    store.StoreName,
                    store.SchemaVersion,
                    records,
                    objects));
                storeIndex++;
            }

            foreach (var entry in archive.Entries)
            {
                if (!expectedEntries.Contains(entry.FullName))
                {
                    throw new HostedDataException(
                        "Export package contains an unexpected entry.",
                        "export_tampered");
                }
            }

            return new VerifiedExportPackage(
                manifest,
                ComputeManifestHash(manifest),
                snapshots,
                stagingRoot);
        }
        catch (InvalidDataException)
        {
            throw new HostedDataException(
                "Export package archive is not valid.",
                "export_tampered");
        }
    }

    private static async Task<byte[]> ReadEntryAsync(
        ZipArchive archive,
        string entryName,
        string extractionRoot,
        CancellationToken cancellationToken)
    {
        var entry = archive.GetEntry(entryName)
            ?? throw new HostedDataException(
                "Export package is missing a required entry.",
                "export_tampered");
        var destination = Path.Combine(extractionRoot, entryName.Replace('/', Path.DirectorySeparatorChar));
        var fullDestination = Path.GetFullPath(destination);
        var root = Path.GetFullPath(extractionRoot) + Path.DirectorySeparatorChar;
        if (!fullDestination.StartsWith(root, StringComparison.OrdinalIgnoreCase))
        {
            throw new HostedDataException("Export entry path is not valid.", "export_tampered");
        }

        Directory.CreateDirectory(Path.GetDirectoryName(fullDestination)!);
        await using (var input = entry.Open())
        await using (var output = new FileStream(
                         fullDestination,
                         FileMode.Create,
                         FileAccess.Write,
                         FileShare.None,
                         bufferSize: 81920,
                         useAsync: true))
        {
            await input.CopyToAsync(output, cancellationToken).ConfigureAwait(false);
        }

        return await File.ReadAllBytesAsync(fullDestination, cancellationToken).ConfigureAwait(false);
    }

    private static void WriteEntry(ZipArchive archive, string entryName, byte[] content)
    {
        var entry = archive.CreateEntry(entryName, CompressionLevel.Optimal);
        using var output = entry.Open();
        output.Write(content, 0, content.Length);
    }

    private static bool IsSafeEntryName(string? entryName) =>
        !string.IsNullOrWhiteSpace(entryName)
        && entryName.StartsWith("objects/", StringComparison.Ordinal)
        && entryName.Length <= 128
        && !entryName.StartsWith('/')
        && !entryName.Contains('\\')
        && !entryName.Contains("..", StringComparison.Ordinal)
        && entryName.All(character =>
            char.IsAsciiLetterOrDigit(character) || character is '/' or '.' or '_' or '-');

    private static string ComputeContentHash(IReadOnlyList<HostedExportStoreManifest> stores)
    {
        var builder = new StringBuilder();
        foreach (var store in stores.OrderBy(item => item.StoreName, StringComparer.Ordinal))
        {
            builder.Append("store:").Append(store.StoreName).Append(':')
                .Append(store.RecordsSha256).Append('\n');
            foreach (var item in store.Objects.OrderBy(value => value.RelativeKey, StringComparer.Ordinal))
            {
                builder.Append("object:").Append(item.TenantObjectKey).Append(':')
                    .Append(item.Sha256).Append('\n');
            }
        }

        return Sha256(Encoding.UTF8.GetBytes(builder.ToString()));
    }

    private static bool TrySanitizePayload(
        string? payloadJson,
        string accountId,
        string organizationId,
        out string sanitized)
    {
        sanitized = string.Empty;
        if (string.IsNullOrWhiteSpace(payloadJson) || payloadJson.Length > 4_000_000)
        {
            return false;
        }

        JsonNode? node;
        try
        {
            node = JsonNode.Parse(payloadJson);
        }
        catch (JsonException)
        {
            return false;
        }

        if (node is null)
        {
            return false;
        }

        var excluded = false;
        node = SanitizeNode(node, accountId, organizationId, ref excluded);
        if (excluded || node is null)
        {
            return false;
        }

        sanitized = node.ToJsonString();
        return true;
    }

    private static JsonNode? SanitizeNode(
        JsonNode? node,
        string accountId,
        string organizationId,
        ref bool excluded)
    {
        if (node is JsonObject obj)
        {
            foreach (var key in obj.Select(pair => pair.Key).ToArray())
            {
                var normalized = Normalize(key);
                if (SensitivePropertyMarkers.Any(marker => normalized.Contains(marker, StringComparison.Ordinal)))
                {
                    obj.Remove(key);
                    continue;
                }

                if (normalized is "organizationid" or "accountid")
                {
                    if (obj[key] is JsonValue value && value.TryGetValue<string>(out var text))
                    {
                        var expected = normalized == "organizationid" ? organizationId : accountId;
                        if (!string.Equals(text, expected, StringComparison.Ordinal))
                        {
                            excluded = true;
                            return null;
                        }
                    }
                    else
                    {
                        excluded = true;
                        return null;
                    }
                }

                var child = obj[key];
                if (child is JsonValue childValue
                    && childValue.TryGetValue<string>(out var childText)
                    && childText.StartsWith("vault://", StringComparison.OrdinalIgnoreCase))
                {
                    obj.Remove(key);
                    continue;
                }

                var sanitizedChild = SanitizeNode(child, accountId, organizationId, ref excluded);
                if (excluded)
                {
                    return null;
                }

                if (sanitizedChild is null)
                {
                    obj.Remove(key);
                }
                else
                {
                    obj[key] = sanitizedChild;
                }
            }

            return obj;
        }

        if (node is JsonArray array)
        {
            for (var index = array.Count - 1; index >= 0; index--)
            {
                var sanitizedItem = SanitizeNode(array[index], accountId, organizationId, ref excluded);
                if (excluded)
                {
                    return null;
                }

                if (sanitizedItem is null)
                {
                    array.RemoveAt(index);
                }
                else
                {
                    array[index] = sanitizedItem;
                }
            }

            return array;
        }

        return node?.DeepClone();
    }

    private static bool IsRuntimeRecordType(string? recordType, HostedTenantExportOptions options)
    {
        if (string.IsNullOrWhiteSpace(recordType))
        {
            return true;
        }

        var normalized = Normalize(recordType);
        if (RuntimeRecordMarkers.Any(marker => normalized.Contains(marker, StringComparison.Ordinal)))
        {
            return true;
        }

        return options.ExcludedRecordTypes
            .Select(Normalize)
            .Any(excluded => normalized == excluded);
    }

    private static string Normalize(string value) =>
        value.Trim().ToLowerInvariant().Replace("_", string.Empty).Replace("-", string.Empty);

    private static byte[] DeriveKey(byte[] hostKey, byte[] salt)
    {
        var prk = HMACSHA256.HashData(salt, hostKey);
        return HMACSHA256.HashData(prk, "cronusflow-sfexport-v1"u8.ToArray());
    }

    private static string Sha256(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class ExportEnvelope
    {
        public string Format { get; set; } = string.Empty;
        public int FormatVersion { get; set; }
        public string Algorithm { get; set; } = string.Empty;
        public string Salt { get; set; } = string.Empty;
        public string Nonce { get; set; } = string.Empty;
        public string Ciphertext { get; set; } = string.Empty;
        public string Tag { get; set; } = string.Empty;
    }
}
