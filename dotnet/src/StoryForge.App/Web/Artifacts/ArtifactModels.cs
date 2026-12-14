namespace StoryForge.App.Web.Artifacts;

/// <summary>One version of a project artifact.</summary>
public sealed record ArtifactVersionSummaryDto(
    string ArtifactId,
    int Version,
    string ArtifactType,
    string Status,
    string? EpisodeId,
    string? ContentHash,
    string RunId,
    string StepId,
    int Attempt,
    string MediaType,
    long ByteLength,
    DateTimeOffset CreatedAt,
    string? FileName = null);

/// <summary>One page of artifact families, with paging values.</summary>
public sealed record ArtifactListDto(
    IReadOnlyList<ArtifactFamilyDto> Families,
    int Offset,
    int Limit,
    int Total,
    bool HasMore);

/// <summary>One artifact family with its versions, oldest first.</summary>
public sealed record ArtifactFamilyDto(
    string ArtifactId,
    string ArtifactType,
    string? EpisodeId,
    IReadOnlyList<ArtifactVersionSummaryDto> Versions);

/// <summary>One endpoint of a lineage edge.</summary>
public sealed record ArtifactLinkDto(string ArtifactId, int Version, string Role);

/// <summary>One artifact version with its lineage and relative links.</summary>
public sealed record ArtifactVersionDetailDto(
    string ArtifactId,
    int Version,
    string ArtifactType,
    string Status,
    string? EpisodeId,
    string? ContentHash,
    string RunId,
    string StepId,
    int Attempt,
    string MediaType,
    long ByteLength,
    DateTimeOffset CreatedAt,
    ArtifactDecisionDto? Decision,
    IReadOnlyList<ArtifactLinkDto> Parents,
    IReadOnlyList<ArtifactLinkDto> Children,
    string ContentLink,
    string? DiffLink,
    string? FileName = null);

/// <summary>One changed JSON path between two artifact versions.</summary>
public sealed record ArtifactChangeDto(string Path, string? Before, string? After);

/// <summary>One artifact version compared with its parent.</summary>
public sealed record ArtifactDiffDto(
    string ArtifactId,
    int Version,
    ArtifactLinkDto Parent,
    IReadOnlyList<ArtifactChangeDto> Changes);
