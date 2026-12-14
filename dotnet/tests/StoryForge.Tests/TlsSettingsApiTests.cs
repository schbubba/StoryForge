using System.Net;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;

namespace StoryForge.Tests;

/// <summary>Certificate status, CA download, generate and import over the real host.</summary>
public sealed class TlsSettingsApiTests
{
    [Fact]
    public async Task Host_reports_no_certificate_before_one_exists()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            var body = await client.GetStringAsync("/api/settings/tls");
            using var document = JsonDocument.Parse(body);

            Assert.False(document.RootElement.GetProperty("hasCertificate").GetBoolean());
            Assert.Equal("local", document.RootElement.GetProperty("mode").GetString());
            Assert.Equal(0, document.RootElement.GetProperty("daysRemaining").GetInt32());
            Assert.False(document.RootElement.GetProperty("restartRequired").GetBoolean());
            Assert.Equal(JsonValueKind.Null, document.RootElement.GetProperty("fingerprint").ValueKind);
            Assert.DoesNotContain("PRIVATE KEY", body, StringComparison.Ordinal);
            Assert.DoesNotContain(data, body, StringComparison.Ordinal);

            using var ca = await client.GetAsync("/api/settings/tls/ca");
            Assert.Equal(HttpStatusCode.NotFound, ca.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_generates_a_certificate_and_serves_the_ca()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var generated = await client.PostAsync("/api/settings/tls/generate", null);
            Assert.Equal(HttpStatusCode.OK, generated.StatusCode);
            var body = await generated.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(body);

            Assert.True(document.RootElement.GetProperty("hasCertificate").GetBoolean());
            // LocalOwner serves no TLS, so nothing is pending a restart.
            Assert.False(document.RootElement.GetProperty("restartRequired").GetBoolean());
            Assert.Equal(
                64,
                document.RootElement.GetProperty("fingerprint").GetString()!.Length);
            Assert.True(document.RootElement.GetProperty("daysRemaining").GetInt32() > 0);
            Assert.DoesNotContain("PRIVATE KEY", body, StringComparison.Ordinal);
            Assert.DoesNotContain(data, body, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(data, "certs", "host.pfx")));
            Assert.True(File.Exists(Path.Combine(data, "certs", "ca.crt")));

            using var ca = await client.GetAsync("/api/settings/tls/ca");
            Assert.Equal(HttpStatusCode.OK, ca.StatusCode);
            var pem = await ca.Content.ReadAsStringAsync();
            Assert.Contains("BEGIN CERTIFICATE", pem, StringComparison.Ordinal);
            Assert.DoesNotContain("PRIVATE KEY", pem, StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_refuses_a_second_generate()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var first = await client.PostAsync("/api/settings/tls/generate", null);
            Assert.Equal(HttpStatusCode.OK, first.StatusCode);

            using var second = await client.PostAsync("/api/settings/tls/generate", null);
            Assert.Equal(HttpStatusCode.Conflict, second.StatusCode);
            Assert.Contains(
                "already exists",
                await second.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_imports_a_matching_pair_and_refuses_a_mismatch()
    {
        var data = TemporaryDirectory();
        using var key = RSA.Create(2048);
        var request = new CertificateRequest(
            "CN=imported-host",
            key,
            HashAlgorithmName.SHA256,
            RSASignaturePadding.Pkcs1);
        using var certificate = request.CreateSelfSigned(
            DateTimeOffset.UtcNow.AddDays(-1),
            DateTimeOffset.UtcNow.AddYears(1));
        var certificatePem = certificate.ExportCertificatePem();
        var matchingKey = key.ExportPkcs8PrivateKeyPem();
        using var otherKey = RSA.Create(2048);
        var mismatchedKey = otherKey.ExportPkcs8PrivateKeyPem();

        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var mismatch = await client.PostAsJsonAsync(
                "/api/settings/tls/import",
                new { certificatePem, privateKeyPem = mismatchedKey });
            Assert.Equal(HttpStatusCode.BadRequest, mismatch.StatusCode);
            Assert.False(File.Exists(Path.Combine(data, "certs", "host.pfx")));

            using var incomplete = await client.PostAsJsonAsync(
                "/api/settings/tls/import",
                new { certificatePem });
            Assert.Equal(HttpStatusCode.BadRequest, incomplete.StatusCode);

            using var unknown = await client.PostAsJsonAsync(
                "/api/settings/tls/import",
                new { certificatePem, privateKeyPem = matchingKey, extra = true });
            Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);

            using var imported = await client.PostAsJsonAsync(
                "/api/settings/tls/import",
                new { certificatePem, privateKeyPem = matchingKey });
            Assert.True(
                imported.StatusCode == HttpStatusCode.OK,
                await imported.Content.ReadAsStringAsync());
            Assert.True(File.Exists(Path.Combine(data, "certs", "host.pfx")));
            Assert.True(File.Exists(Path.Combine(data, "certs", "host.pfx.password")));
            Assert.DoesNotContain(
                "PRIVATE KEY",
                await imported.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);

            var status = await client.GetStringAsync("/api/settings/tls");
            using var document = JsonDocument.Parse(status);
            Assert.True(document.RootElement.GetProperty("hasCertificate").GetBoolean());
            Assert.Contains(
                "imported-host",
                document.RootElement.GetProperty("subject").GetString()!,
                StringComparison.Ordinal);
            Assert.False(document.RootElement.GetProperty("restartRequired").GetBoolean());
        }
        finally
        {
            Delete(data);
        }
    }

    private static async Task<WebServerHandle> StartAsync(string data)
    {
        // Serve a UI build, as the shipped host does, so an unmatched API path
        // takes the same fallback route here as in production.
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        File.WriteAllText(Path.Combine(ui, "index.html"), "<!doctype html><title>test</title>");
        return await new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = WorkflowsDirectory(),
            DataDirectory = data,
            UiDirectory = ui,
        });
    }

    private static string WorkflowsDirectory() =>
        Path.Combine(RepositoryRoot(), "workflows");

    private static string RepositoryRoot()
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return directory?.FullName
            ?? throw new InvalidOperationException("The repository root was not found.");
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-tls-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            Directory.Delete(path, true);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
