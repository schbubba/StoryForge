using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Diagnostics;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>
/// Durable diagnostic occurrence storage in runs.db: schema, filters,
/// idempotence, savepoint isolation, retention and commit failure.
/// </summary>
public sealed class DiagnosticStoreTests
{
    [Fact]
    public void Initialize_creates_diagnostic_table_and_indexes()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            using var connection = new SqliteConnection($"Data Source={store.DatabasePath}");
            connection.Open();

            var columns = new HashSet<string>(StringComparer.OrdinalIgnoreCase);
            using (var table = connection.CreateCommand())
            {
                table.CommandText = "PRAGMA table_info(diagnostic_occurrences);";
                using var reader = table.ExecuteReader();
                while (reader.Read())
                {
                    columns.Add(reader.GetString(1));
                }
            }

            foreach (var expected in new[]
                     {
                         "occurrence_id",
                         "created_at",
                         "severity",
                         "category",
                         "source_boundary",
                         "operation",
                         "code",
                         "message",
                         "trace_id",
                         "request_id",
                         "parent_occurrence_id",
                         "run_id",
                         "step_id",
                         "attempt",
                         "project_id",
                         "workflow_id",
                         "workflow_version",
                         "provider_id",
                         "model_id",
                         "integration_id",
                         "connection_id",
                         "retryable",
                         "fingerprint",
                         "fingerprint_version",
                         "details_json",
                         "exception_type",
                     })
            {
                Assert.Contains(expected, columns);
            }

            var indexes = new HashSet<string>(StringComparer.Ordinal);
            using (var index = connection.CreateCommand())
            {
                index.CommandText =
                    "SELECT name FROM sqlite_master WHERE type = 'index' "
                    + "AND tbl_name = 'diagnostic_occurrences';";
                using var reader = index.ExecuteReader();
                while (reader.Read())
                {
                    indexes.Add(reader.GetString(0));
                }
            }

            foreach (var expected in new[]
                     {
                         "idx_diagnostic_occurrences_created_at",
                         "idx_diagnostic_occurrences_severity_created",
                         "idx_diagnostic_occurrences_category_created",
                         "idx_diagnostic_occurrences_boundary_created",
                         "idx_diagnostic_occurrences_run",
                         "idx_diagnostic_occurrences_step",
                         "idx_diagnostic_occurrences_workflow",
                         "idx_diagnostic_occurrences_provider",
                         "idx_diagnostic_occurrences_integration",
                         "idx_diagnostic_occurrences_fingerprint",
                     })
            {
                Assert.Contains(expected, indexes);
            }
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Occurrences_round_trip_deduplicate_and_filter()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var now = DateTimeOffset.UtcNow;
            var old = Occurrence(
                "provider.unavailable",
                DiagnosticSeverity.Error,
                "old failure",
                timestamp: now.AddDays(-40),
                providerId: "openai",
                integrationId: "openai",
                runId: "run_old",
                stepId: "draft",
                attempt: 1,
                traceId: "trace-old");
            var warning1 = Occurrence(
                "provider.rate-limited",
                DiagnosticSeverity.Warning,
                "rate limited",
                timestamp: now.AddHours(-2),
                providerId: "anthropic",
                integrationId: "anthropic",
                runId: "run_a",
                stepId: "draft",
                attempt: 1,
                traceId: "trace-a",
                retryable: true,
                details: new Dictionary<string, object?>
                {
                    ["retry_after_seconds"] = 30,
                    ["attempt"] = 1,
                });
            var warning2 = Occurrence(
                "provider.rate-limited",
                DiagnosticSeverity.Warning,
                "rate limited again",
                timestamp: now.AddHours(-1),
                providerId: "anthropic",
                integrationId: "anthropic",
                runId: "run_b",
                stepId: "revise",
                attempt: 2,
                traceId: "trace-b",
                retryable: true);
            var error = Occurrence(
                "workflow.step-failed",
                DiagnosticSeverity.Error,
                "step failed",
                timestamp: now.AddMinutes(-30),
                runId: "run_b",
                stepId: "revise",
                attempt: 2,
                traceId: "trace-b",
                parentOccurrenceId: warning2.OccurrenceId);

