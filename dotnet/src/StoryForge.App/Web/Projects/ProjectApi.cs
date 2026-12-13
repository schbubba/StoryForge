using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Projects;

/// <summary>Lists, creates, changes and archives projects.</summary>
public sealed class ProjectApi
{
    private readonly IProjectStore _projects;

    public ProjectApi(IProjectStore projects)
    {
        ArgumentNullException.ThrowIfNull(projects);
        _projects = projects;
    }

    /// <summary>Projects by most recent change, with run counts.</summary>
    public IReadOnlyList<ProjectSummaryDto> List(bool includeArchived = false, int limit = 50) =>
        _projects.List(includeArchived, limit)
            .Select(summary => new ProjectSummaryDto(
                summary.Project.ProjectId,
                summary.Project.Name,
                summary.Project.Description,
                summary.Project.Status,
                summary.RunCount,
                summary.Project.CreatedAt,
                summary.Project.UpdatedAt))
            .ToArray();

    /// <summary>Creates one active project.</summary>
    public ProjectDetailDto Create(ProjectCreateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return Detail(_projects.Create(request.Name, request.Description));
    }

    /// <summary>One project, or null.</summary>
    public ProjectDetailDto? Get(string projectId) =>
        _projects.Get(projectId) is { } project ? Detail(project) : null;

    /// <summary>Changes the name or description, or both.</summary>
    public ProjectDetailDto? Update(string projectId, ProjectUpdateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return _projects.Update(projectId, request.Name, request.Description) is { } project
            ? Detail(project)
            : null;
    }

    /// <summary>Archives a project that is active.</summary>
    public ProjectDetailDto? Archive(string projectId) =>
        Transition(projectId, ProjectStatuses.Archived);

    /// <summary>Restores a project that is archived.</summary>
    public ProjectDetailDto? Restore(string projectId) =>
        Transition(projectId, ProjectStatuses.Active);

    private ProjectDetailDto? Transition(string projectId, string status)
    {
        var project = _projects.Get(projectId);
        if (project is null)
        {
            return null;
        }

        if (project.Status == status)
        {
            throw new InvalidOperationException(
                $"Project '{projectId}' is already {status}.");
        }

        return Detail(_projects.SetStatus(projectId, status)!);
    }

    private static ProjectDetailDto Detail(ProjectRecord project) => new(
        project.ProjectId,
        project.Name,
        project.Description,
        project.Status,
        project.CreatedAt,
        project.UpdatedAt);
}
