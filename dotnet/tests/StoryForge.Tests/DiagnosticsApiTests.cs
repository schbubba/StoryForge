using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;

namespace StoryForge.Tests;

/// <summary>Diagnostics bundle routes, driven through the real host.</summary>
public sealed class DiagnosticsApiTests
{
    [Fact]
    public async Task Host_creates_a_bundle_with_a_download_link()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.PostAsync("/api/settings/diagnostics", null);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(body);
            var bundleId = document.RootElement.GetProperty("bundleId").GetString();
            Assert.NotNull(bundleId);
            Assert.StartsWith("diag-", bundleId, StringComparison.Ordinal);
            Assert.Equal(
                $"/api/settings/diagnostics/{bundleId}",
                document.RootElement.GetProperty("downloadUrl").GetString());
            Assert.True(document.RootElement.GetProperty("sizeBytes").GetInt64() > 0);
            Assert.DoesNotContain(data, body, StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(data, "diagnostics", bundleId + ".json")));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_downloads_the_bundle_as_json()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var created = await client.PostAsync("/api/settings/diagnostics", null);
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            using var dto = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            var link = dto.RootElement.GetProperty("downloadUrl").GetString();
            Assert.NotNull(link);

            using var download = await client.GetAsync(link);
            Assert.Equal(HttpStatusCode.OK, download.StatusCode);
            Assert.Equal("application/json", download.Content.Headers.ContentType?.MediaType);
            using var bundle = JsonDocument.Parse(await download.Content.ReadAsStringAsync());
            Assert.Equal("local", bundle.RootElement.GetProperty("mode").GetString());
            Assert.Equal(
                JsonValueKind.Object,
                bundle.RootElement.GetProperty("runtime").ValueKind);
            Assert.True(bundle.RootElement.TryGetProperty("generatedAt", out _));
            Assert.True(bundle.RootElement.TryGetProperty("logs", out var logs));
            Assert.Equal(JsonValueKind.Array, logs.ValueKind);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_writes_its_own_log_file_for_the_bundle()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var created = await client.PostAsync("/api/settings/diagnostics", null);
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            using var dto = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            var path = Path.Combine(
                data,
                "diagnostics",
                dto.RootElement.GetProperty("bundleId").GetString() + ".json");
            using var bundle = JsonDocument.Parse(await File.ReadAllTextAsync(path));

            var logs = bundle.RootElement.GetProperty("logs").EnumerateArray().ToArray();
            var host = Assert.Single(
                logs,
                entry => entry.GetProperty("name").GetString()!
                    .StartsWith("host-", StringComparison.Ordinal));
            Assert.NotEmpty(host.GetProperty("lines").EnumerateArray());
            Assert.True(File.Exists(Path.Combine(
                data,
                "logs",
                host.GetProperty("name").GetString()!)));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_removes_secrets_and_home_paths_from_the_bundle()
    {
        var data = TemporaryDirectory();
        try
        {
            var home = Environment.GetFolderPath(Environment.SpecialFolder.UserProfile);
            var logs = Path.Combine(data, "logs");
            Directory.CreateDirectory(logs);
            await File.WriteAllTextAsync(
                Path.Combine(logs, "host.log"),
                "start key=sk-test-secret token=sf_abcdefghijklmnop\n"
                + "cookie sf_session=cookiesecret\n"
                + "setup token: AbCdEfGhIjKlMnOpQrStUvWxYz0123456789_-ab\n"
                + "request /pair?code=SECRETPAIR123\n"
                + $"path {Path.Combine(home, "notes.txt")}\n");

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var created = await client.PostAsync("/api/settings/diagnostics", null);
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            using var dto = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            var path = Path.Combine(
                data,
                "diagnostics",
                dto.RootElement.GetProperty("bundleId").GetString() + ".json");
            var text = await File.ReadAllTextAsync(path);

            Assert.Contains("host.log", text, StringComparison.Ordinal);
            Assert.DoesNotContain("sk-test-secret", text, StringComparison.Ordinal);
            Assert.DoesNotContain("abcdefghijklmnop", text, StringComparison.Ordinal);
            Assert.DoesNotContain("cookiesecret", text, StringComparison.Ordinal);
            Assert.DoesNotContain(
                "AbCdEfGhIjKlMnOpQrStUvWxYz0123456789_-ab",
                text,
                StringComparison.Ordinal);
            Assert.DoesNotContain("SECRETPAIR123", text, StringComparison.Ordinal);
            Assert.Contains("code=***", text, StringComparison.Ordinal);
            if (!string.IsNullOrWhiteSpace(home) && home.Length > 1)
            {
                // The log line carries the raw path; the bundle holds it escaped.
                var escapedHome = JsonSerializer.Serialize(home).Trim('"');
                Assert.DoesNotContain(home, text, StringComparison.Ordinal);
                Assert.DoesNotContain(escapedHome, text, StringComparison.OrdinalIgnoreCase);
                Assert.Contains("~", text, StringComparison.Ordinal);
            }

            Assert.DoesNotContain(data, text, StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_omits_vault_and_key_material_from_the_bundle()
    {
        var data = TemporaryDirectory();
        try
        {
            var secrets = Path.Combine(data, "secrets");
            Directory.CreateDirectory(secrets);
            await File.WriteAllTextAsync(
                Path.Combine(secrets, "vault.json"),
                "VAULT-JSON-MARKER");
            await File.WriteAllTextAsync(
                Path.Combine(secrets, "vault.key"),
                "VAULT-KEY-MARKER");

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var created = await client.PostAsync("/api/settings/diagnostics", null);
            Assert.Equal(HttpStatusCode.OK, created.StatusCode);
            using var dto = JsonDocument.Parse(await created.Content.ReadAsStringAsync());
            var path = Path.Combine(
                data,
                "diagnostics",
                dto.RootElement.GetProperty("bundleId").GetString() + ".json");
            var text = await File.ReadAllTextAsync(path);

            Assert.DoesNotContain("VAULT-JSON-MARKER", text, StringComparison.Ordinal);
            Assert.DoesNotContain("VAULT-KEY-MARKER", text, StringComparison.Ordinal);
            Assert.DoesNotContain("vault.json", text, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("vault.key", text, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_answers_404_for_an_unknown_bundle()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.GetAsync(
                "/api/settings/diagnostics/diag-20260101T000000Z-00000000");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_answers_404_and_deletes_an_expired_bundle()
    {
        var data = TemporaryDirectory();
        try
        {
            var directory = Path.Combine(data, "diagnostics");
            Directory.CreateDirectory(directory);
            const string bundleId = "diag-20200101T000000Z-deadbeef";
            var path = Path.Combine(directory, bundleId + ".json");
            await File.WriteAllTextAsync(path, "{}");

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.GetAsync(
                $"/api/settings/diagnostics/{bundleId}");

            Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
            Assert.False(File.Exists(path));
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
        await File.WriteAllTextAsync(
            Path.Combine(ui, "index.html"),
            "<!doctype html><title>test</title>");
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
            $"storyforge-diagnostics-{Guid.NewGuid():N}");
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
