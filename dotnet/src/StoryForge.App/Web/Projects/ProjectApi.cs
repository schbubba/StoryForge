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
    public IReadOnlyList<ProjectSummaryDto> List(
        bool includeArchived = false,
        int limit = 50,
        int offset = 0,
        string? ownerUserId = null,
        IReadOnlySet<string>? accessibleProjectIds = null)
    {
        IReadOnlyList<ProjectSummaryRecord> summaries;
        if (accessibleProjectIds is not null)
        {
            summaries = ScanPages(
                    includeArchived,
                    summary => accessibleProjectIds.Contains(summary.Project.ProjectId))
                .Skip(Math.Max(0, offset))
                .Take(Math.Clamp(limit, 1, 200))
                .ToArray();
        }
        else if (ownerUserId is not null)
        {
            summaries = ScanPages(
                    includeArchived,
                    summary => ProjectAccess.Owns(summary.Project, ownerUserId))
                .Skip(Math.Max(0, offset))
                .Take(Math.Clamp(limit, 1, 200))
                .ToArray();
        }
        else
        {
            summaries = _projects.List(includeArchived, limit, offset);
        }

        return summaries
            .Select(summary => new ProjectSummaryDto(
                summary.Project.ProjectId,
                summary.Project.Name,
                summary.Project.Description,
                summary.Project.Status,
                summary.RunCount,
                summary.Project.CreatedAt,
                summary.Project.UpdatedAt,
                summary.Project.OrganizationId))
            .ToArray();
    }

    private IReadOnlyList<ProjectSummaryRecord> ScanPages(
        bool includeArchived,
        Func<ProjectSummaryRecord, bool> matches)
    {
        var matching = new List<ProjectSummaryRecord>();
        const int pageSize = 200;
        var scanOffset = 0;
        while (true)
        {
            var page = _projects.List(includeArchived, pageSize, scanOffset);
            if (page.Count == 0)
            {
                break;
            }

            matching.AddRange(page.Where(matches));
            if (page.Count < pageSize)
            {
                break;
            }

            scanOffset += page.Count;
        }

        return matching;
    }

    /// <summary>Creates one active project with validated safe settings.</summary>
    public ProjectDetailDto Create(
        ProjectCreateRequestDto request,
        string? ownerUserId = null,
        string? organizationId = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var settings = SettingsJson(request.Settings);
        return Detail(_projects.CreateInOrganization(
            request.Name,
            request.Description,
            settings,
            ownerUserId,
            organizationId ?? StoryForge.Core.Organizations.OrganizationIds.LocalOrganization));
    }

    internal ProjectRecord? Snapshot(string projectId) => _projects.Get(projectId);

    internal void DeleteCreated(string projectId) =>
        _projects.DeleteForAuditRollback(projectId);

    internal void RestoreSnapshot(ProjectRecord project) =>
        _projects.RestoreForAuditRollback(project);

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
            if (current is null)
            {
                return null;
            }

            var result = WriteUpdate(projectId, current, request, ifMatchHeader: null);
            return result.Outcome == ProjectWriteOutcome.Success ? result.Project : null;
        }
    }

    /// <summary>
    /// Changes a project when the If-Match precondition still names its current
    /// state. The store checks the ETag and writes in one transaction.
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

            return WriteUpdate(projectId, current, request, ifMatchHeader);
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

    private ProjectWriteResult WriteUpdate(
        string projectId,
        ProjectRecord current,
        ProjectUpdateRequestDto request,
        string? ifMatchHeader)
    {
        var settings = request.Settings is null
            ? null
            : MergeSettings(current.SettingsJson, request.Settings);
        var result = _projects.UpdateIfMatch(
            projectId,
            request.Name,
            request.Description,
            settings,
            ifMatchHeader);
        return new(
            Outcome(result.Outcome),
            result.Project is { } project ? Detail(project) : null);
    }

    private ProjectDetailDto? LockedTransition(string projectId, string status)
    {
        lock (WriteLock(projectId))
        {
            var result = _projects.SetStatusIfMatch(projectId, status, null);
            return result.Outcome == ProjectConditionalOutcome.Success
                && result.Project is { } project
                ? Detail(project)
                : null;
        }
    }

    private ProjectWriteResult TransitionIfMatch(
        string projectId,
        string status,
        string? ifMatchHeader)
    {
        lock (WriteLock(projectId))
        {
            var result = _projects.SetStatusIfMatch(projectId, status, ifMatchHeader);
            return new(
                Outcome(result.Outcome),
                result.Project is { } project ? Detail(project) : null);
        }
    }

    private static ProjectWriteOutcome Outcome(ProjectConditionalOutcome outcome) =>
        outcome switch
        {
            ProjectConditionalOutcome.Success => ProjectWriteOutcome.Success,
            ProjectConditionalOutcome.NotFound => ProjectWriteOutcome.NotFound,
            _ => ProjectWriteOutcome.PreconditionFailed,
        };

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
        project.UpdatedAt,
        project.OrganizationId);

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
