using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.App.Web.Artifacts;

/// <summary>
/// Lists and serves organization-owned documents through the separate
/// organization document boundary. It never resolves project artifact routes
/// and never returns a stored path.
/// </summary>
public sealed class OrganizationDocumentApi
{
    private readonly WorkflowRunStore _store;

    public OrganizationDocumentApi(WorkflowRunStore store)
    {
        ArgumentNullException.ThrowIfNull(store);
        _store = store;
    }

    /// <summary>One page of organization document families, oldest family first.</summary>
    public OrganizationDocumentListDto List(
        string organizationId,
        int limit = 200,
        int offset = 0)
    {
        var pageLimit = Math.Clamp(limit, 1, 500);
        var pageOffset = Math.Max(offset, 0);
        var total = _store.CountOrganizationDocuments(organizationId);
        var documents = _store.ListOrganizationDocuments(organizationId, pageLimit, pageOffset);
        var families = documents
            .GroupBy(document => document.ArtifactId, StringComparer.Ordinal)
            .OrderBy(group => group.Key, StringComparer.Ordinal)
            .Select(group =>
            {
                var versions = group.OrderBy(document => document.Version).ToArray();
                return new OrganizationDocumentFamilyDto(
                    group.Key,
                    versions[0].ArtifactType,
                    versions.Select(Version).ToArray());
            })
            .ToArray();
        return new OrganizationDocumentListDto(
            organizationId,
            families,
            pageOffset,
            pageLimit,
            total,
            pageOffset + documents.Count < total);
    }

    /// <summary>One version with its relative content link, or null outside its owner.</summary>
    public OrganizationDocumentDetailDto? Get(
        string organizationId,
        string artifactId,
        int version)
    {
        var document = _store.GetOrganizationDocument(organizationId, artifactId, version);
        return document is null ? null : Detail(organizationId, document);
    }

    /// <summary>The stored bytes of one version, or null when absent or outside its owner.</summary>
    public ArtifactContent? Content(
        string organizationId,
        string artifactId,
        int version)
    {
        var document = _store.GetOrganizationDocument(organizationId, artifactId, version);
        if (document is null)
        {
            return null;
        }

        var data = Path.GetDirectoryName(_store.DatabasePath)!;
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
            return new ArtifactContent(
                File.ReadAllBytes(path),
                document.MediaType,
                FileName(document));
        }
        catch (Exception exception) when (
            exception is FileNotFoundException or DirectoryNotFoundException)
        {
            return null;
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            throw new ArtifactContentUnreadableException(
                $"The stored content of organization document '{artifactId}@{version}' could not be read.",
                exception);
        }
    }

    private static OrganizationDocumentVersionDto Version(OrganizationDocumentRecord document) =>
        new(
            document.OrganizationId,
            document.ArtifactId,
            document.Version,
            document.ArtifactType,
            document.Status,
            document.ContentHash,
            document.ProducerKind,
            document.ReportGenerationId,
            document.MediaType,
            document.ByteLength,
            document.CreatedAt,
            FileName(document));

    private static OrganizationDocumentDetailDto Detail(
        string organizationId,
        OrganizationDocumentRecord document) =>
        new(
            document.OrganizationId,
            document.ArtifactId,
            document.Version,
            document.ArtifactType,
            document.Status,
            document.ContentHash,
            document.ProducerKind,
            document.ReportGenerationId,
            document.MediaType,
            document.ByteLength,
            document.CreatedAt,
            $"/api/organizations/{Uri.EscapeDataString(organizationId)}"
            + $"/documents/{Uri.EscapeDataString(document.ArtifactId)}"
            + $"/versions/{document.Version}/content",
            FileName(document));

    private static string FileName(OrganizationDocumentRecord document) =>
        string.IsNullOrWhiteSpace(document.FileName)
            ? Path.GetFileName(document.RelativePath.Replace('\\', '/'))
            : document.FileName;
}
