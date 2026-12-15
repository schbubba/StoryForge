using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Projects;

internal enum ProjectWriteOutcome
{
    Success,
    NotFound,
    PreconditionFailed,
}

internal sealed record ProjectWriteResult(ProjectWriteOutcome Outcome, ProjectDetailDto? Project);

/// <summary>Lists, creates, changes and archives projects.</summary>
public sealed class ProjectApi
{
    private readonly IProjectStore _projects;
    private readonly Func<string, IReadOnlyList<ProjectPendingApprovalRecord>> _pendingApprovals;
    private readonly object[] _writeLocks = CreateWriteLocks();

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

        lock (WriteLock(projectId))
        {
            var current = _projects.Get(projectId);
            return current is null ? null : UpdateCore(projectId, current, request);
        }
    }

    /// <summary>
    /// Changes a project when the If-Match precondition still names its current
    /// state. The check and the write share one per-project lock, so two
    /// requests with the same tag cannot both pass.
    /// </summary>
    internal ProjectWriteResult UpdateIfMatch(
        string projectId,
        ProjectUpdateRequestDto request,
        string? ifMatchHeader)
    {
        ArgumentNullException.ThrowIfNull(request);

        lock (WriteLock(projectId))
        {
            var current = _projects.Get(projectId);
            if (current is null)
            {
                return new(ProjectWriteOutcome.NotFound, null);
            }

            if (!ProjectEtags.MatchesIfMatch(ifMatchHeader, ProjectEtags.For(current)))
            {
                return new(ProjectWriteOutcome.PreconditionFailed, null);
            }

            return UpdateCore(projectId, current, request) is { } updated
                ? new(ProjectWriteOutcome.Success, updated)
                : new(ProjectWriteOutcome.NotFound, null);
        }
    }

    /// <summary>
    /// Archives a project that is active. The store refuses while runs are
    /// active, so the check and the status change share one transaction.
    /// </summary>
    public ProjectDetailDto? Archive(string projectId) =>
        LockedTransition(projectId, ProjectStatuses.Archived);

    /// <summary>Restores a project that is archived. Runs and artifacts stay.</summary>
    public ProjectDetailDto? Restore(string projectId) =>
        LockedTransition(projectId, ProjectStatuses.Active);

    /// <summary>Archives when the If-Match precondition still holds.</summary>
    internal ProjectWriteResult ArchiveIfMatch(string projectId, string? ifMatchHeader) =>
        TransitionIfMatch(projectId, ProjectStatuses.Archived, ifMatchHeader);

    /// <summary>Restores when the If-Match precondition still holds.</summary>
    internal ProjectWriteResult RestoreIfMatch(string projectId, string? ifMatchHeader) =>
        TransitionIfMatch(projectId, ProjectStatuses.Active, ifMatchHeader);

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

    private ProjectDetailDto? UpdateCore(
        string projectId,
        ProjectRecord current,
        ProjectUpdateRequestDto request)
    {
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

    private ProjectDetailDto? LockedTransition(string projectId, string status)
    {
        lock (WriteLock(projectId))
        {
            var project = _projects.Get(projectId);
            return project is null ? null : TransitionCore(projectId, project, status);
        }
    }

    private ProjectWriteResult TransitionIfMatch(
        string projectId,
        string status,
        string? ifMatchHeader)
    {
        lock (WriteLock(projectId))
        {
            var project = _projects.Get(projectId);
            if (project is null)
            {
                return new(ProjectWriteOutcome.NotFound, null);
            }

            if (!ProjectEtags.MatchesIfMatch(ifMatchHeader, ProjectEtags.For(project)))
            {
                return new(ProjectWriteOutcome.PreconditionFailed, null);
            }

            return TransitionCore(projectId, project, status) is { } changed
                ? new(ProjectWriteOutcome.Success, changed)
                : new(ProjectWriteOutcome.NotFound, null);
        }
    }

    private ProjectDetailDto? TransitionCore(
        string projectId,
        ProjectRecord current,
        string status)
    {
        if (current.Status == status)
        {
            throw new InvalidOperationException(
                $"Project '{projectId}' is already {status}.");
        }

        return _projects.SetStatus(projectId, status) is { } project
            ? Detail(project)
            : null;
    }

    private object WriteLock(string projectId) =>
        _writeLocks[
            (StringComparer.Ordinal.GetHashCode(projectId) & int.MaxValue)
            % _writeLocks.Length];

    private static object[] CreateWriteLocks()
    {
        var locks = new object[64];
        for (var index = 0; index < locks.Length; index++)
        {
            locks[index] = new object();
        }

        return locks;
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

/// <summary>Strong project validators used by reads and conditional writes.</summary>
internal static class ProjectEtags
{
    public static string For(ProjectDetailDto project) =>
        For(project.ProjectId, project.UpdatedAt);

    public static string For(ProjectRecord project) =>
        For(project.ProjectId, project.UpdatedAt);

    /// <summary>
    /// A missing If-Match is no precondition, so an older client keeps working.
    /// A present value must name the current state.
    /// </summary>
    public static bool MatchesIfMatch(string? header, string etag)
    {
        if (string.IsNullOrWhiteSpace(header) || header.Trim() == "*")
        {
            return true;
        }

        return header
            .Split(',')
            .Any(value => string.Equals(value.Trim(), etag, StringComparison.Ordinal));
    }

    private static string For(string projectId, DateTimeOffset updatedAt) =>
        $"\"{projectId}-{updatedAt.ToUniversalTime().Ticks:x}\"";
}
