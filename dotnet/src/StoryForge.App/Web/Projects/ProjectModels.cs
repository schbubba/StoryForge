namespace StoryForge.App.Web.Projects;

/// <summary>Creates one project.</summary>
public sealed record ProjectCreateRequestDto(string Name, string? Description);

/// <summary>Changes a project. A null field stays unchanged.</summary>
public sealed record ProjectUpdateRequestDto(string? Name, string? Description);

/// <summary>One project in a list, with its run count.</summary>
public sealed record ProjectSummaryDto(
    string ProjectId,
    string Name,
    string? Description,
    string Status,
    int RunCount,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);

/// <summary>One project. It never carries an absolute path.</summary>
public sealed record ProjectDetailDto(
    string ProjectId,
    string Name,
    string? Description,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
