using StoryForge.App.Security;
using StoryForge.Reporting;

namespace StoryForge.App.Web.Reporting;

/// <summary>
/// Adapts the existing RBAC service to the reporting provider authority
/// boundary. Callers must hold reporting read for the organization and project
/// read plus reporting read for project-scoped providers.
/// </summary>
internal sealed class ReportingRbacDataAuthorizer : IReportDataAuthorizer
{
    private readonly RbacService _rbac;
    private readonly RbacPrincipal _principal;

    public ReportingRbacDataAuthorizer(RbacService rbac, RbacPrincipal principal)
    {
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(principal);
        _rbac = rbac;
        _principal = principal;
    }

    public void DemandOrganization(string organizationId)
    {
        if (!_rbac.HasOrganizationPermission(
                _principal,
                organizationId,
                RbacPermissions.ReportingRead)
            || !_rbac.HasOrganizationPermission(
                _principal,
                organizationId,
                RbacPermissions.OperationsRead))
        {
            throw Forbidden();
        }
    }

    public void DemandProject(string organizationId, string projectId)
    {
        var project = _rbac.GetProject(projectId);
        if (project is null
            || !string.Equals(
                RbacService.EffectiveOrganizationId(project),
                organizationId,
                StringComparison.Ordinal)
            || !_rbac.HasProjectPermission(
                _principal,
                project,
                RbacPermissions.ReportingRead)
            || !_rbac.HasProjectPermission(
                _principal,
                project,
                RbacPermissions.ProjectRead))
        {
            throw Forbidden();
        }
    }

    private static ReportingValidationException Forbidden() =>
        new(
            ReportingErrorContract.ProblemFor(ReportingErrorCodes.GenerationForbidden).Message,
            ReportingErrorCodes.GenerationForbidden);
}
