using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Projects;

/// <summary>Lists, creates, changes and archives projects.</summary>
public sealed class ProjectApi
{
    private readonly IProjectStore _projects;
    private readonly Func<string, IReadOnlyList<ProjectPendingApprovalRecord>> _pendingApprovals;

    public ProjectApi(
        IProjectStore projects,
        Func<string, IReadOnlyList<ProjectPendingApprovalRecord>> pendingApprovals)
    {
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(pendingApprovals);

        _projects = projects;
        _pendingApprovals = pendingApprovals;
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

    /// <summary>Creates one active project with validated safe settings.</summary>
    public ProjectDetailDto Create(ProjectCreateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var settings = SettingsJson(request.Settings);
        return Detail(_projects.Create(request.Name, request.Description, settings));
    }

    /// <summary>One project, or null.</summary>
    public ProjectDetailDto? Get(string projectId) =>
        _projects.Get(projectId) is { } project ? Detail(project) : null;

    /// <summary>Changes the name, description or settings, or a mix.</summary>
    public ProjectDetailDto? Update(string projectId, ProjectUpdateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);

        var current = _projects.Get(projectId);
        if (current is null)
        {
            return null;
        }

        var settings = request.Settings is null
            ? null
            : MergeSettings(current.SettingsJson, request.Settings);
        var project = _projects.Update(projectId, request.Name, request.Description);
        if (settings is not null)
        {
            project = _projects.UpdateSettings(projectId, settings);
        }

        return project is null ? null : Detail(project);
    }

    /// <summary>
    /// Archives a project that is active. The store refuses while runs are
    /// active, so the check and the status change share one transaction.
    /// </summary>
    public ProjectDetailDto? Archive(string projectId) =>
        Transition(projectId, ProjectStatuses.Archived);

    /// <summary>Restores a project that is archived. Runs and artifacts stay.</summary>
    public ProjectDetailDto? Restore(string projectId) =>
        Transition(projectId, ProjectStatuses.Active);

    /// <summary>
    /// Pending approvals across the project's runs, oldest first. Returns null
    /// for an unknown project and an empty list when nothing waits.
    /// </summary>
    public IReadOnlyList<ProjectApprovalDto>? Approvals(string projectId)
    {
        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        var now = DateTimeOffset.UtcNow;
        return _pendingApprovals(projectId)
            .Select(item => new ProjectApprovalDto(
                item.RunId,
                item.StepId,
                item.Attempt,
                Math.Max(
                    0,
                    (int)(now - item.WaitingSince.ToUniversalTime()).TotalSeconds),
                $"/runs/{item.RunId}#step-{item.StepId}"))
            .ToArray();
    }

    /// <summary>Locations of one project, or null when the project is absent.</summary>
    public IReadOnlyList<ProjectLocationDto>? Locations(string projectId) =>
        _projects.Get(projectId) is null
            ? null
            : _projects.ListLocations(projectId).Select(Location).ToArray();

    /// <summary>Adds one location, or returns null when the project is absent.</summary>
    public ProjectLocationDto? CreateLocation(
        string projectId,
        ProjectLocationCreateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return _projects.CreateLocation(projectId, request.Name, request.Description) is { } location
            ? Location(location)
            : null;
    }

    /// <summary>Changes one location. Returns null when the project or location is absent.</summary>
    public ProjectLocationDto? UpdateLocation(
        string projectId,
        string locationId,
        ProjectLocationUpdateRequestDto request)
    {
        ArgumentNullException.ThrowIfNull(request);

        return _projects.UpdateLocation(
                projectId,
                locationId,
                request.Name,
                request.Description) is { } location
            ? Location(location)
            : null;
    }

    /// <summary>Deletes one location. False when the project or location is absent.</summary>
    public bool DeleteLocation(string projectId, string locationId) =>
        _projects.DeleteLocation(projectId, locationId);

    private static ProjectLocationDto Location(ProjectLocationRecord location) => new(
        location.LocationId,
        location.Name,
        location.Description,
        location.CreatedAt,
        location.UpdatedAt);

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

    /// <summary>Validates submitted settings and returns their stored JSON.</summary>
    private static string SettingsJson(JsonElement? settings)
    {
        if (settings is null || settings.Value.ValueKind == JsonValueKind.Null)
        {
            return ProjectSettings.Empty.ToJson();
        }

        return ProjectSettings.Parse(settings.Value.GetRawText()).ToJson();
    }

    /// <summary>
    /// A PATCH merges into the stored settings, so a partial change keeps the
    /// other safe preferences. A null value clears one key.
    /// </summary>
    private static string MergeSettings(string storedJson, JsonElement? patch)
    {
        if (patch is null || patch.Value.ValueKind == JsonValueKind.Null)
        {
            return ProjectSettings.Empty.ToJson();
        }

        if (patch.Value.ValueKind != JsonValueKind.Object)
        {
            throw new ArgumentException("Project settings must be a JSON object.");
        }

        var merged = StoredSettings(storedJson) as JsonObject ?? new JsonObject();
        foreach (var property in patch.Value.EnumerateObject())
        {
            merged[property.Name] = property.Value.ValueKind == JsonValueKind.Null
                ? null
                : JsonNode.Parse(property.Value.GetRawText());
        }

        return ProjectSettings.Parse(merged.ToJsonString()).ToJson();
    }

    private static ProjectDetailDto Detail(ProjectRecord project) => new(
        project.ProjectId,
        project.Name,
        project.Description,
        project.Status,
        StoredSettings(project.SettingsJson),
        project.CreatedAt,
        project.UpdatedAt);

    /// <summary>
    /// Shows stored settings as an object. A legacy or damaged value is shown
    /// as empty settings instead of failing the whole project read.
    /// </summary>
    private static JsonNode StoredSettings(string settingsJson)
    {
        if (string.IsNullOrWhiteSpace(settingsJson))
        {
            return new JsonObject();
        }

        try
        {
            return JsonNode.Parse(settingsJson) as JsonObject ?? new JsonObject();
        }
        catch (JsonException)
        {
            return new JsonObject();
        }
    }
}
