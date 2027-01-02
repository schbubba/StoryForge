using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using CronusFlow.Conductor.Projects;
using CronusFlow.Core.Artifacts;
using CronusFlow.Core.Projects;
using CronusFlow.Core.Workflows;

namespace CronusFlow.Conductor.Workflows.Runs;

/// <summary>One queued run to create.</summary>
public sealed record WorkflowRunSeed(
    string RunId,
    WorkflowPackage Package,
    string InputsJson,
    string? Provider,
    string? Model,
    string? ProjectId,
    string? PackageHash,
    string? PackageSnapshotPath,
    string? OutPath,
    string? ConnectionsJson = null,
    string? InitiatedByUserId = null,
    string? ExecutingServiceIdentityId = null,
    string? ExecutingAgentId = null,
    string? ExecutingAgentName = null,
    int? ExecutingAgentInstructionRevision = null,
    string? ExecutingAgentInstructionSha256 = null,
    string? OrganizationId = null,
    string? RequestKey = null);

/// <summary>The run that was queued or the existing run for a repeated request key.</summary>
public sealed record WorkflowRunCreateResult(string RunId, bool Created);

/// <summary>
/// The durable run store. It is the only writer of runs, steps, events and
/// approvals, so a paused run survives a restart.
/// </summary>
public partial class WorkflowRunStore
{
    private static readonly JsonSerializerOptions Json = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
    };

    private readonly string _connectionString;
    private readonly object _observerGate = new();
    private readonly List<IWorkflowRunLifecycleObserver> _lifecycleObservers = [];

    /// <summary>Opens or creates the store at one SQLite file.</summary>
    public WorkflowRunStore(
        string databasePath,
        IArtifactContentBackend? artifactContentBackend = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);

        DatabasePath = Path.GetFullPath(databasePath);
        Directory.CreateDirectory(Path.GetDirectoryName(DatabasePath)!);
        ArtifactContentBackend = artifactContentBackend;
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
        }.ToString();
        Initialize();
    }

    /// <summary>The absolute database file.</summary>
    public string DatabasePath { get; }

    /// <summary>Optional hosted content backend; null keeps local filesystem storage.</summary>
    public IArtifactContentBackend? ArtifactContentBackend { get; }

    /// <summary>Stores artifact bytes locally or in hosted object storage.</summary>
    public string WriteArtifactContent(
        string? organizationId,
        string? projectId,
        string artifactId,
        string extension,
        byte[] bytes,
        string contentType)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (ArtifactContentBackend is not null)
        {
            if (string.IsNullOrWhiteSpace(organizationId))
            {
                throw new UnauthorizedAccessException(
                    "Hosted artifact storage requires an explicit organization id.");
            }

            var relativeKey = ArtifactFileWriter.RelativePathFor(projectId, artifactId, extension);
            ArtifactContentBackend.Put(organizationId, relativeKey, bytes, contentType);
            return HostedArtifactReference.Format(relativeKey);
        }

        return ArtifactFileWriter.Write(DatabasePath, projectId, artifactId, extension, bytes);
    }

    /// <summary>Stores organization document bytes locally or in hosted object storage.</summary>
    public string WriteOrganizationDocumentContent(
        string organizationId,
        string fileName,
        byte[] bytes,
        string contentType)
    {
        ArgumentNullException.ThrowIfNull(bytes);
        if (ArtifactContentBackend is not null)
        {
            var relativeKey = OrganizationStorage.DocumentRelativePath(organizationId, fileName);
            ArtifactContentBackend.Put(organizationId, relativeKey, bytes, contentType);
            return HostedArtifactReference.Format(relativeKey);
        }

        return ArtifactFileWriter.WriteOrganizationDocument(
            DatabasePath,
            organizationId,
            fileName,
            bytes);
    }

    /// <summary>Reads one hosted artifact content reference for an organization.</summary>
    public byte[]? ReadHostedArtifactContent(string organizationId, string relativePath)
    {
        if (!HostedArtifactReference.TryParse(relativePath, out var relativeKey))
        {
            return null;
        }

        if (ArtifactContentBackend is null)
        {
            throw new InvalidOperationException(
                "Hosted artifact content requires a hosted content backend.");
        }

        return ArtifactContentBackend.Get(organizationId, relativeKey);
    }

    /// <summary>Adds an observer invoked after each committed run transition.</summary>
    public void AddLifecycleObserver(IWorkflowRunLifecycleObserver observer)
    {
        ArgumentNullException.ThrowIfNull(observer);
        lock (_observerGate)
        {
            if (!_lifecycleObservers.Contains(observer))
            {
                _lifecycleObservers.Add(observer);
            }
        }
    }

    private void NotifyCommitted(WorkflowRunLifecycleNotification notification)
    {
        IWorkflowRunLifecycleObserver[] observers;
        lock (_observerGate)
        {
            observers = _lifecycleObservers.ToArray();
        }

        foreach (var observer in observers)
        {
            try
            {
                observer.RunTransitionCommitted(notification);
            }
            catch (Exception)
            {
                // Observation never rolls back or breaks a committed run.
            }
        }
    }

    private static (string? OrganizationId, string? ProjectId) ReadRunScope(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT organization_id, project_id FROM runs WHERE run_id = $id;
            """;
        command.Parameters.AddWithValue("$id", runId);
        using var reader = command.ExecuteReader();
        if (!reader.Read())
        {
            return (null, null);
        }

        return (
            reader.IsDBNull(0) ? null : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1));
    }

    /// <summary>The directory that holds step-result artifacts beside the database.</summary>
    public string ArtifactsDirectory =>
        Path.Combine(Path.GetDirectoryName(DatabasePath)!, "artifacts");

    /// <summary>Creates the tables when they are absent.</summary>
    public void Initialize()
    {
        using var connection = Open();
        PreflightExistingSchema(connection);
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
                out_path TEXT NULL,
                project_id TEXT NULL,
                package_hash TEXT NULL,
                package_snapshot_path TEXT NULL,
                connections_json TEXT NULL,
                initiated_by_user_id TEXT NULL,
                executing_service_identity_id TEXT NULL,
                executing_agent_id TEXT NULL,
                executing_agent_name TEXT NULL,
                executing_agent_instruction_revision INTEGER NULL,
                executing_agent_instruction_sha256 TEXT NULL,
                organization_id TEXT NULL,
                request_key TEXT NULL
            );
            CREATE TABLE IF NOT EXISTS run_steps (
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                attempt INTEGER NOT NULL,
                status TEXT NOT NULL,
                outputs_json TEXT NULL,
                diagnostics_json TEXT NULL,
                evaluation_json TEXT NULL,
                provider TEXT NULL,
                model TEXT NULL,
                request_id TEXT NULL,
                started_at TEXT NULL,
                finished_at TEXT NULL,
                service_kind TEXT NULL,
                connection_id TEXT NULL,
                operation TEXT NULL,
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
            CREATE TABLE IF NOT EXISTS run_leases (
                run_id TEXT PRIMARY KEY,
                owner_id TEXT NOT NULL,
                acquired_at TEXT NOT NULL,
                expires_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS run_feedback (
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                evaluation_step_id TEXT NOT NULL,
                evaluation_attempt INTEGER NOT NULL,
                feedback_json TEXT NOT NULL,
                created_at TEXT NOT NULL,
                PRIMARY KEY (run_id, step_id)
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
                project_id TEXT NULL,
                slot TEXT NOT NULL DEFAULT '',
                PRIMARY KEY (run_id, step_id, attempt, slot)
            );
            CREATE TABLE IF NOT EXISTS project_artifacts (
                project_id TEXT NULL,
                organization_id TEXT NULL,
                artifact_id TEXT NOT NULL,
                version INTEGER NOT NULL,
                artifact_type TEXT NOT NULL,
                status TEXT NOT NULL,
                content_hash TEXT NULL,
                run_id TEXT NULL,
                step_id TEXT NULL,
                attempt INTEGER NULL,
                created_at TEXT NOT NULL,
                slot TEXT NOT NULL DEFAULT '',
                producer_kind TEXT NOT NULL DEFAULT 'workflow_step'
                    CHECK (producer_kind IN ('workflow_step', 'upload', 'report_generation')),
                report_generation_id TEXT NULL,
                media_type TEXT NOT NULL DEFAULT 'application/octet-stream',
                byte_length INTEGER NOT NULL DEFAULT 0,
                relative_path TEXT NOT NULL DEFAULT '',
                file_name TEXT NULL,
                UNIQUE (run_id, step_id, attempt, slot),
                CHECK (
                    (project_id IS NOT NULL AND organization_id IS NULL)
                    OR (project_id IS NULL AND organization_id IS NOT NULL)),
                CHECK (
                    (producer_kind <> 'report_generation'
                        AND report_generation_id IS NULL)
                    OR (producer_kind = 'report_generation'
                        AND report_generation_id IS NOT NULL
                        AND length(report_generation_id) > 0
                        AND run_id IS NULL AND step_id IS NULL AND attempt IS NULL)),
                CHECK (
                    producer_kind <> 'workflow_step'
                    OR (run_id IS NOT NULL AND step_id IS NOT NULL AND attempt IS NOT NULL))
            );
            CREATE TABLE IF NOT EXISTS project_artifact_edges (
                project_id TEXT NOT NULL,
                child_artifact_id TEXT NOT NULL,
                child_version INTEGER NOT NULL,
                parent_artifact_id TEXT NOT NULL,
                parent_version INTEGER NOT NULL,
                role TEXT NOT NULL,
                PRIMARY KEY (
                    project_id, child_artifact_id, child_version,
                    parent_artifact_id, parent_version)
            );
            CREATE UNIQUE INDEX IF NOT EXISTS project_artifacts_owner_version
                ON project_artifacts (
                    CASE WHEN project_id IS NOT NULL
                        THEN 'project:' || project_id
                        ELSE 'organization:' || organization_id END,
                    artifact_id,
                    version);
            CREATE INDEX IF NOT EXISTS project_artifacts_project_family
                ON project_artifacts (project_id, artifact_id, version);
            CREATE INDEX IF NOT EXISTS project_artifacts_organization_family
                ON project_artifacts (organization_id, artifact_id, version);
            CREATE UNIQUE INDEX IF NOT EXISTS runs_org_request_key
                ON runs (organization_id, request_key)
                WHERE request_key IS NOT NULL;
            """;
        command.ExecuteNonQuery();
        using (var review = connection.CreateCommand())
        {
            review.CommandText = """
                CREATE TABLE IF NOT EXISTS artifact_decisions (
                    project_id TEXT NOT NULL,
                    artifact_id TEXT NOT NULL,
                    version INTEGER NOT NULL,
                    decision TEXT NOT NULL,
                    comment TEXT NULL,
                    actor TEXT NOT NULL,
                    decided_at TEXT NOT NULL,
                    PRIMARY KEY (project_id, artifact_id, version)
                );
                CREATE TABLE IF NOT EXISTS artifact_ratings (
                    rating_id INTEGER PRIMARY KEY AUTOINCREMENT,
                    project_id TEXT NOT NULL,
                    artifact_id TEXT NOT NULL,
                    version INTEGER NOT NULL,
                    score INTEGER NOT NULL,
                    note TEXT NULL,
                    actor TEXT NOT NULL,
                    created_at TEXT NOT NULL
                );
                """;
            review.ExecuteNonQuery();
        }

        CreateRevisionTables(connection);
        InitializeDiagnosticStorage(connection);

        EnsureApprovalRounds(connection);
        ValidateRunSchema(connection);
        ArtifactSchema.ValidateSchema(connection);
    }

    private static void PreflightExistingSchema(SqliteConnection connection)
    {
        if (TableExists(connection, "runs"))
        {
            RequireColumns(
                connection,
                "runs",
                "out_path",
                "project_id",
                "package_hash",
                "package_snapshot_path",
                "connections_json",
                "initiated_by_user_id",
                "executing_service_identity_id",
                "executing_agent_id",
                "executing_agent_name",
                "executing_agent_instruction_revision",
                "executing_agent_instruction_sha256",
                "organization_id",
                "request_key");
        }

        if (TableExists(connection, "run_steps"))
        {
            RequireColumns(connection, "run_steps", "evaluation_json", "service_kind", "connection_id", "operation");
        }

        if (TableExists(connection, "approvals"))
        {
            RequireColumns(connection, "approvals", "round");
        }

        ArtifactSchema.ValidateExistingColumns(connection);
    }

    private static bool TableExists(SqliteConnection connection, string table)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = $name;";
        command.Parameters.AddWithValue("$name", table);
        return Convert.ToInt32(command.ExecuteScalar()) > 0;
    }

    private static void ValidateRunSchema(SqliteConnection connection)
    {
        RequireColumns(
            connection,
            "runs",
            "out_path",
            "project_id",
            "package_hash",
            "package_snapshot_path",
            "connections_json",
            "initiated_by_user_id",
            "executing_service_identity_id",
            "executing_agent_id",
            "executing_agent_name",
            "executing_agent_instruction_revision",
            "executing_agent_instruction_sha256",
            "organization_id",
            "request_key");
        RequireColumns(connection, "run_steps", "evaluation_json", "service_kind", "connection_id", "operation");
        RequireColumns(connection, "approvals", "round");
        RequireIndex(connection, "runs_org_request_key");
    }

    private static void RequireColumns(SqliteConnection connection, string table, params string[] names)
    {
        var missing = names.Where(name => !HasColumn(connection, table, name)).ToArray();
        if (missing.Length > 0)
        {
            throw new InvalidOperationException(
                $"The workflow run table '{table}' has an incompatible schema; missing columns: {string.Join(", ", missing)}. Recreate the pre-production database.");
        }
    }

    private static void RequireIndex(SqliteConnection connection, string index)
    {
        using var command = connection.CreateCommand();
        command.CommandText =
            "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' AND name = $name;";
        command.Parameters.AddWithValue("$name", index);
        if (Convert.ToInt32(command.ExecuteScalar()) == 0)
        {
            throw new InvalidOperationException(
                $"The workflow run database schema is incompatible; missing index: {index}. Recreate the pre-production database.");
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
        string? projectId = null,
        string? packageHash = null,
        string? packageSnapshotPath = null,
        string? initiatedByUserId = null,
        string? executingServiceIdentityId = null,
        string? executingAgentId = null,
        string? executingAgentName = null,
        int? executingAgentInstructionRevision = null,
        string? executingAgentInstructionSha256 = null)
    {
        _ = CreateRuns(
            [
                new WorkflowRunSeed(
                    runId,
                    package,
                    inputsJson,
                    provider,
                    model,
                    projectId,
                    packageHash,
                    packageSnapshotPath,
                    null,
                    null,
                    initiatedByUserId,
                    executingServiceIdentityId,
                    executingAgentId,
                    executingAgentName,
                    executingAgentInstructionRevision,
                    executingAgentInstructionSha256),
            ]);
    }

    /// <summary>
    /// Inserts queued runs and their first events in one transaction. A seed
    /// with a request key returns the existing run for that organization and
    /// key instead of inserting a second one. The key and the queued run share
    /// one immediate transaction, so a retry or restart cannot see a partial
    /// result and a concurrent starter waits for the first commit.
    /// </summary>
    public IReadOnlyList<WorkflowRunCreateResult> CreateRuns(IReadOnlyList<WorkflowRunSeed> runs)
    {
        ArgumentNullException.ThrowIfNull(runs);
        if (runs.Count == 0)
        {
            return [];
        }

        foreach (var run in runs)
        {
            ArgumentNullException.ThrowIfNull(run);
            ArgumentException.ThrowIfNullOrWhiteSpace(run.RunId);
            ArgumentNullException.ThrowIfNull(run.Package);
            ArgumentNullException.ThrowIfNull(run.InputsJson);
            if (run.RequestKey is not null)
            {
                RequireRequestKey(run.RequestKey);
                if (string.IsNullOrWhiteSpace(run.OrganizationId))
                {
                    throw new ArgumentException(
                        "organizationId is required when requestKey is set.",
                        nameof(runs));
                }
            }
        }

        var now = Timestamp(DateTimeOffset.UtcNow);
        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var results = new List<WorkflowRunCreateResult>(runs.Count);
        var notifications = new List<WorkflowRunLifecycleNotification>(runs.Count);
        var projects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var run in runs)
        {
            if (run.RequestKey is not null
                && FindRunByRequestKey(connection, transaction, run.OrganizationId!, run.RequestKey) is { } existing)
            {
                results.Add(new WorkflowRunCreateResult(existing, false));
                continue;
            }

            if (run.ProjectId is not null && projects.Add(run.ProjectId))
            {
                EnsureProjectActive(connection, transaction, run.ProjectId, run.OrganizationId);
            }

            using (var command = connection.CreateCommand())
            {
                command.Transaction = transaction;
                command.CommandText = """
                    INSERT INTO runs (
                        run_id, workflow_id, workflow_version, package_path, status,
                        provider, model, inputs_json, error, created_at, updated_at,
                        project_id, package_hash, package_snapshot_path, out_path,
                        connections_json, initiated_by_user_id,
                        executing_service_identity_id, executing_agent_id,
                        executing_agent_name, executing_agent_instruction_revision,
                        executing_agent_instruction_sha256, organization_id, request_key)
                    VALUES ($id, $workflow, $version, $path, $status, $provider,
                        $model, $inputs, NULL, $now, $now, $project, $hash, $snapshot,
                        $out, $connections, $initiator, $service, $agent, $agentName,
                        $agentRevision, $agentSha, $organization, $requestKey);
                    """;
                command.Parameters.AddWithValue("$id", run.RunId);
                command.Parameters.AddWithValue("$workflow", run.Package.Id);
                command.Parameters.AddWithValue("$version", run.Package.Version);
                command.Parameters.AddWithValue("$path", run.Package.RootDirectory);
                command.Parameters.AddWithValue("$status", WorkflowRunStatuses.Queued);
                command.Parameters.AddWithValue("$provider", (object?)run.Provider ?? DBNull.Value);
                command.Parameters.AddWithValue("$model", (object?)run.Model ?? DBNull.Value);
                command.Parameters.AddWithValue("$inputs", run.InputsJson);
                command.Parameters.AddWithValue("$project", (object?)run.ProjectId ?? DBNull.Value);
                command.Parameters.AddWithValue("$hash", (object?)run.PackageHash ?? DBNull.Value);
                command.Parameters.AddWithValue(
                    "$snapshot",
                    (object?)run.PackageSnapshotPath ?? DBNull.Value);
                command.Parameters.AddWithValue("$out", (object?)run.OutPath ?? DBNull.Value);
                command.Parameters.AddWithValue(
                    "$connections",
                    (object?)run.ConnectionsJson ?? DBNull.Value);
                command.Parameters.AddWithValue(
                    "$initiator",
                    (object?)run.InitiatedByUserId ?? DBNull.Value);
                command.Parameters.AddWithValue(
                    "$service",
                    (object?)run.ExecutingServiceIdentityId ?? DBNull.Value);
                command.Parameters.AddWithValue(
                    "$agent",
                    (object?)run.ExecutingAgentId ?? DBNull.Value);
                command.Parameters.AddWithValue(
                    "$agentName",
                    (object?)run.ExecutingAgentName ?? DBNull.Value);
                command.Parameters.AddWithValue(
                    "$agentRevision",
                    (object?)run.ExecutingAgentInstructionRevision ?? DBNull.Value);
                command.Parameters.AddWithValue(
                    "$agentSha",
                    (object?)run.ExecutingAgentInstructionSha256 ?? DBNull.Value);
                command.Parameters.AddWithValue(
                    "$organization",
                    (object?)run.OrganizationId?.Trim() ?? DBNull.Value);
                command.Parameters.AddWithValue(
                    "$requestKey",
                    (object?)run.RequestKey ?? DBNull.Value);
                command.Parameters.AddWithValue("$now", now);
                command.ExecuteNonQuery();
            }

            var eventSequence = InsertEvent(
                connection,
                transaction,
                run.RunId,
                "run.queued",
                new { });
            notifications.Add(new WorkflowRunLifecycleNotification(
                run.RunId,
                run.OrganizationId,
                run.ProjectId,
                WorkflowRunStatuses.Queued,
                null,
                eventSequence,
                "run.queued",
                "{}",
                DateTimeOffset.UtcNow));
            results.Add(new WorkflowRunCreateResult(run.RunId, true));
        }

        transaction.Commit();
        foreach (var notification in notifications)
        {
            NotifyCommitted(notification);
        }

        return results;
    }

    /// <summary>Finds the run already queued for one organization request key.</summary>
    public WorkflowRunRecord? FindRunByRequestKey(string organizationId, string requestKey)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(organizationId);
        RequireRequestKey(requestKey);
        using var connection = Open();
        var runId = FindRunByRequestKey(connection, null, organizationId, requestKey);
        return runId is null ? null : GetRun(runId);
    }

    private static string? FindRunByRequestKey(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string organizationId,
        string requestKey)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT run_id FROM runs
            WHERE organization_id = $organization AND request_key = $key;
            """;
        command.Parameters.AddWithValue("$organization", organizationId.Trim());
        command.Parameters.AddWithValue("$key", requestKey);
        return command.ExecuteScalar() as string;
    }

    private static void RequireRequestKey(string requestKey)
    {
        if (string.IsNullOrEmpty(requestKey)
            || requestKey.Length > 128
            || !string.Equals(requestKey, requestKey.Trim(), StringComparison.Ordinal)
            || requestKey.Any(character =>
                !(char.IsAsciiLetterOrDigit(character)
                    || character is '.' or '_' or '-' or ':')))
        {
            throw new ArgumentException(
                "requestKey must be a bounded safe identifier.",
                nameof(requestKey));
        }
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

    /// <summary>
    /// Runs newest first, optionally limited to one project, status, workflow
    /// or allowed project set. Access filtering happens before LIMIT/OFFSET so
    /// hidden rows never consume a page or affect an offset.
    /// </summary>
    public virtual IReadOnlyList<WorkflowRunRecord> ListRuns(
        int limit = 50,
        int offset = 0,
        string? projectId = null,
        string? status = null,
        string? workflowId = null,
        string? workflowVersion = null,
        IReadOnlyCollection<string>? allowedProjectIds = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT * FROM runs
            WHERE ($project IS NULL OR project_id = $project)
              AND ($status IS NULL OR status = $status)
              AND ($workflow IS NULL OR workflow_id = $workflow)
              AND ($workflowVersion IS NULL OR workflow_version = $workflowVersion)
              AND ($allowedProjects IS NULL
                   OR project_id IN (SELECT value FROM json_each($allowedProjects)))
            ORDER BY created_at DESC, run_id DESC
            LIMIT $limit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$project", (object?)projectId ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", (object?)status ?? DBNull.Value);
        command.Parameters.AddWithValue("$workflow", (object?)workflowId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$workflowVersion",
            (object?)workflowVersion ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$allowedProjects",
            allowedProjectIds is null
                ? DBNull.Value
                : JsonSerializer.Serialize(allowedProjectIds));
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        command.Parameters.AddWithValue("$offset", Math.Max(offset, 0));
        using var reader = command.ExecuteReader();
        var runs = new List<WorkflowRunRecord>();
        while (reader.Read())
        {
            runs.Add(ReadRun(reader));
        }

        return runs;
    }

    /// <summary>
    /// Runs that start or resume work, oldest first. Terminal and waiting runs
    /// are excluded in SQL so a large completed history cannot hide them.
    /// </summary>
    public virtual IReadOnlyList<WorkflowRunRecord> ListResumableRuns()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT * FROM runs
            WHERE status IN ($queued, $running)
            ORDER BY created_at ASC, run_id ASC;
            """;
        command.Parameters.AddWithValue("$queued", WorkflowRunStatuses.Queued);
        command.Parameters.AddWithValue("$running", WorkflowRunStatuses.Running);
        using var reader = command.ExecuteReader();
        var runs = new List<WorkflowRunRecord>();
        while (reader.Read())
        {
            runs.Add(ReadRun(reader));
        }

        return runs;
    }

    /// <summary>
    /// Refuses a new run in an archived project in the run's own transaction,
    /// so a run cannot land in a project that was just archived.
    /// </summary>
    private static void EnsureProjectActive(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string? organizationId = null)
    {
        using (var table = connection.CreateCommand())
        {
            table.Transaction = transaction;
            table.CommandText =
                "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' AND name = 'projects';";
            if (Convert.ToInt32(table.ExecuteScalar(), CultureInfo.InvariantCulture) == 0)
            {
                return;
            }
        }

        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        var hasOrganization = false;
        using (var info = connection.CreateCommand())
        {
            info.Transaction = transaction;
            info.CommandText = "PRAGMA table_info(projects);";
            using var reader = info.ExecuteReader();
            while (reader.Read())
            {
                if (string.Equals(reader.GetString(1), "organization_id", StringComparison.Ordinal))
                {
                    hasOrganization = true;
                    break;
                }
            }
        }

        command.CommandText = hasOrganization
            ? "SELECT status, organization_id FROM projects WHERE project_id = $id;"
            : "SELECT status, NULL FROM projects WHERE project_id = $id;";
        command.Parameters.AddWithValue("$id", projectId);
        using var reader2 = command.ExecuteReader();
        if (!reader2.Read())
        {
            return;
        }

        var status = reader2.IsDBNull(0) ? null : reader2.GetString(0);
        if (status is not null && status != ProjectStatuses.Active)
        {
            throw new InvalidOperationException(
                $"Project '{projectId}' is archived, so it cannot start a run.");
        }

        if (!string.IsNullOrWhiteSpace(organizationId)
            && !reader2.IsDBNull(1)
            && !string.IsNullOrWhiteSpace(reader2.GetString(1))
            && !string.Equals(
                reader2.GetString(1).Trim(),
                organizationId.Trim(),
                StringComparison.Ordinal))
        {
            throw new InvalidOperationException(
                $"Project '{projectId}' does not belong to organization '{organizationId}'.");
        }
    }

    /// <summary>
    /// Pending approvals across a project's waiting runs, oldest first. The
    /// approval record stays on the run step; this is a read-only view.
    /// </summary>
    public IReadOnlyList<ProjectPendingApprovalRecord> ListPendingApprovals(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT run_id, updated_at FROM runs
            WHERE project_id = $project AND status = 'waiting_for_approval'
            ORDER BY updated_at, run_id;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        var waiting = new List<(string RunId, DateTimeOffset Since)>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                waiting.Add((reader.GetString(0), ParseTimestamp(reader.GetString(1))));
            }
        }

        var pending = new List<ProjectPendingApprovalRecord>();
        foreach (var (runId, since) in waiting)
        {
            var stepId = GetPendingStepId(runId);
            if (stepId is null)
            {
                continue;
            }

            // A re-opened gate keeps its earlier approval rows. The decision
            // records the next round, so show that number. Old waiting runs
            // without an approval_rounds row keep WaitingSince and null due
            // fields.
            var openRound = ReadOpenApprovalRound(connection, runId, stepId);
            pending.Add(new(
                runId,
                stepId,
                NextApprovalRound(runId, stepId),
                openRound?.OpenedAt ?? since,
                openRound?.ApprovalRoundId,
                openRound?.OpenedAt,
                openRound?.DueAt,
                openRound?.TimeZone));
        }

        return pending;
    }

    /// <summary>Changes the run status and appends one event in one transaction.</summary>
    public void Transition(
        string runId,
        string status,
        string? error,
        string eventType,
        object? payload = null,
        IReadOnlyList<CronusFlow.Core.Diagnostics.ErrorOccurrence>? occurrences = null)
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

        var transitionPayload = payload ?? new { status };
        var transitionSequence = InsertEvent(
            connection,
            transaction,
            runId,
            eventType,
            transitionPayload);
        TryInsertOccurrencesInSavepoint(
            connection,
            transaction,
            occurrences,
            runId,
            stepId: null,
            attempt: null);
        var scope = ReadRunScope(connection, transaction, runId);
        transaction.Commit();
        NotifyCommitted(new WorkflowRunLifecycleNotification(
            runId,
            scope.OrganizationId,
            scope.ProjectId,
            status,
            error,
            transitionSequence,
            eventType,
            JsonSerializer.Serialize(transitionPayload, Json),
            DateTimeOffset.UtcNow));
    }

    /// <summary>
    /// Starts a run only while it still has the expected status. A run that
    /// was cancelled after it was read is left unchanged.
    /// </summary>
    public bool TryStart(string runId, string expectedStatus)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(expectedStatus);
        if (expectedStatus != WorkflowRunStatuses.Queued
            && expectedStatus != WorkflowRunStatuses.Running)
        {
            return false;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        int changed;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE runs SET status = $running, error = NULL, updated_at = $now
                WHERE run_id = $id AND status = $expected;
                """;
            command.Parameters.AddWithValue("$running", WorkflowRunStatuses.Running);
            command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
            command.Parameters.AddWithValue("$id", runId);
            command.Parameters.AddWithValue("$expected", expectedStatus);
            changed = command.ExecuteNonQuery();
        }

        if (changed == 0)
        {
            transaction.Rollback();
            return false;
        }

        var startSequence = InsertEvent(
            connection,
            transaction,
            runId,
            "run.started",
            new { status = WorkflowRunStatuses.Running });
        var startScope = ReadRunScope(connection, transaction, runId);
        transaction.Commit();
        NotifyCommitted(new WorkflowRunLifecycleNotification(
            runId,
            startScope.OrganizationId,
            startScope.ProjectId,
            WorkflowRunStatuses.Running,
            null,
            startSequence,
            "run.started",
            JsonSerializer.Serialize(new { status = WorkflowRunStatuses.Running }, Json),
            DateTimeOffset.UtcNow));
        return true;
    }

    /// <summary>
    /// Cancels a run only while it is still queued. A running or terminal
    /// run is left unchanged.
    /// </summary>
    public bool TryCancelQueued(string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        int changed;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                UPDATE runs SET status = $status, error = $error, updated_at = $now
                WHERE run_id = $id AND status = $queued;
                """;
            command.Parameters.AddWithValue("$status", WorkflowRunStatuses.Cancelled);
            command.Parameters.AddWithValue("$error", "cancelled");
            command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
            command.Parameters.AddWithValue("$id", runId);
            command.Parameters.AddWithValue("$queued", WorkflowRunStatuses.Queued);
            changed = command.ExecuteNonQuery();
        }

        if (changed == 0)
        {
            transaction.Rollback();
            return false;
        }

        var cancelSequence = InsertEvent(
            connection,
            transaction,
            runId,
            "run.cancelled",
            new { });
        var cancelScope = ReadRunScope(connection, transaction, runId);
        transaction.Commit();
        NotifyCommitted(new WorkflowRunLifecycleNotification(
            runId,
            cancelScope.OrganizationId,
            cancelScope.ProjectId,
            WorkflowRunStatuses.Cancelled,
            "cancelled",
            cancelSequence,
            "run.cancelled",
            "{}",
            DateTimeOffset.UtcNow));
        return true;
    }

    /// <summary>
    /// Takes the run lease for one owner when it is free, expired, or already
    /// held by that owner. One statement keeps two hosts from both winning.
    /// </summary>
    public bool TryAcquireLease(
        string runId,
        string ownerId,
        DateTimeOffset expiresAt,
        DateTimeOffset? utcNow = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        var now = Timestamp(utcNow ?? DateTimeOffset.UtcNow);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO run_leases (run_id, owner_id, acquired_at, expires_at)
            VALUES ($id, $owner, $now, $expires)
            ON CONFLICT(run_id) DO UPDATE SET
                owner_id = excluded.owner_id,
                acquired_at = excluded.acquired_at,
                expires_at = excluded.expires_at
            WHERE run_leases.expires_at <= $now OR run_leases.owner_id = $owner;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$owner", ownerId);
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$expires", Timestamp(expiresAt));
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>Extends a live lease only while the same owner still holds it.</summary>
    public virtual bool RenewLease(
        string runId,
        string ownerId,
        DateTimeOffset expiresAt,
        DateTimeOffset? utcNow = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        var now = Timestamp(utcNow ?? DateTimeOffset.UtcNow);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE run_leases SET expires_at = $expires
            WHERE run_id = $id AND owner_id = $owner AND expires_at > $now;
            """;
        command.Parameters.AddWithValue("$expires", Timestamp(expiresAt));
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$owner", ownerId);
        command.Parameters.AddWithValue("$now", now);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>Releases the lease only for the owner that holds it.</summary>
    public bool ReleaseLease(string runId, string ownerId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        ArgumentException.ThrowIfNullOrWhiteSpace(ownerId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = "DELETE FROM run_leases WHERE run_id = $id AND owner_id = $owner;";
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$owner", ownerId);
        return command.ExecuteNonQuery() == 1;
    }

    /// <summary>True when the run recorded that its execution started.</summary>
    public bool HasStarted(string runId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(runId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM run_events
            WHERE run_id = $id AND type = 'run.started';
            """;
        command.Parameters.AddWithValue("$id", runId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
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
    public void StartStep(
        string runId,
        string stepId,
        int attempt,
        string? serviceKind = null,
        string? connectionId = null,
        string? operation = null)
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
                    provider, model, request_id, started_at, finished_at,
                    service_kind, connection_id, operation)
                VALUES ($id, $step, $attempt, $status, NULL, NULL, NULL, NULL, NULL,
                    $now, NULL, $serviceKind, $connectionId, $operation);
                """;
            command.Parameters.AddWithValue("$id", runId);
            command.Parameters.AddWithValue("$step", stepId);
            command.Parameters.AddWithValue("$attempt", attempt);
            command.Parameters.AddWithValue("$status", WorkflowRunStatuses.Running);
            command.Parameters.AddWithValue("$now", now);
            command.Parameters.AddWithValue(
                "$serviceKind",
                (object?)serviceKind ?? DBNull.Value);
            command.Parameters.AddWithValue(
                "$connectionId",
                (object?)connectionId ?? DBNull.Value);
            command.Parameters.AddWithValue(
                "$operation",
                (object?)operation ?? DBNull.Value);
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
        ClearFeedbackRow(connection, transaction, runId, stepId);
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
        string? requestId,
        WorkflowEvaluationResult? evaluation = null,
        IReadOnlyList<CronusFlow.Core.Diagnostics.ErrorOccurrence>? occurrences = null)
    {
        var now = Timestamp(DateTimeOffset.UtcNow);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        FinishStepAttempt(
            connection,
            transaction,
            runId,
            stepId,
            attempt,
            status,
            outputs,
            diagnostics,
            provider,
            model,
            requestId,
            evaluation is null ? null : JsonSerializer.Serialize(evaluation, Json),
            now,
            occurrences);
        if (evaluation is not null)
        {
            InsertEvaluationCompletedEvent(
                connection,
                transaction,
                runId,
                stepId,
                attempt,
                evaluation);
        }

        if (status == WorkflowRunStatuses.Succeeded)
        {
            ClearFeedbackRow(connection, transaction, runId, stepId);
        }

        transaction.Commit();
    }

    /// <summary>
    /// Finishes a step attempt and records its artifact in one transaction, so
    /// a successful step cannot land without its artifact row.
    /// </summary>
    public void FinishStepWithArtifact(
        string runId,
        string stepId,
        int attempt,
        string status,
        IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonNode?>? outputs,
        IReadOnlyList<string> diagnostics,
        string? provider,
        string? model,
        string? requestId,
        WorkflowArtifactRecord artifact,
        WorkflowEvaluationResult? evaluation = null,
        IReadOnlyList<WorkflowArtifactRecord>? additionalArtifacts = null,
        IReadOnlyList<CronusFlow.Core.Diagnostics.ErrorOccurrence>? occurrences = null)
    {
        ArgumentNullException.ThrowIfNull(artifact);
        var now = Timestamp(DateTimeOffset.UtcNow);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        FinishStepAttempt(
            connection,
            transaction,
            runId,
            stepId,
            attempt,
            status,
            outputs,
            diagnostics,
            provider,
            model,
            requestId,
            evaluation is null ? null : JsonSerializer.Serialize(evaluation, Json),
            now,
            occurrences);
        if (evaluation is not null)
        {
            InsertEvaluationCompletedEvent(
                connection,
                transaction,
                runId,
                stepId,
                attempt,
                evaluation);
        }

        AddArtifactRow(connection, transaction, artifact);
        if (additionalArtifacts is not null)
        {
            foreach (var additional in additionalArtifacts)
            {
                ArgumentNullException.ThrowIfNull(additional);
                AddArtifactRow(connection, transaction, additional);
            }
        }

        if (status == WorkflowRunStatuses.Succeeded)
        {
            ClearFeedbackRow(connection, transaction, runId, stepId);
        }

        transaction.Commit();
    }

    /// <summary>
    /// Records a completed failed evaluation and either routes the run back to
    /// the configured retry step or ends the run, in one transaction.
    /// </summary>
    public void FinishFailedEvaluation(
        string runId,
        string stepId,
        int attempt,
        IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonNode?>? outputs,
        IReadOnlyList<string> diagnostics,
        string? provider,
        string? model,
        string? requestId,
        WorkflowEvaluationResult evaluation,
        string? retryStep,
        int retriesUsed,
        int maxRetries,
        IReadOnlyList<string> resetSteps,
        bool retrying,
        WorkflowEvaluationFeedback? feedback,
        string? runError,
        IReadOnlyList<CronusFlow.Core.Diagnostics.ErrorOccurrence>? occurrences = null)
    {
        ArgumentNullException.ThrowIfNull(evaluation);
        var now = Timestamp(DateTimeOffset.UtcNow);
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        FinishStepAttempt(
            connection,
            transaction,
            runId,
            stepId,
            attempt,
            WorkflowRunStatuses.Failed,
            outputs,
            diagnostics,
            provider,
            model,
            requestId,
            JsonSerializer.Serialize(evaluation, Json),
            now,
            occurrences);
        InsertEvent(
            connection,
            transaction,
            runId,
            "evaluation.failed",
            new
            {
                stepId,
                attempt,
                passed = evaluation.Passed,
                summary = evaluation.Summary,
                conditions = evaluation.Conditions,
                retryStep,
                retriesUsed,
                maxRetries,
                retrying,
                resetSteps = retrying ? resetSteps : Array.Empty<string>(),
            });
        long failedSequence = 0;
        string? failedError = null;
        if (retrying && retryStep is not null && feedback is not null)
        {
            StoreEvaluationRetry(
                connection,
                transaction,
                runId,
                stepId,
                evaluation.Summary,
                retryStep,
                resetSteps,
                feedback,
                attempt,
                now);
        }
        else
        {
            using (var update = connection.CreateCommand())
            {
                update.Transaction = transaction;
                update.CommandText = """
                    UPDATE runs SET status = $status, error = $error, updated_at = $now
                    WHERE run_id = $id;
                    """;
                update.Parameters.AddWithValue("$status", WorkflowRunStatuses.Failed);
                update.Parameters.AddWithValue("$error", (object?)runError ?? evaluation.Summary);
                update.Parameters.AddWithValue("$now", now);
                update.Parameters.AddWithValue("$id", runId);
                update.ExecuteNonQuery();
            }

            failedError = runError ?? evaluation.Summary;
            failedSequence = InsertEvent(
                connection,
                transaction,
                runId,
                "run.failed",
                new { diagnostics, invalidInput = false });
        }

        var failedScope = failedSequence > 0
            ? ReadRunScope(connection, transaction, runId)
            : (null, null);
        transaction.Commit();
        if (failedSequence > 0)
        {
            NotifyCommitted(new WorkflowRunLifecycleNotification(
                runId,
                failedScope.Item1,
                failedScope.Item2,
                WorkflowRunStatuses.Failed,
                failedError,
                failedSequence,
                "run.failed",
                JsonSerializer.Serialize(new { diagnostics, invalidInput = false }, Json),
                DateTimeOffset.UtcNow));
        }
    }

    /// <summary>The number of automatic evaluation retries already performed for one step.</summary>
    public int GetEvaluationRetryCount(string runId, string stepId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT payload_json FROM run_events
            WHERE run_id = $id AND type = 'evaluation.failed'
            ORDER BY sequence;
            """;
        command.Parameters.AddWithValue("$id", runId);
        using var reader = command.ExecuteReader();
        var count = 0;
        while (reader.Read())
        {
            try
            {
                using var payload = JsonDocument.Parse(reader.GetString(0));
                var root = payload.RootElement;
                if (root.TryGetProperty("stepId", out var eventStepId)
                    && string.Equals(
                        eventStepId.GetString(),
                        stepId,
                        StringComparison.Ordinal)
                    && root.TryGetProperty("retrying", out var retrying)
                    && retrying.ValueKind == JsonValueKind.True)
                {
                    count++;
                }
            }
            catch (JsonException)
            {
            }
        }

        return count;
    }

    /// <summary>The pending evaluation feedback for one step, or null.</summary>
    public WorkflowEvaluationFeedback? GetFeedback(string runId, string stepId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT feedback_json FROM run_feedback
            WHERE run_id = $id AND step_id = $step;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        var json = command.ExecuteScalar() as string;
        if (string.IsNullOrWhiteSpace(json))
        {
            return null;
        }

        try
        {
            return JsonSerializer.Deserialize<WorkflowEvaluationFeedback>(json, Json);
        }
        catch (JsonException)
        {
            return null;
        }
    }

    private static int? SupersedeLatestRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string stepId,
        string reason)
    {
        int? attempt = null;
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = """
                SELECT MAX(attempt) FROM run_steps
                WHERE run_id = $id AND step_id = $step;
                """;
            select.Parameters.AddWithValue("$id", runId);
            select.Parameters.AddWithValue("$step", stepId);
            var value = select.ExecuteScalar();
            if (value is null || value is DBNull)
            {
                return null;
            }

            attempt = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        using var update = connection.CreateCommand();
        update.Transaction = transaction;
        update.CommandText = """
            UPDATE run_steps SET status = $status, diagnostics_json = $diagnostics
            WHERE run_id = $id AND step_id = $step AND attempt = $attempt;
            """;
        update.Parameters.AddWithValue("$status", WorkflowRunStatuses.Superseded);
        update.Parameters.AddWithValue(
            "$diagnostics",
            JsonSerializer.Serialize(new[] { reason }, Json));
        update.Parameters.AddWithValue("$id", runId);
        update.Parameters.AddWithValue("$step", stepId);
        update.Parameters.AddWithValue("$attempt", attempt.Value);
        return update.ExecuteNonQuery() == 0 ? null : attempt;
    }

    private static void ReopenApprovalIfPresent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string stepId,
        string note)
    {
        int? highest = null;
        using (var select = connection.CreateCommand())
        {
            select.Transaction = transaction;
            select.CommandText = """
                SELECT MAX(round) FROM approvals
                WHERE run_id = $id AND step_id = $step;
                """;
            select.Parameters.AddWithValue("$id", runId);
            select.Parameters.AddWithValue("$step", stepId);
            var value = select.ExecuteScalar();
            if (value is null || value is DBNull)
            {
                return;
            }

            highest = Convert.ToInt32(value, CultureInfo.InvariantCulture);
        }

        var round = highest.Value + 1;
        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT OR IGNORE INTO approvals (
                run_id, step_id, round, decision, actor, note, decided_at)
            VALUES ($id, $step, $round, $decision, $actor, $note, $now);
            """;
        insert.Parameters.AddWithValue("$id", runId);
        insert.Parameters.AddWithValue("$step", stepId);
        insert.Parameters.AddWithValue("$round", round);
        insert.Parameters.AddWithValue("$decision", "changes_requested");
        insert.Parameters.AddWithValue("$actor", "system");
        insert.Parameters.AddWithValue("$note", note);
        insert.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
        if (insert.ExecuteNonQuery() == 0)
        {
            return;
        }

        InsertEvent(
            connection,
            transaction,
            runId,
            "approval.recorded",
            new
            {
                stepId,
                round,
                decision = "changes_requested",
                actor = "system",
            });
    }

    private void FinishStepAttempt(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string stepId,
        int attempt,
        string status,
        IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonNode?>? outputs,
        IReadOnlyList<string> diagnostics,
        string? provider,
        string? model,
        string? requestId,
        string? evaluationJson,
        string now,
        IReadOnlyList<CronusFlow.Core.Diagnostics.ErrorOccurrence>? occurrences)
    {
        UpdateStepRow(
            connection,
            transaction,
            runId,
            stepId,
            attempt,
            status,
            outputs,
            diagnostics,
            provider,
            model,
            requestId,
            evaluationJson,
            now);
        InsertEvent(
            connection,
            transaction,
            runId,
            status == WorkflowRunStatuses.Succeeded ? "step.succeeded" : "step.finished",
            new { stepId, attempt, status, diagnostics });
        TryInsertOccurrencesInSavepoint(
            connection,
            transaction,
            occurrences,
            runId,
            stepId,
            attempt);
    }

    private static void StoreEvaluationRetry(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string stepId,
        string evaluationSummary,
        string retryStep,
        IReadOnlyList<string> resetSteps,
        WorkflowEvaluationFeedback feedback,
        int attempt,
        string now)
    {
        var reason = $"Evaluation step '{stepId}' failed: {evaluationSummary}";
        foreach (var resetStep in resetSteps)
        {
            if (string.Equals(resetStep, stepId, StringComparison.Ordinal))
            {
                continue;
            }

            var resetAttempt = SupersedeLatestRow(
                connection,
                transaction,
                runId,
                resetStep,
                reason);
            if (resetAttempt is null)
            {
                continue;
            }

            InsertEvent(
                connection,
                transaction,
                runId,
                "step.superseded",
                new
                {
                    stepId = resetStep,
                    attempt = resetAttempt.Value,
                    diagnostics = new[] { reason },
                });
            ReopenApprovalIfPresent(
                connection,
                transaction,
                runId,
                resetStep,
                $"Re-opened by evaluation retry on step '{stepId}'.");
        }

        using var insert = connection.CreateCommand();
        insert.Transaction = transaction;
        insert.CommandText = """
            INSERT INTO run_feedback (
                run_id, step_id, evaluation_step_id, evaluation_attempt,
                feedback_json, created_at)
            VALUES ($run, $step, $evaluation, $attempt, $feedback, $now)
            ON CONFLICT(run_id, step_id) DO UPDATE SET
                evaluation_step_id = excluded.evaluation_step_id,
                evaluation_attempt = excluded.evaluation_attempt,
                feedback_json = excluded.feedback_json,
                created_at = excluded.created_at;
            """;
        insert.Parameters.AddWithValue("$run", runId);
        insert.Parameters.AddWithValue("$step", retryStep);
        insert.Parameters.AddWithValue("$evaluation", stepId);
        insert.Parameters.AddWithValue("$attempt", attempt);
        insert.Parameters.AddWithValue("$feedback", JsonSerializer.Serialize(feedback, Json));
        insert.Parameters.AddWithValue("$now", now);
        insert.ExecuteNonQuery();
    }

    private static void InsertEvaluationCompletedEvent(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string stepId,
        int attempt,
        WorkflowEvaluationResult evaluation)
    {
        InsertEvent(
            connection,
            transaction,
            runId,
            "evaluation.completed",
            new
            {
                stepId,
                attempt,
                passed = evaluation.Passed,
                summary = evaluation.Summary,
                conditions = evaluation.Conditions,
            });
    }

    private static void ClearFeedbackRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string stepId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            DELETE FROM run_feedback WHERE run_id = $id AND step_id = $step;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        command.ExecuteNonQuery();
    }

    private static void UpdateStepRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId,
        string stepId,
        int attempt,
        string status,
        IReadOnlyDictionary<string, System.Text.Json.Nodes.JsonNode?>? outputs,
        IReadOnlyList<string> diagnostics,
        string? provider,
        string? model,
        string? requestId,
        string? evaluationJson,
        string now)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            UPDATE run_steps SET status = $status, outputs_json = $outputs,
                diagnostics_json = $diagnostics, evaluation_json = $evaluation,
                provider = $provider, model = $model, request_id = $request,
                finished_at = $now
            WHERE run_id = $id AND step_id = $step AND attempt = $attempt;
            """;
        command.Parameters.AddWithValue("$status", status);
        command.Parameters.AddWithValue(
            "$outputs",
            outputs is null ? DBNull.Value : JsonSerializer.Serialize(outputs, Json));
        command.Parameters.AddWithValue(
            "$diagnostics",
            diagnostics.Count == 0 ? DBNull.Value : JsonSerializer.Serialize(diagnostics, Json));
        command.Parameters.AddWithValue("$evaluation", (object?)evaluationJson ?? DBNull.Value);
        command.Parameters.AddWithValue("$provider", (object?)provider ?? DBNull.Value);
        command.Parameters.AddWithValue("$model", (object?)model ?? DBNull.Value);
        command.Parameters.AddWithValue("$request", (object?)requestId ?? DBNull.Value);
        command.Parameters.AddWithValue("$now", now);
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        command.Parameters.AddWithValue("$attempt", attempt);
        command.ExecuteNonQuery();
    }

    /// <summary>The latest attempt at one step, or null.</summary>
    public WorkflowRunStepRecord? GetStep(string runId, string stepId)
    {
        return GetSteps(runId).LastOrDefault(step => string.Equals(step.StepId, stepId, StringComparison.Ordinal));
    }

    /// <summary>Every step attempt in start order, including old attempts.</summary>
    public IReadOnlyList<WorkflowRunStepRecord> GetStepAttempts(string runId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT run_id, step_id, attempt, status, outputs_json, diagnostics_json,
                   provider, model, request_id, started_at, finished_at, evaluation_json,
                   service_kind, connection_id, operation
            FROM run_steps WHERE run_id = $id
            ORDER BY COALESCE(started_at, finished_at), step_id, attempt;
            """;
        command.Parameters.AddWithValue("$id", runId);
        using var reader = command.ExecuteReader();
        var steps = new List<WorkflowRunStepRecord>();
        while (reader.Read())
        {
            steps.Add(ReadStep(reader));
        }

        return steps;
    }

    /// <summary>The latest attempt at every step, in start order.</summary>
    public IReadOnlyList<WorkflowRunStepRecord> GetSteps(string runId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT s.run_id, s.step_id, s.attempt, s.status, s.outputs_json,
                   s.diagnostics_json, s.provider, s.model, s.request_id,
                   s.started_at, s.finished_at, s.evaluation_json,
                   s.service_kind, s.connection_id, s.operation
            FROM run_steps s
            JOIN (
                SELECT step_id, MAX(attempt) AS attempt FROM run_steps
                WHERE run_id = $id GROUP BY step_id
            ) latest ON latest.step_id = s.step_id AND latest.attempt = s.attempt
            WHERE s.run_id = $id
            ORDER BY COALESCE(s.started_at, s.finished_at), s.step_id, s.attempt;
            """;
        command.Parameters.AddWithValue("$id", runId);
        using var reader = command.ExecuteReader();
        var steps = new List<WorkflowRunStepRecord>();
        while (reader.Read())
        {
            steps.Add(ReadStep(reader));
        }

        return steps;
    }

    private static WorkflowRunStepRecord ReadStep(SqliteDataReader reader) => new(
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
        reader.IsDBNull(10) ? null : ParseTimestamp(reader.GetString(10)),
        reader.IsDBNull(11) ? null : reader.GetString(11),
        reader.FieldCount > 12 && !reader.IsDBNull(12) ? reader.GetString(12) : null,
        reader.FieldCount > 13 && !reader.IsDBNull(13) ? reader.GetString(13) : null,
        reader.FieldCount > 14 && !reader.IsDBNull(14) ? reader.GetString(14) : null);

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
        var now = Timestamp(DateTimeOffset.UtcNow);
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
            command.Parameters.AddWithValue("$now", now);
            if (command.ExecuteNonQuery() == 0)
            {
                transaction.Rollback();
                return false;
            }
        }

        using (var close = connection.CreateCommand())
        {
            close.Transaction = transaction;
            close.CommandText = """
                UPDATE approval_rounds SET closed_at = $now
                WHERE run_id = $id AND step_id = $step AND round = $round
                  AND closed_at IS NULL;
                """;
            close.Parameters.AddWithValue("$id", runId);
            close.Parameters.AddWithValue("$step", stepId);
            close.Parameters.AddWithValue("$round", round);
            close.Parameters.AddWithValue("$now", now);
            close.ExecuteNonQuery();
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
        using         var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.run_id, a.step_id, a.decision, a.actor, a.note,
                   a.decided_at, a.round, r.approval_round_id, r.opened_at,
                   r.due_at, r.time_zone
            FROM approvals a
            LEFT JOIN approval_rounds r
              ON r.run_id = a.run_id AND r.step_id = a.step_id
             AND r.round = a.round
            WHERE a.run_id = $id ORDER BY a.decided_at, a.round;
            """;
        command.Parameters.AddWithValue("$id", runId);
        using var reader = command.ExecuteReader();
        var approvals = new List<WorkflowApprovalRecord>();
        while (reader.Read())
        {
            approvals.Add(ReadApprovalRecord(reader));
        }

        return approvals;
    }

    /// <summary>The latest recorded decision for one step, or null.</summary>
    public WorkflowApprovalRecord? GetApproval(string runId, string stepId)
    {
        using var connection = Open();
        using         var command = connection.CreateCommand();
        command.CommandText = """
            SELECT a.run_id, a.step_id, a.decision, a.actor, a.note,
                   a.decided_at, a.round, r.approval_round_id, r.opened_at,
                   r.due_at, r.time_zone
            FROM approvals a
            LEFT JOIN approval_rounds r
              ON r.run_id = a.run_id AND r.step_id = a.step_id
             AND r.round = a.round
            WHERE a.run_id = $id AND a.step_id = $step
            ORDER BY a.round DESC LIMIT 1;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$step", stepId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadApprovalRecord(reader) : null;
    }

    /// <summary>
    /// Records one step-result artifact. A repeat for the same attempt is
    /// ignored. When the producing run has a project, the artifact also becomes
    /// one project-owned version in its family.
    /// </summary>
    public void AddArtifact(WorkflowArtifactRecord artifact)
    {
        ArgumentNullException.ThrowIfNull(artifact);

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        AddArtifactRow(connection, transaction, artifact);
        transaction.Commit();
    }

    private static void AddArtifactRow(
        SqliteConnection connection,
        SqliteTransaction transaction,
        WorkflowArtifactRecord artifact)
    {
        var (projectId, workflowId) = RunScope(connection, transaction, artifact.RunId);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO run_artifacts (
                    run_id, step_id, attempt, artifact_id, media_type, relative_path,
                    byte_length, source, created_at, project_id, slot)
                VALUES ($run, $step, $attempt, $artifact, $media, $path, $bytes,
                    $source, $now, $project, $slot);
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
            command.Parameters.AddWithValue("$project", (object?)projectId ?? DBNull.Value);
            command.Parameters.AddWithValue("$slot", artifact.Slot ?? string.Empty);
            command.ExecuteNonQuery();
        }

        if (projectId is not null && workflowId is not null)
        {
            AddProjectArtifactVersion(
                connection,
                transaction,
                projectId,
                workflowId,
                artifact);
        }
    }

    /// <summary>True when one step attempt already has an artifact row.</summary>
    public bool HasArtifact(string runId, string stepId, int attempt, string? slot = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = slot is null
            ? """
                SELECT COUNT(*) FROM run_artifacts
                WHERE run_id = $run AND step_id = $step AND attempt = $attempt;
                """
            : """
                SELECT COUNT(*) FROM run_artifacts
                WHERE run_id = $run AND step_id = $step AND attempt = $attempt
                  AND slot = $slot;
                """;
        command.Parameters.AddWithValue("$run", runId);
        command.Parameters.AddWithValue("$step", stepId);
        command.Parameters.AddWithValue("$attempt", attempt);
        if (slot is not null)
        {
            command.Parameters.AddWithValue("$slot", slot);
        }

        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture) > 0;
    }

    /// <summary>
    /// The family id of one step output. The package id scopes it, so two
    /// packages that both have an `outline` step do not share a family. A binary
    /// output adds its output slot, so one step can own several media families.
    /// </summary>
    public static string FamilyId(string workflowId, string stepId, string? slot = null) =>
        ArtifactSchema.FamilyId(workflowId, stepId, slot);

    private static void AddProjectArtifactVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string workflowId,
        WorkflowArtifactRecord artifact)
    {
        var artifactId = FamilyId(workflowId, artifact.StepId, artifact.Slot);
        var version = NextArtifactVersion(connection, transaction, projectId, artifactId);
        int inserted;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT OR IGNORE INTO project_artifacts (
                    project_id, artifact_id, version, artifact_type, status,
                    content_hash, run_id, step_id, attempt, created_at, slot,
                    producer_kind, media_type, byte_length, relative_path)
                VALUES ($project, $artifact, $version, $type, $status, $hash,
                    $run, $step, $attempt, $now, $slot,
                    'workflow_step', $media, $bytes, $path);
                """;
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$artifact", artifactId);
            command.Parameters.AddWithValue("$version", version);
            command.Parameters.AddWithValue("$type", StepArtifactType);
            command.Parameters.AddWithValue("$status", ArtifactStatus.Draft);
            command.Parameters.AddWithValue("$hash", artifact.ArtifactId);
            command.Parameters.AddWithValue("$run", artifact.RunId);
            command.Parameters.AddWithValue("$step", artifact.StepId);
            command.Parameters.AddWithValue("$attempt", artifact.Attempt);
            command.Parameters.AddWithValue("$now", Timestamp(artifact.CreatedAt));
            command.Parameters.AddWithValue("$slot", artifact.Slot ?? string.Empty);
            command.Parameters.AddWithValue("$media", artifact.MediaType);
            command.Parameters.AddWithValue("$bytes", artifact.ByteLength);
            command.Parameters.AddWithValue("$path", artifact.RelativePath);
            inserted = command.ExecuteNonQuery();
        }

        if (inserted > 0 && version > 1)
        {
            using var edge = connection.CreateCommand();
            edge.Transaction = transaction;
            edge.CommandText = """
                INSERT OR IGNORE INTO project_artifact_edges (
                    project_id, child_artifact_id, child_version,
                    parent_artifact_id, parent_version, role)
                VALUES ($project, $child, $childVersion, $parent, $parentVersion, $role);
                """;
            edge.Parameters.AddWithValue("$project", projectId);
            edge.Parameters.AddWithValue("$child", artifactId);
            edge.Parameters.AddWithValue("$childVersion", version);
            edge.Parameters.AddWithValue("$parent", artifactId);
            edge.Parameters.AddWithValue("$parentVersion", version - 1);
            edge.Parameters.AddWithValue("$role", ArtifactEdgeRole.Primary);
            edge.ExecuteNonQuery();
        }
    }

    /// <summary>One project artifact version with its producing run details.</summary>
    public ProjectArtifactRecord? GetProjectArtifact(
        string projectId,
        string artifactId,
        int version)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {ProjectArtifactSelect}
            WHERE a.project_id = $project AND a.artifact_id = $artifact
              AND a.version = $version
              AND {HiddenReportArtifactPredicate};
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ProjectArtifactRow.Read(reader) : null;
    }

    /// <summary>Project artifact versions, oldest family and version first.</summary>
    public IReadOnlyList<ProjectArtifactRecord> ListProjectArtifacts(
        string projectId,
        int limit = 200,
        int offset = 0)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {ProjectArtifactSelect}
            WHERE a.project_id = $project
              AND {HiddenReportArtifactPredicate}
            ORDER BY a.artifact_id, a.version
            LIMIT $limit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        command.Parameters.AddWithValue("$offset", Math.Max(offset, 0));
        using var reader = command.ExecuteReader();
        var artifacts = new List<ProjectArtifactRecord>();
        while (reader.Read())
        {
            artifacts.Add(ProjectArtifactRow.Read(reader));
        }

        return artifacts;
    }

    /// <summary>How many artifact version rows one project holds.</summary>
    public int CountProjectArtifacts(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            SELECT COUNT(*) FROM project_artifacts a
            WHERE a.project_id = $project
              AND {HiddenReportArtifactPredicate};
            """;
        command.Parameters.AddWithValue("$project", projectId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Recorded inputs of one project artifact version.</summary>
    public IReadOnlyList<ProjectArtifactEdgeRecord> ArtifactParents(
        string projectId,
        string artifactId,
        int version) =>
        ReadEdges(projectId, artifactId, version, parents: true);

    /// <summary>Recorded children of one project artifact version.</summary>
    public IReadOnlyList<ProjectArtifactEdgeRecord> ArtifactChildren(
        string projectId,
        string artifactId,
        int version) =>
        ReadEdges(projectId, artifactId, version, parents: false);

    private IReadOnlyList<ProjectArtifactEdgeRecord> ReadEdges(
        string projectId,
        string artifactId,
        int version,
        bool parents)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = parents
            ? """
                SELECT project_id, child_artifact_id, child_version,
                       parent_artifact_id, parent_version, role
                FROM project_artifact_edges
                WHERE project_id = $project AND child_artifact_id = $artifact
                  AND child_version = $version
                ORDER BY child_artifact_id, child_version, parent_artifact_id, parent_version;
                """
            : """
                SELECT project_id, child_artifact_id, child_version,
                       parent_artifact_id, parent_version, role
                FROM project_artifact_edges
                WHERE project_id = $project AND parent_artifact_id = $artifact
                  AND parent_version = $version
                ORDER BY child_artifact_id, child_version, parent_artifact_id, parent_version;
                """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        using var reader = command.ExecuteReader();
        var edges = new List<ProjectArtifactEdgeRecord>();
        while (reader.Read())
        {
            edges.Add(new(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetString(5)));
        }

        return edges;
    }

    /// <summary>
    /// Adds one lineage edge after checking the project graph rules: same
    /// project, present endpoints, no cycle and an older same-family parent.
    /// </summary>
    public void AddProjectArtifactEdge(
        string projectId,
        ArtifactRef child,
        ArtifactRef parent,
        string role)
    {
        var graphId = GraphProjectId(projectId);
        var graph = LoadProjectGraph(graphId, projectId);
        graph.AddEdge(ArtifactEdge.Create(graphId, child, parent, role));

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT OR IGNORE INTO project_artifact_edges (
                project_id, child_artifact_id, child_version,
                parent_artifact_id, parent_version, role)
            VALUES ($project, $child, $childVersion, $parent, $parentVersion, $role);
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$child", child.ArtifactId);
        command.Parameters.AddWithValue("$childVersion", child.Version);
        command.Parameters.AddWithValue("$parent", parent.ArtifactId);
        command.Parameters.AddWithValue("$parentVersion", parent.Version);
        command.Parameters.AddWithValue("$role", ArtifactEdgeRole.Validate(role));
        command.ExecuteNonQuery();
    }

    /// <summary>
    /// The graph validates project ids as slugs; stored project ids use an
    /// underscore. Map one to the other without changing the stored id.
    /// </summary>
    private static string GraphProjectId(string projectId) =>
        new string(projectId
            .ToLowerInvariant()
            .Select(character => char.IsAsciiLetterOrDigit(character) || character == '-'
                ? character
                : '-')
            .ToArray())
        .Trim('-');

    private ArtifactGraph LoadProjectGraph(string graphId, string projectId)
    {
        var graph = new ArtifactGraph(graphId);
        foreach (var artifact in ListAllProjectArtifacts(projectId))
        {
            graph.AddNode(ArtifactNode.Create(
                graphId,
                new ArtifactRef(artifact.ArtifactId, artifact.Version),
                artifact.ArtifactType,
                artifact.Status,
                artifact.CreatedAt,
                contentHash: artifact.ContentHash));
        }

        foreach (var edge in ListProjectEdges(projectId))
        {
            graph.AddEdge(ArtifactEdge.Create(
                graphId,
                new ArtifactRef(edge.ChildArtifactId, edge.ChildVersion),
                new ArtifactRef(edge.ParentArtifactId, edge.ParentVersion),
                edge.Role));
        }

        return graph;
    }

    private IReadOnlyList<ProjectArtifactRecord> ListAllProjectArtifacts(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {ProjectArtifactSelect}
            WHERE a.project_id = $project
              AND {HiddenReportArtifactPredicate}
            ORDER BY a.artifact_id, a.version;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        var artifacts = new List<ProjectArtifactRecord>();
        while (reader.Read())
        {
            artifacts.Add(ProjectArtifactRow.Read(reader));
        }

        return artifacts;
    }

    private IReadOnlyList<ProjectArtifactEdgeRecord> ListProjectEdges(string projectId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT project_id, child_artifact_id, child_version,
                   parent_artifact_id, parent_version, role
            FROM project_artifact_edges WHERE project_id = $project
            ORDER BY child_artifact_id, child_version, parent_artifact_id, parent_version;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        var edges = new List<ProjectArtifactEdgeRecord>();
        while (reader.Read())
        {
            edges.Add(new(
                reader.GetString(0),
                reader.GetString(1),
                reader.GetInt32(2),
                reader.GetString(3),
                reader.GetInt32(4),
                reader.GetString(5)));
        }

        return edges;
    }

    private const string StepArtifactType = "step-output";

    private const string ProjectArtifactSelect = """
        SELECT a.project_id, a.artifact_id, a.version, a.artifact_type, a.status,
               a.content_hash, a.run_id, a.step_id, a.attempt,
               a.created_at,
               COALESCE(r.media_type, a.media_type),
               COALESCE(r.byte_length, a.byte_length),
               COALESCE(r.relative_path, a.relative_path),
               a.organization_id, a.producer_kind, a.report_generation_id,
               a.file_name
        FROM project_artifacts a
        LEFT JOIN run_artifacts r
          ON r.run_id = a.run_id AND r.step_id = a.step_id
         AND r.attempt = a.attempt AND r.slot = a.slot
        """;

    private static (string? ProjectId, string? WorkflowId) RunScope(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string runId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = "SELECT project_id, workflow_id FROM runs WHERE run_id = $id;";
        command.Parameters.AddWithValue("$id", runId);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? (
                reader.IsDBNull(0) ? null : reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1))
            : (null, null);
    }

    private static int NextArtifactVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string projectId,
        string artifactId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COALESCE(MAX(version), 0) + 1 FROM project_artifacts
            WHERE project_id = $project AND artifact_id = $artifact;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Every step-result artifact of one run, oldest first.</summary>
    public IReadOnlyList<WorkflowArtifactRecord> ListArtifacts(string runId)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT run_id, step_id, attempt, artifact_id, media_type, relative_path,
                   byte_length, source, created_at, slot
            FROM run_artifacts WHERE run_id = $run
            ORDER BY created_at, step_id, attempt, slot;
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
                ParseTimestamp(reader.GetString(8)),
                reader.GetString(9)));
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
        reader.FieldCount > 12 && !reader.IsDBNull(12) ? reader.GetString(12) : null,
        reader.FieldCount > 13 && !reader.IsDBNull(13) ? reader.GetString(13) : null,
        reader.FieldCount > 14 && !reader.IsDBNull(14) ? reader.GetString(14) : null,
        reader.FieldCount > 15 && !reader.IsDBNull(15) ? reader.GetString(15) : null,
        reader.FieldCount > 16 && !reader.IsDBNull(16) ? reader.GetString(16) : null,
        reader.FieldCount > 17 && !reader.IsDBNull(17) ? reader.GetString(17) : null,
        reader.FieldCount > 18 && !reader.IsDBNull(18) ? reader.GetString(18) : null,
        reader.FieldCount > 19 && !reader.IsDBNull(19) ? reader.GetString(19) : null,
        reader.FieldCount > 20 && !reader.IsDBNull(20) ? reader.GetInt32(20) : null,
        reader.FieldCount > 21 && !reader.IsDBNull(21) ? reader.GetString(21) : null,
        reader.FieldCount > 22 && !reader.IsDBNull(22) ? reader.GetString(22) : null,
        reader.FieldCount > 23 && !reader.IsDBNull(23) ? reader.GetString(23) : null);

    protected virtual SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        using var pragma = connection.CreateCommand();
        pragma.CommandText = "PRAGMA busy_timeout = 5000;";
        pragma.ExecuteNonQuery();
        return connection;
    }

    private static long InsertEvent(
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
                $type, $payload, $now)
            RETURNING sequence;
            """;
        command.Parameters.AddWithValue("$id", runId);
        command.Parameters.AddWithValue("$type", type);
        command.Parameters.AddWithValue("$payload", JsonSerializer.Serialize(payload, Json));
        command.Parameters.AddWithValue("$now", Timestamp(DateTimeOffset.UtcNow));
        var value = command.ExecuteScalar();
        return Convert.ToInt64(value, CultureInfo.InvariantCulture);
    }

    /// <summary>Artifact versions that match an id and version, optionally in one project.</summary>
    public IReadOnlyList<ProjectArtifactRecord> FindArtifacts(
        string artifactId,
        int version,
        string? projectId = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {ProjectArtifactSelect}
            WHERE a.artifact_id = $artifact AND a.version = $version
              AND a.project_id IS NOT NULL
              AND {HiddenReportArtifactPredicate}
              AND ($project IS NULL OR a.project_id = $project)
            ORDER BY a.project_id
            LIMIT 2;
            """;
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$project", (object?)projectId ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        var artifacts = new List<ProjectArtifactRecord>();
        while (reader.Read())
        {
            artifacts.Add(ProjectArtifactRow.Read(reader));
        }

        return artifacts;
    }

    /// <summary>One decision for an artifact version, or null.</summary>
    public ArtifactDecisionRecord? GetArtifactDecision(
        string projectId,
        string artifactId,
        int version)
    {
        using var connection = Open();
        return GetArtifactDecision(connection, null, projectId, artifactId, version);
    }

    private static ArtifactDecisionRecord? GetArtifactDecision(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string projectId,
        string artifactId,
        int version)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT decision, comment, actor, decided_at FROM artifact_decisions
            WHERE project_id = $project AND artifact_id = $artifact
              AND version = $version;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read()
            ? new ArtifactDecisionRecord(
                projectId,
                artifactId,
                version,
                reader.GetString(0),
                reader.IsDBNull(1) ? null : reader.GetString(1),
                reader.GetString(2),
                ParseTimestamp(reader.GetString(3)))
            : null;
    }

    /// <summary>
    /// Stores one decision per artifact version. A repeated decision returns
    /// the stored record; a different decision reports a conflict and writes
    /// nothing.
    /// </summary>
    public (ArtifactDecisionRecord Record, bool Conflict) RecordArtifactDecision(
        string projectId,
        string artifactId,
        int version,
        string decision,
        string? comment,
        string actor)
    {
        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        var existing = GetArtifactDecision(
            connection,
            transaction,
            projectId,
            artifactId,
            version);
        if (existing is not null)
        {
            transaction.Rollback();
            return (
                existing,
                !string.Equals(existing.Decision, decision, StringComparison.Ordinal));
        }

        var now = DateTimeOffset.UtcNow;
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO artifact_decisions (
                    project_id, artifact_id, version, decision, comment, actor, decided_at)
                VALUES ($project, $artifact, $version, $decision, $comment, $actor, $now);
                """;
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$artifact", artifactId);
            command.Parameters.AddWithValue("$version", version);
            command.Parameters.AddWithValue("$decision", decision);
            command.Parameters.AddWithValue("$comment", (object?)comment ?? DBNull.Value);
            command.Parameters.AddWithValue("$actor", actor);
            command.Parameters.AddWithValue("$now", Timestamp(now));
            try
            {
                command.ExecuteNonQuery();
            }
            catch (SqliteException)
            {
                // Another request inserted first. Report its decision instead of
                // failing with a 500; a different decision is a conflict.
                transaction.Rollback();
                var winner = GetArtifactDecision(
                    connection,
                    null,
                    projectId,
                    artifactId,
                    version);
                if (winner is null)
                {
                    throw;
                }

                return (
                    winner,
                    !string.Equals(winner.Decision, decision, StringComparison.Ordinal));
            }
        }

        if (string.Equals(decision, "approved", StringComparison.Ordinal))
        {
            ActivateApprovedVersion(connection, transaction, projectId, artifactId, version);
        }

        transaction.Commit();
        return (new ArtifactDecisionRecord(
            projectId,
            artifactId,
            version,
            decision,
            comment,
            actor,
            now), false);
    }

    /// <summary>Stores one human rating for an artifact version.</summary>
    public ArtifactRatingRecord AddArtifactRating(
        string projectId,
        string artifactId,
        int version,
        int score,
        string? note,
        string actor)
    {
        var now = DateTimeOffset.UtcNow;
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO artifact_ratings (
                project_id, artifact_id, version, score, note, actor, created_at)
            VALUES ($project, $artifact, $version, $score, $note, $actor, $now)
            RETURNING rating_id;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$score", score);
        command.Parameters.AddWithValue("$note", (object?)note ?? DBNull.Value);
        command.Parameters.AddWithValue("$actor", actor);
        command.Parameters.AddWithValue("$now", Timestamp(now));
        var id = Convert.ToInt64(command.ExecuteScalar(), CultureInfo.InvariantCulture);
        return new ArtifactRatingRecord(id, score, note, actor, now);
    }

    /// <summary>Ratings for one artifact version, oldest first.</summary>
    public IReadOnlyList<ArtifactRatingRecord> ListArtifactRatings(
        string projectId,
        string artifactId,
        int version)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT rating_id, score, note, actor, created_at FROM artifact_ratings
            WHERE project_id = $project AND artifact_id = $artifact
              AND version = $version
            ORDER BY rating_id;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        using var reader = command.ExecuteReader();
        var ratings = new List<ArtifactRatingRecord>();
        while (reader.Read())
        {
            ratings.Add(new ArtifactRatingRecord(
                reader.GetInt64(0),
                reader.GetInt32(1),
                reader.IsDBNull(2) ? null : reader.GetString(2),
                reader.GetString(3),
                ParseTimestamp(reader.GetString(4))));
        }

        return ratings;
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
