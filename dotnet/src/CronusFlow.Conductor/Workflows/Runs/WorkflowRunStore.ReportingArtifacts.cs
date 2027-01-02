using System.Globalization;
using System.Security.Cryptography;
using Microsoft.Data.Sqlite;
using CronusFlow.Conductor.Projects;
using CronusFlow.Core.Artifacts;

namespace CronusFlow.Conductor.Workflows.Runs;

/// <summary>A generated artifact row linked to one report generation job.</summary>
public sealed record ReportGenerationArtifactRecord(
    string OrganizationId,
    string? ProjectId,
    string ArtifactId,
    int Version,
    string Status,
    string? ContentHash,
    string ReportGenerationId,
    string RelativePath,
    long ByteLength);

/// <summary>
/// Report-generated document versions in the shared artifact table. Project
/// documents have a project owner and the existing artifact review; organization
/// documents have an organization owner and never use project routes.
/// </summary>
public partial class WorkflowRunStore
{
    private const string OrganizationDocumentSelect = """
        SELECT a.organization_id, a.artifact_id, a.version, a.artifact_type, a.status,
               a.content_hash, a.producer_kind, a.report_generation_id,
               a.media_type, a.byte_length, a.relative_path, a.file_name, a.created_at
        FROM project_artifacts a
        WHERE a.organization_id = $org AND a.project_id IS NULL
        """;

    private const string HiddenReportArtifactPredicate =
        "NOT (a.producer_kind = 'report_generation' AND a.status = 'pending')";

    /// <summary>
    /// Appends one immutable project-scoped generated document version. It has
    /// no workflow run, step or attempt and stays reviewable through the
    /// existing artifact review tables. Caller authority is enforced by the
    /// host adapter; this writer only validates the explicit project owner.
    /// </summary>
    public ProjectArtifactRecord AddReportGenerationArtifact(
        string projectId,
        string artifactId,
        string reportGenerationId,
        string artifactType,
        string mediaType,
        string? fileName,
        byte[] bytes,
        DateTimeOffset createdAt,
        string status = ArtifactStatus.Draft)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        ArgumentNullException.ThrowIfNull(bytes);
        if (new ProjectStore(DatabasePath).Get(projectId) is null)
        {
            throw new ArgumentException("Project was not found.", nameof(projectId));
        }

        artifactId = ArtifactIds.Validate(artifactId, nameof(artifactId));
        reportGenerationId = ArtifactIds.Validate(
            reportGenerationId,
            nameof(reportGenerationId));
        artifactType = ArtifactTypeName.Validate(artifactType, nameof(artifactType));
        mediaType = ValidateMediaType(mediaType);
        status = ArtifactStatus.Validate(status, nameof(status));
        var (extension, storedFileName) = ValidateOutputFileName(mediaType, fileName);
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var project = new ProjectStore(DatabasePath).Get(projectId);
        var relativePath = WriteArtifactContent(
            project?.OrganizationId,
            projectId,
            digest,
            extension,
            bytes,
            mediaType);

