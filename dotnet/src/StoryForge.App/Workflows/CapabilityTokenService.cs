using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.App.Security;

namespace StoryForge.App.Workflows;

/// <summary>
/// Owns the host EC P-256 signing key and publishes its public JWK set for the
/// runtime. The private key stays in an owner-only file under the host data
/// directory; callers never receive the key material.
/// </summary>
internal sealed class CapabilityTokenIssuer : IDisposable
{
    public const string PublicKeyEnvironmentVariable =
        "INFERENCE_CAPABILITY_PUBLIC_KEY_FILE";
    public const string Audience = "storyforge-runtime";
    public const string PrivateKeyFileName = "host-signing-key.json";
    public const string PublicKeyFileName = "public-keys.json";

    private static readonly TimeSpan DefaultLifetime = TimeSpan.FromMinutes(5);
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        WriteIndented = true,
    };

    private readonly ECDsa _key;

    private CapabilityTokenIssuer(ECDsa key, string keyId, string publicKeyPath)
    {
        _key = key;
        KeyId = keyId;
        PublicKeyPath = publicKeyPath;
    }

    public string KeyId { get; }

    public string PublicKeyPath { get; }

    /// <summary>Reads the host key or creates it on first start, then writes the public set.</summary>
    public static CapabilityTokenIssuer Ensure(
        string dataDirectory,
        string? publicKeyFile = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        var capabilityDirectory = Path.Combine(
            Path.GetFullPath(dataDirectory),
            "capabilities");
        HostPermissions.RestrictDirectory(capabilityDirectory);
        var privateKeyPath = Path.Combine(capabilityDirectory, PrivateKeyFileName);
        var publicPath = ResolvePublicKeyPath(dataDirectory, publicKeyFile);

        ECDsa key;
        string keyId;
        if (File.Exists(privateKeyPath))
        {
            var stored = ReadStoredKey(privateKeyPath);
            byte[] privateKeyBytes;
            try
            {
                privateKeyBytes = Convert.FromBase64String(stored.PrivateKey);
            }
            catch (FormatException exception)
            {
                throw new InvalidDataException(
                    "The host capability signing key is invalid.",
                    exception);
            }
            key = ECDsa.Create();
            key.ImportPkcs8PrivateKey(privateKeyBytes, out _);
            keyId = stored.Kid;
        }
        else
        {
            key = ECDsa.Create(ECCurve.NamedCurves.nistP256);
            keyId = "cap-" + Guid.NewGuid().ToString("N");
            var privateKey = key.ExportPkcs8PrivateKey();
            var document = new StoredCapabilityKey(
                1,
                keyId,
                Convert.ToBase64String(privateKey));
            WritePrivateFile(
                privateKeyPath,
                JsonSerializer.Serialize(document, Json));
        }

        try
        {
            var parameters = key.ExportParameters(false);
            var publicDocument = new
            {
                keys = new[]
                {
                    new
                    {
                        kid = keyId,
                        kty = "EC",
                        crv = "P-256",
                        x = Base64Url(parameters.Q.X!),
                        y = Base64Url(parameters.Q.Y!),
                        alg = "ES256",
                        use = "sig",
                    },
                },
            };
            var publicDirectory = Path.GetDirectoryName(Path.GetFullPath(publicPath));
            if (!string.IsNullOrWhiteSpace(publicDirectory))
            {
                Directory.CreateDirectory(publicDirectory);
            }

            var tempPath = publicPath + "." + Guid.NewGuid().ToString("N") + ".tmp";
            File.WriteAllText(
                tempPath,
                JsonSerializer.Serialize(publicDocument, Json),
                new UTF8Encoding(false));
            HostPermissions.RestrictFile(tempPath);
            File.Move(tempPath, publicPath, overwrite: true);
            HostPermissions.RestrictFile(publicPath);
            return new CapabilityTokenIssuer(key, keyId, Path.GetFullPath(publicPath));
        }
        catch
        {
            key.Dispose();
            throw;
        }
    }

    /// <summary>Issues one short-lived capability bounded by the step timeout.</summary>
    public string Issue(
        string runId,
        string stepId,
        int attempt,
        string projectId,
        string connectionId,
        string operation,
        TimeSpan stepTimeout,
        DateTimeOffset? now = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(stepId);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(connectionId);
        ArgumentException.ThrowIfNullOrWhiteSpace(operation);
        if (attempt < 1)
        {
            throw new ArgumentOutOfRangeException(nameof(attempt));
        }

        var issuedAt = now ?? DateTimeOffset.UtcNow;
        var lifetime = stepTimeout > TimeSpan.Zero
            ? (stepTimeout < DefaultLifetime ? stepTimeout : DefaultLifetime)
            : DefaultLifetime;
        var iat = issuedAt.ToUnixTimeSeconds();
        var exp = issuedAt.Add(lifetime).ToUnixTimeSeconds();
        if (exp <= iat)
        {
            exp = iat + 1;
        }

        var header = JsonSerializer.SerializeToUtf8Bytes(new
        {
            alg = "ES256",
            kid = KeyId,
            typ = "JWT",
        });
        var payload = JsonSerializer.SerializeToUtf8Bytes(new
        {
            ver = 1,
            jti = "cap_" + Guid.NewGuid().ToString("N"),
            runId,
            stepId,
            attempt,
            projectId,
            connectionId,
            operations = new[] { operation },
            iat,
            exp,
            aud = Audience,
        });
        var signingInput = Encoding.ASCII.GetBytes(
            Base64Url(header) + "." + Base64Url(payload));
        var signature = _key.SignData(
            signingInput,
            HashAlgorithmName.SHA256,
            DSASignatureFormat.IeeeP1363FixedFieldConcatenation);
        return Encoding.ASCII.GetString(signingInput)
            + "."
            + Base64Url(signature);
    }

    public void Dispose() => _key.Dispose();

    private static string ResolvePublicKeyPath(string dataDirectory, string? explicitPath)
    {
        if (!string.IsNullOrWhiteSpace(explicitPath))
        {
            return Path.GetFullPath(explicitPath.Trim());
        }

        var environment = Environment.GetEnvironmentVariable(
            PublicKeyEnvironmentVariable);
        if (!string.IsNullOrWhiteSpace(environment))
        {
            return Path.GetFullPath(environment.Trim());
        }

        return Path.Combine(
            Path.GetFullPath(dataDirectory),
            "capabilities",
            PublicKeyFileName);
    }

    private static StoredCapabilityKey ReadStoredKey(string path)
    {
        StoredCapabilityKey? stored;
        try
        {
            stored = JsonSerializer.Deserialize<StoredCapabilityKey>(
                File.ReadAllText(path),
                Json);
        }
        catch (Exception exception) when (
            exception is IOException
                or UnauthorizedAccessException
                or JsonException)
        {
            throw new InvalidDataException(
                "The host capability signing key could not be read.",
                exception);
        }

        if (stored is null
            || stored.Version != 1
            || string.IsNullOrWhiteSpace(stored.Kid)
            || string.IsNullOrWhiteSpace(stored.PrivateKey))
        {
            throw new InvalidDataException(
                "The host capability signing key is invalid.");
        }

        return stored;
    }

    private static void WritePrivateFile(string path, string content)
    {
        var tempPath = path + "." + Guid.NewGuid().ToString("N") + ".tmp";
        File.WriteAllText(tempPath, content, new UTF8Encoding(false));
        HostPermissions.RestrictFile(tempPath);
        File.Move(tempPath, path, overwrite: true);
        HostPermissions.RestrictFile(path);
    }

    internal static string Base64Url(byte[] bytes) =>
        Convert.ToBase64String(bytes)
            .TrimEnd('=')
            .Replace('+', '-')
            .Replace('/', '_');

    private sealed record StoredCapabilityKey(int Version, string Kid, string PrivateKey);
}
