using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;

namespace StoryForge.App.Security;

/// <summary>
/// The host certificate. Network mode creates a local CA and a leaf signed by
/// it, or loads a certificate the owner supplied.
/// </summary>
internal static class TlsCertificate
{
    public static X509Certificate2 Ensure(
        string dataDirectory,
        string bindAddress,
        string? path,
        string? password,
        bool create)
    {
        if (!string.IsNullOrWhiteSpace(path))
        {
            if (!File.Exists(path))
            {
                throw new InvalidOperationException($"The certificate file '{path}' was not found.");
            }

            return new X509Certificate2(path, password);
        }

        var certificatePath = Path.Combine(dataDirectory, "certs", "host.pfx");
        // Reuse the stored certificate: a new one would change the fingerprint
        // and break every device that trusted the old leaf.
        if (File.Exists(certificatePath))
        {
            var stored = Path.Combine(dataDirectory, "certs", "host.pfx.password");
            return new X509Certificate2(certificatePath, File.ReadAllText(stored).Trim());
        }

        if (!create)
        {
            throw new InvalidOperationException(
                "Network mode needs a certificate. Run once with --create-cert, or pass --cert <pfx>.");
        }

        return Create(dataDirectory, bindAddress).Certificate;
    }

    public static (X509Certificate2 Certificate, string Fingerprint) Create(
        string dataDirectory,
        string bindAddress)
    {
        var directory = Path.Combine(dataDirectory, "certs");
        Directory.CreateDirectory(directory);
        var now = DateTimeOffset.UtcNow;

        using var caKey = RSA.Create(2048);
        var caRequest = new CertificateRequest(
            "CN=StorivaraOS Local CA",
            caKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        caRequest.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(true, false, 0, true));
        caRequest.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.KeyCertSign | X509KeyUsageFlags.CrlSign,
                true));
        caRequest.CertificateExtensions.Add(
            new X509SubjectKeyIdentifierExtension(caRequest.PublicKey, false));
        using var ca = caRequest.CreateSelfSigned(now.AddDays(-1), now.AddYears(10));

        using var leafKey = RSA.Create(2048);
        var leafRequest = new CertificateRequest(
            "CN=StorivaraOS",
            leafKey,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        leafRequest.CertificateExtensions.Add(
            new X509BasicConstraintsExtension(false, false, 0, false));
        leafRequest.CertificateExtensions.Add(
            new X509KeyUsageExtension(
                X509KeyUsageFlags.DigitalSignature | X509KeyUsageFlags.KeyEncipherment,
                true));
        leafRequest.CertificateExtensions.Add(
            new X509EnhancedKeyUsageExtension(
                new OidCollection { new("1.3.6.1.5.5.7.3.1") },
                false));

        var names = new SubjectAlternativeNameBuilder();
        names.AddDnsName("localhost");
        names.AddIpAddress(IPAddress.Loopback);
        names.AddIpAddress(IPAddress.IPv6Loopback);
        if (IPAddress.TryParse(bindAddress, out var bindIp)
            && !bindIp.Equals(IPAddress.Any)
            && !bindIp.Equals(IPAddress.IPv6Any)
            && !IPAddress.IsLoopback(bindIp))
        {
            names.AddIpAddress(bindIp);
        }

        // The machine name and its LAN addresses, so a browser on another
        // device can trust the advertised URL, not only 127.0.0.1.
        names.AddDnsName(Dns.GetHostName());
        try
        {
            foreach (var address in Dns.GetHostAddresses(Dns.GetHostName()))
            {
                if (!IPAddress.IsLoopback(address)
                    && !address.Equals(IPAddress.Any)
                    && !address.Equals(IPAddress.IPv6Any))
                {
                    names.AddIpAddress(address);
                }
            }
        }
        catch (SocketException)
        {
            // The bind address is still in the certificate.
        }

        leafRequest.CertificateExtensions.Add(names.Build());
        using var issued = leafRequest.Create(
            ca,
            now.AddDays(-1),
            now.AddYears(2),
            RandomNumberGenerator.GetBytes(16));
        using var leaf = issued.CopyWithPrivateKey(leafKey);

        var password = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32));
        var pfxPath = Path.Combine(directory, "host.pfx");
        File.WriteAllBytes(pfxPath, leaf.Export(X509ContentType.Pfx, password));
        File.WriteAllText(Path.Combine(directory, "host.pfx.password"), password);
        File.WriteAllText(Path.Combine(directory, "ca.crt"), ca.ExportCertificatePem());
        Restrict(pfxPath);
        Restrict(Path.Combine(directory, "host.pfx.password"));

        var certificate = new X509Certificate2(pfxPath, password);
        return (certificate, Fingerprint(certificate));
    }

    public static string Fingerprint(X509Certificate2 certificate) =>
        Convert.ToHexString(certificate.GetCertHash(HashAlgorithmName.SHA256))
            .ToLowerInvariant();

    private static void Restrict(string path)
    {
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(path, UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }
    }
}
