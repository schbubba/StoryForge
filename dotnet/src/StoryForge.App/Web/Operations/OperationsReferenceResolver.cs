using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Resolves contextual link targets inside the active organization. A target
/// that is absent or not visible to the caller resolves to false so the route
/// returns 404 and never discloses another organization's data.
/// </summary>
internal sealed class OperationsReferenceResolver
{
    private readonly ProjectStore _projects;
    private readonly WorkflowRunStore _runs;
    private readonly RbacService _rbac;
    private readonly OperationsStore _operations;

    public OperationsReferenceResolver(
        ProjectStore projects,
        WorkflowRunStore runs,
        RbacService rbac,
        OperationsStore operations)
    {
        _projects = projects;
        _runs = runs;
        _rbac = rbac;
        _operations = operations;
    }

    public bool TargetExists(
        OperationsScope scope,
        string targetType,
        string targetId,
        int? targetVersion = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return targetType switch
        {
            "project" => ProjectVisible(scope, targetId),
            "run" => RunVisible(scope, targetId),
            "artifact" => ArtifactVisible(scope, targetId, targetVersion),
            "work_item" => WorkItemVisible(scope, targetId, targetVersion),
            "operation" => OperationVisible(scope, targetId),
            _ => false,
        };
    }

    private bool WorkItemVisible(OperationsScope scope, string workItemId, int? targetVersion)
    {
        var workItem = _operations.GetWorkItem(scope.OrganizationId, workItemId);
        return workItem is not null
            && (targetVersion is null || workItem.Version == targetVersion);
    }

    private bool OperationVisible(OperationsScope scope, string operationId) =>
        _operations.GetOperation(scope.OrganizationId, operationId) is not null;

    private bool RunVisible(OperationsScope scope, string runId)
    {
        var run = _runs.GetRun(runId);
        if (run is null
            || string.IsNullOrWhiteSpace(run.ProjectId)
            || !ProjectVisible(scope, run.ProjectId))
        {
            return false;
        }

        return true;
    }

    private bool ProjectVisible(OperationsScope scope, string projectId)
    {
        var project = _projects.Get(projectId);
        if (project is null)
        {
            return false;
        }

        return string.Equals(
                RbacService.EffectiveOrganizationId(project),
                scope.OrganizationId,
                StringComparison.Ordinal)
            && _rbac.IsProjectVisible(scope.Principal, project);
    }

    private bool ArtifactVisible(OperationsScope scope, string artifactId, int? targetVersion) =>
        ResolveArtifact(scope, artifactId, targetVersion) is not null;

    public ProjectArtifactRecord? ResolveArtifact(
        OperationsScope scope,
        string artifactId,
        int? targetVersion,
        IReadOnlyList<string>? preferredProjectIds = null)
    {
        ArgumentNullException.ThrowIfNull(scope);
        if (targetVersion is null or <= 0)
        {
            return null;
        }

        var searchedProjects = new HashSet<string>(StringComparer.Ordinal);
        foreach (var projectId in preferredProjectIds ?? [])
        {
            if (string.IsNullOrWhiteSpace(projectId)
                || !searchedProjects.Add(projectId))
            {
                continue;
            }

            var project = _projects.Get(projectId);
            if (project is null || !ArtifactProjectVisible(scope, project))
            {
                continue;
            }

            var preferred = FindArtifactInProject(
                project.ProjectId,
                artifactId,
                targetVersion.Value);
            if (preferred is not null)
            {
                return preferred;
            }
        }

        const int pageSize = 200;
        var projectOffset = 0;
        while (true)
        {
            var projects = _projects.List(
                includeArchived: true,
                limit: pageSize,
                offset: projectOffset);
            if (projects.Count == 0)
            {
                return null;
            }

            foreach (var summary in projects)
            {
                var project = summary.Project;
                if (!ArtifactProjectVisible(scope, project)
                    || !searchedProjects.Add(project.ProjectId))
                {
                    continue;
                }

                var found = FindArtifactInProject(
                    project.ProjectId,
                    artifactId,
                    targetVersion.Value);
                if (found is not null)
                {
                    return found;
                }
            }

            if (projects.Count < pageSize)
            {
                return null;
            }

            projectOffset += projects.Count;
        }
    }

    private bool ArtifactProjectVisible(OperationsScope scope, ProjectRecord project) =>
        string.Equals(
                RbacService.EffectiveOrganizationId(project),
                scope.OrganizationId,
                StringComparison.Ordinal)
            && _rbac.IsProjectVisible(scope.Principal, project)
            && _rbac.HasProjectPermission(
                scope.Principal,
                project,
                RbacPermissions.ArtifactRead);

    private ProjectArtifactRecord? FindArtifactInProject(
        string projectId,
        string artifactId,
        int targetVersion)
    {
        var artifactOffset = 0;
        while (true)
        {
            var artifacts = _runs.ListProjectArtifacts(
                projectId,
                limit: 500,
                offset: artifactOffset);
            if (artifacts.Count == 0)
            {
                return null;
            }

            var found = artifacts.FirstOrDefault(artifact =>
                string.Equals(artifact.ArtifactId, artifactId, StringComparison.Ordinal)
                && artifact.Version == targetVersion);
            if (found is not null)
            {
                return found;
            }

            if (artifacts.Count < 500)
            {
                return null;
            }

            artifactOffset += artifacts.Count;
        }
    }
}
