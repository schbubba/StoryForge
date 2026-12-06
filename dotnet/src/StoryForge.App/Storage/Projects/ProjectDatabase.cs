using System.Globalization;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Projects;

namespace StoryForge.App.Storage.Projects;

/// <summary>
/// One project's SQLite database. The database filename is fixed, and its
/// <c>PRAGMA user_version</c> is the authoritative schema version.
/// </summary>
public sealed class ProjectDatabase
{
    /// <summary>The only schema version this build understands.</summary>
    public const int CurrentSchemaVersion = 1;

    /// <summary>Fixed database filename inside a project directory.</summary>
    public const string FileName = "project.db";

    private const string CreateProjectsTableSql = """
        CREATE TABLE projects (
            id         TEXT PRIMARY KEY NOT NULL,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL
        ) STRICT;
        """;

    private readonly string _directory;

    public ProjectDatabase(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("A project directory is required.", nameof(directory));
        }

        _directory = Path.GetFullPath(directory);
    }

    /// <summary>Absolute directory that owns this database.</summary>
    public string Directory => _directory;

    /// <summary>Absolute database path.</summary>
    public string DatabasePath => Path.Combine(_directory, FileName);

    /// <summary>
    /// Opens the database and verifies or creates schema v1. Read-only opens
    /// never migrate and never write.
    /// </summary>
    public async Task<SqliteConnection> OpenAsync(
        bool create,
        bool readOnly,
        CancellationToken cancellationToken = default)
    {
        if (create && !readOnly)
        {
            System.IO.Directory.CreateDirectory(_directory);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            // A project directory is moved into place and deleted as a unit; a
            // pooled handle would keep the database locked on Windows.
            Pooling = false,
            Mode = readOnly
                ? SqliteOpenMode.ReadOnly
                : create
                    ? SqliteOpenMode.ReadWriteCreate
                    : SqliteOpenMode.ReadWrite,
        };

        var connection = new SqliteConnection(builder.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ApplyPragmasAsync(connection, readOnly, cancellationToken).ConfigureAwait(false);
            await EnsureSchemaAsync(connection, create, cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch (SqliteException exception)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw new InvalidDataException(
                $"Cannot open project database '{DatabasePath}': {exception.Message}",
                exception);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Inserts the project row into an already-initialized database.</summary>
    public async Task InsertProjectAsync(
        SqliteConnection connection,
        Project project,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(project);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO projects (id, title, created_at)
            VALUES ($id, $title, $createdAt);
            """;
        command.Parameters.AddWithValue("$id", project.Id);
        command.Parameters.AddWithValue("$title", project.Title);
        command.Parameters.AddWithValue(
            "$createdAt",
            project.CreatedAt.ToString("O", CultureInfo.InvariantCulture));

        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            throw new InvalidDataException(
                $"Project '{project.Id}' already exists in '{DatabasePath}'.",
                exception);
        }
    }

    /// <summary>Reads the one project row, or throws when the database is unusable.</summary>
    public async Task<Project> ReadProjectAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, title, created_at FROM projects LIMIT 2;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' contains no project row.");
        }

        var createdAtText = reader.GetString(2);
        if (!DateTimeOffset.TryParse(
            createdAtText,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var createdAt))
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has an invalid created_at value "
                + $"'{createdAtText}'.");
        }

        var project = Project.Create(
            reader.GetString(0),
            reader.GetString(1),
            createdAt);

        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' contains more than one project row.");
        }

        return project;
    }

    private async Task EnsureSchemaAsync(
        SqliteConnection connection,
        bool create,
        CancellationToken cancellationToken)
    {
        var version = await ReadUserVersionAsync(connection, cancellationToken).ConfigureAwait(false);

        if (version == 0)
        {
            if (!create)
            {
                throw new InvalidDataException(
                    $"'{DatabasePath}' is not an initialized StoryForge project database.");
            }

            using var transaction = connection.BeginTransaction();
            await ExecuteAsync(
                    connection,
                    transaction,
                    CreateProjectsTableSql,
                    cancellationToken)
                .ConfigureAwait(false);
            await ExecuteAsync(
                    connection,
                    transaction,
                    $"PRAGMA user_version = {CurrentSchemaVersion};",
                    cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            version = CurrentSchemaVersion;
        }

        if (version > CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' uses schema {version}, but this "
                + $"StoryForge build supports schema {CurrentSchemaVersion}. Upgrade StoryForge.");
        }

        if (version < CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' uses schema {version}, which this "
                + "build cannot migrate. Restore a backup or use the matching StoryForge build.");
        }

        await VerifyProjectsTableAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    private async Task ApplyPragmasAsync(
        SqliteConnection connection,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, null, "PRAGMA foreign_keys = ON;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, null, "PRAGMA busy_timeout = 5000;", cancellationToken)
            .ConfigureAwait(false);

        if (readOnly)
        {
            await ExecuteAsync(connection, null, "PRAGMA query_only = ON;", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await ExecuteAsync(connection, null, "PRAGMA journal_mode = WAL;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, null, "PRAGMA synchronous = FULL;", cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task VerifyProjectsTableAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'table' AND name = 'projects';
            """;
        var count = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        if (count == 0)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has no projects table.");
        }
    }

    private static async Task<int> ReadUserVersionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
