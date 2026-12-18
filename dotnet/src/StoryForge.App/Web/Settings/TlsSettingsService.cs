using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using StoryForge.App.Security;

namespace StoryForge.App.Web.Settings;

/// <summary>
/// Certificate status and the two ways to change the host certificate. In
/// Network mode a change needs a restart, so the status says so. No answer
/// carries key material or an absolute path.
/// </summary>
internal sealed class TlsSettingsService
{
    private readonly string _dataDirectory;
    private readonly string _mode;
    private readonly string _host;
    private readonly string _certificatePath;
    private readonly string _passwordPath;
    private readonly string _pemPath;
    private readonly string _caPath;
    private readonly X509Certificate2? _activeCertificate;
    private readonly string? _activeFingerprint;
    private readonly object _gate = new();

    public TlsSettingsService(
        string dataDirectory,
        SecurityMode mode,
        string host,
        X509Certificate2? activeCertificate = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);
        ArgumentException.ThrowIfNullOrWhiteSpace(host);

        _dataDirectory = Path.GetFullPath(dataDirectory);
        _mode = mode == SecurityMode.Network ? "network" : "local";
        _host = host;
        var directory = CertsDirectory(_dataDirectory);
        _certificatePath = Path.Combine(directory, "host.pfx");
        _passwordPath = Path.Combine(directory, "host.pfx.password");
        _pemPath = Path.Combine(directory, "host.crt");
        _caPath = Path.Combine(directory, "ca.crt");
        _activeCertificate = activeCertificate;
        _activeFingerprint = activeCertificate is null
            ? null
            : TlsCertificate.Fingerprint(activeCertificate);
    }

    /// <summary>The current certificate state.</summary>
    public TlsStatusDto Get()
    {
        // A writer must not be seen half way through its three files.
        lock (_gate)
        {
            using var stored = Load();
            if (stored is not null)
            {
                // LocalOwner serves no TLS, so stored material is not pending.
                // In Network mode a stored certificate the running host did not
                // load needs a restart.
                var restart = _mode == "network"
                    && (_activeFingerprint is null
                        || !string.Equals(
                            TlsCertificate.Fingerprint(stored),
                            _activeFingerprint,
                            StringComparison.Ordinal));
                return Status(stored, restart);
            }

            // Network mode can run a certificate the owner supplied with --cert.
            return Status(_activeCertificate, restartRequired: false);
        }
    }

    /// <summary>The local CA file, or null when the host has no local CA.</summary>
    public string? CaPath => File.Exists(_caPath) ? _caPath : null;

    internal sealed record TlsSnapshot(
        byte[]? Certificate,
        byte[]? Password,
        byte[]? Pem,
        byte[]? Ca);

    internal TlsSnapshot Snapshot()
    {
        lock (_gate)
        {
            return new TlsSnapshot(
                ReadBytes(_certificatePath),
                ReadBytes(_passwordPath),
                ReadBytes(_pemPath),
                ReadBytes(_caPath));
        }
    }

    internal void Restore(TlsSnapshot snapshot)
    {
        lock (_gate)
        {
            RestoreFile(_certificatePath, snapshot.Certificate);
            RestoreFile(_passwordPath, snapshot.Password);
            RestoreFile(_pemPath, snapshot.Pem);
            RestoreFile(_caPath, snapshot.Ca);
        }
    }

    private static byte[]? ReadBytes(string path) =>
        File.Exists(path) ? File.ReadAllBytes(path) : null;

    private static void RestoreFile(string path, byte[]? content)
    {
        if (content is null)
        {
            TryDelete(path);
            return;
        }

        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        File.WriteAllBytes(path, content);
        HostPermissions.RestrictFile(path);
    }

    /// <summary>
    /// Creates a local CA and a leaf for the bind address. An existing
    /// certificate is not replaced: new material would break every device that
    /// trusted the old leaf.
    /// </summary>
    /// <exception cref="InvalidOperationException">A certificate already exists.</exception>
    public TlsStatusDto Generate()
    {
        lock (_gate)
        {
            if (File.Exists(_certificatePath))
            {
                throw new InvalidOperationException(
                    "A host certificate already exists. Import a pair to replace it, "
                    + "or remove it from data/certs first.");
            }

            var (certificate, _) = TlsCertificate.Create(_dataDirectory, _host);
            certificate.Dispose();
            using var stored = Load();
            return Status(stored, restartRequired: _mode == "network");
        }
    }

    /// <summary>Stores an imported pair, then reports the new state.</summary>
    /// <exception cref="ArgumentException">The pair is missing, invalid or mismatched.</exception>
    public TlsStatusDto Import(TlsImportRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);
        if (string.IsNullOrWhiteSpace(request.CertificatePem)
            || string.IsNullOrWhiteSpace(request.PrivateKeyPem))
        {
            throw new ArgumentException(
                "certificatePem and privateKeyPem are required.");
        }

        lock (_gate)
        {
            X509Certificate2 certificate;
            try
            {
                certificate = X509Certificate2.CreateFromPem(
                    request.CertificatePem,
                    request.PrivateKeyPem);
            }
            catch (CryptographicException exception)
            {
                throw new ArgumentException(
                    "The certificate and the private key are not a valid pair.",
                    exception);
            }

            using (certificate)
            {
                if (!HasMatchingKey(certificate))
                {
                    throw new ArgumentException(
                        "The certificate and the private key do not match.");
                }

                Write(certificate);
            }

            // An imported leaf is not issued by the local CA, so the old CA file
            // would no longer match the certificate the host serves.
            TryDelete(_caPath);
            using var stored = Load();
            return Status(stored, restartRequired: _mode == "network");
        }
    }

    /// <summary>
    /// The certificate's public key must be the public part of the supplied
    /// private key. The runtime does not prove that, so a mismatched pair would
    /// otherwise be stored and only fail when TLS binds.
    /// </summary>
    private static bool HasMatchingKey(X509Certificate2 certificate)
    {
        if (!certificate.HasPrivateKey)
        {
            return false;
        }

        // Compare the public halves of the two key objects. GetPublicKey()
        // returns the certificate's encoded key, which is not always the same
        // byte sequence as the private key's exported public part.
        using var rsaPrivate = certificate.GetRSAPrivateKey();
        if (rsaPrivate is not null)
        {
            using var rsaPublic = certificate.GetRSAPublicKey();
            return rsaPublic is not null
                && CryptographicOperations.FixedTimeEquals(
                    rsaPrivate.ExportSubjectPublicKeyInfo(),
                    rsaPublic.ExportSubjectPublicKeyInfo());
        }

        using var ecdsaPrivate = certificate.GetECDsaPrivateKey();
        if (ecdsaPrivate is not null)
        {
            using var ecdsaPublic = certificate.GetECDsaPublicKey();
            return ecdsaPublic is not null
                && CryptographicOperations.FixedTimeEquals(
                    ecdsaPrivate.ExportSubjectPublicKeyInfo(),
                    ecdsaPublic.ExportSubjectPublicKeyInfo());
        }

        return false;
    }

    private void Write(X509Certificate2 certificate)
    {
        var directory = CertsDirectory(_dataDirectory);
        HostPermissions.RestrictDirectory(directory);
        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var temporary = _certificatePath + ".tmp";
        File.WriteAllBytes(temporary, certificate.Export(X509ContentType.Pfx, password));
        File.Move(temporary, _certificatePath, overwrite: true);
        File.WriteAllText(_passwordPath, password);
        File.WriteAllText(_pemPath, certificate.ExportCertificatePem());
        HostPermissions.RestrictFile(_certificatePath);
        HostPermissions.RestrictFile(_passwordPath);
        HostPermissions.RestrictFile(_pemPath);
    }

    private TlsStatusDto Status(X509Certificate2? certificate, bool restartRequired)
    {
        if (certificate is null)
        {
            return new TlsStatusDto(
                _mode,
                false,
                null,
                null,
                null,
                null,
                null,
                0,
                restartRequired);
        }

        var remaining = (certificate.NotAfter.ToUniversalTime() - DateTime.UtcNow).TotalDays;
        return new TlsStatusDto(
            _mode,
            true,
            certificate.Subject,
            certificate.Issuer,
            new DateTimeOffset(certificate.NotBefore.ToUniversalTime()),
            new DateTimeOffset(certificate.NotAfter.ToUniversalTime()),
            TlsCertificate.Fingerprint(certificate),
            Math.Max(0, (int)Math.Floor(remaining)),
            restartRequired);
    }

    private X509Certificate2? Load()
    {
        if (!File.Exists(_certificatePath))
        {
            return null;
        }

        try
        {
            var password = File.Exists(_passwordPath)
                ? File.ReadAllText(_passwordPath).TrimEnd('\r', '\n')
                : string.Empty;
            return new X509Certificate2(_certificatePath, password);
        }
        catch (CryptographicException)
        {
            // A damaged or password-less file is reported as no certificate
            // rather than as a host error.
            return null;
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private static void TryDelete(string path)
    {
        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string CertsDirectory(string dataDirectory) =>
        Path.Combine(dataDirectory, "certs");
}
