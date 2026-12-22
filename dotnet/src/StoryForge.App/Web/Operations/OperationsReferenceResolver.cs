using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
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

    private bool ArtifactVisible(OperationsScope scope, string artifactId, int? targetVersion)
    {
        if (targetVersion is null or <= 0)
        {
            return false;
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
                return false;
            }

            foreach (var summary in projects)
            {
                var project = summary.Project;
                if (!string.Equals(
                        RbacService.EffectiveOrganizationId(project),
                        scope.OrganizationId,
                        StringComparison.Ordinal)
                    || !_rbac.IsProjectVisible(scope.Principal, project))
                {
                    continue;
                }

                var artifactOffset = 0;
                while (true)
                {
                    var artifacts = _runs.ListProjectArtifacts(
                        project.ProjectId,
                        limit: 500,
                        offset: artifactOffset);
                    if (artifacts.Count == 0)
                    {
                        break;
                    }

                    if (artifacts.Any(artifact =>
                            string.Equals(artifact.ArtifactId, artifactId, StringComparison.Ordinal)
                            && artifact.Version == targetVersion))
                    {
                        return true;
                    }

                    if (artifacts.Count < 500)
                    {
                        break;
                    }

                    artifactOffset += artifacts.Count;
                }
            }

            if (projects.Count < pageSize)
            {
                return false;
            }

            projectOffset += projects.Count;
        }
    }
}