            store.InsertDiagnosticOccurrence(old);
            store.InsertDiagnosticOccurrence(warning1);
            store.InsertDiagnosticOccurrence(warning2);
            store.InsertDiagnosticOccurrence(error);
            // Same occurrence id is ignored, not duplicated.
            store.InsertDiagnosticOccurrence(warning1);

            Assert.Equal(4, store.QueryDiagnosticOccurrences(new()).Total);
            Assert.Equal(0, store.DiagnosticWriteFailureCount);

            var stored = store.GetDiagnosticOccurrence(warning1.OccurrenceId);
            Assert.NotNull(stored);
            Assert.Equal(DiagnosticSeverity.Warning, stored!.Severity);
            Assert.Equal(DiagnosticCategory.Provider, stored.Category);
            Assert.Equal(DiagnosticSourceBoundary.HostConductor, stored.SourceBoundary);
            Assert.True(stored.Retryable);
            Assert.Equal("trace-a", stored.TraceId);
            Assert.Equal("run_a", stored.RunId);
            Assert.Equal("draft", stored.StepId);
            Assert.Equal(1, stored.Attempt);
            var retryAfter = Assert.IsType<System.Text.Json.JsonElement>(
                stored.Details!["retry_after_seconds"]);
            Assert.Equal(30, retryAfter.GetInt32());
            Assert.Equal(warning1.Fingerprint, stored.Fingerprint);

            Assert.Null(store.GetDiagnosticOccurrence("occ_host_missing"));
            Assert.Equal(
                error.OccurrenceId,
                store.QueryDiagnosticOccurrences(new()).Items[0].OccurrenceId);

            Assert.Equal(
                2,
                store.QueryDiagnosticOccurrences(new() { Severity = "warning" }).Total);
            Assert.Equal(
                3,
                store.QueryDiagnosticOccurrences(
                    new() { Category = "provider" }).Total);
            Assert.Equal(
                1,
                store.QueryDiagnosticOccurrences(
                    new() { ProviderId = "openai" }).Total);
            Assert.Equal(
                2,
                store.QueryDiagnosticOccurrences(
                    new() { IntegrationId = "anthropic" }).Total);
            Assert.Equal(
                2,
                store.QueryDiagnosticOccurrences(new() { RunId = "run_b" }).Total);
            Assert.Equal(
                2,
                store.QueryDiagnosticOccurrences(
                    new() { StepId = "revise", Attempt = 2 }).Total);
            Assert.Equal(
                2,
                store.QueryDiagnosticOccurrences(
                    new() { TraceId = "trace-b" }).Total);
            Assert.Equal(
                2,
                store.QueryDiagnosticOccurrences(
                    new() { Fingerprint = warning1.Fingerprint }).Total);
            Assert.Equal(
                3,
                store.QueryDiagnosticOccurrences(
                    new() { Since = now.AddDays(-1) }).Total);
            Assert.Equal(
                1,
                store.QueryDiagnosticOccurrences(
                    new() { Until = now.AddDays(-30) }).Total);

            var page = store.QueryDiagnosticOccurrences(
                new() { Limit = 2, Offset = 1 });
            Assert.Equal(4, page.Total);
            Assert.Equal(2, page.Limit);
            Assert.Equal(1, page.Offset);
            Assert.Equal(2, page.Items.Count);
            Assert.Equal(warning1.OccurrenceId, page.Items[1].OccurrenceId);