        using var connection = Open();
        // Immediate transactions serialize version allocation across writers
        // so two generated documents cannot claim the same next version.
        using var transaction = connection.BeginTransaction(deferred: false);
        var version = NextArtifactVersion(connection, transaction, projectId, artifactId);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO project_artifacts (
                    project_id, organization_id, artifact_id, version, artifact_type,
                    status, content_hash, run_id, step_id, attempt, created_at, slot,
                    producer_kind, report_generation_id, media_type, byte_length,
                    relative_path, file_name)
                VALUES (
                    $project, NULL, $artifact, $version, $type, $status, $hash,
                    NULL, NULL, NULL, $now, '',
                    'report_generation', $generation, $media, $bytes, $path, $file);
                """;
            command.Parameters.AddWithValue("$project", projectId);
            command.Parameters.AddWithValue("$artifact", artifactId);
            command.Parameters.AddWithValue("$version", version);
            command.Parameters.AddWithValue("$type", artifactType);
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$hash", digest);
            command.Parameters.AddWithValue("$now", Timestamp(createdAt));
            command.Parameters.AddWithValue("$generation", reportGenerationId);
            command.Parameters.AddWithValue("$media", mediaType);
            command.Parameters.AddWithValue("$bytes", bytes.LongLength);
            command.Parameters.AddWithValue("$path", relativePath);
            command.Parameters.AddWithValue(
                "$file",
                string.IsNullOrEmpty(storedFileName) ? DBNull.Value : storedFileName);
            command.ExecuteNonQuery();
        }

        if (version > 1)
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

        transaction.Commit();
        return GetProjectArtifactIncludingPending(projectId, artifactId, version)
            ?? throw new InvalidOperationException("The generated document version was not stored.");
    }

    /// <summary>
    /// Appends one immutable organization-owned document version. The bytes
    /// stay under the organization document area and the row has no project
    /// owner and no workflow origin. Caller authority is enforced by the host
    /// adapter (R11); this writer only validates the explicit organization owner.
    /// </summary>
    public OrganizationDocumentRecord AddOrganizationDocumentVersion(
        string organizationId,
        string artifactId,
        string reportGenerationId,
        string artifactType,
        string mediaType,
        string? fileName,
        byte[] bytes,
        DateTimeOffset createdAt,
        string status = ArtifactStatus.Draft)
    {
        OrganizationStorage.ValidateOrganizationId(organizationId);
        ArgumentNullException.ThrowIfNull(bytes);
        artifactId = ArtifactIds.Validate(artifactId, nameof(artifactId));
        reportGenerationId = ArtifactIds.Validate(
            reportGenerationId,
            nameof(reportGenerationId));
        artifactType = ArtifactTypeName.Validate(artifactType, nameof(artifactType));
        mediaType = ValidateMediaType(mediaType);
        status = ArtifactStatus.Validate(status, nameof(status));
        var (extension, storedFileName) = ValidateOutputFileName(mediaType, fileName);
        var digest = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var dataFileName = digest + extension;
        var relativePath = OrganizationStorage.DocumentRelativePath(
            organizationId,
            dataFileName);
        var written = WriteOrganizationDocumentContent(
            organizationId,
            dataFileName,
            bytes,
            mediaType);
        var writtenKey = HostedArtifactReference.TryParse(written, out var hostedKey)
            ? hostedKey
            : written;
        if (!string.Equals(writtenKey, relativePath, StringComparison.Ordinal))
        {
            throw new InvalidOperationException("The organization document path changed.");
        }
        relativePath = written;

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        var version = NextOrganizationDocumentVersion(
            connection,
            transaction,
            organizationId,
            artifactId);
        using (var command = connection.CreateCommand())
        {
            command.Transaction = transaction;
            command.CommandText = """
                INSERT INTO project_artifacts (
                    project_id, organization_id, artifact_id, version, artifact_type,
                    status, content_hash, run_id, step_id, attempt, created_at, slot,
                    producer_kind, report_generation_id, media_type, byte_length,
                    relative_path, file_name)
                VALUES (
                    NULL, $org, $artifact, $version, $type, $status, $hash,
                    NULL, NULL, NULL, $now, '',
                    'report_generation', $generation, $media, $bytes, $path, $file);
                """;
            command.Parameters.AddWithValue("$org", organizationId);
            command.Parameters.AddWithValue("$artifact", artifactId);
            command.Parameters.AddWithValue("$version", version);
            command.Parameters.AddWithValue("$type", artifactType);
            command.Parameters.AddWithValue("$status", status);
            command.Parameters.AddWithValue("$hash", digest);
            command.Parameters.AddWithValue("$now", Timestamp(createdAt));
            command.Parameters.AddWithValue("$generation", reportGenerationId);
            command.Parameters.AddWithValue("$media", mediaType);
            command.Parameters.AddWithValue("$bytes", bytes.LongLength);
            command.Parameters.AddWithValue("$path", relativePath);
            command.Parameters.AddWithValue(
                "$file",
                string.IsNullOrEmpty(storedFileName) ? DBNull.Value : storedFileName);
            command.ExecuteNonQuery();
        }

        transaction.Commit();
        return GetOrganizationDocumentIncludingPending(organizationId, artifactId, version)
            ?? throw new InvalidOperationException(
                "The organization document version was not stored.");
    }

    /// <summary>One organization document version, or null outside its organization.</summary>
    public OrganizationDocumentRecord? GetOrganizationDocument(
        string organizationId,
        string artifactId,
        int version)
    {
        OrganizationStorage.ValidateOrganizationId(organizationId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {OrganizationDocumentSelect}
              AND a.artifact_id = $artifact AND a.version = $version
              AND {HiddenReportArtifactPredicate};
            """;
        command.Parameters.AddWithValue("$org", organizationId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? OrganizationDocumentRow.Read(reader) : null;
    }

