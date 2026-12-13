using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;

namespace StoryForge.Conductor.Workflows.Runs;

/// <summary>
/// The durable run store. It is the only writer of runs, steps, events and
/// approvals, so a paused run survives a restart.
/// </summary>
public sealed class WorkflowRunStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _connectionString;

    /// <summary>Opens or creates the store at one SQLite file.</summary>
    public WorkflowRunStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
        }.ToString();
        Initialize();
    }

    /// <summary>The absolute database file.</summary>
    public string DatabasePath { get; }

    /// <summary>The directory that holds step-result artifacts beside the database.</summary>
    public string ArtifactsDirectory =>
        Path.Combine(Path.GetDirectoryName(DatabasePath)!, "artifacts");

    /// <summary>Creates the tables when they are absent.</summary>
    public void Initialize()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS runs (
                run_id TEXT PRIMARY KEY,
                workflow_id TEXT NOT NULL,
                workflow_version TEXT NOT NULL,
                package_path TEXT NOT NULL,
                status TEXT NOT NULL,
                provider TEXT NULL,
                model TEXT NULL,
                inputs_json TEXT NOT NULL,
                error TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL,
                out_path TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS run_steps (
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                attempt INTEGER NOT NULL,
                status TEXT NOT NULL,
                outputs_json TEXT NULL,
                diagnostics_json TEXT NULL,
                provider TEXT NULL,
                model TEXT NULL,
                request_id TEXT NULL,
                started_at TEXT NULL,
                finished_at TEXT NULL,
                PRIMARY KEY (run_id, step_id, attempt)
            );
            CREATE TABLE IF NOT EXISTS run_events (
                run_id TEXT NOT NULL,
                sequence INTEGER NOT NULL,
                type TEXT NOT NULL,
                payload_json TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (run_id, sequence)
            );
            CREATE TABLE IF NOT EXISTS approvals (
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                round INTEGER NOT NULL DEFAULT 1,
                decision TEXT NOT NULL,
                actor TEXT NOT NULL,
                note TEXT NULL,
                decided_at TEXT NOT NULL,
                PRIMARY KEY (run_id, step_id, round)
            );
            CREATE TABLE IF NOT EXISTS run_artifacts (
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                attempt INTEGER NOT NULL,
                artifact_id TEXT NOT NULL,
                media_type TEXT NOT NULL,
                relative_path TEXT NOT NULL,
                byte_length INTEGER NOT NULL,
                source TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (run_id, step_id, attempt)
            );
            """;
        command.ExecuteNonQuery();
        AddOutPathColumn(connection);
        AddApprovalRoundColumn(connection);
        AddProjectColumn(connection);
    }

    /// <summary>Adds the output folder column to a store that predates it.</summary>
    private static void AddOutPathColumn(SqliteConnection connection)
    {
        if (HasColumn(connection, "runs", "out_path"))
        {
            return;
        }

        using var alter = connection.CreateCommand();
        alter.CommandText = "ALTER TABLE runs ADD COLUMN out_path TEXT NULL;";
        try
        {
            alter.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            // A second process can add the column first; refuse only when it is still absent.
            if (!HasColumn(connection, "runs", "out_path"))
            {
                throw;
            }
        }
    }

    /// <summary>
    /// Gives the approvals table a decision round. An older store holds one
    /// decision per step, so it becomes round 1; the table is rebuilt because
    /// the primary key changes.
    /// </summary>
    private static void AddApprovalRoundColumn(SqliteConnection connection)
    {
        if (HasColumn(connection, "approvals", "round"))
        {
            return;
        }

        using var transaction = connection.BeginTransaction();
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS approvals_round (
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                round INTEGER NOT NULL DEFAULT 1,
                decision TEXT NOT NULL,
                actor TEXT NOT NULL,
                note TEXT NULL,
                decided_at TEXT NOT NULL,
                PRIMARY KEY (run_id, step_id, round)
            );
            INSERT OR IGNORE INTO approvals_round (
                run_id, step_id, round, decision, actor, note, decided_at)
            SELECT run_id, step_id, 1, decision, actor, note, decided_at FROM approvals;
            DROP TABLE approvals;
            ALTER TABLE approvals_round RENAME TO approvals;
            """;
        try
        {
            command.ExecuteNonQuery();
            transaction.Commit();
        }
        catch (SqliteException)
        {
            // A second process can migrate first; refuse only when the column is still absent.
            transaction.Rollback();
            if (!HasColumn(connection, "approvals", "round"))
            {
                throw;
            }
        }
    }

    /// <summary>
    /// Adds the project column to a store that predates projects. The column
    /// stays nullable, so a run that predates projects can be backfilled.
    /// </summary>
    private static void AddProjectColumn(SqliteConnection connection)
    {
        if (HasColumn(connection, "runs", "project_id"))
        {
            return;
        }

        using var alter = connection.CreateCommand();
        alter.CommandText = "ALTER TABLE runs ADD COLUMN project_id TEXT NULL;";
        try
        {
            alter.ExecuteNonQuery();
        }
        catch (SqliteException)
        {
            // A second process can add the column first; refuse only when it is still absent.
            if (!HasColumn(connection, "runs", "project_id"))
            {
                throw;
            }
        }
    }

    private static bool HasColumn(SqliteConnection connection, string table, string name)
    {
        using var command = connection.CreateCommand();
        command.CommandText = $"PRAGMA table_info({table});";
        using var reader = command.ExecuteReader();
        while (reader.Read())
        {
            if (string.Equals(reader.GetString(1), name, StringComparison.Ordinal))
            {
                return true;
            }
        }

        return false;
    }

    /// <summary>Inserts a queued run and its first event.</summary>
    public void CreateRun(
        string runId,
        WorkflowPackage package,
        string inputsJson,
        string? provider,
        string? model,
        string? projectId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentNullException.ThrowIfNull(package);
        ArgumentNullException.ThrowIfNull(inputsJson);

        var now = Timestamp(DateTimeOffset.UtcNow);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO runs (
                    run_id, workflow_id, workflow_version, package_path, status,
                    provider, model, inputs_json, error, created_at, updated_at,
                    project_id)
                VALUES ($id, $workflow, $version, $path, $status, $provider,
                    $model, $inputs, NULL, $now, $now, $project);
                """;
            command.Parameters.AddWithValue("$id", runId);
            command.Parameters.AddWithValue("$workflow", package.Id);
            command.Parameters.AddWithValue("$version", package.Version);
            command.Parameters.AddWithValue("$path", package.RootDirectory);
            command.Parameters.AddWithValue("$status", WorkflowRunStatuses.Queued);
            command.Parameters.AddWithValue("$provider", (object?)provider ?? DBNull.Value);
            command.Parameters.AddWithValue("$model", (object?)model ?? DBNull.Value);
            command.Parameters.AddWithValue("$inputs", inputsJson);
            command.Parameters.AddWithValue("$project", (object?)projectId ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", now);
            command.ExecuteNonQuery();
        }

        InsertEvent(connection, transaction, runId, "run.queued", new { });
        transaction.Commit();
    }

    /// <summary>
    /// Remembers the folder that holds the run's output files and snapshot, so a
    /// later command that resumes the run can rewrite them.
    /// </summary>
    public void SetOutPath(string runId, string? outPath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "UPDATE runs SET out_path = $path WHERE run_id = $id;";
        command.Parameters.AddWithValue("$path", (object?)outPath ?? DBNull.Value);
        command.Parameters.AddWithValue("$id", runId);
        command.ExecuteNonQuery();
    }

    /// <summary>Reads one run, or null.</summary>
    public WorkflowRunRecord? GetRun(string runId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM runs WHERE run_id = $id;";
        command.Parameters.AddWithValue("$id", runId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadRun(reader) : null;
    }

    /// <summary>Recent runs, newest first.</summary>
    public IReadOnlyList<WorkflowRunRecord> ListRuns(int limit = 50)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "SELECT * FROM runs ORDER BY created_at DESC LIMIT $limit;";
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        using var reader = command.ExecuteReader();
        var runs = new List<WorkflowRunRecord>();
        while (reader.Read())
        {
            runs.Add(ReadRun(reader));
        }

        return runs;
    }

    /// <summary>Changes the run status and appends one event in one transaction.</summary>
    public void Transition(string runId, string status, string? error, string eventType, object? payload = null)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE runs SET status = $status, error = $error, updated_at = $now
                WHERE run_id = $id;
                """;
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$error", (object?)error ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
            command.Parameters.AddWithValue("$id", runId);
            command.ExecuteNonQuery();
        }

        InsertEvent(connection, transaction, runId, eventType, payload ?? new { status });
        transaction.Commit();
    }

    /// <summary>Events after one sequence, in order.</summary>
    public IReadOnlyList<WorkflowRunEventRecord> GetEvents(string runId, long afterSequence = 0)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT sequence, type, payload_json, created_at FROM run_events
            WHERE run_id = $id AND sequence > $after ORDER BY sequence;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$after", afterSequence);
        using var reader = command.ExecuteReader();
        var events = new List<WorkflowRunEventRecord>();
        while (reader.Read())
        {
            events.Add(new(
                reader.GetInt64(0),
                reader.GetString(1),
                reader.GetString(2),
                ParseTimestamp(reader.GetString(3))));
        }

        return events;
    }

    /// <summary>The next attempt number for one step.</summary>
    public int NextAttempt(string runId, string stepId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(MAX(attempt), 0) + 1 FROM run_steps
            WHERE run_id = $id AND step_id = $step;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Records that one step attempt started.</summary>
    public void StartStep(string runId, string stepId, int attempt)
    {
        var now = Timestamp(DateTimeOffset.UtcNow);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO run_steps (
                    run_id, step_id, attempt, status, outputs_json, diagnostics_json,
                    provider, model, request_id, started_at, finished_at)
                VALUES ($id, $step, $attempt, $status, NULL, NULL, NULL, NULL, NULL, $now, NULL);
                """;
            command.Parameters.AddWithValue("$id", runId);
            command.Parameters.AddWithValue("$step", stepId);
            command.Parameters.AddWithValue("$attempt", attempt);
            command.Parameters.AddWithValue("$status", WorkflowRunStatuses.Running);
            command.Parameters.AddWithValue("$now", now);
            command.ExecuteNonQuery();
        }

        InsertEvent(connection, transaction, runId, "step.started", new { stepId, attempt });
        transaction.Commit();
    }

    /// <summary>Records a skipped step without a start event or a start time.</summary>
    public void SkipStep(string runId, string stepId, int attempt, string reason)
    {
        var now = Timestamp(DateTimeOffset.UtcNow);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO run_steps (
                    run_id, step_id, attempt, status, outputs_json, diagnostics_json,
                    provider, model, request_id, started_at, finished_at)
                VALUES ($id, $step, $attempt, $status, NULL, $diagnostics,
                    NULL, NULL, NULL, NULL, $now);
                """;
            command.Parameters.AddWithValue("$id", runId);
            command.Parameters.AddWithValue("$step", stepId);
            command.Parameters.AddWithValue("$attempt", attempt);
            command.Parameters.AddWithValue("$status", WorkflowRunStatuses.Skipped);
            command.Parameters.AddWithValue(
                "$diagnostics",
                JsonSerializer.Serialize(new[] { reason }, Json));
            command.Parameters.AddWithValue("$now", now);
            command.ExecuteNonQuery();
        }

        InsertEvent(
            connection,
            transaction,
            runId,
            "step.skipped",
            new { stepId, attempt, diagnostics = new[] { reason } });
        transaction.Commit();
    }

    /// <summary>Finishes one step attempt and records its outputs.</summary>
    public void FinishStep(
        string runId,
        string stepId,
        int attempt,
        string status,
        IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonNode?>? outputs,
        IReadOnlyList<string> diagnostics,
        string? provider,
        string? model,
        string? requestId)
    {
        var now = Timestamp(DateTimeOffset.UtcNow);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE run_steps SET status = $status, outputs_json = $outputs,
                    diagnostics_json = $diagnostics, provider = $provider, model = $model,
                    request_id = $request, finished_at = $now
                WHERE run_id = $id AND step_id = $step AND attempt = $attempt;
                """;
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue(
                "$outputs",
                outputs is null ? DBNull.Value : JsonSerializer.Serialize(outputs, Json));
            command.Parameters.AddWithValue(
                "$diagnostics",
                diagnostics.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(diagnostics, Json));
            command.Parameters.AddWithValue("$provider", (object?)provider ?? DBNull.Value);
            command.Parameters.AddWithValue("$model", (object?)model ?? DBNull.Value);
            command.Parameters.AddWithValue("$request", (object?)requestId ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", now);
            command.Parameters.AddWithValue("$id", runId);
            command.Parameters.AddWithValue("$step", stepId);
            command.Parameters.AddWithValue("$attempt", attempt);
            command.ExecuteNonQuery();
        }

        InsertEvent(
            connection,
            transaction,
            runId,
            status == WorkflowRunStatuses.Succeeded ? "step.succeeded" : "step.finished",
            new { stepId, attempt, status, diagnostics });
        transaction.Commit();
    }

    /// <summary>The latest attempt at one step, or null.</summary>
    public WorkflowRunStepRecord? GetStep(string runId, string stepId)
    {
        return GetSteps(runId).LastOrDefault(step => string.Equals(step.StepId, stepId, StringComparison.Ordinal));
    }

    /// <summary>The latest attempt at every step, in start order.</summary>
    public IReadOnlyList<WorkflowRunStepRecord> GetSteps(string runId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.run_id, s.step_id, s.attempt, s.status, s.outputs_json,
                   s.diagnostics_json, s.provider, s.model, s.request_id,
                   s.started_at, s.finished_at
            FROM run_steps s
            JOIN (
                SELECT step_id, MAX(attempt) AS attempt FROM run_steps
                WHERE run_id = $id GROUP BY step_id
            ) latest ON latest.step_id = s.step_id AND latest.attempt = s.attempt
            WHERE s.run_id = $id
            ORDER BY s.rowid;
            """;
        command.Parameters.AddWithValue("$id", runId);
        using var reader = command.ExecuteReader();
        var steps = new List<WorkflowRunStepRecord>();
        while (reader.Read())
        {
            steps.Add(new(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                reader.IsDBNull(5) ? null : reader.GetString(5),
                reader.IsDBNull(6) ? null : reader.GetString(6),
                reader.IsDBNull(7) ? null : reader.GetString(7),
                reader.IsDBNull(8) ? null : reader.GetString(8),
                reader.IsDBNull(9) ? null : ParseTimestamp(reader.GetString(9)),
                reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10))));
        }

        return steps;
    }

    /// <summary>
    /// Records one decision for one round. Every round keeps its own row, so a
    /// change request and the later approval both stay in the history.
    /// </summary>
    public bool RecordApproval(
        string runId,
        string stepId,
        int round,
        string decision,
        string actor,
        string? note)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO approvals (
                    run_id, step_id, round, decision, actor, note, decided_at)
                VALUES ($id, $step, $round, $decision, $actor, $note, $now);
                """;
            command.Parameters.AddWithValue("$id", runId);
            command.Parameters.AddWithValue("$step", stepId);
            command.Parameters.AddWithValue("$round", round);
            command.Parameters.AddWithValue("$decision", decision);
            command.Parameters.AddWithValue("$actor", actor);
            command.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
            command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
            if (command.ExecuteNonQuery() == 0)
            {
                transaction.Rollback();
                return false;
            }
        }

        InsertEvent(
            connection,
            transaction,
            runId,
            "approval.recorded",
            new { stepId, round, decision, actor });
        transaction.Commit();
        return true;
    }

    /// <summary>The next decision round for one step. The first round is 1.</summary>
    public int NextApprovalRound(string runId, string stepId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COALESCE(MAX(round), 0) + 1 FROM approvals
            WHERE run_id = $id AND step_id = $step;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>
    /// Marks the last attempt of one step as out of date, so a change request
    /// runs that step again as the next attempt. The outputs stay as history.
    /// </summary>
    public bool SupersedeStep(string runId, string stepId, string reason)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(stepId);
        ArgumentException.ThrowIfNullOrWhiteSpace(reason);

        var latest = GetStep(runId, stepId);
        if (latest is null)
        {
            return false;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE run_steps SET status = $status, diagnostics_json = $diagnostics
                WHERE run_id = $id AND step_id = $step AND attempt = $attempt;
                """;
            command.Parameters.AddWithValue("$status", WorkflowRunStatuses.Superseded);
            command.Parameters.AddWithValue(
                "$diagnostics",
                JsonSerializer.Serialize(new[] { reason }, Json));
            command.Parameters.AddWithValue("$id", runId);
            command.Parameters.AddWithValue("$step", stepId);
            command.Parameters.AddWithValue("$attempt", latest.Attempt);
            command.ExecuteNonQuery();
        }

        InsertEvent(
            connection,
            transaction,
            runId,
            "step.superseded",
            new { stepId, attempt = latest.Attempt, diagnostics = new[] { reason } });
        transaction.Commit();
        return true;
    }

    /// <summary>The step the run is waiting for, from the last pause event.</summary>
    public string? GetPendingStepId(string runId)
    {
        if (GetRun(runId) is not { Status: WorkflowRunStatuses.WaitingForApproval })
        {
            return null;
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json FROM run_events
            WHERE run_id = $id AND type = 'run.waiting_for_approval'
            ORDER BY sequence DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", runId);
        var payload = command.ExecuteScalar() as string;
        if (string.IsNullOrWhiteSpace(payload))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(payload);
            return document.RootElement.TryGetProperty("stepId", out var stepId)
                ? stepId.GetString()
                : null;
        }
        catch (JsonException)
        {
            return null;
        }
    }

    /// <summary>Every recorded decision for a run, oldest first.</summary>
    public IReadOnlyList<WorkflowApprovalRecord> GetApprovals(string runId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT run_id, step_id, decision, actor, note, decided_at, round
            FROM approvals WHERE run_id = $id ORDER BY decided_at, round;
            """;
        command.Parameters.AddWithValue("$id", runId);
        using var reader = command.ExecuteReader();
        var approvals = new List<WorkflowApprovalRecord>();
        while (reader.Read())
        {
            approvals.Add(new(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                ParseTimestamp(reader.GetString(5)),
                reader.GetInt32(6)));
        }

        return approvals;
    }

    /// <summary>The latest recorded decision for one step, or null.</summary>
    public WorkflowApprovalRecord? GetApproval(string runId, string stepId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT run_id, step_id, decision, actor, note, decided_at, round
            FROM approvals WHERE run_id = $id AND step_id = $step
            ORDER BY round DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetString(2),
                reader.GetString(3),
                reader.IsDBNull(4) ? null : reader.GetString(4),
                ParseTimestamp(reader.GetString(5)),
                reader.GetInt32(6))
            : null;
    }

    /// <summary>Records one step-result artifact. A repeat for the same attempt is ignored.</summary>
    public void AddArtifact(WorkflowArtifactRecord artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO run_artifacts (
                run_id, step_id, attempt, artifact_id, media_type, relative_path,
                byte_length, source, created_at)
            VALUES ($run, $step, $attempt, $artifact, $media, $path, $bytes, $source, $now);
            """;
        command.Parameters.AddWithValue("$run", artifact.RunId);
        command.Parameters.AddWithValue("$step", artifact.StepId);
        command.Parameters.AddWithValue("$attempt", artifact.Attempt);
        command.Parameters.AddWithValue("$artifact", artifact.ArtifactId);
        command.Parameters.AddWithValue("$media", artifact.MediaType);
        command.Parameters.AddWithValue("$path", artifact.RelativePath);
        command.Parameters.AddWithValue("$bytes", artifact.ByteLength);
        command.Parameters.AddWithValue("$source", artifact.Source);
        command.Parameters.AddWithValue("$now", Timestamp(artifact.CreatedAt));
        command.ExecuteNonQuery();
    }

    /// <summary>Every step-result artifact of one run, oldest first.</summary>
    public IReadOnlyList<WorkflowArtifactRecord> ListArtifacts(string runId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT run_id, step_id, attempt, artifact_id, media_type, relative_path,
                   byte_length, source, created_at
            FROM run_artifacts WHERE run_id = $run ORDER BY rowid;
            """;
        command.Parameters.AddWithValue("$run", runId);
        using var reader = command.ExecuteReader();
        var artifacts = new List<WorkflowArtifactRecord>();
        while (reader.Read())
        {
            artifacts.Add(new(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetString(4),
                reader.GetString(5),
                reader.GetInt64(6),
                reader.GetString(7),
                ParseTimestamp(reader.GetString(8))));
        }

        return artifacts;
    }

    private static WorkflowRunRecord ReadRun(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetString(4),
        reader.IsDBNull(5) ? null : reader.GetString(5),
        reader.IsDBNull(6) ? null : reader.GetString(6),
        reader.GetString(7),
        reader.IsDBNull(8) ? null : reader.GetString(8),
        ParseTimestamp(reader.GetString(9)),
        ParseTimestamp(reader.GetString(10)),
        reader.FieldCount > 11 && !reader.IsDBNull(11) ? reader.GetString(11) : null,
        reader.FieldCount > 12 && !reader.IsDBNull(12) ? reader.GetString(12) : null);

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static void InsertEvent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string type,
        object payload)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO run_events (run_id, sequence, type, payload_json, created_at)
            VALUES ($id, (SELECT COALESCE(MAX(sequence), 0) + 1 FROM run_events WHERE run_id = $id),
                $type, $payload, $now);
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$type", type);
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(payload, Json));
        command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
        command.ExecuteNonQuery();
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
