namespace StoryForge.App.Web.Artifacts;

/// <summary>One organization-owned document version without paths or bytes.</summary>
public sealed record OrganizationDocumentVersionDto(
    string OrganizationId,
    string ArtifactId,
    int Version,
    string ArtifactType,
    string Status,
    string? ContentHash,
    string ProducerKind,
    string? ReportGenerationId,
    string MediaType,
    long ByteLength,
    DateTimeOffset CreatedAt,
    string? FileName = null);

/// <summary>One organization document family with its versions, oldest first.</summary>
public sealed record OrganizationDocumentFamilyDto(
    string ArtifactId,
    string ArtifactType,
    IReadOnlyList<OrganizationDocumentVersionDto> Versions);

/// <summary>One page of organization documents.</summary>
public sealed record OrganizationDocumentListDto(
    string OrganizationId,
    IReadOnlyList<OrganizationDocumentFamilyDto> Families,
    int Offset,
    int Limit,
    int Total,
    bool HasMore);

/// <summary>One organization document version with its relative content link.</summary>
public sealed record OrganizationDocumentDetailDto(
    string OrganizationId,
    string ArtifactId,
    int Version,
    string ArtifactType,
    string Status,
    string? ContentHash,
    string ProducerKind,
    string? ReportGenerationId,
    string MediaType,
    long ByteLength,
    DateTimeOffset CreatedAt,
    string ContentLink,
    string? FileName = null);
