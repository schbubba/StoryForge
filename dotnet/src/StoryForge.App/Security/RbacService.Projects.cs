using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Projects;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

internal sealed partial class RbacService
{
    public bool UserOwnsProjectsInOrganization(string organizationId, string userId)
    {
        const int pageSize = 200;
        var offset = 0;
        while (true)
        {
            var page = _projects.List(includeArchived: true, pageSize, offset);
            if (page.Count == 0)
            {
                break;
            }

            foreach (var summary in page)
            {
                if (string.Equals(
                        EffectiveOrganizationId(summary.Project),
                        organizationId,
                        StringComparison.Ordinal)
                    && string.Equals(
                        EffectiveProjectOwner(summary.Project),
                        userId,
                        StringComparison.Ordinal))
                {
                    return true;
                }
            }

            if (page.Count < pageSize)
            {
                break;
            }

            offset += page.Count;
        }

        return false;
    }

    public ProjectRecord? TransferProjectOwner(
        string projectId,
        string newOwnerUserId,
        string previousOwnerUserId,
        string previousOwnerRole,
        string? assignedByUserId)
    {
        var before = _projects.Get(projectId);
        if (before is null)
        {
            return null;
        }

        var organizationId = EffectiveOrganizationId(before);
        var previousRoles = _store.GetActiveProjectRoles(
            projectId,
            RbacPrincipal.UserType,
            previousOwnerUserId);
        var newOwnerRoles = _store.GetActiveProjectRoles(
            projectId,
            RbacPrincipal.UserType,
            newOwnerUserId);
        var updated = _projects.TransferOwner(projectId, newOwnerUserId);
        if (updated is null)
        {
            return null;
        }

        try
        {
            var roles = previousRoles
                .Append(previousOwnerRole)
                .Distinct(StringComparer.Ordinal)
                .ToArray();
            _store.SetProjectRoleAssignments(
                organizationId,
                projectId,
                RbacPrincipal.UserType,
                previousOwnerUserId,
                roles,
                assignedByUserId);
            return updated;
        }
        catch
        {
            // Compensate the runs.db owner change when the app.db role write
            // fails, so the project never keeps a new owner without the
            // matching role transition.
            _projects.TransferOwner(projectId, previousOwnerUserId);
            _store.SetProjectRoleAssignments(
                organizationId,
                projectId,
                RbacPrincipal.UserType,
                previousOwnerUserId,
                previousRoles,
                assignedByUserId);
            _store.SetProjectRoleAssignments(
                organizationId,
                projectId,
                RbacPrincipal.UserType,
                newOwnerUserId,
                newOwnerRoles,
                assignedByUserId);
            throw;
        }
    }

    public ProjectRecord? RestoreProjectOwnership(
        string projectId,
        string previousOwnerUserId,
        IReadOnlyList<string> previousOwnerRoles,
        string newOwnerUserId,
        IReadOnlyList<string> newOwnerRoles,
        string? assignedByUserId)
    {
        var before = _projects.Get(projectId);
        if (before is null)
        {
            return null;
        }

        var organizationId = EffectiveOrganizationId(before);
        var restored = _projects.TransferOwner(projectId, previousOwnerUserId);
        if (restored is null)
        {
            return null;
        }

        _store.SetProjectRoleAssignments(
            organizationId,
            projectId,
            RbacPrincipal.UserType,
            previousOwnerUserId,
            previousOwnerRoles,
            assignedByUserId);
        _store.SetProjectRoleAssignments(
            organizationId,
            projectId,
            RbacPrincipal.UserType,
            newOwnerUserId,
            newOwnerRoles,
            assignedByUserId);
        return restored;
    }

    public IReadOnlyList<string> OrganizationRoles(RbacPrincipal principal, string organizationId) =>
        _store.GetActiveOrganizationRoles(organizationId, principal.Type, principal.Id);

    public IReadOnlyList<string> ProjectRoles(
        RbacPrincipal principal,
        string projectId) =>
        _store.GetActiveProjectRoles(projectId, principal.Type, principal.Id);

