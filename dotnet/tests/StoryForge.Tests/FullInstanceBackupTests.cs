using System.IO.Compression;
using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App;
using StoryForge.App.Audit;
using StoryForge.App.Web;
using StoryForge.App.Web.Settings;

namespace StoryForge.Tests;

/// <summary>Full-instance backup format, restore validation, retention and schedule.</summary>
public sealed class FullInstanceBackupTests
{
    private const string Passphrase = "full-instance-test-passphrase-2026";

    [Fact]
    public async Task Full_backup_round_trips_all_stores_files_and_audit_chain()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        await SeedDataAsync(data);
        var passphraseFile = WritePassphraseFile(temp.Path);

        var policy = new BackupPolicy { PassphraseFile = passphraseFile, RetentionCount = 5 };
        var service = new FullInstanceBackupService(data, policy);
        var createdAt = new DateTimeOffset(2026, 12, 23, 12, 34, 56, 789, TimeSpan.Zero);
        var backup = await service.CreateAsync(createdAt);

        Assert.True(backup.Encrypted);
        Assert.StartsWith("full-", backup.BackupId, StringComparison.Ordinal);
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        Assert.True(File.Exists(archivePath));

        var archiveBytes = await File.ReadAllBytesAsync(archivePath);
        Assert.False(ContainsAscii(archiveBytes, "SQLite format 3"));
        Assert.False(ContainsAscii(archiveBytes, "VAULT-JSON-MARKER"));
        Assert.False(ContainsAscii(archiveBytes, "VAULT-KEY-MARKER"));
        Assert.False(ContainsAscii(archiveBytes, "project-sentinel"));

        var restored = Path.Combine(temp.Path, "restored");
        var result = FullInstanceBackupService.Restore(
            archivePath,
            restored,
            passphraseFile,
            policy);
        Assert.True(result.AuditChainValid);
        Assert.Equal(2, result.AuditEventsChecked);
        Assert.True(result.FilesRestored > 0);

        Assert.Equal(
            "{\"theme\":\"dark\"}",
            await File.ReadAllTextAsync(Path.Combine(restored, "host-settings.json")));
        Assert.Equal(
            "project-sentinel",
            await File.ReadAllTextAsync(Path.Combine(restored, "projects", "p1", "notes.txt")));
        Assert.Equal(
            "workflow-marker",
            await File.ReadAllTextAsync(
                Path.Combine(restored, "workflows", "org_alpha", "custom-v1.0.0", "workflow.yaml")));
        Assert.Equal(
            "draft-marker",
            await File.ReadAllTextAsync(
                Path.Combine(
                    restored,
                    "workflow-builder",
                    "organizations",
                    "org_alpha",
                    "drafts",
                    "draft-1.json")));
        Assert.False(Directory.Exists(Path.Combine(
            restored,
            "workflow-builder",
            "organizations",
            "org_alpha",
            "tmp")));
        Assert.Equal(
            "CA-MARKER",
            await File.ReadAllTextAsync(Path.Combine(restored, "certs", "ca.crt")));
        Assert.Equal(
            "VAULT-JSON-MARKER",
            await File.ReadAllTextAsync(Path.Combine(restored, "secrets", "vault.json")));
        Assert.Equal(
            "VAULT-KEY-MARKER",
            await File.ReadAllTextAsync(Path.Combine(restored, "secrets", "vault.key")));
        Assert.Equal(
            "PUBLIC-KEY-MARKER",
            await File.ReadAllTextAsync(
                Path.Combine(restored, "capabilities", "public-keys.json")));
        Assert.Equal(
            "auth-log-marker",
            await File.ReadAllTextAsync(Path.Combine(restored, "auth.log")));
        Assert.Equal(
            "{\"log\":\"marker\"}",
            await File.ReadAllTextAsync(
                Path.Combine(restored, "logs", "host-20261223.jsonl")));
        Assert.False(Directory.Exists(Path.Combine(restored, "backups")));
        Assert.False(Directory.Exists(Path.Combine(restored, "diagnostics")));
        Assert.False(File.Exists(Path.Combine(restored, "setup-token")));

