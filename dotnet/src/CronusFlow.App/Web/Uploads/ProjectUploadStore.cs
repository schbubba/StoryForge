using System.Globalization;
using Microsoft.Data.Sqlite;

namespace CronusFlow.App.Web.Uploads;

/// <summary>One stored upload of a project.</summary>
public sealed record ProjectUploadRecord(
    string ProjectId,
    string ArtifactId,
    string FileName,
    string MediaType,
    long ByteLength,
    string RelativePath,
    DateTimeOffset CreatedAt);

/// <summary>
/// The uploads of a project, kept in the run database. An upload has no run and
/// no step, so it cannot be a project artifact row; this table is its record.
/// </summary>
public sealed class ProjectUploadStore
{
    private readonly string _databasePath;
    private readonly IHostedUploadContentBackend? _hostedContent;

    public ProjectUploadStore(string databasePath, IHostedUploadContentBackend? hostedContent = null)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        _databasePath = Path.GetFullPath(databasePath);
        _hostedContent = hostedContent;
        Initialize();
    }

    /// <summary>True when content is kept in hosted object storage, not local files.</summary>
    public bool UsesHostedContent => _hostedContent is not null;

    /// <summary>The configured hosted content backend, when hosted mode is active.</summary>
    public IHostedUploadContentBackend? HostedContent => _hostedContent;

    /// <summary>Records one upload. A repeat of the same content updates its name.</summary>
    public void Add(ProjectUploadRecord upload)
    {
        ArgumentNullException.ThrowIfNull(upload);
        if (_hostedContent is not null
            && !HostedUploadObjectReference.TryParse(upload.RelativePath, out _))
        {
            throw new ArgumentException(
                "Hosted uploads require an opaque hosted-object reference, not a filesystem path.",
                nameof(upload));
        }

        if (_hostedContent is null
            && upload.RelativePath.StartsWith(HostedUploadObjectReference.Prefix, StringComparison.Ordinal)
            && !HostedUploadObjectReference.TryParse(upload.RelativePath, out _))
        {
            throw new ArgumentException(
                "The hosted upload object reference is not valid.",
                nameof(upload));
        }

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO project_uploads (
                project_id, artifact_id, file_name, media_type, byte_length,
                relative_path, created_at)
            VALUES ($project, $artifact, $name, $type, $length, $path, $created)
            ON CONFLICT (project_id, artifact_id) DO UPDATE SET
                file_name = excluded.file_name,
                media_type = excluded.media_type,
                byte_length = excluded.byte_length,
                relative_path = excluded.relative_path,
                created_at = excluded.created_at;
            """;
        command.Parameters.AddWithValue("$project", upload.ProjectId);
        command.Parameters.AddWithValue("$artifact", upload.ArtifactId);
        command.Parameters.AddWithValue("$name", upload.FileName);
        command.Parameters.AddWithValue("$type", upload.MediaType);
        command.Parameters.AddWithValue("$length", upload.ByteLength);
        command.Parameters.AddWithValue("$path", upload.RelativePath);
        command.Parameters.AddWithValue(
            "$created",
            upload.CreatedAt.ToUniversalTime().ToString("O", CultureInfo.InvariantCulture));
        command.ExecuteNonQuery();

        // The manifest is the project's own record; keep it current.
        Conductor.Projects.ProjectStorage.WriteManifest(_databasePath, upload.ProjectId);
    }

    /// <summary>
    /// The file of one upload on this host, or null when the path leaves the
    /// data directory or the upload is hosted in object storage. The stored
    /// local path is relative to the data directory.
    /// </summary>
    public static string? ResolvePath(string databasePath, ProjectUploadRecord upload)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(databasePath);
        ArgumentNullException.ThrowIfNull(upload);
        if (upload.RelativePath.StartsWith(HostedUploadObjectReference.Prefix, StringComparison.Ordinal))
        {
            return null;
        }

        var data = Path.GetDirectoryName(Path.GetFullPath(databasePath))!;
        var path = Path.GetFullPath(
            Path.Combine(
                data,
                upload.RelativePath
                    .Replace('\\', '/')
                    .Replace('/', Path.DirectorySeparatorChar)));
        return Conductor.Projects.ProjectStorage.IsUnderData(data, path) ? path : null;
    }

    /// <summary>Every upload of one project, oldest first.</summary>
    public IReadOnlyList<ProjectUploadRecord> List(string projectId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT project_id, artifact_id, file_name, media_type, byte_length,
                   relative_path, created_at
            FROM project_uploads
            WHERE project_id = $project
            ORDER BY created_at, artifact_id;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        using var reader = command.ExecuteReader();
        var uploads = new List<ProjectUploadRecord>();
        while (reader.Read())
        {
            uploads.Add(Read(reader));
        }

        return uploads;
    }

    /// <summary>One upload, or null when the project has no such id.</summary>
    public ProjectUploadRecord? Get(string projectId, string artifactId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);

        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT project_id, artifact_id, file_name, media_type, byte_length,
                   relative_path, created_at
            FROM project_uploads
            WHERE project_id = $project AND artifact_id = $artifact;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        using var reader = command.ExecuteReader();
        return reader.Read() ? Read(reader) : null;
    }

    private static ProjectUploadRecord Read(SqliteDataReader reader) => new(
        reader.GetString(0),
        reader.GetString(1),
        reader.GetString(2),
        reader.GetString(3),
        reader.GetInt64(4),
        reader.GetString(5),
        DateTimeOffset.Parse(
            reader.GetString(6),
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind));

    private void Initialize()
    {
        using var connection = Open();
        global::CronusFlow.Conductor.Projects.ProjectStorage.EnsureUploadSchema(connection);
    }

    private SqliteConnection Open()
    {
        var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder { DataSource = _databasePath }.ToString());
        connection.Open();
        return connection;
    }
}
