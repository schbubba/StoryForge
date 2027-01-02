using System.Collections.Concurrent;
using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Uploads;
using CronusFlow.App.Web.Artifacts;
using CronusFlow.App.Web.Projects;
using CronusFlow.Conductor.Workflows.Runs;
using CronusFlow.Identity;
using CronusFlow.Core.Artifacts;
using CronusFlow.Core.Projects;
using CronusFlow.Core.Users;

namespace CronusFlow.App.Web.Exports;

/// <summary>Raised when the review gate blocks an export.</summary>
public sealed class ExportBlockedException : Exception
{
    public ExportBlockedException(string message, IReadOnlyList<QaBlockerDto> blockers)
        : base(message)
    {
        Blockers = blockers;
    }

    public IReadOnlyList<QaBlockerDto> Blockers { get; }
}

/// <summary>
/// Renders the approved artifacts of one project into one Markdown file under
/// <c>data/exports</c>. No response carries an absolute path.
/// </summary>
public sealed class ExportService
{
    private const string MediaType = "text/markdown; charset=utf-8";
    private const string IdPrefix = "export-";

    private readonly IProjectStore _projects;
    private readonly ArtifactApi _artifacts;
    private readonly QaStore _qa;
    private readonly QaSummary _summary;
    private readonly ProjectUploadStore _uploads;
    private readonly ConcurrentDictionary<string, string> _exportProjects =
        new(StringComparer.Ordinal);
    private readonly string _directory;
    private readonly IArtifactContentBackend? _contentBackend;

    public ExportService(
        IProjectStore projects,
        ArtifactApi artifacts,
        QaStore qa,
        ProjectUploadStore uploads,
        string dataDirectory,
        IArtifactContentBackend? contentBackend = null)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(qa);
        ArgumentNullException.ThrowIfNull(uploads);
        ArgumentException.ThrowIfNullOrWhiteSpace(dataDirectory);