    /// <summary>The stored bytes of one version, resolved inside the store only.</summary>
    public OrganizationDocumentContent? GetOrganizationDocumentContent(
        string organizationId,
        string artifactId,
        int version)
    {
        var document = GetOrganizationDocument(organizationId, artifactId, version);
        if (document is null)
        {
            return null;
        }

        if (HostedArtifactReference.TryParse(document.RelativePath, out _))
        {
            try
            {
                var hostedBytes = ReadHostedArtifactContent(
                    organizationId,
                    document.RelativePath);
                return hostedBytes is null
                    ? null
                    : new OrganizationDocumentContent(
                        hostedBytes,
                        document.MediaType,
                        DocumentFileName(document));
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                throw new OrganizationDocumentUnreadableException(
                    $"The stored content of organization document '{artifactId}@{version}' could not be read.",
                    exception);
            }
        }

        var data = Path.GetDirectoryName(DatabasePath)!;
        var path = Path.GetFullPath(
            Path.Combine(
                data,
                document.RelativePath
                    .Replace('\\', '/')
                    .Replace('/', Path.DirectorySeparatorChar)));
        if (!ProjectStorage.IsUnderData(data, path))
        {
            return null;
        }

        try
        {
            return new OrganizationDocumentContent(
                File.ReadAllBytes(path),
                document.MediaType,
                DocumentFileName(document));
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new OrganizationDocumentUnreadableException(
                $"The stored content of organization document '{artifactId}@{version}' could not be read.",
                exception);
        }
    }

    /// <summary>One page of organization document families, oldest family first.</summary>
    public IReadOnlyList<OrganizationDocumentFamilyRecord> ListOrganizationDocumentFamilies(
        string organizationId,
        int limit = 200,
        int offset = 0)
    {
        OrganizationStorage.ValidateOrganizationId(organizationId);
        using var connection = Open();
        var artifactIds = new List<string>();
        using (var families = connection.CreateCommand())
        {
            families.CommandText = """
                SELECT artifact_id FROM project_artifacts
                WHERE organization_id = $org AND project_id IS NULL
                GROUP BY artifact_id
                ORDER BY artifact_id
                LIMIT $limit OFFSET $offset;
                """;
            families.Parameters.AddWithValue("$org", organizationId);
            families.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
            families.Parameters.AddWithValue("$offset", Math.Max(offset, 0));
            using var reader = families.ExecuteReader();
            while (reader.Read())
            {
                artifactIds.Add(reader.GetString(0));
            }
        }

        var result = new List<OrganizationDocumentFamilyRecord>(artifactIds.Count);
        foreach (var artifactId in artifactIds)
        {
            using var versions = connection.CreateCommand();
            versions.CommandText = $"""
                {OrganizationDocumentSelect}
                  AND a.artifact_id = $artifact
                  AND {HiddenReportArtifactPredicate}
                ORDER BY a.version;
                """;
            versions.Parameters.AddWithValue("$org", organizationId);
            versions.Parameters.AddWithValue("$artifact", artifactId);
            using var reader = versions.ExecuteReader();
            var documents = new List<OrganizationDocumentRecord>();
            while (reader.Read())
            {
                documents.Add(OrganizationDocumentRow.Read(reader));
            }

            if (documents.Count > 0)
            {
                result.Add(new OrganizationDocumentFamilyRecord(
                    artifactId,
                    documents[0].ArtifactType,
                    documents));
            }
        }

        return result;
    }

