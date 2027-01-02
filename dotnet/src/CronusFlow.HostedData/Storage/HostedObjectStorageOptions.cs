using System.Text;

namespace CronusFlow.HostedData.Storage;

/// <summary>
/// Host-owned configuration for the hosted object-storage adapter. The adapter is
/// disabled by default and stays off until an explicit operator setting enables
/// it. Self-hosted local file storage never reads this flag or these options.
/// </summary>
public sealed class HostedObjectStorageOptions
{
    public const string EnableEnvironmentVariable = "CRONUSFLOW_HOSTED_OBJECT_STORAGE_ENABLED";

    public bool Enabled { get; init; }

    public string RootDirectory { get; init; } = string.Empty;

    /// <summary>At least 32 random bytes used to sign short-lived download URLs.</summary>
    public byte[] SigningKey { get; init; } = [];

    /// <summary>Public base URL used in signed download URLs. Never a filesystem path.</summary>
    public string PublicBaseUrl { get; init; } = "https://objects.cronusflow.invalid";

    public long DefaultQuotaBytes { get; init; } = 1024L * 1024 * 1024;

    public IReadOnlyDictionary<string, long> QuotaOverrides { get; init; } =
        new Dictionary<string, long>(StringComparer.Ordinal);

    public long MaxObjectBytes { get; init; } = 64L * 1024 * 1024;

    public int MaxObjectsPerTenant { get; init; } = 10_000;

    public TimeSpan MaxSignedUrlLifetime { get; init; } = TimeSpan.FromHours(1);

    public static bool IsEnabled(Func<string, string?>? environment = null)
    {
        var value = (environment ?? Environment.GetEnvironmentVariable)(EnableEnvironmentVariable)?.Trim();
        return string.Equals(value, "true", StringComparison.OrdinalIgnoreCase)
            || string.Equals(value, "1", StringComparison.Ordinal);
    }

    internal void Validate()
    {
        if (string.IsNullOrWhiteSpace(RootDirectory) || RootDirectory.Any(char.IsControl))
        {
            throw new HostedDataException(
                "A host-owned object storage root directory is required.",
                "object_storage_configuration_invalid");
        }

        if (SigningKey is null || SigningKey.Length < 32 || SigningKey.Length > 256)
        {
            throw new HostedDataException(
                "Object storage signing key must contain 32 to 256 bytes.",
                "object_storage_configuration_invalid");
        }

        if (!Uri.TryCreate(PublicBaseUrl, UriKind.Absolute, out var baseUri)
            || (baseUri.Scheme != Uri.UriSchemeHttps && baseUri.Scheme != Uri.UriSchemeHttp)
            || PublicBaseUrl.Any(char.IsControl))
        {
            throw new HostedDataException(
                "Object storage public base URL must be an absolute HTTP or HTTPS URL.",
                "object_storage_configuration_invalid");
        }

        if (DefaultQuotaBytes < 0 || MaxObjectBytes < 1 || MaxObjectsPerTenant < 1)
        {
            throw new HostedDataException(
                "Object storage quota and limits are not valid.",
                "object_storage_configuration_invalid");
        }

        if (MaxSignedUrlLifetime <= TimeSpan.Zero || MaxSignedUrlLifetime > TimeSpan.FromDays(1))
        {
            throw new HostedDataException(
                "Object storage signed URL lifetime must be between zero and one day.",
                "object_storage_configuration_invalid");
        }

        foreach (var pair in QuotaOverrides)
        {
            if (string.IsNullOrWhiteSpace(pair.Key) || pair.Value < 0)
            {
                throw new HostedDataException(
                    "Object storage quota overrides are not valid.",
                    "object_storage_configuration_invalid");
            }
        }
    }
}

internal static class HostedObjectStorageKeyRules
{
    private static readonly string[] SecretMarkers =
    [
        "secret",
        "password",
        "passwd",
        "credential",
        "privatekey",
        "private_key",
        "apikey",
        "api_key",
        "token",
        "authorization",
        "cookie",
    ];

    public static bool ContainsSecretMarker(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return false;
        }

        var normalized = value.Trim().ToLowerInvariant();
        return SecretMarkers.Any(marker => normalized.Contains(marker, StringComparison.Ordinal));
    }

    public static void RequireNoSecretMarkers(string relativeKey, IReadOnlyDictionary<string, string>? metadata)
    {
        foreach (var segment in relativeKey.Split('/'))
        {
            if (ContainsSecretMarker(segment))
            {
                throw new HostedDataException(
                    "Secrets and credentials cannot be stored in object storage.",
                    "object_storage_secret_rejected");
            }
        }

        if (metadata is null)
        {
            return;
        }

        foreach (var pair in metadata)
        {
            if (ContainsSecretMarker(pair.Key) || ContainsSecretMarker(pair.Value))
            {
                throw new HostedDataException(
                    "Secrets and credentials cannot be stored in object storage metadata.",
                    "object_storage_secret_rejected");
            }
        }
    }

    public static string QuotaKey(string accountId, string organizationId) =>
        $"{accountId}|{organizationId}";

    public static string ComputeHash(string value)
    {
        var bytes = Encoding.UTF8.GetBytes(value);
        return Convert.ToHexString(System.Security.Cryptography.SHA256.HashData(bytes)).ToLowerInvariant();
    }
}