        _projects = projects;
        _artifacts = artifacts;
        _qa = qa;
        _summary = new QaSummary(qa);
        _uploads = uploads;
        _directory = Path.Combine(Path.GetFullPath(dataDirectory), "exports");
        _contentBackend = contentBackend;
    }

    /// <summary>
    /// Renders one export, or returns null for an unknown project. Throws
    /// <see cref="ExportBlockedException"/> when the review gate is open or the
    /// project has no approved artifact.
    /// </summary>
    public ExportDto? Create(string projectId)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectId);

        var project = _projects.Get(projectId);
        if (project is null)
        {
            return null;
        }

        var summary = _summary.Summarize(projectId);
        if (summary.Blockers.Count > 0)
        {
            var names = string.Join(
                ", ",
                summary.Blockers
                    .Take(3)
                    .Select(blocker => $"{blocker.ArtifactId} v{blocker.Version}"));
            var more = summary.Blockers.Count > 3
                ? $" and {summary.Blockers.Count - 3} more"
                : string.Empty;
            throw new ExportBlockedException(
                $"The review gate is open: {names}{more} not approved.",
                summary.Blockers);
        }

        var approved = _qa.ListLatestProjectArtifactsWithDecisions(projectId)
            .Where(pair =>
                pair.Artifact.ProducerKind == ArtifactProducerKinds.WorkflowStep
                && pair.Decision?.Decision == "approved")
            .OrderBy(pair => pair.Artifact.ArtifactId, StringComparer.Ordinal)
            .ToArray();
        if (approved.Length == 0)
        {
            throw new ExportBlockedException(
                "The project has no approved artifact to export.",
                []);
        }

        var createdAt = DateTimeOffset.UtcNow;
        var exportId = IdPrefix
            + createdAt.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture)
            + "-"
            + RandomNumberGenerator.GetHexString(8, lowercase: true);
        var text = Render(projectId, project.Name, approved);
        var bytes = new UTF8Encoding(encoderShouldEmitUTF8Identifier: false).GetBytes(text);
        if (_contentBackend is not null)
        {
            var organizationId = ResolveOrganization(project);
            _contentBackend.Put(
                organizationId,
                $"exports/{exportId}.md",
                bytes,
                MediaType);
            _contentBackend.Put(
                organizationId,
                $"exports/{exportId}.project.json",
                JsonSerializer.SerializeToUtf8Bytes(new { projectId }),
                "application/json");
            _exportProjects[exportId] = projectId;
            return new ExportDto(
                exportId,
                projectId,
                FileName(project.Name),
                MediaType,
                bytes.LongLength,
                createdAt,
                $"/api/exports/{exportId}");
        }

        Directory.CreateDirectory(_directory);
        HostPermissions.RestrictDirectory(_directory);
        var path = Path.Combine(_directory, exportId + ".md");
        File.WriteAllText(path, text, new UTF8Encoding(encoderShouldEmitUTF8Identifier: false));
        HostPermissions.RestrictFile(path);
        var metadataPath = Path.Combine(_directory, exportId + ".project.json");
        File.WriteAllText(metadataPath, JsonSerializer.Serialize(new { projectId }));
        HostPermissions.RestrictFile(metadataPath);
        _exportProjects[exportId] = projectId;

        return new ExportDto(
            exportId,
            projectId,
            FileName(project.Name),
            MediaType,
            new FileInfo(path).Length,
            createdAt,
            $"/api/exports/{exportId}");
    }

    /// <summary>The stored bytes of one export, or null when the id is unknown.</summary>
    public ExportFile? Get(
        string exportId,
        string? ownerUserId = null,
        bool allowAuthorizedProject = false)
    {
        if (!IsValidId(exportId))
        {
            return null;
        }

        if (_contentBackend is not null)
        {
            var hostedProjectId = ExportProjectId(exportId);
            if (hostedProjectId is null
                || (ownerUserId is not null
                    && !CanRead(exportId, ownerUserId, allowAuthorizedProject)))
            {
                return null;
            }

            var hostedProject = _projects.Get(hostedProjectId);
            if (hostedProject is null)
            {
                return null;
            }

            try
            {
                var hostedBytes = _contentBackend.Get(
                    ResolveOrganization(hostedProject),
                    $"exports/{exportId}.md");
                return hostedBytes is null
                    ? null
                    : new ExportFile(hostedBytes, MediaType, exportId + ".md");
            }
            catch (Exception exception) when (exception is IOException or UnauthorizedAccessException)
            {
                return null;
            }
        }

        var path = Path.Combine(_directory, exportId + ".md");
        if (!File.Exists(path))
        {
            return null;
        }

        if (ownerUserId is not null
            && !CanRead(exportId, ownerUserId, allowAuthorizedProject))
        {
            return null;
        }

        try
        {
            return new ExportFile(
                File.ReadAllBytes(path),
                MediaType,
                exportId + ".md");
        }
        catch (IOException)
        {
            return null;
        }
        catch (UnauthorizedAccessException)
        {
            return null;
        }
    }

    private bool CanRead(
        string exportId,
        string ownerUserId,
        bool allowAuthorizedProject)
    {
        var projectId = ExportProjectId(exportId);
        if (projectId is null)
        {
            // Exports from older builds have no sidecar. Only the implicit
            // local owner can open those, never another user.
            return string.Equals(ownerUserId, UserIds.LocalOwner, StringComparison.Ordinal);
        }

        return allowAuthorizedProject
            || ProjectAccess.FindOwned(_projects, projectId, ownerUserId) is not null;
    }

    internal string? ResolveProjectId(string exportId) => ExportProjectId(exportId);

    private string? ExportProjectId(string exportId)
    {
        if (_exportProjects.TryGetValue(exportId, out var cached))
        {
            return cached;
        }

        if (_contentBackend is not null)
        {
            var organizationId = TenantContextScope.Current?.OrganizationId;
            if (string.IsNullOrWhiteSpace(organizationId))
            {
                return null;
            }

            try
            {
                var metadataBytes = _contentBackend.Get(
                    organizationId,
                    $"exports/{exportId}.project.json");
                if (metadataBytes is null)
                {
                    return null;
                }

                using var hostedDocument = JsonDocument.Parse(metadataBytes);
                if (hostedDocument.RootElement.ValueKind == JsonValueKind.Object
                    && hostedDocument.RootElement.TryGetProperty("projectId", out var hostedValue)
                    && hostedValue.ValueKind == JsonValueKind.String
                    && hostedValue.GetString() is { Length: > 0 } hostedProjectId)
                {
                    _exportProjects[exportId] = hostedProjectId;
                    return hostedProjectId;
                }
            }
            catch (Exception exception) when (
                exception is IOException or UnauthorizedAccessException or JsonException)
            {
            }

            return null;
        }

        var metadataPath = Path.Combine(_directory, exportId + ".project.json");
        if (!File.Exists(metadataPath))
        {
            return null;
        }

        try
        {
            using var document = JsonDocument.Parse(File.ReadAllText(metadataPath));
            if (document.RootElement.ValueKind == JsonValueKind.Object
                && document.RootElement.TryGetProperty("projectId", out var value)
                && value.ValueKind == JsonValueKind.String
                && value.GetString() is { Length: > 0 } projectId)
            {
                _exportProjects[exportId] = projectId;
                return projectId;
            }
        }
        catch (IOException)
        {
        }
        catch (JsonException)
        {
        }

        return null;
    }

    private static string ResolveOrganization(ProjectRecord project)
    {
        if (!string.IsNullOrWhiteSpace(project.OrganizationId))
        {
            return project.OrganizationId;
        }

        var context = TenantContextScope.Current;
        if (context is not null && !string.IsNullOrWhiteSpace(context.OrganizationId))
        {
            return context.OrganizationId;
        }

        throw new InvalidOperationException(
            "Hosted project exports require an organization-scoped project.");
    }

    private string Render(
        string projectId,
        string projectName,
        IReadOnlyList<(ProjectArtifactRecord Artifact, ArtifactDecisionRecord? Decision)> approved)
    {
        var builder = new StringBuilder();
        builder.Append("# ").AppendLine(projectName);
        foreach (var (artifact, _) in approved)
        {
            builder.AppendLine();
            builder.Append("## ")
                .Append(artifact.ArtifactId)
                .Append(" (version ")
                .Append(artifact.Version)
                .AppendLine(")");
            builder.AppendLine();

            var content = _artifacts.Content(
                artifact.ProjectId,
                artifact.ArtifactId,
                artifact.Version);
            builder.AppendLine(content is null
                ? "_The stored content is missing._"
                : Text(content));
        }

        // An upload has no review decision, so it never blocks the export. It is
        // named here so a file the user supplied is not lost from the result.
        var uploads = _uploads.List(projectId);
        if (uploads.Count > 0)
        {
            builder.AppendLine();
            builder.AppendLine("## Uploaded files");
            foreach (var upload in uploads)
            {
                builder.AppendLine();
                builder.Append("### ").AppendLine(upload.FileName);
                builder.AppendLine();
                var content = _artifacts.Content(projectId, upload.ArtifactId, 1);
                builder.AppendLine(content is null
                    ? "_The stored file is missing._"
                    : Text(content));
            }
        }

        return builder.ToString();
    }

    private static string Text(ArtifactContent content)
    {
        var isText = content.MediaType.StartsWith("text/", StringComparison.OrdinalIgnoreCase)
            || content.MediaType.Contains("json", StringComparison.OrdinalIgnoreCase)
            || content.MediaType.Contains("xml", StringComparison.OrdinalIgnoreCase);
        return isText
            ? Encoding.UTF8.GetString(content.Bytes)
            : $"_Binary content: {content.MediaType}, {content.Bytes.Length} bytes._";
    }

    /// <summary>A generated id only. A caller cannot name a path.</summary>
    private static bool IsValidId(string exportId) =>
        exportId.Length > IdPrefix.Length
        && exportId.Length <= 80
        && exportId.StartsWith(IdPrefix, StringComparison.Ordinal)
        && exportId.All(character =>
            char.IsAsciiLetterOrDigit(character) || character == '-');

    private static string FileName(string projectName)
    {
        var builder = new StringBuilder();
        foreach (var character in projectName.Trim().ToLowerInvariant())
        {
            if (char.IsAsciiLetterOrDigit(character))
            {
                builder.Append(character);
            }
            else if (builder.Length > 0 && builder[^1] != '-')
            {
                builder.Append('-');
            }
        }

        var slug = builder.ToString().Trim('-');
        return (slug.Length == 0 ? "project" : slug) + ".md";
    }
}