    /// <summary>How many document families one organization holds.</summary>
    public int CountOrganizationDocumentFamilies(string organizationId)
    {
        OrganizationStorage.ValidateOrganizationId(organizationId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(DISTINCT artifact_id) FROM project_artifacts a
            WHERE a.organization_id = $org AND a.project_id IS NULL
              AND NOT (a.producer_kind = 'report_generation' AND a.status = 'pending');
            """;
        command.Parameters.AddWithValue("$org", organizationId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    /// <summary>Organization document versions, oldest family and version first.</summary>
    public IReadOnlyList<OrganizationDocumentRecord> ListOrganizationDocuments(
        string organizationId,
        int limit = 200,
        int offset = 0)
    {
        OrganizationStorage.ValidateOrganizationId(organizationId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {OrganizationDocumentSelect}
              AND {HiddenReportArtifactPredicate}
            ORDER BY a.artifact_id, a.version
            LIMIT $limit OFFSET $offset;
            """;
        command.Parameters.AddWithValue("$org", organizationId);
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        command.Parameters.AddWithValue("$offset", Math.Max(offset, 0));
        using var reader = command.ExecuteReader();
        var documents = new List<OrganizationDocumentRecord>();
        while (reader.Read())
        {
            documents.Add(OrganizationDocumentRow.Read(reader));
        }

        return documents;
    }

    /// <summary>How many document version rows one organization holds.</summary>
    public int CountOrganizationDocuments(string organizationId)
    {
        OrganizationStorage.ValidateOrganizationId(organizationId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM project_artifacts a
            WHERE a.organization_id = $org AND a.project_id IS NULL
              AND NOT (a.producer_kind = 'report_generation' AND a.status = 'pending');
            """;
        command.Parameters.AddWithValue("$org", organizationId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private static int NextOrganizationDocumentVersion(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string organizationId,
        string artifactId)
    {
        using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            SELECT COALESCE(MAX(version), 0) + 1 FROM project_artifacts
            WHERE organization_id = $org AND project_id IS NULL
              AND artifact_id = $artifact;
            """;
        command.Parameters.AddWithValue("$org", organizationId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        return Convert.ToInt32(command.ExecuteScalar(), CultureInfo.InvariantCulture);
    }

    private const string ReportGenerationArtifactSelect = """
        SELECT COALESCE(a.organization_id, p.organization_id),
               a.project_id, a.artifact_id, a.version, a.status, a.content_hash,
               a.report_generation_id, a.relative_path, a.byte_length
        FROM project_artifacts a
        LEFT JOIN projects p ON p.project_id = a.project_id
        WHERE a.producer_kind = 'report_generation'
        """;

    /// <summary>Finds the artifact staged or committed for one generation job.</summary>
    public ReportGenerationArtifactRecord? FindReportGenerationArtifact(
        string organizationId,
        string? projectId,
        string reportGenerationId)
    {
        RequireReportGenerationOwner(organizationId, projectId, reportGenerationId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {ReportGenerationArtifactSelect}
              AND a.report_generation_id = $generation
              AND (
                (a.project_id = $project AND $project IS NOT NULL)
                OR ($project IS NULL AND a.organization_id = $org AND a.project_id IS NULL)
              )
            ORDER BY a.version DESC
            LIMIT 1;
            """;
        command.Parameters.AddWithValue("$generation", reportGenerationId);
        command.Parameters.AddWithValue("$org", organizationId);
        command.Parameters.AddWithValue("$project", (object?)projectId ?? DBNull.Value);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ReadReportGenerationArtifact(reader) : null;
    }

    /// <summary>Commits one staged report artifact to the normal draft status.</summary>
    public ReportGenerationArtifactRecord? CommitReportGenerationArtifact(
        string organizationId,
        string? projectId,
        string reportGenerationId,
        string artifactId,
        int version)
    {
        RequireReportGenerationOwner(organizationId, projectId, reportGenerationId);
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            UPDATE project_artifacts
            SET status = 'draft'
            WHERE producer_kind = 'report_generation'
              AND report_generation_id = $generation
              AND artifact_id = $artifact
              AND version = $version
              AND status = 'pending'
              AND (
                (project_id = $project AND $project IS NOT NULL)
                OR ($project IS NULL AND organization_id = $org AND project_id IS NULL)
              );
            """;
        command.Parameters.AddWithValue("$generation", reportGenerationId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        command.Parameters.AddWithValue("$org", organizationId);
        command.Parameters.AddWithValue("$project", (object?)projectId ?? DBNull.Value);
        if (command.ExecuteNonQuery() == 0)
        {
            return null;
        }

        if (projectId is not null)
        {
            ProjectStorage.WriteManifest(DatabasePath, projectId);
        }

        return FindReportGenerationArtifact(organizationId, projectId, reportGenerationId);
    }

    /// <summary>Lists staged report artifacts that are hidden from normal reads.</summary>
    public IReadOnlyList<ReportGenerationArtifactRecord> ListPendingReportGenerationArtifacts(
        int limit = 200)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {ReportGenerationArtifactSelect}
              AND a.status = 'pending'
            ORDER BY a.created_at, a.artifact_id
            LIMIT $limit;
            """;
        command.Parameters.AddWithValue("$limit", Math.Clamp(limit, 1, 500));
        using var reader = command.ExecuteReader();
        var artifacts = new List<ReportGenerationArtifactRecord>();
        while (reader.Read())
        {
            artifacts.Add(ReadReportGenerationArtifact(reader));
        }

        return artifacts;
    }

    /// <summary>Removes one staged report artifact that was not committed.</summary>
    public bool RemoveReportGenerationArtifact(
        string organizationId,
        string? projectId,
        string reportGenerationId)
    {
        RequireReportGenerationOwner(organizationId, projectId, reportGenerationId);
        var existing = FindReportGenerationArtifact(organizationId, projectId, reportGenerationId);
        if (existing is null
            || !string.Equals(existing.Status, ArtifactStatus.Pending, StringComparison.Ordinal))
        {
            return false;
        }

        using var connection = Open();
        using var transaction = connection.BeginTransaction(deferred: false);
        if (existing.ProjectId is not null)
        {
            using var edges = connection.CreateCommand();
            edges.Transaction = transaction;
            edges.CommandText = """
                DELETE FROM project_artifact_edges
                WHERE project_id = $project
                  AND (
                    (child_artifact_id = $artifact AND child_version = $version)
                    OR (parent_artifact_id = $artifact AND parent_version = $version)
                  );
                """;
            edges.Parameters.AddWithValue("$project", existing.ProjectId);
            edges.Parameters.AddWithValue("$artifact", existing.ArtifactId);
            edges.Parameters.AddWithValue("$version", existing.Version);
            edges.ExecuteNonQuery();
        }

        using (var remove = connection.CreateCommand())
        {
            remove.Transaction = transaction;
            remove.CommandText = """
                DELETE FROM project_artifacts
                WHERE producer_kind = 'report_generation'
                  AND report_generation_id = $generation
                  AND artifact_id = $artifact
                  AND version = $version
                  AND status = 'pending'
                  AND (
                    (project_id = $project AND $project IS NOT NULL)
                    OR ($project IS NULL AND organization_id = $org AND project_id IS NULL)
                  );
                """;
            remove.Parameters.AddWithValue("$generation", reportGenerationId);
            remove.Parameters.AddWithValue("$artifact", existing.ArtifactId);
            remove.Parameters.AddWithValue("$version", existing.Version);
            remove.Parameters.AddWithValue("$org", organizationId);
            remove.Parameters.AddWithValue("$project", (object?)projectId ?? DBNull.Value);
            if (remove.ExecuteNonQuery() == 0)
            {
                transaction.Rollback();
                return false;
            }
        }

        using (var references = connection.CreateCommand())
        {
            references.Transaction = transaction;
            references.CommandText = """
                SELECT COUNT(*) FROM project_artifacts WHERE relative_path = $path;
                """;
            references.Parameters.AddWithValue("$path", existing.RelativePath);
            var remaining = Convert.ToInt64(
                references.ExecuteScalar(),
                CultureInfo.InvariantCulture);
            transaction.Commit();
            if (remaining == 0 && !string.IsNullOrWhiteSpace(existing.RelativePath))
            {
                TryDeleteArtifactFile(existing.RelativePath, existing.OrganizationId);
            }

            if (existing.ProjectId is not null)
            {
                ProjectStorage.WriteManifest(DatabasePath, existing.ProjectId);
            }
        }

        return true;
    }

    private ProjectArtifactRecord? GetProjectArtifactIncludingPending(
        string projectId,
        string artifactId,
        int version)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {ProjectArtifactSelect}
            WHERE a.project_id = $project AND a.artifact_id = $artifact
              AND a.version = $version;
            """;
        command.Parameters.AddWithValue("$project", projectId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? ProjectArtifactRow.Read(reader) : null;
    }

    private OrganizationDocumentRecord? GetOrganizationDocumentIncludingPending(
        string organizationId,
        string artifactId,
        int version)
    {
        using var connection = Open();
        using var command = connection.CreateCommand();
        command.CommandText = $"""
            {OrganizationDocumentSelect}
              AND a.artifact_id = $artifact AND a.version = $version;
            """;
        command.Parameters.AddWithValue("$org", organizationId);
        command.Parameters.AddWithValue("$artifact", artifactId);
        command.Parameters.AddWithValue("$version", version);
        using var reader = command.ExecuteReader();
        return reader.Read() ? OrganizationDocumentRow.Read(reader) : null;
    }

    private static ReportGenerationArtifactRecord ReadReportGenerationArtifact(
        SqliteDataReader reader) =>
        new(
            reader.IsDBNull(0) ? string.Empty : reader.GetString(0),
            reader.IsDBNull(1) ? null : reader.GetString(1),
            reader.GetString(2),
            reader.GetInt32(3),
            reader.GetString(4),
            reader.IsDBNull(5) ? null : reader.GetString(5),
            reader.GetString(6),
            reader.GetString(7),
            reader.GetInt64(8));

    private static void RequireReportGenerationOwner(
        string organizationId,
        string? projectId,
        string reportGenerationId)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            OrganizationStorage.ValidateOrganizationId(organizationId);
        }
        else
        {
            ArgumentException.ThrowIfNullOrWhiteSpace(projectId);
        }

        ArgumentException.ThrowIfNullOrWhiteSpace(reportGenerationId);
    }

    private void TryDeleteArtifactFile(string relativePath, string organizationId)
    {
        if (HostedArtifactReference.TryParse(relativePath, out var hostedKey))
        {
            try
            {
                _ = ArtifactContentBackend?.Delete(organizationId, hostedKey);
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
            }

            return;
        }

        var data = Path.GetDirectoryName(DatabasePath)!;
        var path = Path.GetFullPath(
            Path.Combine(
                data,
                relativePath.Replace('\\', '/').Replace('/', Path.DirectorySeparatorChar)));
        if (!ProjectStorage.IsUnderData(data, path))
        {
            return;
        }

        try
        {
            File.Delete(path);
        }
        catch (IOException)
        {
        }
        catch (UnauthorizedAccessException)
        {
        }
    }

    private static string DocumentFileName(OrganizationDocumentRecord document) =>
        string.IsNullOrWhiteSpace(document.FileName)
            ? Path.GetFileName(document.RelativePath.Replace('\\', '/'))
            : document.FileName;

    private static string ValidateMediaType(string mediaType)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(mediaType);
        var trimmed = mediaType.Trim();
        if (trimmed.Length > 200
            || trimmed.Any(character => char.IsControl(character) || character is '\r' or '\n'))
        {
            throw new ArgumentException("Media type is not valid.", nameof(mediaType));
        }

        return trimmed;
    }

    private static (string Extension, string FileName) ValidateOutputFileName(
        string mediaType,
        string? fileName)
    {
        var fallbackExtension = ArtifactFileWriter.ExtensionFor(mediaType);
        if (string.IsNullOrWhiteSpace(fileName))
        {
            return (fallbackExtension, string.Empty);
        }

        var trimmed = fileName.Trim();
        if (trimmed.Length > 200
            || trimmed != Path.GetFileName(trimmed)
            || trimmed is "." or ".."
            || trimmed.Any(character =>
                char.IsControl(character) || character is '/' or '\\'))
        {
            throw new ArgumentException("Document file name is not safe.", nameof(fileName));
        }

        var extension = Path.GetExtension(trimmed);
        if (string.IsNullOrEmpty(extension))
        {
            return (fallbackExtension, trimmed + fallbackExtension);
        }

        if (extension.Length > 16
            || extension.Any(character => char.IsControl(character) || character is '/' or '\\'))
        {
            throw new ArgumentException("Document file name is not safe.", nameof(fileName));
        }

        return (extension.ToLowerInvariant(), trimmed);
    }
}
