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
        var total = _store.CountOrganizationDocumentFamilies(organizationId);
        var families = _store
            .ListOrganizationDocumentFamilies(organizationId, pageLimit, pageOffset)
            .Select(family => new OrganizationDocumentFamilyDto(
                family.ArtifactId,
                family.ArtifactType,
                family.Versions.Select(Version).ToArray()))
            .ToArray();
        return new OrganizationDocumentListDto(
            organizationId,
            families,
            pageOffset,
            pageLimit,
            total,
            pageOffset + families.Length < total);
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
        try
        {
            var content = _store.GetOrganizationDocumentContent(
                organizationId,
                artifactId,
                version);
            return content is null
                ? null
                : new ArtifactContent(content.Bytes, content.MediaType, content.FileName);
        }
        catch (OrganizationDocumentUnreadableException exception)
        {
            throw new ArtifactContentUnreadableException(exception.Message, exception);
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
