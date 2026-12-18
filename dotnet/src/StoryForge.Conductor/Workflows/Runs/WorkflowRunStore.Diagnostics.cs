using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Diagnostics;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>
/// Durable diagnostic occurrences in runs.db. Host and conductor own these rows;
/// runtime step occurrences arrive through the workflow response and are
/// inserted on the owning step/run transaction.
/// </summary>
public partial class WorkflowRunStore
{
    private long _diagnosticWriteFailureCount;

    /// <summary>Number of failed occurrence writes since this store instance opened.</summary>
    public long DiagnosticWriteFailureCount =>
        Interlocked.Read(ref _diagnosticWriteFailureCount);

    private static void CreateDiagnosticTables(SqliteConnection connection)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS diagnostic_occurrences (
                occurrence_id TEXT PRIMARY KEY,
                created_at TEXT NOT NULL,
                severity TEXT NOT NULL,
                category TEXT NOT NULL,
                source_boundary TEXT NOT NULL,
                operation TEXT NOT NULL,
                code TEXT NOT NULL,
                message TEXT NOT NULL,
                trace_id TEXT NULL,
                request_id TEXT NULL,
                parent_occurrence_id TEXT NULL,
                run_id TEXT NULL,
                step_id TEXT NULL,
                attempt INTEGER NULL,
                project_id TEXT NULL,
                workflow_id TEXT NULL,
                workflow_version TEXT NULL,
                provider_id TEXT NULL,
                model_id TEXT NULL,
                integration_id TEXT NULL,
                connection_id TEXT NULL,
                retryable INTEGER NULL,
                fingerprint TEXT NOT NULL,
                fingerprint_version TEXT NOT NULL,
                details_json TEXT NULL,
                exception_type TEXT NULL
            );
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_created_at
                ON diagnostic_occurrences (created_at);
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_severity_created
                ON diagnostic_occurrences (severity, created_at);
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_category_created
                ON diagnostic_occurrences (category, created_at);
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_boundary_created
                ON diagnostic_occurrences (source_boundary, created_at);
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_run
                ON diagnostic_occurrences (run_id);
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_step
                ON diagnostic_occurrences (step_id, attempt);
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_workflow
                ON diagnostic_occurrences (workflow_id, created_at);
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_provider
                ON diagnostic_occurrences (provider_id);
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_integration
                ON diagnostic_occurrences (integration_id);
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_fingerprint
                ON diagnostic_occurrences (fingerprint_version, fingerprint, created_at);
            CREATE INDEX IF NOT EXISTS idx_diagnostic_occurrences_trace
                ON diagnostic_occurrences (trace_id, created_at);
            """;
        command.ExecuteNonQuery();
    }

    /// <summary>Creates the diagnostic table and enforces retention at startup.</summary>
    private void InitializeDiagnosticStorage(SqliteConnection connection)
    {
        CreateDiagnosticTables(connection);
        CleanupDiagnosticOccurrencesCore(
            connection,
            DateTimeOffset.UtcNow.AddDays(-30),
            maxRows: 50_000);
    }

    /// <summary>Queries durable occurrences newest first with filters and paging.</summary>
    public DiagnosticOccurrencePage QueryDiagnosticOccurrences(
        DiagnosticOccurrenceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var limit = Math.Clamp(query.Limit <= 0 ? 100 : query.Limit, 1, 10_000);
        var offset = Math.Max(query.Offset, 0);
        var (where, parameters) = BuildOccurrenceFilter(query);
        using var connection = Open();
        var total = CountOccurrences(connection, where, parameters);
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {OccurrenceColumns} FROM diagnostic_occurrences{where} "
            + "ORDER BY created_at DESC, occurrence_id DESC "
            + "LIMIT $limit OFFSET $offset;";
        AddParameters(command, parameters);
        command.Parameters.AddWithValue("$limit", limit);
        command.Parameters.AddWithValue("$offset", offset);
        using var reader = command.ExecuteReader();
        var items = new List<ErrorOccurrence>();
        while (reader.Read())
        {
            items.Add(ReadOccurrence(reader));
        }

        return new DiagnosticOccurrencePage
        {
            Items = items,
            Total = total,
            Limit = limit,
            Offset = offset,
        };
    }

    /// <summary>Returns all matching occurrence ids without reading row payloads.</summary>
    public IReadOnlySet<string> QueryDiagnosticOccurrenceIds(
        DiagnosticOccurrenceQuery query)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (where, parameters) = BuildOccurrenceFilter(query);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT occurrence_id FROM diagnostic_occurrences{where};";
        AddParameters(command, parameters);
        using var reader = command.ExecuteReader();
        var ids = new HashSet<string>(StringComparer.Ordinal);
        while (reader.Read())
        {
            ids.Add(reader.GetString(0));
        }

        return ids;
    }

    /// <summary>Returns one occurrence by id, or null.</summary>
    public ErrorOccurrence? GetDiagnosticOccurrence(string occurrenceId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(occurrenceId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            $"SELECT {OccurrenceColumns} FROM diagnostic_occurrences "
            + "WHERE occurrence_id = $id;";
        command.Parameters.AddWithValue("$id", occurrenceId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadOccurrence(reader) : null;
    }

    /// <summary>Returns fingerprint groups ordered by count then most recent.</summary>
    public IReadOnlyList<DiagnosticFingerprintSummary> QueryDiagnosticFingerprintSummaries(
        DiagnosticOccurrenceQuery query,
        int limit = 50)
    {
        ArgumentNullException.ThrowIfNull(query);
        var (where, parameters) = BuildOccurrenceFilter(query);
        using var connection = Open();
        var groups = new List<(
            string Version,
            string Fingerprint,
            int Count,
            string FirstSeen,
            string LastSeen)>();
        using (var command = connection.CreateCommand())
        {
            // Aggregate only; representative-row lookups below are much cheaper
            // than MIN(message)/MIN(severity) over every matching row.
            command.CommandText =
                "SELECT fingerprint_version, fingerprint, COUNT(*), "
                + $"MIN(created_at), MAX(created_at) FROM diagnostic_occurrences{where} "
                + "GROUP BY fingerprint_version, fingerprint "
                + "ORDER BY COUNT(*) DESC, MAX(created_at) DESC "
                + "LIMIT $limit;";
            AddParameters(command, parameters);
            command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                groups.Add((
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetInt32(2),
                    reader.GetString(3),
                    reader.GetString(4)));
            }
        }

        var summaries = new List<DiagnosticFingerprintSummary>(groups.Count);
        var representativeWhere = string.IsNullOrEmpty(where)
            ? " WHERE "
            : where + " AND ";
        foreach (var group in groups)
        {
            using var representative = connection.CreateCommand();
            representative.CommandText =
                $"SELECT code, severity, category, message FROM diagnostic_occurrences"
                + $"{representativeWhere}fingerprint_version = $version "
                + "AND fingerprint = $fingerprint "
                + "ORDER BY created_at DESC, occurrence_id DESC LIMIT 1;";
            AddParameters(representative, parameters);
            representative.Parameters.AddWithValue("$version", group.Version);
            representative.Parameters.AddWithValue("$fingerprint", group.Fingerprint);
            using var reader = representative.ExecuteReader();
            if (!reader.Read())
            {
                continue;
            }

            summaries.Add(new DiagnosticFingerprintSummary
            {
                FingerprintVersion = group.Version,
                Fingerprint = group.Fingerprint,
                Code = reader.GetString(0),
                Severity = reader.GetString(1),
                Category = reader.GetString(2),
                Message = reader.GetString(3),
                Count = group.Count,
                FirstSeenAt = ParseTimestamp(group.FirstSeen),
                LastSeenAt = ParseTimestamp(group.LastSeen),
            });
        }

        return summaries;
    }

    /// <summary>Deletes occurrences older than a cutoff and then trims the oldest rows.</summary>
    public int CleanupDiagnosticOccurrences(
        DateTimeOffset olderThan,
        int maxRows = 50_000)
    {
        try
        {
            using var connection = Open();
            return CleanupDiagnosticOccurrencesCore(
                connection,
                olderThan,
                Math.Max(maxRows, 0));
        }
        catch (Exception)
        {
            Interlocked.Increment(ref _diagnosticWriteFailureCount);
            return 0;
        }
    }

    /// <summary>How many occurrences were recorded at or after a timestamp.</summary>
    public int CountDiagnosticOccurrencesSince(DateTimeOffset since)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM diagnostic_occurrences WHERE created_at >= $since;";
        command.Parameters.AddWithValue("$since", Timestamp(since));
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Best-effort standalone insert. Never throws; a duplicate occurrence id is
    /// ignored and a failed write increments <see cref="DiagnosticWriteFailureCount"/>.
    /// </summary>
    public void InsertDiagnosticOccurrence(ErrorOccurrence occurrence)
    {
        if (occurrence is null)
        {
            Interlocked.Increment(ref _diagnosticWriteFailureCount);
            return;
        }

        try
        {
            occurrence.Validate();
            using var connection = Open();
            InsertOccurrenceRow(connection, null, occurrence);
        }
        catch (Exception)
        {
            Interlocked.Increment(ref _diagnosticWriteFailureCount);
        }
    }

    /// <summary>
    /// Best-effort insert inside an existing connection/transaction. If the
    /// caller opts in, a savepoint protects the outer operation from a
    /// diagnostic-only write failure.
    /// </summary>
    public bool TryInsertDiagnosticOccurrence(
        ErrorOccurrence occurrence,
        SqliteConnection connection,
        SqliteTransaction transaction)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(transaction);
        if (occurrence is null)
        {
            Interlocked.Increment(ref _diagnosticWriteFailureCount);
            return false;
        }

        return TryInsertOccurrencesInSavepoint(
            connection,
            transaction,
            [occurrence],
            runId: null,
            stepId: null,
            attempt: null);
    }

    private int CleanupDiagnosticOccurrencesCore(
        SqliteConnection connection,
        DateTimeOffset olderThan,
        int maxRows)
    {
        try
        {
            using var transaction = connection.BeginTransaction();
            var deleted = 0;
            using (var old = connection.CreateCommand())
            {
                old.Transaction = transaction;
                old.CommandText =
                    "DELETE FROM diagnostic_occurrences WHERE created_at < $cutoff;";
                old.Parameters.AddWithValue("$cutoff", Timestamp(olderThan));
                deleted += old.ExecuteNonQuery();
            }

            using (var count = connection.CreateCommand())
            {
                count.Transaction = transaction;
                count.CommandText = "SELECT COUNT(*) FROM diagnostic_occurrences;";
                var rows = Convert.ToInt32(
                    count.ExecuteScalar(),
                    CultureInfo.InvariantCulture);
                var excess = rows - maxRows;
                if (excess > 0)
                {
                    using var trim = connection.CreateCommand();
                    trim.Transaction = transaction;
                    trim.CommandText = """
                        DELETE FROM diagnostic_occurrences
                        WHERE occurrence_id IN (
                            SELECT occurrence_id FROM diagnostic_occurrences
                            ORDER BY created_at ASC, occurrence_id ASC
                            LIMIT $excess
                        );
                        """;
                    trim.Parameters.AddWithValue("$excess", excess);
                    deleted += trim.ExecuteNonQuery();
                }
            }

            transaction.Commit();
            return deleted;
        }
        catch (Exception)
        {
            Interlocked.Increment(ref _diagnosticWriteFailureCount);
            return 0;
        }
    }

    private static bool TryInsertOccurrencesInSavepoint(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<ErrorOccurrence>? occurrences,
        string? runId,
        string? stepId,
        int? attempt,
        WorkflowRunStore? owner = null)
    {
        if (occurrences is null || occurrences.Count == 0)
        {
            return true;
        }

        var savepoint = false;
        try
        {
            Execute(connection, transaction, "SAVEPOINT diagnostic_occurrences;");
            savepoint = true;
            foreach (var occurrence in occurrences)
            {
                if (occurrence is null)
                {
                    continue;
                }

                var stamped = WithContext(occurrence, runId, stepId, attempt);
                stamped.Validate();
                InsertOccurrenceRow(connection, transaction, stamped);
            }

            Execute(connection, transaction, "RELEASE SAVEPOINT diagnostic_occurrences;");
            return true;
        }
        catch (Exception)
        {
            if (savepoint)
            {
                TryExecute(connection, transaction, "ROLLBACK TO SAVEPOINT diagnostic_occurrences;");
                TryExecute(connection, transaction, "RELEASE SAVEPOINT diagnostic_occurrences;");
            }

            if (owner is not null)
            {
                Interlocked.Increment(ref owner._diagnosticWriteFailureCount);
            }

            return false;
        }
    }

    private bool TryInsertOccurrencesInSavepoint(
        SqliteConnection connection,
        SqliteTransaction transaction,
        IReadOnlyList<ErrorOccurrence>? occurrences,
        string? runId,
        string? stepId,
        int? attempt) =>
        TryInsertOccurrencesInSavepoint(
            connection,
            transaction,
            occurrences,
            runId,
            stepId,
            attempt,
            this);

    private static ErrorOccurrence WithContext(
        ErrorOccurrence occurrence,
        string? runId,
        string? stepId,
        int? attempt) =>
        occurrence with
        {
            RunId = occurrence.RunId ?? runId,
            StepId = occurrence.StepId ?? stepId,
            Attempt = occurrence.Attempt ?? attempt,
        };

    private static int InsertOccurrenceRow(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        ErrorOccurrence occurrence)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT OR IGNORE INTO diagnostic_occurrences (
                occurrence_id, created_at, severity, category, source_boundary,
                operation, code, message, trace_id, request_id,
                parent_occurrence_id, run_id, step_id, attempt, project_id,
                workflow_id, workflow_version, provider_id, model_id,
                integration_id, connection_id, retryable, fingerprint,
                fingerprint_version, details_json, exception_type)
            VALUES (
                $occurrence_id, $created_at, $severity, $category, $source_boundary,
                $operation, $code, $message, $trace_id, $request_id,
                $parent_occurrence_id, $run_id, $step_id, $attempt, $project_id,
                $workflow_id, $workflow_version, $provider_id, $model_id,
                $integration_id, $connection_id, $retryable, $fingerprint,
                $fingerprint_version, $details_json, $exception_type);
            """;
        command.Parameters.AddWithValue("$occurrence_id", occurrence.OccurrenceId);
        command.Parameters.AddWithValue("$created_at", Timestamp(occurrence.Timestamp));
        command.Parameters.AddWithValue(
            "$severity",
            DiagnosticContract.WireValue(occurrence.Severity));
        command.Parameters.AddWithValue(
            "$category",
            DiagnosticContract.WireValue(occurrence.Category));
        command.Parameters.AddWithValue(
            "$source_boundary",
            DiagnosticContract.WireValue(occurrence.SourceBoundary));
        command.Parameters.AddWithValue("$operation", occurrence.Operation);
        command.Parameters.AddWithValue("$code", occurrence.Code);
        command.Parameters.AddWithValue("$message", occurrence.Message);
        command.Parameters.AddWithValue("$trace_id", DbValue(occurrence.TraceId));
        command.Parameters.AddWithValue("$request_id", DbValue(occurrence.RequestId));
        command.Parameters.AddWithValue(
            "$parent_occurrence_id",
            DbValue(occurrence.ParentOccurrenceId));
        command.Parameters.AddWithValue("$run_id", DbValue(occurrence.RunId));
        command.Parameters.AddWithValue("$step_id", DbValue(occurrence.StepId));
        command.Parameters.AddWithValue(
            "$attempt",
            occurrence.Attempt is null ? DBNull.Value : occurrence.Attempt.Value);
        command.Parameters.AddWithValue("$project_id", DbValue(occurrence.ProjectId));
        command.Parameters.AddWithValue("$workflow_id", DbValue(occurrence.WorkflowId));
        command.Parameters.AddWithValue(
            "$workflow_version",
            DbValue(occurrence.WorkflowVersion));
        command.Parameters.AddWithValue("$provider_id", DbValue(occurrence.ProviderId));
        command.Parameters.AddWithValue("$model_id", DbValue(occurrence.ModelId));
        command.Parameters.AddWithValue(
            "$integration_id",
            DbValue(occurrence.IntegrationId));
        command.Parameters.AddWithValue(
            "$connection_id",
            DbValue(occurrence.ConnectionId));
        command.Parameters.AddWithValue(
            "$retryable",
            occurrence.Retryable is null
                ? DBNull.Value
                : occurrence.Retryable.Value ? 1 : 0);
        command.Parameters.AddWithValue("$fingerprint", occurrence.Fingerprint);
        command.Parameters.AddWithValue(
            "$fingerprint_version",
            occurrence.FingerprintVersion);
        command.Parameters.AddWithValue(
            "$details_json",
            occurrence.Details is null
                ? DBNull.Value
                : JsonSerializer.Serialize(occurrence.Details));
        command.Parameters.AddWithValue(
            "$exception_type",
            DbValue(occurrence.ExceptionType));
        return command.ExecuteNonQuery();
    }

    private static ErrorOccurrence ReadOccurrence(SqliteDataReader reader) =>
        new()
        {
            Schema = DiagnosticContract.Schema,
            OccurrenceId = reader.GetString(0),
            Timestamp = ParseTimestamp(reader.GetString(1)),
            Severity = ParseSeverity(reader.GetString(2)),
            Category = ParseCategory(reader.GetString(3)),
            SourceBoundary = ParseBoundary(reader.GetString(4)),
            Operation = reader.GetString(5),
            Code = reader.GetString(6),
            Message = reader.GetString(7),
            TraceId = reader.IsDBNull(8) ? null : reader.GetString(8),
            RequestId = reader.IsDBNull(9) ? null : reader.GetString(9),
            ParentOccurrenceId = reader.IsDBNull(10) ? null : reader.GetString(10),
            RunId = reader.IsDBNull(11) ? null : reader.GetString(11),
            StepId = reader.IsDBNull(12) ? null : reader.GetString(12),
            Attempt = reader.IsDBNull(13) ? null : reader.GetInt32(13),
            ProjectId = reader.IsDBNull(14) ? null : reader.GetString(14),
            WorkflowId = reader.IsDBNull(15) ? null : reader.GetString(15),
            WorkflowVersion = reader.IsDBNull(16) ? null : reader.GetString(16),
            ProviderId = reader.IsDBNull(17) ? null : reader.GetString(17),
            ModelId = reader.IsDBNull(18) ? null : reader.GetString(18),
            IntegrationId = reader.IsDBNull(19) ? null : reader.GetString(19),
            ConnectionId = reader.IsDBNull(20) ? null : reader.GetString(20),
            Retryable = reader.IsDBNull(21) ? null : reader.GetInt64(21) != 0,
            Fingerprint = reader.GetString(22),
            FingerprintVersion = reader.GetString(23),
            Details = reader.IsDBNull(24)
                ? null
                : JsonSerializer.Deserialize<Dictionary<string, object?>>(
                    reader.GetString(24)),
            ExceptionType = reader.IsDBNull(25) ? null : reader.GetString(25),
        };

    private const string OccurrenceColumns = """
        occurrence_id, created_at, severity, category, source_boundary,
        operation, code, message, trace_id, request_id,
        parent_occurrence_id, run_id, step_id, attempt, project_id,
        workflow_id, workflow_version, provider_id, model_id,
        integration_id, connection_id, retryable, fingerprint,
        fingerprint_version, details_json, exception_type
        """;

    private static (string Where, List<(string Name, object? Value)> Parameters)
        BuildOccurrenceFilter(DiagnosticOccurrenceQuery query)
    {
        var clauses = new List<string>();
        var parameters = new List<(string Name, object? Value)>();
        void Add(string column, object? value, string op = "=")
        {
            var name = "$p" + parameters.Count.ToString(CultureInfo.InvariantCulture);
            clauses.Add($"{column} {op} {name}");
            parameters.Add((name, value));
        }

        if (query.Since is not null)
        {
            Add("created_at", Timestamp(query.Since.Value), ">=");
        }

        if (query.Until is not null)
        {
            Add("created_at", Timestamp(query.Until.Value), "<=");
        }

        if (!string.IsNullOrWhiteSpace(query.Severity)
            && !string.Equals(query.Severity, "both", StringComparison.OrdinalIgnoreCase)
            && !string.Equals(query.Severity, "all", StringComparison.OrdinalIgnoreCase))
        {
            Add("severity", query.Severity.Trim().ToLowerInvariant());
        }

        if (!string.IsNullOrWhiteSpace(query.Category))
        {
            Add("category", query.Category.Trim().ToLowerInvariant());
        }

        if (!string.IsNullOrWhiteSpace(query.Boundary))
        {
            Add("source_boundary", query.Boundary.Trim().ToLowerInvariant());
        }

        AddIf(query.Code, "code");
        AddIf(query.Operation, "operation");
        AddIf(query.WorkflowId, "workflow_id");
        AddIf(query.WorkflowVersion, "workflow_version");
        AddIf(query.RunId, "run_id");
        AddIf(query.StepId, "step_id");
        AddIf(query.ProjectId, "project_id");
        AddIf(query.ProviderId, "provider_id");
        AddIf(query.IntegrationId, "integration_id");
        AddIf(query.ConnectionId, "connection_id");
        AddIf(query.Fingerprint, "fingerprint");
        AddIf(query.TraceId, "trace_id");
        if (query.Attempt is not null)
        {
            Add("attempt", query.Attempt.Value);
        }

        void AddIf(string? value, string column)
        {
            if (!string.IsNullOrWhiteSpace(value))
            {
                Add(column, value.Trim());
            }
        }

        return (clauses.Count == 0 ? string.Empty : " WHERE " + string.Join(" AND ", clauses),
            parameters);
    }

    private static int CountOccurrences(
        SqliteConnection connection,
        string where,
        List<(string Name, object? Value)> parameters)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"SELECT COUNT(*) FROM diagnostic_occurrences{where};";
        AddParameters(command, parameters);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static void AddParameters(
        SqliteCommand command,
        List<(string Name, object? Value)> parameters)
    {
        foreach (var (name, value) in parameters)
        {
            command.Parameters.AddWithValue(name, DbValue(value));
        }
    }

    private static object DbValue(object? value) => value ?? DBNull.Value;

    private static void Execute(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = sql;
        command.ExecuteNonQuery();
    }

    private static void TryExecute(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string sql)
    {
        try
        {
            Execute(connection, transaction, sql);
        }
        catch (Exception)
        {
        }
    }

    private static DiagnosticSeverity ParseSeverity(string value) => value switch
    {
        "error" => DiagnosticSeverity.Error,
        "warning" => DiagnosticSeverity.Warning,
        "debug" => DiagnosticSeverity.Debug,
        _ => throw new InvalidDataException($"Unknown diagnostic severity '{value}'."),
    };

    private static DiagnosticCategory ParseCategory(string value)
    {
        foreach (var candidate in Enum.GetValues<DiagnosticCategory>())
        {
            if (candidate != DiagnosticCategory.None
                && DiagnosticContract.WireValue(candidate) == value)
            {
                return candidate;
            }
        }

        throw new InvalidDataException($"Unknown diagnostic category '{value}'.");
    }

    private static DiagnosticSourceBoundary ParseBoundary(string value)
    {
        foreach (var candidate in Enum.GetValues<DiagnosticSourceBoundary>())
        {
            if (candidate != DiagnosticSourceBoundary.None
                && DiagnosticContract.WireValue(candidate) == value)
            {
                return candidate;
            }
        }

        throw new InvalidDataException($"Unknown diagnostic boundary '{value}'.");
    }
}
