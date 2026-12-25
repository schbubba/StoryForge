using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Reporting;

namespace StoryForge.Tests;

/// <summary>
/// R2 persistence tests: migrations, immutable versions, durable jobs,
/// bounded snapshots and source references.
/// </summary>
public sealed class ReportingStoreTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 24, 12, 0, 0, TimeSpan.Zero);

    [Fact]
    public void Migrations_and_definition_and_template_versions_follow_immutability_rules()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        var applied = store.AppliedMigrations();
        Assert.Equal(4, applied.Count);
        Assert.Equal(1, applied[0].Version);
        Assert.Equal("reporting_foundation", applied[0].Name);
        Assert.Equal(2, applied[1].Version);
        Assert.Equal("reporting_branding_and_project_overrides", applied[1].Name);
        Assert.Equal(3, applied[2].Version);
        Assert.Equal("reporting_generation_requests", applied[2].Name);
        Assert.Equal(4, applied[3].Version);
        Assert.Equal("reporting_generation_audit_outbox", applied[3].Name);
        Assert.Equal(4, store.SchemaVersion);

        var template = store.CreateTemplateDraft(Template(), Now);
        Assert.Equal(ReportDefinitionStatuses.Draft, template.Template.Status);
        var updatedTemplate = store.UpdateTemplateDraft(
            Template() with { FooterText = "Updated footer" },
            Now.AddMinutes(1));
        Assert.Equal("Updated footer", updatedTemplate!.Template.FooterText);
        var publishedTemplate = store.PublishTemplateVersion(
            "org_a",
            "default-project",
            1,
            Now.AddMinutes(2))!;
        Assert.Equal(ReportDefinitionStatuses.Published, publishedTemplate.Template.Status);
        Assert.NotNull(publishedTemplate.PublishedAt);
        Assert.Equal(
            "report.version.immutable",
            Assert.Throws<ReportingConflictException>(() =>
                store.UpdateTemplateDraft(
                    Template() with { FooterText = "Changed" },
                    Now.AddMinutes(3))).Code);
        Assert.Throws<SqliteException>(() => ExecuteRaw(
            path,
            "UPDATE report_template_versions SET template_json = '{}' WHERE template_key = 'default-project';"));
        var archivedTemplate = store.ArchiveTemplateVersion(
            "org_a",
            "default-project",
            1,
            Now.AddMinutes(4))!;
        Assert.Equal(ReportDefinitionStatuses.Archived, archivedTemplate.Template.Status);
        Assert.Equal("Updated footer", archivedTemplate.Template.FooterText);
        Assert.Equal(
            "report.version.immutable",
            Assert.Throws<ReportingConflictException>(() =>
                store.PublishTemplateVersion("org_a", "default-project", 1, Now.AddMinutes(5))).Code);

        var definition = store.CreateDefinitionDraft(Definition(), Now);
        Assert.Equal(ReportDefinitionStatuses.Draft, definition.Definition.Status);
        var edited = store.UpdateDefinitionDraft(
            Definition() with { Title = "Edited report" },
            Now.AddMinutes(1))!;
        Assert.Equal("Edited report", edited.Definition.Title);
        var published = store.PublishDefinitionVersion(
            "org_a",
            "client-status-report",
            1,
            Now.AddMinutes(2))!;
        Assert.Equal(ReportDefinitionStatuses.Published, published.Definition.Status);
        Assert.Equal(
            "report.version.immutable",
            Assert.Throws<ReportingConflictException>(() =>
                store.UpdateDefinitionDraft(
                    Definition() with { Title = "Changed" },
                    Now.AddMinutes(3))).Code);
        Assert.Throws<SqliteException>(() => ExecuteRaw(
            path,
            "UPDATE report_definition_versions SET definition_json = '{}' WHERE report_key = 'client-status-report';"));
        var archived = store.ArchiveDefinitionVersion(
            "org_a",
            "client-status-report",
            1,
            Now.AddMinutes(4))!;
        Assert.Equal(ReportDefinitionStatuses.Archived, archived.Definition.Status);
        Assert.Equal("Edited report", archived.Definition.Title);
        var listed = store.ListDefinitionVersions("org_a");
        Assert.Single(listed);
        Assert.Equal(ReportDefinitionStatuses.Archived, listed[0].Definition.Status);
        Assert.Empty(store.ListDefinitionVersions("org_other"));
    }

    [Fact]
    public void Generation_jobs_require_published_definition_and_template_versions()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        store.CreateTemplateDraft(Template(), Now);
        store.PublishTemplateVersion("org_a", "default-project", 1, Now);
        store.CreateDefinitionDraft(Definition(), Now);
        var draftDefinition = Assert.Throws<ReportingValidationException>(() =>
            store.CreateGenerationJob(Request("draft-def", "fp"), Now));
        Assert.Equal("report.version.not_published", draftDefinition.Code);
        store.PublishDefinitionVersion("org_a", "client-status-report", 1, Now);
        store.ArchiveDefinitionVersion("org_a", "client-status-report", 1, Now);
        var archivedDefinition = Assert.Throws<ReportingValidationException>(() =>
            store.CreateGenerationJob(Request("archived-def", "fp"), Now));
        Assert.Equal("report.version.not_published", archivedDefinition.Code);
        Assert.Empty(store.ListGenerationJobs("org_a"));

        using var second = new TempDirectory();
        var secondStore = new ReportingStore(Path.Combine(second.Path, "reporting.db"));
        secondStore.CreateTemplateDraft(Template(), Now);
        secondStore.CreateDefinitionDraft(Definition(), Now);
        secondStore.PublishDefinitionVersion("org_a", "client-status-report", 1, Now);
        var draftTemplate = Assert.Throws<ReportingValidationException>(() =>
            secondStore.CreateGenerationJob(Request("draft-template", "fp"), Now));
        Assert.Equal("report.version.not_published", draftTemplate.Code);
        Assert.Empty(secondStore.ListGenerationJobs("org_a"));
    }

    [Fact]
    public void Generation_jobs_are_idempotent_and_reject_conflicting_fingerprints()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        PublishSetup(store);

        var request = Request("gen-key-1", "fp-1");
        var first = store.CreateGenerationJob(request, Now);
        Assert.True(first.Created);
        Assert.Equal(ReportingGenerationJobStates.Queued, first.Job.State);
        Assert.Equal("proj_1", first.Job.ProjectId);
        Assert.Equal(ReportReviewPolicies.None, first.Job.ReviewPolicy);

        var replay = store.CreateGenerationJob(request, Now.AddSeconds(1));
        Assert.False(replay.Created);
        Assert.Equal(first.Job.GenerationId, replay.Job.GenerationId);

        var conflict = Assert.Throws<ReportingConflictException>(() =>
            store.CreateGenerationJob(Request("gen-key-1", "fp-2"), Now.AddSeconds(2)));
        Assert.Equal("report.idempotency.conflict", conflict.Code);
        Assert.Null(store.GetGenerationJob("org_other", first.Job.GenerationId));
        Assert.DoesNotContain(
            store.ListGenerationJobs("org_other"),
            candidate => candidate.GenerationId == first.Job.GenerationId);
    }

    [Fact]
    public async Task Generation_jobs_support_durable_claims_leases_retries_and_concurrency()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        PublishSetup(store);
        var job = store.CreateGenerationJob(
            Request("concurrent-key", "fp", maxAttempts: 2),
            Now).Job;

        var stores = Enumerable.Range(0, 4)
            .Select(_ => new ReportingStore(path))
            .ToArray();
        using var start = new ManualResetEventSlim(false);
        var claimTasks = stores.Select((candidate, index) => Task.Run(() =>
        {
            start.Wait();
            return candidate.ClaimGenerationJob(
                "org_a",
                $"worker-{index}",
                Now.AddSeconds(1),
                TimeSpan.FromSeconds(30));
        })).ToArray();
        start.Set();
        var claims = await Task.WhenAll(claimTasks);
        Assert.Single(claims, claim => claim is not null);
        var claimed = claims.Single(claim => claim is not null)!;
        Assert.Equal(job.GenerationId, claimed.GenerationId);
        Assert.Equal(1, claimed.Attempts);
        Assert.Equal(ReportingGenerationJobStates.Running, claimed.State);
        Assert.NotNull(claimed.LeaseExpiresAt);
        var winnerOwner = claimed.LeaseOwner!;

        Assert.False(store.RenewGenerationLease(
            "org_a",
            job.GenerationId,
            "wrong-owner",
            Now.AddSeconds(2),
            TimeSpan.FromSeconds(30)));
        Assert.True(store.RenewGenerationLease(
            "org_a",
            job.GenerationId,
            winnerOwner,
            Now.AddSeconds(2),
            TimeSpan.FromSeconds(30)));
        Assert.Equal(
            "report.generation.lease-lost",
            Assert.Throws<ReportingConflictException>(() =>
                store.FailGenerationJob(
                    "org_a",
                    job.GenerationId,
                    "wrong-owner",
                    Now.AddSeconds(3),
                    "report.renderer.failed",
                    retryable: true)).Code);

        var retried = store.FailGenerationJob(
            "org_a",
            job.GenerationId,
            winnerOwner,
            Now.AddSeconds(4),
            "report.renderer.failed",
            retryable: true,
            retryDelay: TimeSpan.FromSeconds(10))!;
        Assert.Equal(ReportingGenerationJobStates.Queued, retried.State);
        Assert.Equal(1, retried.Attempts);
        Assert.Equal(Now.AddSeconds(14), retried.NextAttemptAt);
        Assert.Null(store.ClaimGenerationJob(
            "org_a",
            "worker-early",
            Now.AddSeconds(5),
            TimeSpan.FromSeconds(30)));

        var second = store.ClaimGenerationJob(
            "org_a",
            "worker-2",
            Now.AddSeconds(14),
            TimeSpan.FromSeconds(30))!;
        Assert.Equal(2, second.Attempts);
        var final = store.FailGenerationJob(
            "org_a",
            job.GenerationId,
            "worker-2",
            Now.AddSeconds(15),
            "report.renderer.failed",
            retryable: true)!;
        Assert.Equal(ReportingGenerationJobStates.Failed, final.State);
        Assert.Equal(2, final.Attempts);
        Assert.NotNull(final.TerminalAt);
        Assert.NotNull(final.SnapshotExpiresAt);
        Assert.Equal(
            "report.generation.lease-lost",
            Assert.Throws<ReportingConflictException>(() =>
                store.CompleteGenerationJob(
                    "org_a",
                    job.GenerationId,
                    "worker-2",
                    Now.AddSeconds(16))).Code);

        var expiring = store.CreateGenerationJob(Request("expiry-key", "fp"), Now).Job;
        Assert.NotNull(store.ClaimGenerationJob(
            "org_a",
            "worker-expiring",
            Now,
            TimeSpan.FromSeconds(10)));
        Assert.Equal(0, store.RecoverExpiredGenerationLeases("org_a", Now.AddSeconds(5)));
        Assert.DoesNotContain(
            store.ListGenerationJobs("org_a", 50),
            candidate => candidate.GenerationId == expiring.GenerationId
                && candidate.State == ReportingGenerationJobStates.Failed);
    }

    [Fact]
    public void Expired_lease_at_attempt_limit_is_recovered_as_failed()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        PublishSetup(store);
        var job = store.CreateGenerationJob(
            Request("one-attempt", "fp", maxAttempts: 1),
            Now).Job;
        Assert.NotNull(store.ClaimGenerationJob(
            "org_a",
            "worker-1",
            Now,
            TimeSpan.FromSeconds(10)));
        store.SaveSnapshot(
            "org_a",
            job.GenerationId,
            Encoding.UTF8.GetBytes("{\"snapshot\":true}"),
            ReportSensitivities.Internal,
            Now.AddSeconds(1));
        var recovered = store.RecoverExpiredGenerationLeases("org_a", Now.AddSeconds(11));
        Assert.Equal(1, recovered);
        var failed = store.GetGenerationJob("org_a", job.GenerationId)!;
        Assert.Equal(ReportingGenerationJobStates.Failed, failed.State);
        Assert.Equal("report.lease_expired", failed.ErrorCode);
        Assert.Null(failed.LeaseOwner);
        Assert.NotNull(failed.TerminalAt);
        Assert.Equal(Now.AddSeconds(11).AddDays(30), failed.SnapshotExpiresAt);
        Assert.False(failed.SnapshotExpired);
        var recoveredSnapshot = store.GetSnapshotMetadata("org_a", job.GenerationId)!;
        Assert.Equal(failed.SnapshotExpiresAt, recoveredSnapshot.ExpiresAt);
        Assert.Null(store.ClaimGenerationJob(
            "org_a",
            "worker-2",
            Now.AddSeconds(12),
            TimeSpan.FromSeconds(10)));
    }

    [Fact]
    public async Task Concurrent_idempotent_creation_returns_one_job()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        PublishSetup(store);
        var stores = Enumerable.Range(0, 4)
            .Select(_ => new ReportingStore(path))
            .ToArray();
        using var start = new ManualResetEventSlim(false);
        var createTasks = stores.Select(candidate => Task.Run(() =>
        {
            start.Wait();
            return candidate.CreateGenerationJob(Request("same-key", "same-fp"), Now);
        })).ToArray();
        start.Set();
        var results = await Task.WhenAll(createTasks);
        Assert.Single(results, result => result.Created);
        Assert.Single(results.Select(result => result.Job.GenerationId).Distinct());
    }

    [Fact]
    public void Cancellation_is_immediate_when_queued_and_requires_worker_ack_when_running()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        PublishSetup(store);

        var queued = store.CreateGenerationJob(Request("cancel-queued", "fp"), Now).Job;
        var cancelledQueued = store.RequestGenerationCancellation(
            "org_a",
            queued.GenerationId,
            Now.AddSeconds(1))!;
        Assert.Equal(ReportingGenerationJobStates.Cancelled, cancelledQueued.State);
        Assert.Equal("report.generation.cancelled", cancelledQueued.ErrorCode);
        Assert.Null(store.ClaimGenerationJob(
            "org_a",
            "worker",
            Now.AddSeconds(2),
            TimeSpan.FromSeconds(30)));

        var running = store.CreateGenerationJob(Request("cancel-running", "fp"), Now).Job;
        var claimed = store.ClaimGenerationJob(
            "org_a",
            "worker-cancel",
            Now.AddSeconds(3),
            TimeSpan.FromSeconds(30))!;
        Assert.Equal(running.GenerationId, claimed.GenerationId);
        store.SaveSnapshot(
            "org_a",
            running.GenerationId,
            Encoding.UTF8.GetBytes("{\"snapshot\":true}"),
            ReportSensitivities.Internal,
            Now.AddSeconds(4));
        var requested = store.RequestGenerationCancellation(
            "org_a",
            running.GenerationId,
            Now.AddSeconds(5))!;
        Assert.Equal(ReportingGenerationJobStates.Running, requested.State);
        Assert.True(requested.CancellationRequested);
        Assert.Equal(
            "report.generation.lease-lost",
            Assert.Throws<ReportingConflictException>(() =>
                store.CompleteGenerationJob(
                    "org_a",
                    running.GenerationId,
                    "worker-cancel",
                    Now.AddSeconds(6))).Code);
        Assert.False(store.RenewGenerationLease(
            "org_a",
            running.GenerationId,
            "worker-cancel",
            Now.AddSeconds(6),
            TimeSpan.FromSeconds(30)));
        var acknowledged = store.AcknowledgeGenerationCancellation(
            "org_a",
            running.GenerationId,
            "worker-cancel",
            Now.AddSeconds(7))!;
        Assert.Equal(ReportingGenerationJobStates.Cancelled, acknowledged.State);
        Assert.NotNull(acknowledged.TerminalAt);
        var snapshot = store.GetSnapshotMetadata("org_a", running.GenerationId)!;
        Assert.Equal(Now.AddSeconds(7).AddDays(30), snapshot.ExpiresAt);
        Assert.Null(store.GetSnapshotContent(
            "org_a",
            running.GenerationId,
            Now.AddDays(30).AddSeconds(8)));
    }

    [Fact]
    public void Snapshots_enforce_limits_hash_retention_cleanup_and_corruption_checks()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        PublishSetup(store);
        var canonical = Encoding.UTF8.GetBytes("{\"schema\":\"canonical\",\"rows\":[]}");
        var expectedHash = Convert.ToHexString(SHA256.HashData(canonical)).ToLowerInvariant();
        var job = store.CreateGenerationJob(Request("snapshot-key", "fp"), Now).Job;
        var claimed = store.ClaimGenerationJob(
            "org_a",
            "worker-snapshot",
            Now.AddSeconds(1),
            TimeSpan.FromSeconds(30))!;
        var metadata = store.SaveSnapshot(
            "org_a",
            job.GenerationId,
            canonical,
            ReportSensitivities.Internal,
            Now.AddSeconds(2));
        Assert.Equal(expectedHash, metadata.Sha256);
        Assert.Equal(canonical.Length, metadata.ByteLength);
        Assert.Null(metadata.ExpiresAt);
        var content = store.GetSnapshotContent(
            "org_a",
            job.GenerationId,
            Now.AddSeconds(3))!;
        Assert.Equal(canonical, content.Content);
        Assert.Equal(expectedHash, content.Metadata.Sha256);
        Assert.Equal(
            "report.snapshot.exists",
            Assert.Throws<ReportingConflictException>(() =>
                store.SaveSnapshot(
                    "org_a",
                    job.GenerationId,
                    canonical,
                    ReportSensitivities.Internal,
                    Now.AddSeconds(3))).Code);

        var completed = store.CompleteGenerationJob(
            "org_a",
            job.GenerationId,
            "worker-snapshot",
            Now.AddSeconds(4),
            "pdf.fake",
            "1.0.0",
            "artifact-1",
            1,
            new string('a', 64))!;
        Assert.Equal(ReportingGenerationJobStates.Completed, completed.State);
        Assert.Equal("artifact-1", completed.OutputArtifactId);
        var retained = store.GetSnapshotMetadata("org_a", job.GenerationId)!;
        Assert.Equal(Now.AddSeconds(4).AddDays(30), retained.ExpiresAt);
        Assert.Equal(0, store.CleanupExpiredSnapshots(Now.AddDays(30).AddSeconds(3)).ExpiredSnapshots);
        var cleaned = store.CleanupExpiredSnapshots(Now.AddDays(30).AddSeconds(4));
        Assert.Equal(1, cleaned.ExpiredSnapshots);
        var expired = store.GetSnapshotMetadata("org_a", job.GenerationId)!;
        Assert.True(expired.Expired);
        Assert.Equal(Now.AddDays(30).AddSeconds(4), expired.DeletedAt);
        Assert.Equal(expectedHash, expired.Sha256);
        Assert.Null(store.GetSnapshotContent(
            "org_a",
            job.GenerationId,
            Now.AddDays(30).AddSeconds(5)));
        Assert.Equal(0, store.CleanupExpiredSnapshots(Now.AddDays(31)).ExpiredSnapshots);
        var provenance = store.GetGenerationJob("org_a", job.GenerationId)!;
        Assert.Equal(ReportingGenerationJobStates.Completed, provenance.State);
        Assert.True(provenance.SnapshotExpired);
        Assert.Equal(provenance.SnapshotExpiresAt, expired.ExpiresAt);

        var limited = new ReportingStore(path, new ReportLimits(MaxSnapshotBytes: 8));
        var smallJob = limited.CreateGenerationJob(Request("limit-key", "fp"), Now).Job;
        limited.ClaimGenerationJob(
            "org_a",
            "worker-limit",
            Now,
            TimeSpan.FromSeconds(30));
        Assert.Equal(
            "report.limit.exceeded",
            Assert.Throws<ReportingValidationException>(() =>
                limited.SaveSnapshot(
                    "org_a",
                    smallJob.GenerationId,
                    canonical,
                    ReportSensitivities.Internal,
                    Now)).Code);
        Assert.Null(limited.GetSnapshotMetadata("org_a", smallJob.GenerationId));
        Assert.Equal(
            "report.field.not_allowed",
            Assert.Throws<ReportingValidationException>(() =>
                limited.SaveSnapshot(
                    "org_a",
                    smallJob.GenerationId,
                    Encoding.UTF8.GetBytes("{}"),
                    ReportSensitivities.Restricted,
                    Now)).Code);

        var corruptJob = store.CreateGenerationJob(Request("corrupt-key", "fp"), Now).Job;
        store.ClaimGenerationJob(
            "org_a",
            "worker-corrupt",
            Now,
            TimeSpan.FromSeconds(30));
        store.SaveSnapshot(
            "org_a",
            corruptJob.GenerationId,
            canonical,
            ReportSensitivities.Internal,
            Now);
        ExecuteRaw(
            path,
            "UPDATE report_snapshots SET snapshot_bytes = zeroblob(byte_length) " +
            $"WHERE generation_id = '{corruptJob.GenerationId}';");
        var corruption = Assert.Throws<ReportingCorruptionException>(() =>
            store.GetSnapshotContent("org_a", corruptJob.GenerationId, Now));
        Assert.Equal("report.snapshot.corrupt", corruption.Code);
    }

    [Fact]
    public void Expired_snapshot_provenance_is_visible_before_cleanup()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        PublishSetup(store);
        var job = store.CreateGenerationJob(Request("provenance-key", "fp"), Now).Job;
        store.ClaimGenerationJob(
            "org_a",
            "worker-provenance",
            Now,
            TimeSpan.FromSeconds(30));
        store.SaveSnapshot(
            "org_a",
            job.GenerationId,
            Encoding.UTF8.GetBytes("{\"snapshot\":true}"),
            ReportSensitivities.Internal,
            Now.AddSeconds(1));
        store.CompleteGenerationJob(
            "org_a",
            job.GenerationId,
            "worker-provenance",
            Now.AddSeconds(2),
            "artifact-1",
            new string('a', 64));
        const string expiredAt = "2000-01-01T00:00:00.0000000+00:00";
        ExecuteRaw(
            path,
            "UPDATE report_snapshots SET expires_at = '" + expiredAt + "' " +
            $"WHERE generation_id = '{job.GenerationId}'; " +
            "UPDATE report_generation_jobs SET snapshot_expires_at = '" + expiredAt + "' " +
            $"WHERE generation_id = '{job.GenerationId}';");
        Assert.False(store.GetSnapshotMetadata("org_a", job.GenerationId)!.Expired);
        Assert.Null(store.GetSnapshotContent("org_a", job.GenerationId, Now));
        var provenance = store.GetGenerationJob("org_a", job.GenerationId)!;
        Assert.True(provenance.SnapshotExpired);
        Assert.Equal(1, store.CleanupExpiredSnapshots(Now).ExpiredSnapshots);
        Assert.True(store.GetGenerationJob("org_a", job.GenerationId)!.SnapshotExpired);
    }

    [Fact]
    public void Source_references_are_org_scoped_and_preserved()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "reporting.db");
        var store = new ReportingStore(path);
        PublishSetup(store);
        var job = store.CreateGenerationJob(Request("source-key", "fp"), Now).Job;
        var reference = store.AddSourceReference(
            "org_a",
            job.GenerationId,
            new ReportSourceReferenceInput(
                "operations.work_items",
                "item:1",
                "1",
                new string('b', 64),
                "workItems"),
            Now.AddSeconds(1));
        Assert.StartsWith("rr_", reference.ReferenceId, StringComparison.Ordinal);
        var listed = store.ListSourceReferences("org_a", job.GenerationId);
        Assert.Single(listed);
        Assert.Equal(reference.ReferenceId, listed[0].ReferenceId);
        Assert.Equal("item:1", listed[0].SourceId);
        Assert.Empty(store.ListSourceReferences("org_other", job.GenerationId));
        Assert.Equal(
            "report.generation.not_found",
            Assert.Throws<ReportingNotFoundException>(() =>
                store.AddSourceReference(
                    "org_other",
                    job.GenerationId,
                    new ReportSourceReferenceInput("project.metadata", "p1"),
                    Now)).Code);
    }

    private static ReportGenerationJobRequest Request(
        string idempotencyKey,
        string fingerprint,
        int maxAttempts = ReportingJobPolicies.DefaultMaxAttempts) =>
        new(
            "org_a",
            "proj_1",
            "client-status-report",
            1,
            "default-project",
            1,
            ReportFormats.Pdf,
            idempotencyKey,
            fingerprint,
            maxAttempts);

    private static void PublishSetup(ReportingStore store)
    {
        store.CreateTemplateDraft(Template(), Now);
        store.PublishTemplateVersion("org_a", "default-project", 1, Now);
        store.CreateDefinitionDraft(Definition(), Now);
        store.PublishDefinitionVersion("org_a", "client-status-report", 1, Now);
    }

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
            AllowedBlocks: [ReportBlockKinds.Heading, ReportBlockKinds.Paragraph]);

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

    private static void ExecuteRaw(string path, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = path, Pooling = false }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-reporting-store-" + Guid.NewGuid().ToString("N"));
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
