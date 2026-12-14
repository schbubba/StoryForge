namespace StoryForge.Core.Projects;

/// <summary>One location in a project's story bible.</summary>
public sealed record ProjectLocationRecord(
    string ProjectId,
    string LocationId,
    string Name,
    string? Description,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt);
