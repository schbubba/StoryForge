using System.Text.RegularExpressions;
using CronusFlow.HostedData;
using CronusFlow.HostedData.Storage;
using CronusFlow.Platform;

namespace CronusFlow.App.Web.Uploads;

/// <summary>
/// Opaque reference stored in upload metadata when hosted object storage is
/// active. It never contains a local filesystem path.
/// </summary>
public sealed record HostedUploadObjectReference(
    string RelativeKey,
    string ProjectId,
    string ArtifactId,
    string Extension)
{
    public const string Prefix = "hosted-object:";

    private static readonly Regex SafeProjectId = new(
        "^[A-Za-z0-9][A-Za-z0-9_.-]{0,127}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex ArtifactIdPattern = new(
        "^[0-9a-f]{64}$",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    private static readonly Regex SafeExtension = new(
        "\\.[a-z0-9]{1,10}",
        RegexOptions.CultureInvariant | RegexOptions.Compiled);

    public static HostedUploadObjectReference Create(
        string projectId,
        string artifactId,
        string extension)
    {
        if (!SafeProjectId.IsMatch(projectId))
        {
            throw new HostedDataException(
                "The upload project id is not valid.",
                "upload_scope_invalid");
        }

        if (!ArtifactIdPattern.IsMatch(artifactId))
        {
            throw new HostedDataException(
                "The upload artifact id is not valid.",
                "upload_scope_invalid");
        }

        if (!SafeExtension.IsMatch(extension))
        {
            throw new HostedDataException(
                "The upload extension is not valid.",
                "upload_scope_invalid");
        }

        return new HostedUploadObjectReference(
            $"uploads/{projectId}/{artifactId}{extension}",
            projectId,
            artifactId,
            extension);
    }

    public string Format() => Prefix + RelativeKey;

    public static bool TryParse(string? value, out HostedUploadObjectReference? reference)
    {
        reference = null;
        if (string.IsNullOrWhiteSpace(value)
            || !value.StartsWith(Prefix, StringComparison.Ordinal))
        {
            return false;
        }

        var relativeKey = value[Prefix.Length..];
        if (relativeKey.Length is 0 or > 512
            || relativeKey.Any(char.IsControl)
            || relativeKey.StartsWith('/')
            || relativeKey.Contains('\\', StringComparison.Ordinal)
            || relativeKey.Contains(':', StringComparison.Ordinal)
            || relativeKey.Contains("..", StringComparison.Ordinal))
        {
            return false;
        }

        var parts = relativeKey.Split('/');
        if (parts.Length != 3
            || !string.Equals(parts[0], "uploads", StringComparison.Ordinal)
            || !SafeProjectId.IsMatch(parts[1]))
        {
            return false;
        }

        var fileName = parts[2];
        var dot = fileName.LastIndexOf('.');
        if (dot <= 0 || dot >= fileName.Length - 1)
        {
            return false;
        }

        var artifactId = fileName[..dot];
        var extension = fileName[dot..];
        if (!ArtifactIdPattern.IsMatch(artifactId) || !SafeExtension.IsMatch(extension))
        {
            return false;
        }

        reference = new HostedUploadObjectReference(relativeKey, parts[1], artifactId, extension);
        return true;
    }
}

/// <summary>
/// Host content boundary for project uploads. Every operation takes an explicit
/// server-verified object-storage scope; implementations must not expose raw
/// filesystem paths.
/// </summary>
public interface IHostedUploadContentBackend
{
    Task<ObjectStorageObject> StoreAsync(
        ObjectStorageScope scope,
        HostedUploadObjectReference reference,
        byte[] content,
        string contentType,
        CancellationToken cancellationToken = default);

    Task<ObjectStorageRead?> ReadAsync(
        ObjectStorageScope scope,
        HostedUploadObjectReference reference,
        CancellationToken cancellationToken = default);

    Task<bool> DeleteAsync(
        ObjectStorageScope scope,
        HostedUploadObjectReference reference,
        CancellationToken cancellationToken = default);

    Task<HostedSignedUrl> CreateDownloadUrlAsync(
        ObjectStorageScope scope,
        HostedUploadObjectReference reference,
        DateTimeOffset now,
        TimeSpan? lifetime = null,
        CancellationToken cancellationToken = default);

    Task<ObjectStorageRead?> ReadSignedUrlAsync(
        string signedUrl,
        ObjectStorageScope callerScope,
        DateTimeOffset now,
        CancellationToken cancellationToken = default);
}

/// <summary>
/// Routes project upload content through the hosted object-storage adapter.
/// Keys stay under the adapter's tenant prefix and include only upload ids.
/// </summary>
public sealed class HostedUploadContentBackend : IHostedUploadContentBackend
{
    private readonly HostedObjectStorageAdapter _storage;

    public HostedUploadContentBackend(HostedObjectStorageAdapter storage)
    {
        _storage = storage ?? throw new ArgumentNullException(nameof(storage));
    }

    public async Task<ObjectStorageObject> StoreAsync(
        ObjectStorageScope scope,
        HostedUploadObjectReference reference,
        byte[] content,
        string contentType,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(reference);
        ArgumentNullException.ThrowIfNull(content);
        var validated = HostedUploadObjectReference.Create(
            reference.ProjectId,
            reference.ArtifactId,
            reference.Extension);
        if (!string.Equals(validated.RelativeKey, reference.RelativeKey, StringComparison.Ordinal))
        {
            throw new HostedDataException(
                "The upload object reference is not valid.",
                "upload_scope_invalid");
        }

        var typeSuffix = Convert.ToHexString(
                System.Security.Cryptography.SHA256.HashData(
                    System.Text.Encoding.UTF8.GetBytes(contentType)))
            .ToLowerInvariant()[..8];
        var idempotencyKey = $"upload-{reference.ArtifactId}-{typeSuffix}";
        return await _storage.PutAsync(
                new ObjectStoragePutRequest(
                    scope,
                    reference.RelativeKey,
                    content,
                    contentType,
                    ObjectStorageRetentionClass.Temporary,
                    Metadata: new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["kind"] = "upload",
                        ["projectId"] = reference.ProjectId,
                        ["artifactId"] = reference.ArtifactId,
                    }),
                idempotencyKey,
                cancellationToken)
            .ConfigureAwait(false);
    }

    public Task<ObjectStorageRead?> ReadAsync(
        ObjectStorageScope scope,
        HostedUploadObjectReference reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(reference);
        return _storage.GetAsync(scope, reference.RelativeKey, cancellationToken);
    }

    public Task<bool> DeleteAsync(
        ObjectStorageScope scope,
        HostedUploadObjectReference reference,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(reference);
        return _storage.DeleteAsync(scope, reference.RelativeKey, cancellationToken);
    }

    public Task<HostedSignedUrl> CreateDownloadUrlAsync(
        ObjectStorageScope scope,
        HostedUploadObjectReference reference,
        DateTimeOffset now,
        TimeSpan? lifetime = null,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(scope);
        ArgumentNullException.ThrowIfNull(reference);
        return _storage.CreateDownloadUrlAsync(
            scope,
            reference.RelativeKey,
            now,
            lifetime ?? TimeSpan.FromMinutes(15),
            cancellationToken);
    }

    public Task<ObjectStorageRead?> ReadSignedUrlAsync(
        string signedUrl,
        ObjectStorageScope callerScope,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(callerScope);
        return _storage.ReadSignedUrlAsync(signedUrl, callerScope, now, cancellationToken);
    }
}
