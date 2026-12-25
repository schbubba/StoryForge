namespace StoryForge.App.Security;

/// <summary>Reporting and organization document route policies.</summary>
internal static partial class RbacRoutePolicy
{
    private static void AddReportingRoutes(Dictionary<string, RbacRequirement> map)
    {
        void Org(string method, string pattern, string permission, bool humanOnly = false) =>
            map[Key(method, pattern)] = new RbacRequirement(
                RbacScopeKind.Organization,
                permission,
                humanOnly);

        void Project(string method, string pattern, string permission, bool humanOnly = false) =>
            map[Key(method, pattern)] = new RbacRequirement(
                RbacScopeKind.Project,
                permission,
                humanOnly);

        // Organization document routes. Only an organization role with
        // reporting.read grants access; project membership alone never does.
        Org("GET", "/api/organizations/{organizationId}/documents",
            RbacPermissions.ReportingRead);
        Org("GET", "/api/organizations/{organizationId}/documents/{artifactId}/versions/{version:int}",
            RbacPermissions.ReportingRead);
        Org("GET", "/api/organizations/{organizationId}/documents/{artifactId}/versions/{version:int}/content",
            RbacPermissions.ReportingRead);

        // Reporting definitions, templates, branding and generations.
        Org("GET", "/api/organizations/{organizationId}/reporting/catalog",
            RbacPermissions.ReportingRead);
        Org("GET", "/api/organizations/{organizationId}/reporting/definitions",
            RbacPermissions.ReportingRead);
        Org("GET", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}",
            RbacPermissions.ReportingRead);
        Org("GET", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}",
            RbacPermissions.ReportingRead);
        Org("POST", "/api/organizations/{organizationId}/reporting/definitions",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("PUT", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}/publish",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/reporting/definitions/{reportKey}/versions/{version:int}/archive",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("GET", "/api/organizations/{organizationId}/reporting/templates",
            RbacPermissions.ReportingRead);
        Org("GET", "/api/organizations/{organizationId}/reporting/templates/{templateKey}",
            RbacPermissions.ReportingRead);
        Org("GET", "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}",
            RbacPermissions.ReportingRead);
        Org("POST", "/api/organizations/{organizationId}/reporting/templates",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("PUT", "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}/publish",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/reporting/templates/{templateKey}/versions/{version:int}/archive",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("GET", "/api/organizations/{organizationId}/reporting/branding",
            RbacPermissions.ReportingRead);
        Org("PUT", "/api/organizations/{organizationId}/reporting/branding",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("GET", "/api/organizations/{organizationId}/reporting/projects/{projectId}/template",
            RbacPermissions.ReportingRead);
        Org("PUT", "/api/organizations/{organizationId}/reporting/projects/{projectId}/template",
            RbacPermissions.ReportingManage, humanOnly: true);
        Org("GET", "/api/organizations/{organizationId}/reporting/generations",
            RbacPermissions.ReportingRead);
        Org("GET", "/api/organizations/{organizationId}/reporting/generations/{generationId}",
            RbacPermissions.ReportingRead);
        Org("GET", "/api/organizations/{organizationId}/reporting/generations/{generationId}/download",
            RbacPermissions.ReportingRead);
        Org("POST", "/api/organizations/{organizationId}/reporting/preview",
            RbacPermissions.ReportingGenerate, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/reporting/generations",
            RbacPermissions.ReportingGenerate, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/reporting/generations/{generationId}/refresh",
            RbacPermissions.ReportingGenerate, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/reporting/generations/{generationId}/regenerate",
            RbacPermissions.ReportingGenerate, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/reporting/generations/{generationId}/cancel",
            RbacPermissions.ReportingGenerate, humanOnly: true);
        Project("GET", "/api/projects/{projectId}/reporting/catalog",
            RbacPermissions.ReportingRead);
        Project("GET", "/api/projects/{projectId}/reporting/definitions",
            RbacPermissions.ReportingRead);
        Project("GET", "/api/projects/{projectId}/reporting/generations",
            RbacPermissions.ReportingRead);
        Project("GET", "/api/projects/{projectId}/reporting/generations/{generationId}",
            RbacPermissions.ReportingRead);
        Project("GET", "/api/projects/{projectId}/reporting/generations/{generationId}/download",
            RbacPermissions.ReportingRead);
        Project("POST", "/api/projects/{projectId}/reporting/preview",
            RbacPermissions.ReportingGenerate, humanOnly: true);
        Project("POST", "/api/projects/{projectId}/reporting/generations",
            RbacPermissions.ReportingGenerate, humanOnly: true);
        Project("POST", "/api/projects/{projectId}/reporting/generations/{generationId}/refresh",
            RbacPermissions.ReportingGenerate, humanOnly: true);
        Project("POST", "/api/projects/{projectId}/reporting/generations/{generationId}/regenerate",
            RbacPermissions.ReportingGenerate, humanOnly: true);
        Project("POST", "/api/projects/{projectId}/reporting/generations/{generationId}/cancel",
            RbacPermissions.ReportingGenerate, humanOnly: true);
    }
}
