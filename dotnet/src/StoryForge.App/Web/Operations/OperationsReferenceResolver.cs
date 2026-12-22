using StoryForge.App.Security;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;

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

    public OperationsReferenceResolver(
        ProjectStore projects,
        WorkflowRunStore runs,
        RbacService rbac)
    {
        _projects = projects;
        _runs = runs;
        _rbac = rbac;
    }

    public bool TargetExists(OperationsScope scope, string targetType, string targetId)
    {
        ArgumentNullException.ThrowIfNull(scope);
        return targetType switch
        {
            "project" => ProjectVisible(scope, targetId),
            "run" => RunVisible(scope, targetId),
            "artifact" => ArtifactVisible(scope, targetId),
            _ => false,
        };
    }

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

    private bool ArtifactVisible(OperationsScope scope, string artifactId)
    {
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
                            string.Equals(artifact.ArtifactId, artifactId, StringComparison.Ordinal)))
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
