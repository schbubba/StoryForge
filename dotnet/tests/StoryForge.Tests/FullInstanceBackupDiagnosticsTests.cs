using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.App.Web.Settings;

namespace StoryForge.Tests;

/// <summary>Diagnostics bundles carry sanitized full-instance backup status only.</summary>
public sealed class FullInstanceBackupDiagnosticsTests
{
    private const string Passphrase = "full-instance-diagnostics-passphrase";

    [Fact]
    public async Task Diagnostics_bundle_includes_sanitized_backup_status()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        await File.WriteAllTextAsync(Path.Combine(data, "host-settings.json"), "{}");
        var passphraseFile = Path.Combine(temp.Path, "passphrase.txt");
        await File.WriteAllTextAsync(passphraseFile, Passphrase + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                passphraseFile,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var service = new FullInstanceBackupService(
            data,
            new BackupPolicy
            {
                Enabled = true,
                IntervalHours = 12,
                RetentionCount = 4,
                PassphraseFile = passphraseFile,
            });
        var backup = await service.CreateAsync();

        var diagnostics = new DiagnosticsBundleService(
            data,
            SecurityMode.LocalOwner,
            "127.0.0.1",
            5180,
            new Uri("http://127.0.0.1:1"));
        var bundle = await diagnostics.CreateAsync();
        var bundlePath = Path.Combine(data, "diagnostics", bundle.BundleId + ".json");
        var text = await File.ReadAllTextAsync(bundlePath);
        using var document = JsonDocument.Parse(text);
        var status = document.RootElement.GetProperty("backup");
        Assert.Equal(JsonValueKind.Object, status.ValueKind);
        Assert.Equal(backup.BackupId, status.GetProperty("lastBackupId").GetString());
        Assert.True(status.GetProperty("scheduleEnabled").GetBoolean());
        Assert.Equal(12, status.GetProperty("intervalHours").GetDouble());
        Assert.Equal(4, status.GetProperty("retentionCount").GetInt32());
        Assert.True(status.GetProperty("lastSuccessAt").TryGetDateTimeOffset(out _));
        Assert.DoesNotContain(data, text, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain(Passphrase, text, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Diagnostics_bundle_omits_backup_when_no_status_exists()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        var diagnostics = new DiagnosticsBundleService(
            data,
            SecurityMode.LocalOwner,
            "127.0.0.1",
            5180,
            new Uri("http://127.0.0.1:1"));
        var bundle = await diagnostics.CreateAsync();
        var bundlePath = Path.Combine(data, "diagnostics", bundle.BundleId + ".json");
        using var document = JsonDocument.Parse(await File.ReadAllTextAsync(bundlePath));
        Assert.Equal(
            JsonValueKind.Null,
            document.RootElement.GetProperty("backup").ValueKind);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-full-backup-diag-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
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