            var summaries = store.QueryDiagnosticFingerprintSummaries(new());
            Assert.Equal(3, summaries.Count);
            var grouped = Assert.Single(
                summaries,
                item => item.Fingerprint == warning1.Fingerprint);
            Assert.Equal(2, grouped.Count);
            Assert.Equal("provider.rate-limited", grouped.Code);
            Assert.Equal("warning", grouped.Severity);
            Assert.Equal(warning2.Timestamp, grouped.LastSeenAt);
            Assert.Equal(warning1.Timestamp, grouped.FirstSeenAt);
            Assert.Single(store.QueryDiagnosticFingerprintSummaries(new(), limit: 1));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Cleanup_removes_old_rows_and_trims_to_the_row_cap()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var now = DateTimeOffset.UtcNow;
            store.InsertDiagnosticOccurrence(
                Occurrence("host.background-failure", timestamp: now.AddDays(-40)));
            store.InsertDiagnosticOccurrence(
                Occurrence("host.background-failure", timestamp: now.AddHours(-3)));
            store.InsertDiagnosticOccurrence(
                Occurrence("host.background-failure", timestamp: now.AddHours(-2)));
            store.InsertDiagnosticOccurrence(
                Occurrence("host.background-failure", timestamp: now.AddHours(-1)));

            var deleted = store.CleanupDiagnosticOccurrences(now.AddDays(-30));
            Assert.Equal(1, deleted);
            Assert.Equal(3, store.QueryDiagnosticOccurrences(new()).Total);

            var trimmed = store.CleanupDiagnosticOccurrences(now.AddDays(-30), maxRows: 1);
            Assert.Equal(2, trimmed);
            Assert.Equal(1, store.QueryDiagnosticOccurrences(new()).Total);
            Assert.Equal(1, store.CountDiagnosticOccurrencesSince(now.AddDays(-1)));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Occurrence_insert_failure_rolls_back_only_its_savepoint()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            var package = Package();
            store.CreateRun("run_savepoint", package, "{}", null, null);
            store.StartStep("run_savepoint", "draft", 1);

            var valid = Occurrence(
                "workflow.step-failed",
                message: "The step failed.",
                runId: "run_savepoint",
                stepId: "draft",
                attempt: 1,
                traceId: "0123456789abcdef0123456789abcdef");
            var invalid = valid with { Code = "" };

            store.FinishStep(
                "run_savepoint",
                "draft",
                1,
                WorkflowRunStatuses.Succeeded,
                new Dictionary<string, System.Text.Json.Nodes.JsonNode?>
                {
                    ["text"] = System.Text.Json.Nodes.JsonValue.Create("kept"),
                },
                [],
                null,
                null,
                null,
                occurrences: [valid, invalid]);

            Assert.Equal(
                WorkflowRunStatuses.Succeeded,
                store.GetStep("run_savepoint", "draft")!.Status);
            Assert.Equal(1, store.DiagnosticWriteFailureCount);
            Assert.Empty(store.QueryDiagnosticOccurrences(new()).Items);

            // A later valid write still works.
            store.InsertDiagnosticOccurrence(valid with
            {
                OccurrenceId = DiagnosticFactory.NewOccurrenceId("rt"),
            });
            var stored = Assert.Single(store.QueryDiagnosticOccurrences(new()).Items);
            Assert.Equal("run_savepoint", stored.RunId);
            Assert.Equal("draft", stored.StepId);
            Assert.Equal(1, stored.Attempt);
            Assert.Equal("0123456789abcdef0123456789abcdef", stored.TraceId);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void FinishStep_stamps_missing_run_step_and_attempt_context()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new WorkflowRunStore(Path.Combine(root, "data", "runs.db"));
            store.CreateRun("run_context", Package(), "{}", null, null);
            store.StartStep("run_context", "draft", 2);
            var occurrence = Occurrence(
                "provider.rate-limited",
                DiagnosticSeverity.Warning,
                runId: null,
                stepId: null,
                attempt: null);

            store.FinishStep(
                "run_context",
                "draft",
                2,
                WorkflowRunStatuses.Succeeded,
                null,
                [],
                null,
                null,
                null,
                occurrences: [occurrence]);

