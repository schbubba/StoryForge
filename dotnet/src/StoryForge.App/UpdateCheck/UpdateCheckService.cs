using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.App.Web.Settings;

namespace StoryForge.App.UpdateCheck;

/// <summary>
/// Checks signed release metadata on request. The metadata document is verified
/// with its detached ECDSA P-256 signature before it is parsed. The check sends
/// no telemetry, does not install anything, and never runs at host startup.
/// </summary>
internal sealed class UpdateCheckService : IDisposable
{
    private const int MaxMetadataBytes = 1024 * 1024;
    private const int MaxSignatureBytes = 64 * 1024;
    private static readonly TimeSpan MinTimeout = TimeSpan.FromSeconds(1);
    private static readonly TimeSpan MaxTimeout = TimeSpan.FromSeconds(60);

    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNameCaseInsensitive = true,
    };

    private readonly UpdateCheckOptions _options;
    private readonly HttpClient _client;
    private readonly bool _ownsClient;
    private readonly string _currentVersion;

    public UpdateCheckService(
        UpdateCheckOptions options,
        HttpClient? client = null,
        string? currentVersion = null)
    {
        ArgumentNullException.ThrowIfNull(options);
        _options = options;
        _client = client ?? CreateClient();
        _ownsClient = client is null;
        _currentVersion = string.IsNullOrWhiteSpace(currentVersion)
            ? HostVersion.Current
            : currentVersion.Trim();
    }

    private static HttpClient CreateClient()
    {
        var handler = new SocketsHttpHandler
        {
            AllowAutoRedirect = false,
            ConnectTimeout = TimeSpan.FromSeconds(10),
        };
        return new HttpClient(handler)
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
    }

    public async Task<UpdateCheckResult> CheckAsync(
        string? artifactPath = null,
        CancellationToken cancellationToken = default)
    {
        var metadataUri = ValidateMetadataUri();
        var channel = ValidateChannel();
        var timeout = ValidateTimeout();
        using var publicKey = LoadPublicKey();
        if (!UpdateVersion.TryParse(_currentVersion, out var current))
        {
            throw new UpdateCheckException(
                "Update check failed: the current host version is not a valid version.");
        }

        var signatureUri = new Uri(metadataUri.AbsoluteUri + ".sig");
        byte[] metadataBytes;
        byte[] signatureBytes;
        using (var timeoutSource =
               CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            timeoutSource.CancelAfter(timeout);
            try
            {
                metadataBytes = await FetchAsync(
                        metadataUri,
                        MaxMetadataBytes,
                        timeoutSource.Token)
                    .ConfigureAwait(false);
                signatureBytes = await FetchAsync(
                        signatureUri,
                        MaxSignatureBytes,
                        timeoutSource.Token)
                    .ConfigureAwait(false);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                throw new UpdateCheckException(
                    "Update check failed: the signed release metadata could not be "
                    + "retrieved before the timeout.");
            }
            catch (HttpRequestException)
            {
                throw new UpdateCheckException(
                    "Update check failed: the signed release metadata could not be "
                    + "retrieved (offline or blocked network).");
            }
            catch (IOException)
            {
                throw new UpdateCheckException(
                    "Update check failed: the signed release metadata could not be read.");
            }
        }

        VerifySignature(publicKey, metadataBytes, signatureBytes);
        var metadata = ParseMetadata(metadataBytes);
        var latestText = metadata.Version!.Trim();
        if (!UpdateVersion.TryParse(latestText, out var latest))
        {
            throw new UpdateCheckException(
                "Update check failed: the signed release metadata has an invalid version.");
        }

        if (!string.Equals(metadata.Channel, channel, StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateCheckException(
                $"Update check failed: release channel '{Shorten(metadata.Channel)}' "
                + $"does not match the configured channel '{Shorten(channel)}'.");
        }

        var artifactVerified = false;
        string? artifactDigest = null;
        if (!string.IsNullOrWhiteSpace(artifactPath))
        {
            artifactDigest = await VerifyArtifactAsync(
                    artifactPath,
                    metadata.Artifacts!)
                .ConfigureAwait(false);
            artifactVerified = true;
        }

        return new UpdateCheckResult(
            _currentVersion,
            latestText,
            channel,
            latest.CompareTo(current) > 0,
            metadata.PublishedAt,
            MetadataVerified: true,
            artifactVerified,
            artifactDigest);
    }

    private Uri ValidateMetadataUri()
    {
        if (string.IsNullOrWhiteSpace(_options.MetadataUrl))
        {
            throw new UpdateCheckException(
                "Update check is not configured: StoryForge:Update:MetadataUrl is missing.");
        }

        if (!Uri.TryCreate(_options.MetadataUrl, UriKind.Absolute, out var uri))
        {
            throw new UpdateCheckException(
                "Update check is not configured: the metadata URL is not an absolute URL.");
        }

        if (!string.IsNullOrEmpty(uri.UserInfo))
        {
            throw new UpdateCheckException(
                "Update check is not configured: the metadata URL must not contain credentials.");
        }

        if (!string.IsNullOrEmpty(uri.Query) || !string.IsNullOrEmpty(uri.Fragment))
        {
            throw new UpdateCheckException(
                "Update check is not configured: the metadata URL must not contain a query or fragment.");
        }

        if (uri.Scheme == Uri.UriSchemeHttps)
        {
            return uri;
        }

        if (uri.Scheme == Uri.UriSchemeHttp && uri.IsLoopback)
        {
            return uri;
        }

        throw new UpdateCheckException(
            "Update check is not configured: the metadata URL must use HTTPS "
            + "(plain HTTP is accepted only for loopback).");
    }

    private string ValidateChannel()
    {
        var channel = _options.Channel?.Trim();
        if (string.IsNullOrEmpty(channel) || channel.Length > 64)
        {
            throw new UpdateCheckException(
                "Update check is not configured: the release channel is invalid.");
        }

        return channel;
    }

    private TimeSpan ValidateTimeout()
    {
        var seconds = _options.TimeoutSeconds;
        var timeout = TimeSpan.FromSeconds(seconds);
        if (seconds <= 0 || timeout < MinTimeout || timeout > MaxTimeout)
        {
            throw new UpdateCheckException(
                "Update check is not configured: TimeoutSeconds must be between 1 and 60.");
        }

        return timeout;
    }

    private ECDsa LoadPublicKey()
    {
        string? pem = null;
        if (!string.IsNullOrWhiteSpace(_options.PublicKeyPath))
        {
            try
            {
                pem = File.ReadAllText(_options.PublicKeyPath);
            }
            catch (IOException)
            {
                throw new UpdateCheckException(
                    "Update check failed: the configured public key file could not be read.");
            }
            catch (UnauthorizedAccessException)
            {
                throw new UpdateCheckException(
                    "Update check failed: the configured public key file could not be read.");
            }
        }
        else if (!string.IsNullOrWhiteSpace(_options.PublicKey))
        {
            pem = _options.PublicKey.Replace("\\n", "\n", StringComparison.Ordinal);
        }

        if (string.IsNullOrWhiteSpace(pem))
        {
            throw new UpdateCheckException(
                "Update check is not configured: the update public key is missing.");
        }

        if (pem.Contains("PRIVATE KEY", StringComparison.OrdinalIgnoreCase))
        {
            throw new UpdateCheckException(
                "Update check is not configured: the update public key setting must not contain a private key.");
        }

        ECDsa? key = null;
        try
        {
            key = ECDsa.Create();
            key.ImportFromPem(pem);
            if (key.KeySize != 256)
            {
                throw new UpdateCheckException(
                    "Update check is not configured: the update public key must be an ECDSA P-256 key.");
            }

            return key;
        }
        catch (UpdateCheckException)
        {
            key?.Dispose();
            throw;
        }
        catch (Exception exception) when (
            exception is CryptographicException or ArgumentException or FormatException)
        {
            key?.Dispose();
            throw new UpdateCheckException(
                "Update check is not configured: the update public key is not a valid ECDSA public key.");
        }
    }

    private async Task<byte[]> FetchAsync(
        Uri uri,
        int maxBytes,
        CancellationToken cancellationToken)
    {
        using var response = await _client
            .GetAsync(uri, HttpCompletionOption.ResponseHeadersRead, cancellationToken)
            .ConfigureAwait(false);
        if (!response.IsSuccessStatusCode)
        {
            throw new UpdateCheckException(
                $"Update check failed: the signed release endpoint returned HTTP {(int)response.StatusCode}.");
        }

        if (response.Content.Headers.ContentLength is long declared && declared > maxBytes)
        {
            throw new UpdateCheckException(
                "Update check failed: the signed release response is too large.");
        }

        await using var stream = await response.Content
            .ReadAsStreamAsync(cancellationToken)
            .ConfigureAwait(false);
        using var buffer = new MemoryStream();
        var chunk = new byte[8192];
        while (true)
        {
            var read = await stream
                .ReadAsync(chunk.AsMemory(0, chunk.Length), cancellationToken)
                .ConfigureAwait(false);
            if (read == 0)
            {
                return buffer.ToArray();
            }

            if (buffer.Length + read > maxBytes)
            {
                throw new UpdateCheckException(
                    "Update check failed: the signed release response is too large.");
            }

            buffer.Write(chunk, 0, read);
        }
    }

    private static void VerifySignature(
        ECDsa publicKey,
        byte[] metadataBytes,
        byte[] signatureBytes)
    {
        string text;
        try
        {
            text = Encoding.ASCII.GetString(signatureBytes);
        }
        catch (ArgumentException)
        {
            throw new UpdateCheckException(
                "Update check failed: the release metadata signature is invalid.");
        }

        var compact = new StringBuilder(text.Length);
        foreach (var character in text)
        {
            if (!char.IsWhiteSpace(character))
            {
                compact.Append(character);
            }
        }

        byte[] signature;
        try
        {
            signature = Convert.FromBase64String(compact.ToString());
        }
        catch (FormatException)
        {
            throw new UpdateCheckException(
                "Update check failed: the release metadata signature is invalid.");
        }

        bool valid;
        try
        {
            valid = publicKey.VerifyData(
                metadataBytes,
                signature,
                HashAlgorithmName.SHA256,
                DSASignatureFormat.Rfc3279DerSequence);
        }
        catch (CryptographicException)
        {
            valid = false;
        }

        if (!valid)
        {
            throw new UpdateCheckException(
                "Update check failed: the signed release metadata signature is invalid.");
        }
    }

    private static UpdateMetadataDocument ParseMetadata(byte[] metadataBytes)
    {
        UpdateMetadataDocument? metadata;
        try
        {
            metadata = JsonSerializer.Deserialize<UpdateMetadataDocument>(
                metadataBytes,
                Json);
        }
        catch (JsonException)
        {
            throw new UpdateCheckException(
                "Update check failed: the signed release metadata is not valid JSON.");
        }

        if (metadata is null
            || string.IsNullOrWhiteSpace(metadata.Version)
            || string.IsNullOrWhiteSpace(metadata.Channel)
            || metadata.Artifacts is null)
        {
            throw new UpdateCheckException(
                "Update check failed: the signed release metadata is incomplete.");
        }

        foreach (var artifact in metadata.Artifacts)
        {
            if (artifact is null
                || string.IsNullOrWhiteSpace(artifact.Name)
                || string.IsNullOrWhiteSpace(artifact.Sha256)
                || artifact.Sha256.Length != 64
                || !artifact.Sha256.All(Uri.IsHexDigit))
            {
                throw new UpdateCheckException(
                    "Update check failed: the signed release metadata has a malformed artifact entry.");
            }
        }

        return metadata;
    }

    private static async Task<string> VerifyArtifactAsync(
        string artifactPath,
        IReadOnlyList<UpdateArtifactMetadata> artifacts)
    {
        if (!File.Exists(artifactPath))
        {
            throw new UpdateCheckException(
                "Update check failed: the local artifact file was not found.");
        }

        if (artifacts.Count == 0)
        {
            throw new UpdateCheckException(
                "Update check failed: the signed release metadata lists no artifacts, "
                + "so the local artifact cannot be verified.");
        }

        string digest;
        try
        {
            await using var stream = new FileStream(
                artifactPath,
                FileMode.Open,
                FileAccess.Read,
                FileShare.Read);
            var hash = await SHA256.HashDataAsync(stream).ConfigureAwait(false);
            digest = Convert.ToHexString(hash).ToLowerInvariant();
        }
        catch (IOException)
        {
            throw new UpdateCheckException(
                "Update check failed: the local artifact file could not be read.");
        }
        catch (UnauthorizedAccessException)
        {
            throw new UpdateCheckException(
                "Update check failed: the local artifact file could not be read.");
        }

        if (!artifacts.Any(artifact =>
                string.Equals(artifact.Sha256, digest, StringComparison.OrdinalIgnoreCase)))
        {
            throw new UpdateCheckException(
                "Update check failed: the local artifact hash does not match the signed release metadata.");
        }

        return digest;
    }

    private static string Shorten(string? value)
    {
        var text = TerminalText.Sanitize(value, singleLine: true).Trim();
        return text.Length <= 40 ? text : text[..40] + "…";
    }

    public void Dispose()
    {
        if (_ownsClient)
        {
            _client.Dispose();
        }
    }
}
