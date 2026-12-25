using System.Text;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web.Settings;
using StoryForge.Reporting;

namespace StoryForge.Tests;

/// <summary>Full-instance backup and restore coverage for reporting.db.</summary>
public sealed class ReportingStoreBackupTests
{
    private const string Passphrase = "reporting-backup-test-passphrase-2026";
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Full_backup_restores_reporting_definitions_jobs_snapshots_and_references()
    {
        using var temp = new TempDirectory();
        var data = Path.Combine(temp.Path, "data");
        Directory.CreateDirectory(data);
        var passphraseFile = Path.Combine(temp.Path, "passphrase.txt");
        await File.WriteAllTextAsync(passphraseFile, Passphrase + "\n");
        if (!OperatingSystem.IsWindows())
        {
            File.SetUnixFileMode(
                passphraseFile,
                UnixFileMode.UserRead | UnixFileMode.UserWrite);
        }

        var snapshotBytes = Encoding.UTF8.GetBytes("{\"schema\":\"canonical\",\"rows\":[1]}");
        string generationId;
        string queuedGenerationId;
        string snapshotHash;
        var store = new ReportingStore(Path.Combine(data, "reporting.db"));
        store.CreateTemplateDraft(Template(), Now);
        store.PublishTemplateVersion("org_a", "default-project", 1, Now);
        store.CreateDefinitionDraft(Definition(), Now);
        store.PublishDefinitionVersion("org_a", "client-status-report", 1, Now);
        var job = store.CreateGenerationJob(Request("completed-key", "fp-completed"), Now).Job;
        generationId = job.GenerationId;
        Assert.NotNull(store.ClaimGenerationJob(
            "org_a",
            "backup-worker",
            Now.AddSeconds(1),
            TimeSpan.FromSeconds(30)));
        var queued = store.CreateGenerationJob(Request("queued-key", "fp-queued"), Now).Job;
        queuedGenerationId = queued.GenerationId;
        var snapshot = store.SaveSnapshot(
            "org_a",
            generationId,
            snapshotBytes,
            ReportSensitivities.Internal,
            Now.AddSeconds(2));
        snapshotHash = snapshot.Sha256;
        store.AddSourceReference(
            "org_a",
            generationId,
            new ReportSourceReferenceInput(
                "project.metadata",
                "proj_1",
                "1",
                new string('c', 64)),
            Now.AddSeconds(3));
        store.CompleteGenerationJob(
            "org_a",
            generationId,
            "backup-worker",
            Now.AddSeconds(4),
            "pdf.fake",
            "1.0.0",
            "artifact-1",
            1,
            new string('d', 64));

        var policy = new BackupPolicy { PassphraseFile = passphraseFile, RetentionCount = 3 };
        var service = new FullInstanceBackupService(data, policy);
        var backup = await service.CreateAsync(Now.AddMinutes(1));
        var archivePath = Path.Combine(
            service.DestinationDirectory,
            backup.BackupId + FullInstanceBackupService.ArchiveExtension);
        var restoredDirectory = Path.Combine(temp.Path, "restored");
        var result = FullInstanceBackupService.Restore(
            archivePath,
            restoredDirectory,
            passphraseFile,
            policy);
        Assert.True(result.FilesRestored > 0);

        var restored = new ReportingStore(Path.Combine(restoredDirectory, "reporting.db"));
        Assert.Equal(3, restored.AppliedMigrations().Count);
        var template = restored.GetTemplateVersion("org_a", "default-project", 1)!;
        Assert.Equal(ReportDefinitionStatuses.Published, template.Template.Status);
        var definition = restored.GetDefinitionVersion("org_a", "client-status-report", 1)!;
        Assert.Equal(ReportDefinitionStatuses.Published, definition.Definition.Status);
        var restoredQueued = restored.GetGenerationJob("org_a", queuedGenerationId)!;
        Assert.Equal(ReportingGenerationJobStates.Queued, restoredQueued.State);
        var restoredCompleted = restored.GetGenerationJob("org_a", generationId)!;
        Assert.Equal(ReportingGenerationJobStates.Completed, restoredCompleted.State);
        Assert.Equal("artifact-1", restoredCompleted.OutputArtifactId);
        Assert.Equal(new string('d', 64), restoredCompleted.OutputSha256);
        var restoredSnapshot = restored.GetSnapshotContent(
            "org_a",
            generationId,
            Now.AddSeconds(5))!;
        Assert.Equal(snapshotBytes, restoredSnapshot.Content);
        Assert.Equal(snapshotHash, restoredSnapshot.Metadata.Sha256);
        var references = restored.ListSourceReferences("org_a", generationId);
        Assert.Single(references);
        Assert.Equal("project.metadata", references[0].SourceType);
    }

    private static ReportGenerationJobRequest Request(string key, string fingerprint) =>
        new(
            "org_a",
            "proj_1",
            "client-status-report",
            1,
            "default-project",
            1,
            ReportFormats.Pdf,
            key,
            fingerprint);

    private static ReportTemplate Template() =>
        new(
            ReportingSchemaVersions.Template,
            "org_a",
            "default-project",
            1,
            ReportDefinitionStatuses.Draft,
            "Default project template",
            new ReportPageSettings(),
            new ReportTypography(["Segoe UI", "Arial", "sans-serif"]),
            HeaderText: null,
            FooterText: "Confidential report",
            LogoAssetId: null,
            AllowedBlocks: [ReportBlockKinds.Heading]);

    private static ReportDefinition Definition() =>
        new(
            ReportingSchemaVersions.Definition,
            "org_a",
            "client-status-report",
            1,
            ReportDefinitionStatuses.Draft,
            "Client status report",
            new ReportScope(ReportScopeKinds.Project),
            [ReportFormats.Pdf],
            [],
            [],
            [new ReportSectionDefinition(ReportBlockKinds.Heading, Text: "Summary")],
            new ReportTemplateReference("default-project", 1));

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-reporting-backup-" + Guid.NewGuid().ToString("N"));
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
