namespace StoryForge.Core.Projects;

/// <summary>The states a project can be in.</summary>
public static class ProjectStatuses
{
    public const string Active = "active";
    public const string Archived = "archived";

    public static bool IsValid(string status) => status is Active or Archived;
}

/// <summary>One durable project. Runs and artifacts belong to it.</summary>
public sealed record ProjectRecord(
    string ProjectId,
    string Name,
    string? Description,
    string Status,
    string SettingsJson,
    string RootDirectory,
    DateTimeOffset CreatedAt,
    DateTimeOffset UpdatedAt,
    string? OwnerUserId = null,
    string? OrganizationId = null);

/// <summary>One project in a list, with its run count.</summary>
public sealed record ProjectSummaryRecord(ProjectRecord Project, int RunCount);

/// <summary>Creates opaque project ids that are not folder names.</summary>
public static class ProjectIds
{
    public static string New() => $"project_{Guid.NewGuid():N}";
}