    public IReadOnlyList<ProjectMemberRecord> ProjectMembers(ProjectRecord project)
    {
        var organizationId = EffectiveOrganizationId(project);
        var assignments = _store.GetActiveProjectAssignments(project.ProjectId)
            .Where(item => string.Equals(
                item.OrganizationId,
                organizationId,
                StringComparison.Ordinal))
            .GroupBy(
                item => (item.PrincipalType, item.PrincipalId),
                (key, group) => (key.PrincipalType, key.PrincipalId, Roles: group.Select(item => item.RoleId)))
            .ToList();
        var owner = EffectiveProjectOwner(project);
        var rows = new List<ProjectMemberRecord>();
        var seen = new HashSet<(string, string)>();
        var ownerUser = _store.GetUser(owner);
        if (ownerUser is not null)
        {
            rows.Add(new ProjectMemberRecord(
                project.ProjectId,
                organizationId,
                RbacPrincipal.UserType,
                owner,
                ownerUser.DisplayName,
                ownerUser.Status,
                [RbacRoles.Owner],
                true));
            seen.Add((RbacPrincipal.UserType, owner));
        }

        foreach (var assignment in assignments)
        {
            if (!seen.Add((assignment.PrincipalType, assignment.PrincipalId)))
            {
                continue;
            }

            if (string.Equals(assignment.PrincipalType, RbacPrincipal.UserType, StringComparison.Ordinal))
            {
                var user = _store.GetUser(assignment.PrincipalId);
                if (user is null)
                {
                    continue;
                }

                rows.Add(new ProjectMemberRecord(
                    project.ProjectId,
                    organizationId,
                    RbacPrincipal.UserType,
                    assignment.PrincipalId,
                    user.DisplayName,
                    user.Status,
                    assignment.Roles.OrderBy(RoleSort).ToArray(),
                    string.Equals(owner, assignment.PrincipalId, StringComparison.Ordinal)));
            }
            else
            {
                var service = _store.GetServiceIdentityById(assignment.PrincipalId);
                if (service is null)
                {
                    continue;
                }

                rows.Add(new ProjectMemberRecord(
                    project.ProjectId,
                    organizationId,
                    RbacPrincipal.ServiceType,
                    assignment.PrincipalId,
                    service.Name,
                    service.Status,
                    assignment.Roles.OrderBy(RoleSort).ToArray(),
                    false));
            }
        }

        return rows
            .OrderByDescending(row => row.IsOwner)
            .ThenBy(row => row.DisplayName, StringComparer.OrdinalIgnoreCase)
            .ToArray();
    }

    public string? ResolveProjectIdForRequest(string? projectId, string? runId, string? batchId,
        string? artifactId, int? artifactVersion, string? revisionId, string? exportId)
    {
        if (!string.IsNullOrWhiteSpace(projectId))
        {
            return projectId;
        }

        if (!string.IsNullOrWhiteSpace(runId)
            && _runs is not null
            && _runs.GetRun(runId) is { } run
            && !string.IsNullOrWhiteSpace(run.ProjectId))
        {
            return run.ProjectId;
        }

        if (!string.IsNullOrWhiteSpace(batchId))
        {
            var batchProject = _batchProjectResolver?.Invoke(batchId);
            if (!string.IsNullOrWhiteSpace(batchProject))
            {
                return batchProject;
            }
        }

        if (!string.IsNullOrWhiteSpace(revisionId)
            && _runs is not null
            && _runs.GetArtifactRevision(revisionId) is { } revision
            && !string.IsNullOrWhiteSpace(revision.ProjectId))
        {
            return revision.ProjectId;
        }

        if (!string.IsNullOrWhiteSpace(artifactId)
            && artifactVersion is int version
            && _runs is not null)
        {
            var matches = _runs.FindArtifacts(
                artifactId,
                version,
                projectId: null);
            if (matches.Count == 1)
            {
                return matches[0].ProjectId;
            }
        }

        if (!string.IsNullOrWhiteSpace(exportId))
        {
            var exportProject = _exportProjectResolver?.Invoke(exportId);
            if (!string.IsNullOrWhiteSpace(exportProject))
            {
                return exportProject;
            }
        }

        return null;
    }
}
