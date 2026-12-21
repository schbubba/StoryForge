using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Organizations;
using StoryForge.Core.Projects;
using StoryForge.Core.Users;

namespace StoryForge.App.Security;

/// <summary>
/// Resolves effective RBAC permissions from organization and project role
/// assignments. Role names are only interpreted here through
/// <see cref="RbacCatalog"/>; callers check permission identifiers.
/// </summary>
internal sealed class RbacService
{
    private readonly SecurityStore _store;
    private readonly IProjectStore _projects;
    private readonly WorkflowRunStore? _runs;
    private readonly Func<string, string?>? _exportProjectResolver;
    private readonly Func<string, string?>? _batchProjectResolver;

    public RbacService(
        SecurityStore store,
        IProjectStore projects,
        WorkflowRunStore? runs = null,
        Func<string, string?>? exportProjectResolver = null,
        Func<string, string?>? batchProjectResolver = null)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);
        _store = store;
        _projects = projects;
        _runs = runs;
        _exportProjectResolver = exportProjectResolver;
        _batchProjectResolver = batchProjectResolver;
    }

    public SecurityStore Store => _store;

    public static string EffectiveOrganizationId(ProjectRecord project) =>
        string.IsNullOrWhiteSpace(project.OrganizationId)
            ? OrganizationIds.LocalOrganization
            : project.OrganizationId.Trim();

    public static string EffectiveProjectOwner(ProjectRecord project) =>
        string.IsNullOrWhiteSpace(project.OwnerUserId)
            ? UserIds.LocalOwner
            : project.OwnerUserId.Trim();

    public bool IsInstallationOwner(RbacPrincipal principal) =>
        principal.IsUser
        && string.Equals(principal.Id, UserIds.LocalOwner, StringComparison.Ordinal);

    public bool IsAgentLinked(RbacPrincipal principal) =>
        principal.IsService && principal.IsAgent;

    public bool DeniesAgentApproval(RbacPrincipal principal, string? permission) =>
        IsAgentLinked(principal)
        && string.Equals(
            permission,
            RbacPermissions.ApprovalReview,
            StringComparison.Ordinal);

    public bool IsActive(RbacPrincipal principal)
    {
        if (principal.IsService)
        {
            var service = _store.GetServiceIdentityById(principal.Id);
            if (service is null
                || !string.Equals(service.Status, "active", StringComparison.Ordinal))
            {
                return false;
            }

            var organization = _store.GetOrganization(service.OrganizationId);
            return organization is not null
                && string.Equals(organization.Status, "active", StringComparison.Ordinal);
        }

        var user = _store.GetUser(principal.Id);
        if (user is null
            || !string.Equals(user.Status, "active", StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(principal.OrganizationId))
        {
            var bound = _store.GetOrganization(principal.OrganizationId);
            return bound is not null
                && string.Equals(bound.Status, "active", StringComparison.Ordinal);
        }

        return true;
    }

    public IReadOnlySet<string> OrganizationPermissions(
        RbacPrincipal principal,
        string organizationId)
    {
        if (!CanSeeOrganization(principal, organizationId))
        {
            return EmptySet();
        }

        var organization = _store.GetOrganization(organizationId)!;
        var permissions = new HashSet<string>(StringComparer.Ordinal);
        if (principal.IsUser
            && string.Equals(organization.OwnerUserId, principal.Id, StringComparison.Ordinal))
        {
            permissions.UnionWith(RbacCatalog.PermissionsForRole(RbacRoles.Owner));
        }

        var roles = _store.GetActiveOrganizationRoles(
            organizationId,
            principal.Type,
            principal.Id);
        permissions.UnionWith(RbacCatalog.PermissionsForRoles(roles));
        if (!string.Equals(organization.Status, "active", StringComparison.Ordinal))
        {
            permissions.RemoveWhere(permission =>
                permission == RbacPermissions.ProjectCreate
                || RbacPermissions.ProjectScoped.Contains(permission));
        }

        return FilterByScope(principal, permissions);
    }

    public bool CanSeeOrganization(RbacPrincipal principal, string organizationId)
    {
        if (!IsActive(principal))
        {
            return false;
        }

        var organization = _store.GetOrganization(organizationId);
        if (organization is null
            || string.Equals(organization.Status, "removed", StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.IsNullOrWhiteSpace(principal.OrganizationId)
            && !string.Equals(
                principal.OrganizationId,
                organization.OrganizationId,
                StringComparison.Ordinal))
        {
            return false;
        }

        if (principal.IsUser
            && string.Equals(organization.OwnerUserId, principal.Id, StringComparison.Ordinal))
        {
            return true;
        }

        if (principal.IsService
            && !string.Equals(organization.Status, "active", StringComparison.Ordinal))
        {
            return false;
        }

        if (IsAgentLinked(principal))
        {
            var service = _store.GetServiceIdentityById(principal.Id);
            return service is not null
                && string.Equals(
                    service.OrganizationId,
                    organization.OrganizationId,
                    StringComparison.Ordinal);
        }

        return _store.HasActiveOrganizationRole(
            organizationId,
            principal.Type,
            principal.Id);
    }

    public bool HasOrganizationPermission(
        RbacPrincipal principal,
        string organizationId,
        string permission)
    {
        if (!CanSeeOrganization(principal, organizationId))
        {
            return false;
        }

        var organization = _store.GetOrganization(organizationId);
        if (organization is not null
            && !string.Equals(organization.Status, "active", StringComparison.Ordinal)
            && (permission == RbacPermissions.ProjectCreate
                || RbacPermissions.ProjectScoped.Contains(permission)))
        {
            return false;
        }

        if (principal.IsUser
            && organization is not null
            && string.Equals(organization.OwnerUserId, principal.Id, StringComparison.Ordinal))
        {
            return AllowsScope(principal, permission)
                && RbacCatalog.PermissionsForRole(RbacRoles.Owner)
                    .Contains(permission, StringComparer.Ordinal);
        }

        if (!AllowsScope(principal, permission))
        {
            return false;
        }

        var roles = _store.GetActiveOrganizationRoles(
            organizationId,
            principal.Type,
            principal.Id);
        return RbacCatalog.PermissionsForRoles(roles)
            .Contains(permission, StringComparer.Ordinal);
    }

    public IReadOnlyList<OrganizationRecord> ListOrganizations(RbacPrincipal principal) =>
        _store.ListOrganizations()
            .Where(organization =>
                !string.Equals(organization.Status, "removed", StringComparison.Ordinal)
                && CanSeeOrganization(principal, organization.OrganizationId))
            .ToArray();

    public string? EffectiveActiveOrganizationId(RbacPrincipal principal)
    {
        if (!IsActive(principal))
        {
            return null;
        }

        if (principal.IsService)
        {
            var service = _store.GetServiceIdentityById(principal.Id);
            if (service is null)
            {
                return null;
            }

            var serviceOrganization = _store.GetOrganization(service.OrganizationId);
            return serviceOrganization is not null
                && string.Equals(serviceOrganization.Status, "active", StringComparison.Ordinal)
                && CanSeeOrganization(principal, service.OrganizationId)
                    ? service.OrganizationId
                    : null;
        }

        if (!string.IsNullOrWhiteSpace(principal.OrganizationId))
        {
            var bound = _store.GetOrganization(principal.OrganizationId);
            return bound is not null
                && string.Equals(bound.Status, "active", StringComparison.Ordinal)
                && CanSeeOrganization(principal, principal.OrganizationId)
                    ? principal.OrganizationId
                    : null;
        }

        var stored = _store.GetUserActiveOrganization(principal.Id);
        if (!string.IsNullOrWhiteSpace(stored))
        {
            var organization = _store.GetOrganization(stored);
            if (organization is not null
                && string.Equals(organization.Status, "active", StringComparison.Ordinal)
                && CanSeeOrganization(principal, stored))
            {
                return stored;
            }
        }

        return _store.ListOrganizations()
            .FirstOrDefault(organization =>
                string.Equals(organization.Status, "active", StringComparison.Ordinal)
                && CanSeeOrganization(principal, organization.OrganizationId))
            ?.OrganizationId;
    }

    public OrganizationRecord? ActiveOrganization(RbacPrincipal principal)
    {
        var organizationId = EffectiveActiveOrganizationId(principal);
        return organizationId is null ? null : _store.GetOrganization(organizationId);
    }

    public bool TrySetActiveOrganization(RbacPrincipal principal, string organizationId)
    {
        if (!principal.IsUser || !string.IsNullOrWhiteSpace(principal.OrganizationId))
        {
            return false;
        }

        var organization = _store.GetOrganization(organizationId);
        if (organization is null
            || !string.Equals(organization.Status, "active", StringComparison.Ordinal)
            || !CanSeeOrganization(principal, organizationId))
        {
            return false;
        }

        _store.SetUserActiveOrganization(principal.Id, organizationId);
        return true;
    }

    public bool IsProjectVisible(RbacPrincipal principal, ProjectRecord project)
    {
        if (!IsActive(principal))
        {
            return false;
        }

        var organizationId = EffectiveOrganizationId(project);
        if (!CanSeeOrganization(principal, organizationId))
        {
            return false;
        }

        var organization = _store.GetOrganization(organizationId);
        if (organization is null
            || !string.Equals(organization.Status, "active", StringComparison.Ordinal))
        {
            return false;
        }

        if (!string.Equals(
                EffectiveActiveOrganizationId(principal),
                organizationId,
                StringComparison.Ordinal))
        {
            return false;
        }

        if (principal.IsUser
            && string.Equals(
                EffectiveProjectOwner(project),
                principal.Id,
                StringComparison.Ordinal))
        {
            return true;
        }

        return _store.HasActiveOrganizationRole(
                organizationId,
                principal.Type,
                principal.Id)
            || _store.HasActiveProjectRole(
                project.ProjectId,
                principal.Type,
                principal.Id);
    }

    public IReadOnlySet<string> ProjectPermissions(
        RbacPrincipal principal,
        ProjectRecord project)
    {
        if (!IsProjectVisible(principal, project))
        {
            return EmptySet();
        }

        var organizationId = EffectiveOrganizationId(project);
        var permissions = new HashSet<string>(
            OrganizationPermissions(principal, organizationId)
                .Where(permission => RbacPermissions.ProjectScoped.Contains(permission)),
            StringComparer.Ordinal);
        var projectAssignments = _store.GetActiveProjectAssignmentsForPrincipal(
            project.ProjectId,
            principal.Type,
            principal.Id);
        var roles = projectAssignments
            .Where(item => string.Equals(
                item.OrganizationId,
                organizationId,
                StringComparison.Ordinal))
            .Select(item => item.RoleId);
        permissions.UnionWith(RbacCatalog.PermissionsForRoles(roles)
            .Where(permission => RbacPermissions.ProjectScoped.Contains(permission)));
        if (principal.IsUser
            && string.Equals(
                EffectiveProjectOwner(project),
                principal.Id,
                StringComparison.Ordinal))
        {
            permissions.UnionWith(RbacCatalog.PermissionsForRole(RbacRoles.Owner)
                .Where(permission => RbacPermissions.ProjectScoped.Contains(permission)));
        }

        return FilterByScope(principal, permissions);
    }

    public bool HasProjectPermission(
        RbacPrincipal principal,
        ProjectRecord project,
        string permission) =>
        ProjectPermissions(principal, project).Contains(permission, StringComparer.Ordinal);

    public bool HasProjectPermission(
        RbacPrincipal principal,
        string projectId,
        string permission)
    {
        if (string.IsNullOrWhiteSpace(projectId))
        {
            return false;
        }

        var project = _projects.Get(projectId);
        return project is not null && HasProjectPermission(principal, project, permission);
    }

    public bool CanSeeProject(RbacPrincipal principal, string projectId)
    {
        var project = string.IsNullOrWhiteSpace(projectId) ? null : _projects.Get(projectId);
        return project is not null && IsProjectVisible(principal, project);
    }

    public ProjectRecord? GetProject(string projectId) =>
        string.IsNullOrWhiteSpace(projectId) ? null : _projects.Get(projectId);

    public IReadOnlySet<string> AccessibleProjectIds(
        RbacPrincipal principal,
        string permission)
    {
        var ids = new HashSet<string>(StringComparer.Ordinal);
        if (!IsActive(principal))
        {
            return ids;
        }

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
                if (HasProjectPermission(principal, summary.Project, permission))
                {
                    ids.Add(summary.Project.ProjectId);
                }
            }

            if (page.Count < pageSize)
            {
                break;
            }

            offset += page.Count;
        }

        return ids;
    }

    /// <summary>
    /// Permission check for routes without a project id. Installation
    /// permissions belong only to the installation owner; organization and
    /// project permissions come from the matching scope assignments.
    /// </summary>
    public bool HasAnyPermission(RbacPrincipal principal, string permission)
    {
        if (!IsActive(principal) || !AllowsScope(principal, permission))
        {
            return false;
        }

        if (permission == RbacPermissions.OrganizationCreate)
        {
            return principal.IsUser;
        }

        if (RbacPermissions.InstallationScoped.Contains(permission))
        {
            return IsInstallationOwner(principal);
        }

        var activeOrganizationId = EffectiveActiveOrganizationId(principal);
        if (activeOrganizationId is null)
        {
            return false;
        }

        if (RbacPermissions.OrganizationScoped.Contains(permission)
            || !RbacPermissions.ProjectScoped.Contains(permission))
        {
            return HasOrganizationPermission(principal, activeOrganizationId, permission);
        }

        if (HasOrganizationPermission(principal, activeOrganizationId, permission))
        {
            return true;
        }

        var assignments = _store.GetAllActiveAssignmentsForPrincipal(
            principal.Type,
            principal.Id);
        foreach (var assignment in assignments)
        {
            if (!string.Equals(assignment.OrganizationId, activeOrganizationId, StringComparison.Ordinal)
                || !string.Equals(assignment.ScopeType, "project", StringComparison.Ordinal)
                || !RbacCatalog.PermissionsForRoles([assignment.RoleId])
                    .Contains(permission, StringComparer.Ordinal))
            {
                continue;
            }

            var project = _projects.Get(assignment.ScopeId);
            if (project is not null && IsProjectVisible(principal, project))
            {
                return true;
            }
        }

        if (!principal.IsUser
            || !RbacCatalog.PermissionsForRole(RbacRoles.Owner)
                .Contains(permission, StringComparer.Ordinal))
        {
            return false;
        }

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
                        activeOrganizationId,
                        StringComparison.Ordinal)
                    && string.Equals(
                        EffectiveProjectOwner(summary.Project),
                        principal.Id,
                        StringComparison.Ordinal)
                    && IsProjectVisible(principal, summary.Project))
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

    public IReadOnlySet<string> EffectivePermissions(RbacPrincipal principal)
    {
        var permissions = new HashSet<string>(StringComparer.Ordinal);
        if (!IsActive(principal))
        {
            return permissions;
        }

        if (principal.IsUser)
        {
            permissions.Add(RbacPermissions.OrganizationCreate);
        }

        if (IsInstallationOwner(principal))
        {
            permissions.UnionWith(RbacPermissions.InstallationScoped);
        }

        var activeOrganizationId = EffectiveActiveOrganizationId(principal);
        if (activeOrganizationId is not null)
        {
            permissions.UnionWith(
                OrganizationPermissions(principal, activeOrganizationId));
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
                    if (IsProjectVisible(principal, summary.Project))
                    {
                        permissions.UnionWith(ProjectPermissions(principal, summary.Project));
                    }
                }

                if (page.Count < pageSize)
                {
                    break;
                }

                offset += page.Count;
            }
        }
        else
        {
            foreach (var organization in _store.ListOrganizations())
            {
                if (string.Equals(organization.Status, "disabled", StringComparison.Ordinal)
                    && CanSeeOrganization(principal, organization.OrganizationId))
                {
                    permissions.UnionWith(
                        OrganizationPermissions(principal, organization.OrganizationId));
                }
            }
        }

        return FilterByScope(principal, permissions);
    }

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

    private static IReadOnlySet<string> EmptySet() =>
        new HashSet<string>(StringComparer.Ordinal);

    private static bool AllowsScope(RbacPrincipal principal, string permission) =>
        principal.ScopePermissions is null
        || principal.ScopePermissions.Contains(permission, StringComparer.Ordinal);

    private static IReadOnlySet<string> FilterByScope(
        RbacPrincipal principal,
        IReadOnlySet<string> permissions) =>
        principal.ScopePermissions is null
            ? permissions
            : permissions
                .Where(permission => principal.ScopePermissions.Contains(
                    permission,
                    StringComparer.Ordinal))
                .ToHashSet(StringComparer.Ordinal);

    private static int RoleSort(string role) => role switch
    {
        RbacRoles.Owner => 0,
        RbacRoles.Administrator => 1,
        RbacRoles.Manager => 2,
        RbacRoles.Contributor => 3,
        RbacRoles.Viewer => 4,
        _ => 5,
    };
}
