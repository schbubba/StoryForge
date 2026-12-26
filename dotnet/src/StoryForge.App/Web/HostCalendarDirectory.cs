using StoryForge.App.Security;
using StoryForge.Calendar;
using StoryForge.Conductor.Projects;
using StoryForge.Core.Organizations;

namespace StoryForge.App.Web;

/// <summary>
/// Narrow host adapter for cross-store calendar scope checks. The calendar
/// module never reads app.db or runs.db; this adapter resolves active users,
/// active organizations and project ownership through their owning stores.
/// </summary>
internal sealed class HostCalendarDirectory : ICalendarDirectoryPort
{
    private readonly SecurityStore _security;
    private readonly ProjectStore _projects;

    public HostCalendarDirectory(SecurityStore security, ProjectStore projects)
    {
        ArgumentNullException.ThrowIfNull(security);
        ArgumentNullException.ThrowIfNull(projects);
        _security = security;
        _projects = projects;
    }

    public bool IsActiveOrganization(string organizationId)
    {
        var organization = _security.GetOrganization(organizationId);
        return organization is not null
            && string.Equals(organization.Status, "active", StringComparison.Ordinal);
    }

    public bool IsActiveOrganizationUser(string organizationId, string userId)
    {
        if (!IsActiveOrganization(organizationId))
        {
            return false;
        }

        return _security.GetOrganizationMembers(organizationId).Any(member =>
            string.Equals(member.UserId, userId, StringComparison.Ordinal)
            && string.Equals(member.Status, "active", StringComparison.Ordinal));
    }

    public bool ProjectBelongsToOrganization(string organizationId, string projectId)
    {
        var project = _projects.Get(projectId);
        if (project is null)
        {
            return false;
        }

        var ownerOrganizationId = project.OrganizationId ?? OrganizationIds.LocalOrganization;
        return string.Equals(ownerOrganizationId, organizationId, StringComparison.Ordinal);
    }
}