            var stored = Assert.Single(store.QueryDiagnosticOccurrences(new()).Items);
            Assert.Equal(occurrence.OccurrenceId, stored.OccurrenceId);
            Assert.Equal("run_context", stored.RunId);
            Assert.Equal("draft", stored.StepId);
            Assert.Equal(2, stored.Attempt);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Outer_commit_failure_is_not_hidden()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "data", "runs.db");
            var store = new BusyCommitStore(database);
            store.CreateRun("run_busy", Package(), "{}", null, null);
            store.StartStep("run_busy", "draft", 1);

            using var blocker = new SqliteConnection(
                new SqliteConnectionStringBuilder
                {
                    DataSource = database,
                    DefaultTimeout = 1,
                }.ToString());
            blocker.Open();
            using (var begin = blocker.CreateCommand())
            {
                begin.CommandText = "BEGIN; SELECT COUNT(*) FROM runs;";
                using var reader = begin.ExecuteReader();
                Assert.True(reader.Read());
            }

            var occurrence = Occurrence(
                "workflow.step-failed",
                runId: "run_busy",
                stepId: "draft",
                attempt: 1);

            Assert.Throws<SqliteException>(() =>
                store.FinishStep(
                    "run_busy",
                    "draft",
                    1,
                    WorkflowRunStatuses.Succeeded,
                    null,
                    [],
                    null,
                    null,
                    null,
                    occurrences: [occurrence]));

            using (var rollback = blocker.CreateCommand())
            {
                rollback.CommandText = "ROLLBACK;";
                rollback.ExecuteNonQuery();
            }

            Assert.NotEqual(
                WorkflowRunStatuses.Succeeded,
                store.GetStep("run_busy", "draft")!.Status);
            Assert.Empty(store.QueryDiagnosticOccurrences(new()).Items);
        }
        finally
        {
            Delete(root);
        }
    }

    private static ErrorOccurrence Occurrence(
        string code,
        DiagnosticSeverity severity = DiagnosticSeverity.Error,
        string? message = null,
        DateTimeOffset? timestamp = null,
        string? runId = null,
        string? stepId = null,
        int? attempt = null,
        string? traceId = null,
        string? parentOccurrenceId = null,
        string? providerId = null,
        string? integrationId = null,
        bool? retryable = null,
        IReadOnlyDictionary<string, object?>? details = null) =>
        DiagnosticFactory.CreateEvent(
            severity,
            code.StartsWith("host.", StringComparison.Ordinal)
                ? DiagnosticCategory.Host
                : code.StartsWith("provider.", StringComparison.Ordinal)
                    ? DiagnosticCategory.Provider
                    : DiagnosticCategory.Workflow,
            DiagnosticSourceBoundary.HostConductor,
            "workflow.step.execute",
            message ?? code,
            code: code,
            traceId: traceId,
            parentOccurrenceId: parentOccurrenceId,
            runId: runId,
            stepId: stepId,
            attempt: attempt,
            providerId: providerId,
            integrationId: integrationId,
            retryable: retryable,
            details: details,
            timestamp: timestamp ?? DateTimeOffset.UtcNow).ToOccurrence();

    private static WorkflowPackage Package() => new(
        "package",
        "schema",
        "diagnostic-store-test",
        "Diagnostic store test",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

    private sealed class BusyCommitStore : WorkflowRunStore
    {
        public BusyCommitStore(string databasePath)
            : base(databasePath)
        {
        }

        protected override SqliteConnection Open()
        {
            var connection = base.Open();
            using var command = connection.CreateCommand();
            command.CommandText = "PRAGMA busy_timeout = 1;";
            command.ExecuteNonQuery();
            return connection;
        }
    }

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-diagnostic-store-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private static void Delete(string path)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(path))
            {
                Directory.Delete(path, true);
            }
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
