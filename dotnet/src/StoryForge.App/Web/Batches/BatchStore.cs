using System.Globalization;
using Microsoft.Data.Sqlite;

namespace StoryForge.App.Web.Batches;

/// <summary>One stored batch and the child runs it started.</summary>
internal sealed record BatchRecord(
    string BatchId,
    string ProjectId,
    string WorkflowId,
    string WorkflowVersion,
    DateTimeOffset CreatedAt,
    IReadOnlyList<string> RunIds);

/// <summary>
/// Stores batches and their child run ids in the run database. It owns only
/// its two tables; the run rows stay with the run store.
/// </summary>
internal sealed class BatchStore
{
    private readonly string _connectionString;

    public BatchStore(string databasePath)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _connectionString = new SqliteConnectionStringBuilder
        {
            DataSource = databasePath,
        }.ToString();
        Initialize();
    }

    /// <summary>Writes one batch and its children in one transaction.</summary>
    public void Create(BatchRecord batch)
    {
        ArgumentNullException.ThrowIfNull(batch);

        using var connection = Open();
        using var transaction = connection.BeginTransaction();
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO batches (
                    batch_id, project_id, workflow_id, workflow_version, created_at)
                VALUES ($id, $project, $workflow, $version, $created);
                """;
            command.Parameters.AddWithValue("$id", batch.BatchId);
            command.Parameters.AddWithValue("$project", batch.ProjectId);
            command.Parameters.AddWithValue("$workflow", batch.WorkflowId);
            command.Parameters.AddWithValue("$version", batch.WorkflowVersion);
            command.Parameters.AddWithValue("$created", Timestamp(batch.CreatedAt));
            command.ExecuteNonQuery();
        }

        for (var position = 0; position < batch.RunIds.Count; position++)
        {
            using var command = connection.CreateCommand();
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO batch_runs (batch_id, run_id, position)
                VALUES ($batch, $run, $position);
                """;
            command.Parameters.AddWithValue("$batch", batch.BatchId);
            command.Parameters.AddWithValue("$run", batch.RunIds[position]);
            command.Parameters.AddWithValue("$position", position);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
    }

    /// <summary>One batch, or null.</summary>
    public BatchRecord? Get(string batchId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(batchId);

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT batch_id, project_id, workflow_id, workflow_version, created_at
            FROM batches
            WHERE batch_id = $id;
            """;
        command.Parameters.AddWithValue("$id", batchId);
        BatchRecord? record = null;
        using (var reader = command.ExecuteReader())
        {
            if (reader.Read())
            {
                record = Read(reader);
            }
        }

        return record is null
            ? null
            : record with { RunIds = ReadRunIds(connection, record.BatchId) };
    }

    /// <summary>Every batch, newest first, optionally limited to one project.</summary>
    public IReadOnlyList<BatchRecord> List(string? projectId = null)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = projectId is null
            ? """
                SELECT batch_id, project_id, workflow_id, workflow_version, created_at
                FROM batches
                ORDER BY created_at DESC, batch_id DESC;
                """
            : """
                SELECT batch_id, project_id, workflow_id, workflow_version, created_at
                FROM batches
                WHERE project_id = $project
                ORDER BY created_at DESC, batch_id DESC;
                """;
        if (projectId is not null)
        {
            command.Parameters.AddWithValue("$project", projectId);
        }

        var rows = new List<BatchRecord>();
        using (var reader = command.ExecuteReader())
        {
            while (reader.Read())
            {
                rows.Add(Read(reader));
            }
        }

        return rows
            .Select(row => row with { RunIds = ReadRunIds(connection, row.BatchId) })
            .ToArray();
    }

    private void Initialize()
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE IF NOT EXISTS batches (
                batch_id TEXT PRIMARY KEY,
                project_id TEXT NOT NULL,
                workflow_id TEXT NOT NULL,
                workflow_version TEXT NOT NULL,
                created_at TEXT NOT NULL
            );
            CREATE TABLE IF NOT EXISTS batch_runs (
                batch_id TEXT NOT NULL,
                run_id TEXT NOT NULL,
                position INTEGER NOT NULL,
                PRIMARY KEY (batch_id, run_id)
            );
            """;
        command.ExecuteNonQuery();
    }

    private static BatchRecord Read(SqliteDataReader reader) =>
        new(
            reader.GetString(0),
            reader.GetString(1),
            reader.GetString(2),
            reader.GetString(3),
            ParseTimestamp(reader.GetString(4)),
            []);

    private static IReadOnlyList<string> ReadRunIds(
        SqliteConnection connection,
        string batchId)
    {
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT run_id FROM batch_runs
            WHERE batch_id = $id
            ORDER BY position;
            """;
        command.Parameters.AddWithValue("$id", batchId);
        using var reader = command.ExecuteReader();
        var runIds = new List<string>();
        while (reader.Read())
        {
            runIds.Add(reader.GetString(0));
        }

        return runIds;
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(_connectionString);
        connection.Open();
        return connection;
    }

    private static string Timestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture);

    private static DateTimeOffset ParseTimestamp(string value) =>
        DateTimeOffset.Parse(value, CultureInfo.InvariantCulture, DateTimeStyles.RoundtripKind);
}
