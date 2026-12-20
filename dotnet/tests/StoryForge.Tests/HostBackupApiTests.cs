using System.IO.Compression;
using System.Net;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;

namespace StoryForge.Tests;

/// <summary>Host backup routes, driven by the real host over a temporary data directory.</summary>
public sealed class HostBackupApiTests
{
    [Fact]
    public async Task Host_lists_backups_as_an_empty_list()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            var body = await client.GetStringAsync("/api/settings/backups");
            using var document = JsonDocument.Parse(body);
            Assert.Empty(
                document.RootElement.GetProperty("backups").EnumerateArray().ToArray());
            Assert.DoesNotContain(data, body, StringComparison.Ordinal);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_creates_one_backup_and_lists_it()
    {
        var data = TemporaryDirectory();
        var projectFile = Path.Combine(data, "projects", "p1", "notes.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(projectFile)!);
        File.WriteAllText(projectFile, "hello");
        var organizationWorkflow = Path.Combine(
            data,
            "workflows",
            "org_alpha",
            "custom-v1.0.0",
            "workflow.yaml");
        Directory.CreateDirectory(Path.GetDirectoryName(organizationWorkflow)!);
        File.WriteAllText(organizationWorkflow, "id: custom\n");
        var organizationDraft = Path.Combine(
            data,
            "workflow-builder",
            "organizations",
            "org_alpha",
            "drafts",
            "draft-1.json");
        Directory.CreateDirectory(Path.GetDirectoryName(organizationDraft)!);
        File.WriteAllText(organizationDraft, "{}");
        var builderTemp = Path.Combine(
            data,
            "workflow-builder",
            "organizations",
            "org_alpha",
            "tmp",
            "scratch.txt");
        Directory.CreateDirectory(Path.GetDirectoryName(builderTemp)!);
        File.WriteAllText(builderTemp, "temporary");
        var secrets = Path.Combine(data, "secrets");
        Directory.CreateDirectory(secrets);
        File.WriteAllText(Path.Combine(secrets, "vault.json"), "VAULT-JSON-MARKER");
        File.WriteAllText(Path.Combine(secrets, "vault.key"), "VAULT-KEY-MARKER");
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var created = await client.PostAsync("/api/settings/backups", null);
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
            var body = await created.Content.ReadAsStringAsync();
            Assert.DoesNotContain(data, body, StringComparison.Ordinal);

            using var document = JsonDocument.Parse(body);
            var id = document.RootElement.GetProperty("backupId").GetString();
            Assert.False(string.IsNullOrWhiteSpace(id));
            Assert.True(document.RootElement.GetProperty("sizeBytes").GetInt64() > 0);
            Assert.True(document.RootElement.GetProperty("createdAt").TryGetDateTimeOffset(
                out _));

            var archivePath = Path.Combine(data, "backups", id + ".zip");
            Assert.True(File.Exists(archivePath));
            using var archive = ZipFile.OpenRead(archivePath);
            Assert.Contains(archive.Entries, entry => entry.FullName == "runs.db");
            Assert.Contains(archive.Entries, entry => entry.FullName == "app.db");
            Assert.Contains(archive.Entries, entry => entry.FullName == "manifest.json");
            Assert.Contains(
                archive.Entries,
                entry => entry.FullName == "projects/p1/notes.txt");
            Assert.Contains(
                archive.Entries,
                entry => entry.FullName
                    == "workflows/org_alpha/custom-v1.0.0/workflow.yaml");
            Assert.Contains(
                archive.Entries,
                entry => entry.FullName
                    == "workflow-builder/organizations/org_alpha/drafts/draft-1.json");
            Assert.DoesNotContain(
                archive.Entries,
                entry => entry.FullName.StartsWith(
                        "workflow-builder/",
                        StringComparison.Ordinal)
                    && entry.FullName.Contains("/tmp/", StringComparison.Ordinal));
            foreach (var archiveEntry in archive.Entries)
            {
                Assert.DoesNotContain(
                    "secrets",
                    archiveEntry.FullName,
                    StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain(
                    "vault",
                    archiveEntry.FullName,
                    StringComparison.OrdinalIgnoreCase);
                if (archiveEntry.Length == 0)
                {
                    continue;
                }

                using var reader = new StreamReader(archiveEntry.Open());
                var entryText = await reader.ReadToEndAsync();
                Assert.DoesNotContain("VAULT-JSON-MARKER", entryText, StringComparison.Ordinal);
                Assert.DoesNotContain("VAULT-KEY-MARKER", entryText, StringComparison.Ordinal);
            }

            var listed = await client.GetStringAsync("/api/settings/backups");
            Assert.DoesNotContain(data, listed, StringComparison.Ordinal);
            using var after = JsonDocument.Parse(listed);
            var entry = Assert.Single(
                after.RootElement.GetProperty("backups").EnumerateArray().ToArray());
            Assert.Equal(id, entry.GetProperty("backupId").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_lists_the_newest_backup_first()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            var first = await CreateAsync(client);
            // The list orders by file time, so the two writes need distinct times.
            await Task.Delay(TimeSpan.FromSeconds(1.1));
            var second = await CreateAsync(client);
            Assert.NotEqual(first, second);

            var listed = await client.GetStringAsync("/api/settings/backups");
            using var document = JsonDocument.Parse(listed);
            var backups = document.RootElement
                .GetProperty("backups")
                .EnumerateArray()
                .ToArray();
            Assert.Equal(2, backups.Length);
            Assert.Equal(second, backups[0].GetProperty("backupId").GetString());
            Assert.Equal(first, backups[1].GetProperty("backupId").GetString());
        }
        finally
        {
            Delete(data);
        }
    }

    private static async Task<string> CreateAsync(HttpClient client)
    {
        using var response = await client.PostAsync("/api/settings/backups", null);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("backupId").GetString()
            ?? throw new InvalidOperationException("The backup id was absent.");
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
            $"storyforge-backups-{Guid.NewGuid():N}");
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