        Assert.Equal("runs-sentinel", ReadScalar(
            Path.Combine(restored, "runs.db"),
            "SELECT value FROM marker WHERE id = 1"));
        Assert.Equal("app-sentinel", ReadScalar(
            Path.Combine(restored, "app.db"),
            "SELECT value FROM marker WHERE id = 1"));
        Assert.Equal("operations-sentinel", ReadScalar(
            Path.Combine(restored, "operations.db"),
            "SELECT value FROM marker WHERE id = 1"));
        Assert.Equal("calendar-sentinel", ReadScalar(
            Path.Combine(restored, "calendar.db"),
            "SELECT value FROM marker WHERE id = 1"));
        Assert.Equal("inference-sentinel", ReadScalar(
            Path.Combine(restored, "inference.db"),
            "SELECT value FROM marker WHERE id = 1"));
        Assert.Equal("rate-limit-sentinel", ReadScalar(
            Path.Combine(restored, "rate-limits.db"),
            "SELECT value FROM marker WHERE id = 1"));

        var audit = AuditStore.VerifyFile(Path.Combine(restored, "audit.db"));
        Assert.True(audit.Valid, audit.Failure);
        Assert.Equal(2, audit.EventsChecked);
    }

    [Fact]
    public async Task Full_backup_rejects_wrong_passphrase_tampered_and_corrupt_archives()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        await SeedDataAsync(data);
        var passphraseFile = WritePassphraseFile(temp.Path);
        var service = new FullInstanceBackupService(
            data,
            new BackupPolicy { PassphraseFile = passphraseFile });
        var backup = await service.CreateAsync();
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);

        var wrongFile = Path.Combine(temp.Path, "wrong-passphrase.txt");
        await File.WriteAllTextAsync(wrongFile, "another-long-passphrase-2026");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                wrongFile,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var wrongTarget = Path.Combine(temp.Path, "restore-wrong");
        var wrong = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(archivePath, wrongTarget, wrongFile));
        Assert.Contains("passphrase is wrong", wrong.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(wrongTarget));

        var tamperedPath = Path.Combine(temp.Path, "tampered.sfbackup");
        var bytes = await File.ReadAllBytesAsync(archivePath);
        bytes[^1] ^= 0xFF;
        await File.WriteAllBytesAsync(tamperedPath, bytes);
        var tamperedTarget = Path.Combine(temp.Path, "restore-tampered");
        var tampered = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(tamperedPath, tamperedTarget, passphraseFile));
        Assert.Contains("wrong or the archive was modified", tampered.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(tamperedTarget));

        var corruptPath = Path.Combine(temp.Path, "corrupt.sfbackup");
        await File.WriteAllTextAsync(corruptPath, "not a backup archive at all");
        var corruptTarget = Path.Combine(temp.Path, "restore-corrupt");
        Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(corruptPath, corruptTarget, passphraseFile));
        Assert.False(Directory.Exists(corruptTarget));

        // An existing empty destination is still untouched after a failed restore.
        Directory.CreateDirectory(corruptTarget);
        Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(corruptPath, corruptTarget, passphraseFile));
        Assert.Empty(Directory.EnumerateFileSystemEntries(corruptTarget));

        // A non-empty destination is never overwritten.
        Directory.CreateDirectory(wrongTarget);
        await File.WriteAllTextAsync(Path.Combine(wrongTarget, "live.txt"), "keep");
        var occupied = Assert.Throws<InvalidOperationException>(() =>
            FullInstanceBackupService.Restore(archivePath, wrongTarget, passphraseFile));
        Assert.Contains("not empty", occupied.Message, StringComparison.OrdinalIgnoreCase);
        Assert.Equal("keep", await File.ReadAllTextAsync(Path.Combine(wrongTarget, "live.txt")));
    }

    [Fact]
    public async Task Restore_rejects_manifest_hash_mismatch_and_archive_path_traversal()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        await SeedDataAsync(data);
        var passphraseFile = WritePassphraseFile(temp.Path);
        var service = new FullInstanceBackupService(
            data,
            new BackupPolicy { PassphraseFile = passphraseFile });
        var backup = await service.CreateAsync();
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);

        var encrypted = await File.ReadAllBytesAsync(archivePath);
        var zipBytes = FullInstanceBackupService.DecryptArchive(encrypted, Passphrase);
        byte[] modifiedZip;
        using (var source = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read))
        using (var output = new MemoryStream())
        {
            using (var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
            {
                foreach (var entry in source.Entries)
                {
                    var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                    await using var input = entry.Open();
                    await using var stream = copy.Open();
                    await input.CopyToAsync(stream);
                }

                var settingsCopy = target.CreateEntry("host-settings.json", CompressionLevel.Optimal);
                await using (var stream = settingsCopy.Open())
                {
                    await stream.WriteAsync(Encoding.UTF8.GetBytes("{\"theme\":\"tampered\"}"));
                }
            }

            modifiedZip = output.ToArray();
        }

        var modifiedPath = Path.Combine(temp.Path, "modified.sfbackup");
        await File.WriteAllBytesAsync(
            modifiedPath,
            FullInstanceBackupService.EncryptArchive(modifiedZip, Passphrase));
        var modifiedTarget = Path.Combine(temp.Path, "restore-modified");
        var modified = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(modifiedPath, modifiedTarget, passphraseFile));
        Assert.Contains("duplicate", modified.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(Directory.Exists(modifiedTarget));

        // Replace the original entry instead of adding a duplicate so the
        // manifest SHA-256 check is reached.
        var hashBytes = ReplaceEntry(zipBytes, "host-settings.json", "{\"theme\":\"DARK\"}");
        await File.WriteAllBytesAsync(
            modifiedPath,
            FullInstanceBackupService.EncryptArchive(hashBytes, Passphrase));
        var hashFailure = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(modifiedPath, modifiedTarget, passphraseFile));
        Assert.Contains("SHA-256", hashFailure.Message, StringComparison.OrdinalIgnoreCase);

        var maliciousZip = AddEntry(zipBytes, "../escape.txt", "escape");
        var maliciousPath = Path.Combine(temp.Path, "malicious.sfbackup");
        await File.WriteAllBytesAsync(
            maliciousPath,
            FullInstanceBackupService.EncryptArchive(maliciousZip, Passphrase));
        var maliciousTarget = Path.Combine(temp.Path, "restore-malicious");
        var malicious = Assert.Throws<InvalidDataException>(() =>
            FullInstanceBackupService.Restore(maliciousPath, maliciousTarget, passphraseFile));
        Assert.Contains("outside", malicious.Message, StringComparison.OrdinalIgnoreCase);
        Assert.False(File.Exists(Path.Combine(temp.Path, "escape.txt")));
    }

    [Fact]
    public async Task Retention_prunes_oldest_full_backups()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(Path.Combine(data, "host-settings.json"), "{}");
        var passphraseFile = WritePassphraseFile(temp.Path);
        var service = new FullInstanceBackupService(
            data,
            new BackupPolicy { PassphraseFile = passphraseFile, RetentionCount = 2 });

        var first = await service.CreateAsync(DateTimeOffset.UtcNow.AddMinutes(-3));
        await Task.Delay(40);
        var second = await service.CreateAsync(DateTimeOffset.UtcNow.AddMinutes(-2));
        await Task.Delay(40);
        var third = await service.CreateAsync(DateTimeOffset.UtcNow.AddMinutes(-1));

        var list = service.List();
        Assert.Equal(2, list.Count);
        Assert.Contains(list, item => item.BackupId == second.BackupId);
        Assert.Contains(list, item => item.BackupId == third.BackupId);
        Assert.DoesNotContain(list, item => item.BackupId == first.BackupId);
        Assert.False(File.Exists(Path.Combine(
            service.DestinationDirectory,
            first.BackupId + FullInstanceBackupService.ArchiveExtension)));
    }

    [Fact]
    public void Backup_destination_inside_data_is_rejected_unless_in_backups_tree()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        var invalid = new[]
        {
            "archive-out",
            ".",
            Path.Combine(data, "nested"),
            Path.Combine("..", "data", "archive-out"),
        };
        foreach (var destination in invalid)
        {
            var policy = new BackupPolicy { Destination = destination };
            var error = Assert.Throws<ArgumentException>(() => policy.ResolveDestination(data));
            Assert.Contains("Destination", error.Message, StringComparison.Ordinal);
            Assert.Throws<ArgumentException>(() => new FullInstanceBackupService(data, policy));
        }

        Assert.Equal(
            Path.Combine(Path.GetFullPath(data), "backups", "full"),
            new BackupPolicy().ResolveDestination(data));
        Assert.Equal(
            Path.Combine(Path.GetFullPath(data), "backups", "custom"),
            new BackupPolicy { Destination = Path.Combine("backups", "custom") }
                .ResolveDestination(data));
        var external = Path.Combine(temp.Path, "external");
        Assert.Equal(
            Path.GetFullPath(external),
            new BackupPolicy { Destination = external }.ResolveDestination(data));
    }

    [Fact]
    public async Task Restore_validates_project_organization_references()
    {
        using var temp = new TempDirectory();
        var passphraseFile = WritePassphraseFile(temp.Path);

        var validData = Path.Combine(temp.Path, "valid-data");
        CreateOrganizationProjectData(validData, ["org_alpha"], "org_alpha");
        var validService = new FullInstanceBackupService(
            validData,
            new BackupPolicy { PassphraseFile = passphraseFile });
        var validBackup = await validService.CreateAsync();
        var validArchive = Path.Combine(
            validService.DestinationDirectory,
            validBackup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var validRestored = Path.Combine(temp.Path, "valid-restored");
        var validResult = FullInstanceBackupService.Restore(
            validArchive,
            validRestored,
            passphraseFile);
        Assert.True(validResult.FilesRestored > 0);
        Assert.Equal(
            "org_alpha",
            ReadScalar(
                Path.Combine(validRestored, "runs.db"),
                "SELECT organization_id FROM projects WHERE project_id = 'proj_org'"));

        var nullOrgData = Path.Combine(temp.Path, "null-org-data");
        CreateOrganizationProjectData(nullOrgData, [], null);
        var nullOrgService = new FullInstanceBackupService(
            nullOrgData,
            new BackupPolicy { PassphraseFile = passphraseFile });
        var nullOrgBackup = await nullOrgService.CreateAsync();
        var nullOrgArchive = Path.Combine(
            nullOrgService.DestinationDirectory,
            nullOrgBackup.BackupId + FullInstanceBackupService.ArchiveExtension);
        Assert.True(
            FullInstanceBackupService.Restore(
                nullOrgArchive,
                Path.Combine(temp.Path, "null-org-restored"),
                passphraseFile).FilesRestored > 0);

        foreach (var (name, organizationIds) in new (string Name, IReadOnlyList<string>? Ids)[]
                 {
                     ("missing-org-data", []),
                     ("no-org-table-data", null),
                 })
        {
            var data = Path.Combine(temp.Path, name);
            CreateOrganizationProjectData(data, organizationIds, "org_missing");
            var service = new FullInstanceBackupService(
                data,
                new BackupPolicy { PassphraseFile = passphraseFile });
            var backup = await service.CreateAsync();
            var archive = Path.Combine(
                service.DestinationDirectory,
                backup.BackupId + FullInstanceBackupService.ArchiveExtension);
            var target = Path.Combine(temp.Path, name + "-restored");
            var missing = Assert.Throws<InvalidDataException>(() =>
                FullInstanceBackupService.Restore(archive, target, passphraseFile));
            Assert.Contains("organization is missing", missing.Message, StringComparison.OrdinalIgnoreCase);
            Assert.False(Directory.Exists(target));
        }
    }

    [Fact]
    public async Task Schedule_runs_only_when_due_and_records_failure_safely()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(Path.Combine(data, "host-settings.json"), "{}");
        var passphraseFile = WritePassphraseFile(temp.Path);
        var policy = new BackupPolicy
        {
            Enabled = true,
            IntervalHours = 1,
            RetentionCount = 3,
            PassphraseFile = passphraseFile,
        };
        var service = new FullInstanceBackupService(data, policy);
        var start = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

        var first = await service.RunDueAsync(start);
        Assert.NotNull(first);
        Assert.Null(await service.RunDueAsync(start.AddMinutes(30)));
        var second = await service.RunDueAsync(start.AddMinutes(61));
        Assert.NotNull(second);
        Assert.NotEqual(first!.BackupId, second!.BackupId);

        var status = service.GetStatus();
        Assert.True(status.ScheduleEnabled);
        Assert.Equal(start.AddMinutes(61), status.LastSuccessAt);
        Assert.Equal(start.AddMinutes(61), status.LastAttemptAt);
        Assert.Equal(start.AddMinutes(121), status.NextScheduledAt);
        Assert.Null(status.LastError);

        var broken = new FullInstanceBackupService(
            data,
            policy with { PassphraseFile = Path.Combine(temp.Path, "missing-passphrase") });
        await Assert.ThrowsAsync<FileNotFoundException>(() => broken.CreateAsync());
        var failedStatus = broken.GetStatus();
        Assert.NotNull(failedStatus.LastFailureAt);
        Assert.NotNull(failedStatus.LastError);
        Assert.Contains("passphrase file", failedStatus.LastError, StringComparison.OrdinalIgnoreCase);
        var statusText = await File.ReadAllTextAsync(Path.Combine(data, "backup-status.json"));
        Assert.DoesNotContain(data, statusText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(temp.Path, statusText, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Passphrase, statusText, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Schedule_suppresses_retry_when_status_cannot_be_saved()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(Path.Combine(data, "host-settings.json"), "{}");
        var passphraseFile = WritePassphraseFile(temp.Path);
        var statusDirectory = Path.Combine(data, "backup-status.json");
        Directory.CreateDirectory(statusDirectory);
        var policy = new BackupPolicy
        {
            Enabled = true,
            IntervalHours = 1,
            RetentionCount = 5,
            PassphraseFile = passphraseFile,
        };
        var service = new FullInstanceBackupService(data, policy);
        var start = new DateTimeOffset(2026, 12, 23, 10, 0, 0, TimeSpan.Zero);

        var first = await service.RunDueAsync(start);
        Assert.NotNull(first);
        Assert.Null(await service.RunDueAsync(start.AddMinutes(1)));
        Assert.Null(await service.RunDueAsync(start.AddMinutes(30)));
        Assert.Single(Directory.GetFiles(
            service.DestinationDirectory,
            "*" + FullInstanceBackupService.ArchiveExtension));
        Assert.True(Directory.Exists(statusDirectory));

        var second = await service.RunDueAsync(start.AddHours(2));
        Assert.NotNull(second);
        Assert.NotEqual(first!.BackupId, second!.BackupId);
        Assert.Equal(
            2,
            Directory.GetFiles(
                service.DestinationDirectory,
                "*" + FullInstanceBackupService.ArchiveExtension).Length);
    }

    [Fact]
    public async Task Restored_data_starts_host_and_keeps_project_and_audit()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        var passphraseFile = WritePassphraseFile(temp.Path);
        var ui = Path.Combine(data, "ui");
        Directory.CreateDirectory(ui);
        await File.WriteAllTextAsync(
            Path.Combine(ui, "index.html"),
            "<!doctype html><title>test</title>");

        await using (var server = await StartAsync(data, ui))
        {
            using var client = server.CreateClient();
            using var created = await client.PostAsJsonAsync(
                "/api/projects",
                new { name = "Backup survivor", description = "Full backup test project." });
            Assert.Equal(HttpStatusCode.Created, created.StatusCode);
        }

        var service = new FullInstanceBackupService(
            data,
            new BackupPolicy { PassphraseFile = passphraseFile });
        var backup = await service.CreateAsync();
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var restored = Path.Combine(temp.Path, "restored");
        var result = FullInstanceBackupService.Restore(archivePath, restored, passphraseFile);
        Assert.True(result.AuditChainValid);

        await using (var server = await StartAsync(restored, Path.Combine(restored, "ui")))
        {
            using var client = server.CreateClient();
            var info = await client.GetStringAsync("/api/info");
            Assert.Contains("StoryForge", info, StringComparison.OrdinalIgnoreCase);
            var projects = await client.GetStringAsync("/api/projects");
            Assert.Contains("Backup survivor", projects, StringComparison.Ordinal);
        }

        var audit = AuditStore.VerifyFile(Path.Combine(restored, "audit.db"));
        Assert.True(audit.Valid, audit.Failure);
        Assert.True(audit.EventsChecked > 0);
    }

    [Fact]
    public async Task Backup_cli_creates_lists_reports_status_and_restores()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        await SeedDataAsync(data);
        var passphraseFile = WritePassphraseFile(temp.Path);
        var output = Path.Combine(temp.Path, "out");
        var restored = Path.Combine(temp.Path, "restored");

        var createOut = new StringWriter();
        var createErr = new StringWriter();
        var createCode = await Application.RunAsync(
            [
                "backup",
                "create",
                "--data",
                data,
                "--output",
                output,
                "--passphrase-file",
                passphraseFile,
                "--json",
            ],
            createOut,
            createErr);
        Assert.Equal(0, createCode);
        using var created = JsonDocument.Parse(createOut.ToString());
        var backupId = created.RootElement.GetProperty("backupId").GetString();
        Assert.NotNull(backupId);
        var archivePath = Path.Combine(
            output,
            backupId + FullInstanceBackupService.ArchiveExtension);
        Assert.True(File.Exists(archivePath));
        Assert.DoesNotContain(Passphrase, createOut.ToString(), StringComparison.Ordinal);

        var listOut = new StringWriter();
        var listCode = await Application.RunAsync(
            ["backup", "list", "--data", data, "--output", output, "--json"],
            listOut,
            new StringWriter());
        Assert.Equal(0, listCode);
        Assert.Contains(backupId!, listOut.ToString(), StringComparison.Ordinal);

        var statusOut = new StringWriter();
        var statusCode = await Application.RunAsync(
            ["backup", "status", "--data", data, "--json"],
            statusOut,
            new StringWriter());
        Assert.Equal(0, statusCode);
        using var status = JsonDocument.Parse(statusOut.ToString());
        Assert.Equal(
            backupId,
            status.RootElement.GetProperty("lastBackupId").GetString());

        var restoreOut = new StringWriter();
        var restoreCode = await Application.RunAsync(
            [
                "backup",
                "restore",
                archivePath,
                "--data",
                restored,
                "--passphrase-file",
                passphraseFile,
                "--json",
            ],
            restoreOut,
            new StringWriter());
        Assert.Equal(0, restoreCode);
        using var restoredResult = JsonDocument.Parse(restoreOut.ToString());
        Assert.True(restoredResult.RootElement.GetProperty("auditChainValid").GetBoolean());
        Assert.True(
            restoredResult.RootElement.GetProperty("filesRestored").GetInt32() > 0);

        var usageCode = await Application.RunAsync(
            ["backup"],
            new StringWriter(),
            new StringWriter());
        Assert.Equal(2, usageCode);
    }

    private static async Task SeedDataAsync(string data)
    {
        foreach (var (name, marker) in new[]
                 {
                     ("runs.db", "runs-sentinel"),
                     ("app.db", "app-sentinel"),
                     ("operations.db", "operations-sentinel"),
                     ("calendar.db", "calendar-sentinel"),
                     ("inference.db", "inference-sentinel"),
                     ("rate-limits.db", "rate-limit-sentinel"),
                 })
        {
            CreateDatabase(Path.Combine(data, name), marker);
        }

        var audit = new AuditStore(Path.Combine(data, "audit.db"));
        audit.Append(Submission("project.created", "projects", "create"), AuditService.HostProducer, out _);
        audit.Append(Submission("project.updated", "projects", "update"), AuditService.HostProducer, out _);
        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = audit.DatabasePath,
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var checkpoint = connection.CreateCommand();
            checkpoint.CommandText = "PRAGMA wal_checkpoint(TRUNCATE);";
            checkpoint.ExecuteNonQuery();
        }

        await File.WriteAllTextAsync(
            Path.Combine(data, "host-settings.json"),
            "{\"theme\":\"dark\"}");
        await WriteFileAsync(data, Path.Combine("projects", "p1", "notes.txt"), "project-sentinel");
        await WriteFileAsync(
            data,
            Path.Combine("workflows", "org_alpha", "custom-v1.0.0", "workflow.yaml"),
            "workflow-marker");
        await WriteFileAsync(
            data,
            Path.Combine("workflow-builder", "organizations", "org_alpha", "drafts", "draft-1.json"),
            "draft-marker");
        await WriteFileAsync(
            data,
            Path.Combine("workflow-builder", "organizations", "org_alpha", "tmp", "scratch.txt"),
            "temporary");
        await WriteFileAsync(data, Path.Combine("certs", "ca.crt"), "CA-MARKER");
        await WriteFileAsync(data, Path.Combine("secrets", "vault.json"), "VAULT-JSON-MARKER");
        await WriteFileAsync(data, Path.Combine("secrets", "vault.key"), "VAULT-KEY-MARKER");
        await WriteFileAsync(
            data,
            Path.Combine("capabilities", "public-keys.json"),
            "PUBLIC-KEY-MARKER");
        await File.WriteAllTextAsync(Path.Combine(data, "auth.log"), "auth-log-marker");
        await WriteFileAsync(data, Path.Combine("logs", "host-20261223.jsonl"), "{\"log\":\"marker\"}");
        await WriteFileAsync(data, Path.Combine("backups", "partial.zip"), "partial");
        await WriteFileAsync(data, Path.Combine("diagnostics", "diag-old.json"), "{}");
        await File.WriteAllTextAsync(Path.Combine(data, "setup-token"), "expired-token");
    }

    private static void CreateOrganizationProjectData(
        string data,
        IReadOnlyList<string>? organizationIds,
        string? projectOrganizationId)
    {
        Directory.CreateDirectory(data);
        using (var app = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = Path.Combine(data, "app.db"),
                       Pooling = false,
                   }.ToString()))
        {
            app.Open();
            if (organizationIds is not null)
            {
                using (var create = app.CreateCommand())
                {
                    create.CommandText = """
                        CREATE TABLE organizations (
                            organization_id TEXT PRIMARY KEY,
                            name TEXT NOT NULL,
                            description TEXT NULL,
                            owner_user_id TEXT NOT NULL,
                            status TEXT NOT NULL,
                            created_at TEXT NOT NULL,
                            updated_at TEXT NOT NULL
                        );
                        """;
                    create.ExecuteNonQuery();
                }

                foreach (var organizationId in organizationIds)
                {
                    using var insert = app.CreateCommand();
                    insert.CommandText =
                        "INSERT INTO organizations (organization_id, name, description, "
                        + "owner_user_id, status, created_at, updated_at) "
                        + "VALUES ($id, $name, NULL, 'user_owner', 'active', $now, $now);";
                    insert.Parameters.AddWithValue("$id", organizationId);
                    insert.Parameters.AddWithValue("$name", "Organization " + organizationId);
                    insert.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
                    insert.ExecuteNonQuery();
                }
            }
        }

        using (var runs = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = Path.Combine(data, "runs.db"),
                       Pooling = false,
                   }.ToString()))
        {
            runs.Open();
            using (var create = runs.CreateCommand())
            {
                create.CommandText = """
                    CREATE TABLE projects (
                        project_id TEXT PRIMARY KEY,
                        name TEXT NOT NULL,
                        description TEXT NULL,
                        status TEXT NOT NULL,
                        settings_json TEXT NOT NULL,
                        root_directory TEXT NOT NULL,
                        created_at TEXT NOT NULL,
                        updated_at TEXT NOT NULL,
                        owner_user_id TEXT NULL,
                        organization_id TEXT NULL
                    );
                    """;
                create.ExecuteNonQuery();
            }

            using var insert = runs.CreateCommand();
            insert.CommandText =
                "INSERT INTO projects (project_id, name, description, status, settings_json, "
                + "root_directory, created_at, updated_at, owner_user_id, organization_id) "
                + "VALUES ('proj_org', 'Org project', NULL, 'active', '{}', "
                + "'projects/proj_org', $now, $now, NULL, $org);";
            insert.Parameters.AddWithValue("$now", DateTimeOffset.UtcNow.ToString("O"));
            insert.Parameters.AddWithValue(
                "$org",
                (object?)projectOrganizationId ?? DBNull.Value);
            insert.ExecuteNonQuery();
        }

        File.WriteAllText(Path.Combine(data, "host-settings.json"), "{}");
    }

    private static AuditEventSubmission Submission(
        string eventType,
        string category,
        string action) =>
        new(
            AuditContract.SchemaVersion,
            "aud_" + Guid.NewGuid().ToString("N"),
            eventType,
            category,
            DateTimeOffset.UtcNow,
            "success",
            "info",
            new AuditActorRef("human", null, "owner"),
            null,
            new AuditTargetRef("project", "proj_1"),
            action,
            null,
            JsonSerializer.SerializeToElement(
                new { name = "Audited project" },
                AuditContract.Json),
            new AuditSourceRef(AuditService.HostProducer));

    private static void CreateDatabase(string path, string marker)
    {
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "CREATE TABLE marker (id INTEGER PRIMARY KEY, value TEXT NOT NULL);"
            + "INSERT INTO marker (id, value) VALUES (1, $value);";
        command.Parameters.AddWithValue("$value", marker);
        command.ExecuteNonQuery();
    }

    private static string ReadScalar(string path, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar()) ?? string.Empty;
    }

    private static async Task WriteFileAsync(string root, string relative, string content)
    {
        var path = Path.Combine(root, relative);
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        await File.WriteAllTextAsync(path, content);
    }

    private static string WritePassphraseFile(string root)
    {
        var path = Path.Combine(root, "passphrase.txt");
        File.WriteAllText(path, Passphrase + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                path,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        return path;
    }

    private static bool ContainsAscii(byte[] haystack, string needle)
    {
        var bytes = Encoding.UTF8.GetBytes(needle);
        return haystack.AsSpan().IndexOf(bytes) >= 0;
    }

    private static byte[] ReplaceEntry(byte[] zipBytes, string entryName, string content)
    {
        using var source = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        using var output = new MemoryStream();
        using (var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                if (entry.FullName == entryName)
                {
                    var replacement = target.CreateEntry(entryName, CompressionLevel.Optimal);
                    using var stream = replacement.Open();
                    stream.Write(Encoding.UTF8.GetBytes(content));
                    continue;
                }

                var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using var input = entry.Open();
                using var copyStream = copy.Open();
                input.CopyTo(copyStream);
            }
        }

        return output.ToArray();
    }

    private static byte[] AddEntry(byte[] zipBytes, string entryName, string content)
    {
        using var source = new ZipArchive(new MemoryStream(zipBytes), ZipArchiveMode.Read);
        using var output = new MemoryStream();
        using (var target = new ZipArchive(output, ZipArchiveMode.Create, leaveOpen: true))
        {
            foreach (var entry in source.Entries)
            {
                var copy = target.CreateEntry(entry.FullName, CompressionLevel.Optimal);
                using var input = entry.Open();
                using var copyStream = copy.Open();
                input.CopyTo(copyStream);
            }

            var extra = target.CreateEntry(entryName, CompressionLevel.Optimal);
            using var extraStream = extra.Open();
            extraStream.Write(Encoding.UTF8.GetBytes(content));
        }

        return output.ToArray();
    }

    private static async Task<WebServerHandle> StartAsync(string data, string ui)
    {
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

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-full-backup-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
