using System.Net;
using System.Reflection;
using System.Text.Json;
using StoryForge.App.Web;
using StoryForge.App.Web.Settings;

namespace StoryForge.Tests;

/// <summary>Read-only full-instance backup status and archive list.</summary>
public sealed class FullInstanceBackupApiTests
{
    [Fact]
    public async Task Host_lists_empty_full_instance_backup_status_without_paths()
    {
        var data = TemporaryDirectory();
        try
        {
            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            var body = await client.GetStringAsync("/api/settings/full-instance-backups");
            using var document = JsonDocument.Parse(body);
            var status = document.RootElement.GetProperty("status");
            Assert.False(status.GetProperty("scheduleEnabled").GetBoolean());
            Assert.Equal(24, status.GetProperty("intervalHours").GetDouble());
            Assert.Equal(7, status.GetProperty("retentionCount").GetInt32());
            Assert.Equal(JsonValueKind.Null, status.GetProperty("lastAttemptAt").ValueKind);
            Assert.Equal(JsonValueKind.Null, status.GetProperty("lastError").ValueKind);
            Assert.Empty(
                document.RootElement.GetProperty("backups").EnumerateArray().ToArray());
            Assert.DoesNotContain(data, body, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public async Task Host_returns_sanitized_full_instance_status_and_archives()
    {
        var data = TemporaryDirectory();
        try
        {
            Directory.CreateDirectory(data);
            var archiveDirectory = Path.Combine(data, "backups", "full");
            Directory.CreateDirectory(archiveDirectory);
            var archivePath = Path.Combine(
                archiveDirectory,
                "full-20261223-100000.sfbackup");
            await File.WriteAllBytesAsync(archivePath, new byte[2048]);
            var statusPath = Path.Combine(data, "backup-status.json");
            await File.WriteAllTextAsync(
                statusPath,
                JsonSerializer.Serialize(new
                {
                    scheduleEnabled = true,
                    intervalHours = 12,
                    retentionCount = 4,
                    lastAttemptAt = "2026-12-23T10:00:00Z",
                    lastSuccessAt = "2026-12-23T10:00:05Z",
                    lastFailureAt = "2026-12-22T22:00:03Z",
                    lastBackupId = "full-20261223-100000",
                    lastSizeBytes = 2048L,
                    lastError = $"Failed near {Path.Combine(data, "private.db")}",
                    nextScheduledAt = "2026-12-23T22:00:00Z",
                }));

            await using var server = await StartAsync(data);
            using var client = server.CreateClient();

            using var response = await client.GetAsync("/api/settings/full-instance-backups");
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var body = await response.Content.ReadAsStringAsync();
            Assert.DoesNotContain(data, body, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("C:", body, StringComparison.OrdinalIgnoreCase);

            using var document = JsonDocument.Parse(body);
            var status = document.RootElement.GetProperty("status");
            Assert.False(status.GetProperty("scheduleEnabled").GetBoolean());
            Assert.Equal(24, status.GetProperty("intervalHours").GetDouble());
            Assert.Equal(7, status.GetProperty("retentionCount").GetInt32());
            Assert.True(status.GetProperty("lastAttemptAt").TryGetDateTimeOffset(out _));
            Assert.True(status.GetProperty("lastSuccessAt").TryGetDateTimeOffset(out _));
            Assert.True(status.GetProperty("lastFailureAt").TryGetDateTimeOffset(out _));
            Assert.Equal(
                "full-20261223-100000",
                status.GetProperty("lastBackupId").GetString());
            Assert.Equal(2048L, status.GetProperty("lastSizeBytes").GetInt64());
            var lastError = status.GetProperty("lastError").GetString();
            Assert.NotNull(lastError);
            Assert.Contains("~", lastError, StringComparison.Ordinal);

            var archive = Assert.Single(
                document.RootElement.GetProperty("backups").EnumerateArray().ToArray());
            Assert.Equal(
                "full-20261223-100000",
                archive.GetProperty("backupId").GetString());
            Assert.Equal(2048L, archive.GetProperty("sizeBytes").GetInt64());
            Assert.True(archive.GetProperty("encrypted").GetBoolean());
            Assert.True(archive.GetProperty("createdAt").TryGetDateTimeOffset(out _));
        }
        finally
        {
            Delete(data);
        }
    }

    [Fact]
    public void OpenApi_documents_full_instance_backup_route_and_schemas()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(Path.Combine(RepositoryRoot(), "openapi.app.json")));
        var path = document.RootElement
            .GetProperty("paths")
            .GetProperty("/api/settings/full-instance-backups")
            .GetProperty("get");
        Assert.Equal("listFullInstanceBackups", path.GetProperty("operationId").GetString());

        var schemas = document.RootElement
            .GetProperty("components")
            .GetProperty("schemas");
        foreach (var (type, name) in new[]
                 {
                     (typeof(FullInstanceBackupOverviewDto), "FullInstanceBackupOverview"),
                     (typeof(FullBackupStatusDto), "FullInstanceBackupStatus"),
                     (typeof(FullBackupEntryDto), "FullInstanceBackupEntry"),
                 })
        {
            Assert.True(schemas.TryGetProperty(name, out var schema), name);
            var documented = schema.GetProperty("properties")
                .EnumerateObject()
                .Select(property => property.Name)
                .ToHashSet(StringComparer.Ordinal);
            var dto = type.GetProperties(BindingFlags.Public | BindingFlags.Instance)
                .Select(property => JsonNamingPolicy.CamelCase.ConvertName(property.Name))
                .ToHashSet(StringComparer.Ordinal);
            Assert.True(
                dto.SetEquals(documented),
                $"{name}: DTO has {string.Join(", ", dto.Except(documented))}; "
                + $"document has {string.Join(", ", documented.Except(dto))}");
        }
    }

    private static async Task<WebServerHandle> StartAsync(string data)
    {
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        File.WriteAllText(Path.Combine(ui, "index.html"), "<!doctype html><title>test</title>");
        return await new WebCommand().StartAsync(new WebCommandOptions
        {
            Port = 0,
            WorkflowsDirectory = Path.Combine(RepositoryRoot(), "workflows"),
            DataDirectory = data,
            UiDirectory = ui,
        });
    }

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
            $"storyforge-full-backup-api-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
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
