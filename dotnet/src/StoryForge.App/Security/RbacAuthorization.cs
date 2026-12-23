using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Audit;
using StoryForge.Core.Organizations;

namespace StoryForge.App.Security;

internal enum RbacScopeKind
{
    Authenticated,
    HumanSelf,
    Organization,
    Project,
    ProjectList,
    AnyOrganization,
    ActiveOrganization,
}

internal sealed record RbacRequirement(
    RbacScopeKind Kind,
    string? Permission,
    bool HumanOnly = false,
    bool AgentProjectRead = false);

/// <summary>
/// One central route-to-permission map. Endpoint handlers ask for permission
/// identifiers; no handler checks a role name. Unknown protected routes are
/// denied by default.
/// </summary>
internal static class RbacRoutePolicy
{
    private static readonly IReadOnlyDictionary<string, RbacRequirement> Requirements =
        Build();

    public static bool TryGetRequirement(
        string method,
        string routePattern,
        out RbacRequirement requirement) =>
        Requirements.TryGetValue(Key(method, routePattern), out requirement!);

    public static bool HasPattern(string routePattern) =>
        Requirements.Keys.Any(key =>
            key.EndsWith(" " + routePattern.Trim(), StringComparison.Ordinal));

    public static string Key(string method, string pattern) =>
        $"{method.Trim().ToUpperInvariant()} {pattern.Trim()}";

    private static Dictionary<string, RbacRequirement> Build()
    {
        var map = new Dictionary<string, RbacRequirement>(StringComparer.Ordinal);

        void Add(string method, string pattern, RbacScopeKind kind, string? permission = null,
            bool humanOnly = false, bool agentProjectRead = false)
        {
            map[Key(method, pattern)] = new RbacRequirement(
                kind,
                permission,
                humanOnly,
                agentProjectRead);
        }

        void Any(string method, string pattern, string permission, bool humanOnly = false) =>
            Add(method, pattern, RbacScopeKind.AnyOrganization, permission, humanOnly);

        void Org(string method, string pattern, string permission, bool humanOnly = false) =>
            Add(method, pattern, RbacScopeKind.Organization, permission, humanOnly);

        void ActiveOrg(string method, string pattern, string permission, bool humanOnly = false,
            bool agentProjectRead = false) =>
            Add(method, pattern, RbacScopeKind.ActiveOrganization, permission, humanOnly,
                agentProjectRead);

        void Project(string method, string pattern, string permission, bool humanOnly = false) =>
            Add(method, pattern, RbacScopeKind.Project, permission, humanOnly);

        void ProjectList(string method, string pattern, string permission) =>
            Add(method, pattern, RbacScopeKind.ProjectList, permission);

        // Authentication and self-service identity.
        Add("GET", "/api/auth/me", RbacScopeKind.Authenticated);
        Add("POST", "/api/auth/logout", RbacScopeKind.Authenticated);
        Add("POST", "/api/auth/password", RbacScopeKind.HumanSelf);
        Any("GET", "/api/auth/devices", RbacPermissions.AuthManage, humanOnly: true);
        Any("DELETE", "/api/auth/devices/{id}", RbacPermissions.AuthManage, humanOnly: true);
        Any("GET", "/api/auth/tokens", RbacPermissions.AuthManage, humanOnly: true);
        Any("POST", "/api/auth/tokens", RbacPermissions.AuthManage, humanOnly: true);
        Any("DELETE", "/api/auth/tokens/{id}", RbacPermissions.AuthManage, humanOnly: true);
        Any("POST", "/api/auth/pairing-codes", RbacPermissions.AuthManage, humanOnly: true);
        Add("GET", "/api/user/preferences", RbacScopeKind.HumanSelf);
        Add("PATCH", "/api/user/preferences", RbacScopeKind.HumanSelf);

        // Organizations and membership.
        Add("GET", "/api/organizations", RbacScopeKind.Authenticated);
        Add("GET", "/api/organizations/active", RbacScopeKind.HumanSelf);
        Add("PUT", "/api/organizations/active", RbacScopeKind.HumanSelf);
        Any("POST", "/api/organizations", RbacPermissions.OrganizationCreate, humanOnly: true);
        Org("GET", "/api/organizations/{organizationId}", RbacPermissions.OrganizationRead);
        Org("PATCH", "/api/organizations/{organizationId}", RbacPermissions.OrganizationUpdate,
            humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/disable",
            RbacPermissions.OrganizationRemove, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/enable",
            RbacPermissions.OrganizationRemove, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/remove",
            RbacPermissions.OrganizationRemove, humanOnly: true);
        Add("POST", "/api/organizations/{organizationId}/leave", RbacScopeKind.HumanSelf);
        Org("GET", "/api/organizations/{organizationId}/invitations",
            RbacPermissions.OrganizationMembersRead, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/invitations",
            RbacPermissions.OrganizationMembersManage, humanOnly: true);
        Org("DELETE", "/api/organizations/{organizationId}/invitations/{invitationId}",
            RbacPermissions.OrganizationMembersManage, humanOnly: true);
        Add("GET", "/api/invitations", RbacScopeKind.HumanSelf);
        Add("POST", "/api/invitations/{invitationId}/accept", RbacScopeKind.HumanSelf);
        Add("POST", "/api/invitations/{invitationId}/reject", RbacScopeKind.HumanSelf);
        Org("GET", "/api/organizations/{organizationId}/members",
            RbacPermissions.OrganizationMembersRead, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/members",
            RbacPermissions.OrganizationMembersManage, humanOnly: true);
        Org("PUT", "/api/organizations/{organizationId}/members/{userId}",
            RbacPermissions.OrganizationMembersManage, humanOnly: true);
        Org("DELETE", "/api/organizations/{organizationId}/members/{userId}",
            RbacPermissions.OrganizationMembersManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/users",
            RbacPermissions.OrganizationMembersManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/ownership",
            RbacPermissions.OrganizationOwnershipTransfer, humanOnly: true);

        // Service identities.
        Org("GET", "/api/organizations/{organizationId}/service-identities",
            RbacPermissions.OrganizationServiceIdentitiesRead, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/service-identities",
            RbacPermissions.OrganizationServiceIdentitiesManage, humanOnly: true);
        Org("GET", "/api/organizations/{organizationId}/service-identities/{serviceIdentityId}",
            RbacPermissions.OrganizationServiceIdentitiesRead, humanOnly: true);
        Org("PATCH", "/api/organizations/{organizationId}/service-identities/{serviceIdentityId}",
            RbacPermissions.OrganizationServiceIdentitiesManage, humanOnly: true);
        Org("DELETE", "/api/organizations/{organizationId}/service-identities/{serviceIdentityId}",
            RbacPermissions.OrganizationServiceIdentitiesManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/service-identities/{serviceIdentityId}/rotate",
            RbacPermissions.OrganizationServiceIdentitiesManage, humanOnly: true);
        Org("PUT", "/api/organizations/{organizationId}/service-identities/{serviceIdentityId}/roles",
            RbacPermissions.OrganizationServiceIdentitiesManage, humanOnly: true);

        // Agents.
        Add("GET", "/api/agents/me", RbacScopeKind.Authenticated);
        Org("GET", "/api/organizations/{organizationId}/agents",
            RbacPermissions.OrganizationAgentsRead, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/agents",
            RbacPermissions.OrganizationAgentsManage, humanOnly: true);
        Org("GET", "/api/organizations/{organizationId}/agents/{agentId}",
            RbacPermissions.OrganizationAgentsRead, humanOnly: true);
        Org("PATCH", "/api/organizations/{organizationId}/agents/{agentId}",
            RbacPermissions.OrganizationAgentsManage, humanOnly: true);
        Org("PUT", "/api/organizations/{organizationId}/agents/{agentId}/roles",
            RbacPermissions.OrganizationAgentsManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/agents/{agentId}/disable",
            RbacPermissions.OrganizationAgentsManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/agents/{agentId}/enable",
            RbacPermissions.OrganizationAgentsManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/agents/{agentId}/revoke",
            RbacPermissions.OrganizationAgentsManage, humanOnly: true);
        Org("POST", "/api/organizations/{organizationId}/agents/{agentId}/rotate",
            RbacPermissions.OrganizationAgentsManage, humanOnly: true);
        Org("GET", "/api/organizations/{organizationId}/agents/{agentId}/revisions/{revision:int}",
            RbacPermissions.OrganizationAgentsRead, humanOnly: true);

        // Projects and project members.
        ProjectList("GET", "/api/projects", RbacPermissions.ProjectRead);
        Any("POST", "/api/projects", RbacPermissions.ProjectCreate);
        Project("GET", "/api/projects/{projectId}", RbacPermissions.ProjectRead);
        Project("PATCH", "/api/projects/{projectId}", RbacPermissions.ProjectUpdate);
        Project("POST", "/api/projects/{projectId}/archive", RbacPermissions.ProjectArchive);
        Project("POST", "/api/projects/{projectId}/restore", RbacPermissions.ProjectRestore);
        Project("GET", "/api/projects/{projectId}/approvals", RbacPermissions.ProjectRead);
        Project("GET", "/api/projects/{projectId}/runs", RbacPermissions.ProjectRead);
        Project("GET", "/api/projects/{projectId}/artifacts", RbacPermissions.ArtifactRead);
        Project("GET", "/api/projects/{projectId}/revisions", RbacPermissions.ArtifactRead);
        Project("POST", "/api/projects/{projectId}/uploads", RbacPermissions.ArtifactWrite);
        Project("GET", "/api/projects/{projectId}/uploads/{artifactId}",
            RbacPermissions.ArtifactRead);
        Project("POST", "/api/projects/{projectId}/exports", RbacPermissions.ProjectExport);
        Project("GET", "/api/projects/{projectId}/members", RbacPermissions.ProjectMembersRead,
            humanOnly: true);
        Project("PUT", "/api/projects/{projectId}/members/{userId}",
            RbacPermissions.ProjectMembersManage, humanOnly: true);
        Project("DELETE", "/api/projects/{projectId}/members/{userId}",
            RbacPermissions.ProjectMembersManage, humanOnly: true);
        Project("PUT", "/api/projects/{projectId}/service-identities/{serviceIdentityId}",
            RbacPermissions.ProjectMembersManage, humanOnly: true);
        Project("DELETE", "/api/projects/{projectId}/service-identities/{serviceIdentityId}",
            RbacPermissions.ProjectMembersManage, humanOnly: true);
        Project("POST", "/api/projects/{projectId}/transfer",
            RbacPermissions.ProjectOwnershipTransfer, humanOnly: true);
        Project("GET", "/api/projects/{projectId}/connections",
            RbacPermissions.ProjectConnectionsRead, humanOnly: true);
        Project("PUT", "/api/projects/{projectId}/connections/{connectionId}",
            RbacPermissions.ProjectConnectionsManage, humanOnly: true);
        Project("DELETE", "/api/projects/{projectId}/connections/{connectionId}",
            RbacPermissions.ProjectConnectionsManage, humanOnly: true);

        // QA routes.
        Project("GET", "/api/projects/{projectId}/qa", RbacPermissions.ProjectRead);
        Project("GET", "/api/projects/{projectId}/qa/status", RbacPermissions.ProjectRead);
        Project("POST", "/api/projects/{projectId}/qa/reports", RbacPermissions.WorkflowExecute);
        Project("POST", "/api/projects/{projectId}/qa/gate", RbacPermissions.WorkflowExecute);
        Project("POST", "/api/projects/{projectId}/qa/judgments", RbacPermissions.WorkflowExecute);
        Project("POST", "/api/projects/{projectId}/qa/calibration", RbacPermissions.WorkflowExecute);
        Project("POST", "/api/projects/{projectId}/qa/reviews", RbacPermissions.WorkflowExecute);

        // Runs, batches, artifacts and exports.
        ProjectList("GET", "/api/runs", RbacPermissions.ProjectRead);
        Any("POST", "/api/runs", RbacPermissions.WorkflowExecute);
        Project("GET", "/api/runs/{runId}", RbacPermissions.ProjectRead);
        Project("GET", "/api/runs/{runId}/artifacts", RbacPermissions.ArtifactRead);
        Project("GET", "/api/runs/{runId}/steps", RbacPermissions.ProjectRead);
        Project("GET", "/api/runs/{runId}/events", RbacPermissions.ProjectRead);
        Project("POST", "/api/runs/{runId}/retry", RbacPermissions.WorkflowExecute);
        Project("POST", "/api/runs/{runId}/steps/{stepId}/retry", RbacPermissions.WorkflowExecute);
        Project("POST", "/api/runs/{runId}/resume", RbacPermissions.WorkflowExecute);
        Project("POST", "/api/runs/{runId}/cancel", RbacPermissions.WorkflowExecute);
        Project("POST", "/api/runs/{runId}/steps/{stepId}/decision",
            RbacPermissions.ApprovalReview);
        ProjectList("GET", "/api/batches", RbacPermissions.ProjectRead);
        Any("POST", "/api/batches", RbacPermissions.WorkflowExecute);
        Project("GET", "/api/batches/{batchId}", RbacPermissions.ProjectRead);
        Project("POST", "/api/batches/{batchId}/cancel", RbacPermissions.WorkflowExecute);
        Project("GET", "/api/artifacts/{artifactId}/versions/{version:int}",
            RbacPermissions.ArtifactRead);
        Project("GET", "/api/artifacts/{artifactId}/versions/{version:int}/content",
            RbacPermissions.ArtifactRead);
        Project("GET", "/api/artifacts/{artifactId}/versions/{version:int}/diff",
            RbacPermissions.ArtifactRead);
        Project("POST", "/api/artifacts/{artifactId}/versions/{version:int}/decision",
            RbacPermissions.ApprovalReview);
        Project("GET", "/api/artifacts/{artifactId}/versions/{version:int}/ratings",
            RbacPermissions.ArtifactRead);
        Project("POST", "/api/artifacts/{artifactId}/versions/{version:int}/ratings",
            RbacPermissions.ArtifactWrite);
        Project("POST", "/api/artifacts/{artifactId}/versions/{version:int}/revisions",
            RbacPermissions.ArtifactWrite);
        Project("POST", "/api/revisions/{revisionId}/accept", RbacPermissions.ApprovalReview);
        Project("POST", "/api/revisions/{revisionId}/reject", RbacPermissions.ApprovalReview);
        Project("POST", "/api/revisions/{revisionId}/rollback", RbacPermissions.ApprovalReview);
        Project("GET", "/api/exports/{exportId}", RbacPermissions.ArtifactRead);

        // Workflows and connections.
        ActiveOrg("GET", "/api/workflows", RbacPermissions.WorkflowRead,
            agentProjectRead: true);
        Any("GET", "/api/workflows/{id}/{version}", RbacPermissions.WorkflowRead);
        Any("GET", "/api/workflows/{id}/{version}/export", RbacPermissions.WorkflowRead);
        ActiveOrg("POST", "/api/workflows/validate", RbacPermissions.WorkflowRead);
        ActiveOrg("GET", "/api/workflow-contracts", RbacPermissions.WorkflowRead,
            agentProjectRead: true);
        ActiveOrg("GET", "/api/workflow-builder/templates", RbacPermissions.WorkflowRead);
        ActiveOrg("GET", "/api/workflow-builder/drafts", RbacPermissions.WorkflowRead);
        ActiveOrg("POST", "/api/workflow-builder/drafts", RbacPermissions.WorkflowWrite);
        ActiveOrg("GET", "/api/workflow-builder/drafts/{draftId}", RbacPermissions.WorkflowRead);
        ActiveOrg("PUT", "/api/workflow-builder/drafts/{draftId}", RbacPermissions.WorkflowWrite);
        ActiveOrg("DELETE", "/api/workflow-builder/drafts/{draftId}", RbacPermissions.WorkflowWrite);
        ActiveOrg("POST", "/api/workflow-builder/drafts/{draftId}/validate", RbacPermissions.WorkflowRead);
        ActiveOrg("GET", "/api/workflow-builder/drafts/{draftId}/export", RbacPermissions.WorkflowRead);
        ActiveOrg("POST", "/api/workflow-builder/drafts/{draftId}/publish", RbacPermissions.WorkflowWrite);
        ActiveOrg("POST", "/api/workflow-builder/import", RbacPermissions.WorkflowWrite);
        ActiveOrg("GET", "/api/workflow-builder/versions/{id}", RbacPermissions.WorkflowRead);
        Any("POST", "/api/workflow-builder/drafts/{draftId}/test", RbacPermissions.WorkflowExecute);
        Any("GET", "/api/connections", RbacPermissions.ConnectionRead, humanOnly: true);
        Any("POST", "/api/connections", RbacPermissions.ConnectionManage, humanOnly: true);
        Any("PATCH", "/api/connections/{connectionId}", RbacPermissions.ConnectionManage,
            humanOnly: true);
        Any("DELETE", "/api/connections/{connectionId}", RbacPermissions.ConnectionManage,
            humanOnly: true);
        Any("PUT", "/api/connections/{connectionId}/credential",
            RbacPermissions.ConnectionManage, humanOnly: true);
        Any("POST", "/api/connections/{connectionId}/verify",
            RbacPermissions.ConnectionManage, humanOnly: true);

        // Operations Phase 1 route families. Handlers arrive with their slices;
        // an unregistered operations route stays denied by default.
        Any("GET", "/api/operations", RbacPermissions.OperationsRead);
        Any("POST", "/api/operations", RbacPermissions.OperationsWrite);
        Any("GET", "/api/operations/{operationId}", RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/{operationId}", RbacPermissions.OperationsWrite);
        Any("POST", "/api/operations/{operationId}/transition",
            RbacPermissions.OperationsWrite);
        Any("POST", "/api/operations/{operationId}/close",
            RbacPermissions.OperationsWrite);
        Any("POST", "/api/operations/{operationId}/cancel",
            RbacPermissions.OperationsWrite);
        Any("POST", "/api/operations/{operationId}/runs",
            RbacPermissions.OperationsWrite);
        Any("GET", "/api/operations/{operationId}/runs",
            RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/{operationId}/evidence",
            RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/events", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/events/stream", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/rules", RbacPermissions.OperationsRulesRead,
            humanOnly: true);
        Any("POST", "/api/operations/rules", RbacPermissions.OperationsRulesManage,
            humanOnly: true);
        Any("POST", "/api/operations/rules/validate",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("GET", "/api/operations/rules/{ruleId}", RbacPermissions.OperationsRulesRead,
            humanOnly: true);
        Any("POST", "/api/operations/rules/{ruleId}/versions",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("POST", "/api/operations/rules/{ruleId}/versions/{version:int}/validate",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("POST", "/api/operations/rules/{ruleId}/enable",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("POST", "/api/operations/rules/{ruleId}/disable",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("POST", "/api/operations/rules/{ruleId}/test",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("GET", "/api/operations/triggers", RbacPermissions.OperationsRulesRead,
            humanOnly: true);
        Any("GET", "/api/operations/triggers/{triggerId}",
            RbacPermissions.OperationsRulesRead, humanOnly: true);
        Any("PATCH", "/api/operations/triggers/{triggerId}",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("POST", "/api/operations/triggers/{triggerId}/retry",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("GET", "/api/operations/automation-identity",
            RbacPermissions.OperationsRulesRead, humanOnly: true);
        Any("PUT", "/api/operations/automation-identity",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("DELETE", "/api/operations/automation-identity",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("GET", "/api/operations/rule-runs", RbacPermissions.OperationsRulesRead,
            humanOnly: true);
        Any("GET", "/api/operations/rule-runs/{ruleRunId}",
            RbacPermissions.OperationsRulesRead, humanOnly: true);
        Any("POST", "/api/operations/rule-runs/{ruleRunId}/retry",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("GET", "/api/operations/failures",
            RbacPermissions.OperationsRulesRead, humanOnly: true);
        Any("GET", "/api/operations/timeline", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/organization-time-zone", RbacPermissions.OperationsRead);
        Any("PUT", "/api/operations/organization-time-zone",
            RbacPermissions.OperationsResourcesManage, humanOnly: true);
        Any("GET", "/api/operations/calendars", RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/calendars",
            RbacPermissions.OperationsResourcesManage, humanOnly: true);
        Any("GET", "/api/operations/calendars/{calendarId}", RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/calendars/{calendarId}",
            RbacPermissions.OperationsResourcesManage, humanOnly: true);
        Any("DELETE", "/api/operations/calendars/{calendarId}",
            RbacPermissions.OperationsResourcesManage, humanOnly: true);
        Any("GET", "/api/operations/resource-types", RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/resource-types",
            RbacPermissions.OperationsResourcesManage, humanOnly: true);
        Any("GET", "/api/operations/resource-types/{resourceTypeId}",
            RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/resource-types/{resourceTypeId}",
            RbacPermissions.OperationsResourcesManage, humanOnly: true);
        Any("DELETE", "/api/operations/resource-types/{resourceTypeId}",
            RbacPermissions.OperationsResourcesManage, humanOnly: true);
        Any("GET", "/api/operations/resources", RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/resources",
            RbacPermissions.OperationsResourcesManage, humanOnly: true);
        Any("GET", "/api/operations/resources/{resourceId}",
            RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/resources/{resourceId}",
            RbacPermissions.OperationsResourcesManage, humanOnly: true);
        Any("DELETE", "/api/operations/resources/{resourceId}",
            RbacPermissions.OperationsResourcesManage, humanOnly: true);
        Any("GET", "/api/operations/resources/{resourceId}/availability",
            RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/resources/{resourceId}/alternatives",
            RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/reservations", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/reservations/{reservationSetId}",
            RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/reservations",
            RbacPermissions.OperationsReservationsWrite);
        Any("POST", "/api/operations/reservations/{reservationSetId}/confirm",
            RbacPermissions.OperationsReservationsWrite);
        Any("POST", "/api/operations/reservations/{reservationSetId}/move",
            RbacPermissions.OperationsReservationsWrite);
        Any("POST", "/api/operations/reservations/{reservationSetId}/cancel",
            RbacPermissions.OperationsReservationsWrite);
        Any("POST", "/api/operations/reservations/{reservationSetId}/fulfill",
            RbacPermissions.OperationsReservationsWrite);
        Any("POST", "/api/operations/reservations/{reservationSetId}/mark-no-show",
            RbacPermissions.OperationsReservationsWrite);
        Any("GET", "/api/operations/risk-policy", RbacPermissions.OperationsRead);
        Any("PUT", "/api/operations/risk-policy",
            RbacPermissions.OperationsRulesManage, humanOnly: true);
        Any("GET", "/api/operations/views/at-risk", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/views/bottlenecks", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/home", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/reports/summary", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/related", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/saved-views", RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/saved-views", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/saved-views/{viewId}", RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/saved-views/{viewId}", RbacPermissions.OperationsRead);
        Any("DELETE", "/api/operations/saved-views/{viewId}", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/export", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/today", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/overdue", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/decisions", RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/{operationId}/timeline",
            RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/{operationId}/records",
            RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/{operationId}/records",
            RbacPermissions.OperationsWrite);
        Any("GET", "/api/operations/{operationId}/records/{recordId}",
            RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/{operationId}/records/{recordId}",
            RbacPermissions.OperationsWrite);
        Any("GET", "/api/operations/{operationId}/commitments",
            RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/{operationId}/commitments",
            RbacPermissions.OperationsWrite);
        Any("GET", "/api/operations/{operationId}/commitments/{commitmentId}",
            RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/{operationId}/commitments/{commitmentId}",
            RbacPermissions.OperationsWrite);
        Any("POST", "/api/operations/{operationId}/commitments/{commitmentId}/fulfill",
            RbacPermissions.OperationsWrite);
        Any("POST", "/api/operations/{operationId}/commitments/{commitmentId}/cancel",
            RbacPermissions.OperationsWrite);
        Any("GET", "/api/operations/{operationId}/links",
            RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/{operationId}/links",
            RbacPermissions.OperationsWrite);
        Any("DELETE", "/api/operations/{operationId}/links/{linkId}",
            RbacPermissions.OperationsWrite);
        Any("GET", "/api/operations/parties", RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/parties", RbacPermissions.OperationsWrite);
        Any("GET", "/api/operations/parties/{partyId}", RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/parties/{partyId}", RbacPermissions.OperationsWrite);
        Any("GET", "/api/operations/definition-samples",
            RbacPermissions.OperationsDefinitionsRead, humanOnly: true);
        Any("POST", "/api/operations/definition-samples/import",
            RbacPermissions.OperationsDefinitionsManage, humanOnly: true);
        Any("GET", "/api/operations/operation-types",
            RbacPermissions.OperationsDefinitionsRead, humanOnly: true);
        Any("POST", "/api/operations/operation-types",
            RbacPermissions.OperationsDefinitionsManage, humanOnly: true);
        Any("GET", "/api/operations/operation-types/{typeKey}",
            RbacPermissions.OperationsDefinitionsRead, humanOnly: true);
        Any("POST", "/api/operations/operation-types/{typeKey}/publish",
            RbacPermissions.OperationsDefinitionsManage, humanOnly: true);
        Any("POST", "/api/operations/operation-types/{typeKey}/disable",
            RbacPermissions.OperationsDefinitionsManage, humanOnly: true);
        Any("GET", "/api/operations/record-types",
            RbacPermissions.OperationsDefinitionsRead, humanOnly: true);
        Any("POST", "/api/operations/record-types",
            RbacPermissions.OperationsDefinitionsManage, humanOnly: true);
        Any("GET", "/api/operations/record-types/{typeKey}",
            RbacPermissions.OperationsDefinitionsRead, humanOnly: true);
        Any("POST", "/api/operations/record-types/{typeKey}/publish",
            RbacPermissions.OperationsDefinitionsManage, humanOnly: true);
        Any("POST", "/api/operations/record-types/{typeKey}/disable",
            RbacPermissions.OperationsDefinitionsManage, humanOnly: true);
        Any("GET", "/api/operations/teams", RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/teams",
            RbacPermissions.OperationsWorkAssign);
        Any("GET", "/api/operations/teams/{teamId}",
            RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/teams/{teamId}",
            RbacPermissions.OperationsWorkAssign);
        Any("DELETE", "/api/operations/teams/{teamId}",
            RbacPermissions.OperationsWorkAssign);
        Any("GET", "/api/operations/work-items", RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/work-items",
            RbacPermissions.OperationsWorkWrite);
        Any("GET", "/api/operations/work-items/{workItemId}",
            RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/work-items/{workItemId}",
            RbacPermissions.OperationsWorkWrite);
        Any("POST", "/api/operations/work-items/{workItemId}/transition",
            RbacPermissions.OperationsWorkWrite);
        Any("GET", "/api/operations/work-items/{workItemId}/events",
            RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/work-items/{workItemId}/timeline",
            RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/work-items/{workItemId}/evidence",
            RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/work-items/{workItemId}/dependencies",
            RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/work-items/{workItemId}/dependencies",
            RbacPermissions.OperationsWorkWrite);
        Any("DELETE", "/api/operations/work-items/{workItemId}/dependencies/{dependsOnWorkItemId}",
            RbacPermissions.OperationsWorkWrite);
        Any("GET", "/api/operations/work-items/{workItemId}/links",
            RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/work-items/{workItemId}/links",
            RbacPermissions.OperationsWorkWrite);
        Any("GET", "/api/operations/work-items/{workItemId}/runs",
            RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/work-items/{workItemId}/runs",
            RbacPermissions.OperationsWorkWrite);
        Any("DELETE", "/api/operations/work-items/{workItemId}/links/{linkId}",
            RbacPermissions.OperationsWorkWrite);
        Any("GET", "/api/operations/work-items/{workItemId}/decisions",
            RbacPermissions.OperationsRead);
        Any("GET", "/api/operations/work-items/{workItemId}/decision",
            RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/work-items/{workItemId}/assign",
            RbacPermissions.OperationsWorkAssign);
        Any("POST", "/api/operations/work-items/{workItemId}/reassign",
            RbacPermissions.OperationsWorkAssign);
        Any("POST", "/api/operations/work-items/{workItemId}/complete",
            RbacPermissions.OperationsWorkWrite);
        Any("POST", "/api/operations/work-items/{workItemId}/cancel",
            RbacPermissions.OperationsWorkWrite);
        Any("POST", "/api/operations/work-items/{workItemId}/decision",
            RbacPermissions.OperationsDecisionReview, humanOnly: true);
        Any("GET", "/api/operations/queues", RbacPermissions.OperationsRead);
        Any("POST", "/api/operations/queues",
            RbacPermissions.OperationsWorkAssign);
        Any("GET", "/api/operations/queues/{queueId}",
            RbacPermissions.OperationsRead);
        Any("PATCH", "/api/operations/queues/{queueId}",
            RbacPermissions.OperationsWorkAssign);
        Any("DELETE", "/api/operations/queues/{queueId}",
            RbacPermissions.OperationsWorkAssign);

        // Integrations administration (human-only) and public inbound callback.
        Any("GET", "/api/operations/integrations",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("POST", "/api/operations/integrations/connections",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("GET", "/api/operations/integrations/connections/{connectionId}",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("PATCH", "/api/operations/integrations/connections/{connectionId}",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("POST", "/api/operations/integrations/connections/{connectionId}/grants",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("PATCH", "/api/operations/integrations/grants/{grantId}",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("POST", "/api/operations/integrations/endpoints",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("PATCH", "/api/operations/integrations/endpoints/{endpointId}",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("GET", "/api/operations/integrations/actions",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("POST", "/api/operations/integrations/actions",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("GET", "/api/operations/integrations/actions/{actionId}",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("POST", "/api/operations/integrations/actions/{actionId}/retry",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);
        Any("POST", "/api/operations/integrations/exceptions/{exceptionId}/resolve",
            RbacPermissions.OperationsIntegrationsManage, humanOnly: true);

        // Host and installation administration.
        Any("GET", "/api/health/ready", RbacPermissions.InstallationRead);
        Any("GET", "/api/settings", RbacPermissions.InstallationRead);
        Any("PATCH", "/api/settings", RbacPermissions.InstallationManage);
        Any("GET", "/api/settings/tls", RbacPermissions.InstallationRead);
        Any("GET", "/api/settings/tls/ca", RbacPermissions.InstallationRead);
        Any("POST", "/api/settings/tls/generate", RbacPermissions.InstallationManage);
        Any("POST", "/api/settings/tls/import", RbacPermissions.InstallationManage);
        Any("GET", "/api/settings/backups", RbacPermissions.InstallationRead);
        Any("POST", "/api/settings/backups", RbacPermissions.InstallationManage);
        Any("GET", "/api/settings/providers", RbacPermissions.InstallationRead);
        Any("PATCH", "/api/settings/providers/{providerId}",
            RbacPermissions.InstallationManage);
        Any("POST", "/api/settings/providers/{providerId}/verify",
            RbacPermissions.InstallationManage);
        Any("PUT", "/api/settings/providers/{providerId}/credential",
            RbacPermissions.InstallationManage);
        Any("GET", "/api/settings/providers/{providerId}/models",
            RbacPermissions.InstallationRead);
        Any("GET", "/api/settings/models", RbacPermissions.InstallationRead);
        Any("POST", "/api/settings/providers/{providerId}/models/{modelId}/load",
            RbacPermissions.InstallationManage);
        Any("POST", "/api/settings/providers/{providerId}/models/{modelId}/unload",
            RbacPermissions.InstallationManage);
        Any("POST", "/api/settings/diagnostics", RbacPermissions.InstallationManage);
        Any("GET", "/api/settings/diagnostics/{bundleId}", RbacPermissions.InstallationManage);
        Any("GET", "/api/diagnostics/occurrences", RbacPermissions.InstallationRead);
        Any("GET", "/api/diagnostics/occurrences/{occurrenceId}",
            RbacPermissions.InstallationRead);
        Any("GET", "/api/diagnostics/fingerprints", RbacPermissions.InstallationRead);

        // Audit trail. Ordinary access uses the RBAC audit permissions in
        // addition to the separate legacy audit credential scopes.
        Any("GET", "/api/audit/events", RbacPermissions.AuditRead);
        Any("GET", "/api/audit/events/{eventId}", RbacPermissions.AuditRead);
        Any("GET", "/api/audit/export", RbacPermissions.AuditExport);
        Any("GET", "/api/audit/integrity", RbacPermissions.AuditRead);
        Any("POST", "/api/audit/retention/purge", RbacPermissions.AuditManage);

        return map;
    }
}

/// <summary>
/// Enforces RBAC after credential authentication. It resolves route resources,
/// hides unknown and forbidden resources behind consistent 404/403 responses,
/// and records denied attempts in the audit trail.
/// </summary>
internal static class RbacAccess
{
    private static readonly string[] PublicPaths =
    [
        "/api/operations/integrations/inbound",
        "/api/auth/login",
        "/api/auth/setup",
        "/api/health",
        "/api/health/ready/summary",
        "/api/info",
        "/pair",
        "/openapi.app.json",
    ];

    public static void UseAuthorization(
        WebApplication app,
        RbacService rbac,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(rbac);

        app.Use(async (context, next) =>
        {
            var path = context.Request.Path.Value ?? "/";
            var isInbound = context.Request.Method.Equals("POST", StringComparison.OrdinalIgnoreCase)
                && path.StartsWith("/api/operations/integrations/inbound/", StringComparison.OrdinalIgnoreCase);
            if (!path.StartsWith("/api", StringComparison.OrdinalIgnoreCase)
                || isInbound
                || PublicPaths.Contains(path, StringComparer.OrdinalIgnoreCase))
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            var identity = context.Items["storivara.identity"] as AuthIdentity;
            if (identity is null)
            {
                await WriteError(
                        context,
                        StatusCodes.Status401Unauthorized,
                        "Authentication required.")
                    .ConfigureAwait(false);
                return;
            }

            var endpoint = context.GetEndpoint();
            if (endpoint is null)
            {
                await next(context).ConfigureAwait(false);
                return;
            }

            var pattern = (endpoint as RouteEndpoint)?.RoutePattern.RawText
                ?? context.Request.Path.Value
                ?? "/";
            if (!RbacRoutePolicy.TryGetRequirement(
                    context.Request.Method,
                    pattern,
                    out var requirement))
            {
                // A known route with another method returns 405, and the UI
                // fallback returns 404 for an unknown API path. Both are
                // routing outcomes, not authorization decisions.
                if (endpoint is not RouteEndpoint)
                {
                    await next(context).ConfigureAwait(false);
                    return;
                }

                if (endpoint is RouteEndpoint routeEndpoint
                    && ((routeEndpoint.RoutePattern.RawText ?? string.Empty)
                            .StartsWith("{*", StringComparison.Ordinal)
                        || RbacRoutePolicy.HasPattern(pattern)))
                {
                    await next(context).ConfigureAwait(false);
                    return;
                }

                await Deny(
                        context,
                        rbac,
                        audit,
                        identity,
                        StatusCodes.Status403Forbidden,
                        "This action is not permitted.",
                        permission: null)
                    .ConfigureAwait(false);
                return;
            }

            var principal = RbacPrincipal.From(identity);
            if (!rbac.IsActive(principal))
            {
                await Deny(
                        context,
                        rbac,
                        audit,
                        identity,
                        StatusCodes.Status403Forbidden,
                        "The principal is not active.",
                        requirement.Permission)
                    .ConfigureAwait(false);
                return;
            }

            if (requirement.HumanOnly
                && string.Equals(identity.PrincipalType, RbacPrincipal.ServiceType,
                    StringComparison.Ordinal))
            {
                await Deny(
                        context,
                        rbac,
                        audit,
                        identity,
                        StatusCodes.Status403Forbidden,
                        "This action is not permitted.",
                        requirement.Permission)
                    .ConfigureAwait(false);
                return;
            }

            if (rbac.DeniesAgentApproval(principal, requirement.Permission))
            {
                await Deny(
                        context,
                        rbac,
                        audit,
                        identity,
                        StatusCodes.Status403Forbidden,
                        "Agent-linked identities cannot approve.",
                        requirement.Permission)
                    .ConfigureAwait(false);
                return;
            }

            switch (requirement.Kind)
            {
                case RbacScopeKind.Authenticated:
                    break;
                case RbacScopeKind.HumanSelf:
                    if (string.Equals(identity.PrincipalType, RbacPrincipal.ServiceType,
                            StringComparison.Ordinal))
                    {
                        await Deny(
                                context,
                                rbac,
                                audit,
                                identity,
                                StatusCodes.Status403Forbidden,
                                "This action is not permitted.",
                                requirement.Permission)
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                case RbacScopeKind.Organization:
                {
                    var organizationId = RouteValue(context, "organizationId");
                    var organization = string.IsNullOrWhiteSpace(organizationId)
                        ? null
                        : rbac.Store.GetOrganization(organizationId);
                    if (organization is null
                        || !rbac.CanSeeOrganization(principal, organization.OrganizationId))
                    {
                        await WriteNotFound(
                                context,
                                $"Organization '{organizationId}' was not found.")
                            .ConfigureAwait(false);
                        return;
                    }

                    if (!rbac.HasOrganizationPermission(
                            principal,
                            organization.OrganizationId,
                            requirement.Permission!))
                    {
                        await Deny(
                                context,
                                rbac,
                                audit,
                                identity,
                                StatusCodes.Status403Forbidden,
                                "You do not have permission to perform this action.",
                                requirement.Permission)
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                }
                case RbacScopeKind.ProjectList:
                {
                    var projectId = context.Request.Query["projectId"].FirstOrDefault();
                    if (!string.IsNullOrWhiteSpace(projectId)
                        && rbac.GetProject(projectId) is { } project)
                    {
                        if (!rbac.IsProjectVisible(principal, project))
                        {
                            await WriteNotFound(
                                    context,
                                    $"Project '{projectId}' was not found.")
                                .ConfigureAwait(false);
                            return;
                        }

                        if (!rbac.HasProjectPermission(
                                principal,
                                project,
                                requirement.Permission!))
                        {
                            await Deny(
                                    context,
                                    rbac,
                                    audit,
                                    identity,
                                    StatusCodes.Status403Forbidden,
                                    "You do not have permission to perform this action.",
                                    requirement.Permission)
                                .ConfigureAwait(false);
                            return;
                        }
                    }

                    break;
                }
                case RbacScopeKind.Project:
                {
                    var projectId = RouteValue(context, "projectId")
                        ?? context.Request.Query["projectId"].FirstOrDefault();
                    var runId = RouteValue(context, "runId");
                    var batchId = RouteValue(context, "batchId");
                    var artifactId = RouteValue(context, "artifactId");
                    var revisionId = RouteValue(context, "revisionId");
                    var exportId = RouteValue(context, "exportId");
                    int? version = int.TryParse(
                        RouteValue(context, "version"),
                        out var parsedVersion)
                        ? parsedVersion
                        : null;
                    var resolvedProjectId = rbac.ResolveProjectIdForRequest(
                        projectId,
                        runId,
                        batchId,
                        artifactId,
                        version,
                        revisionId,
                        exportId);
                    if (string.IsNullOrWhiteSpace(resolvedProjectId))
                    {
                        // A missing/unknown resource id is left for the handler's
                        // own 404. An ambiguous artifact or legacy export without a
                        // sidecar needs a global permission check; the handler still
                        // applies its local-owner or visibility filter.
                        if (!string.IsNullOrWhiteSpace(artifactId)
                            || !string.IsNullOrWhiteSpace(exportId))
                        {
                            if (!rbac.HasAnyPermission(principal, requirement.Permission!))
                            {
                                await Deny(
                                        context,
                                        rbac,
                                        audit,
                                        identity,
                                        StatusCodes.Status403Forbidden,
                                        "You do not have permission to perform this action.",
                                        requirement.Permission)
                                    .ConfigureAwait(false);
                                return;
                            }
                        }

                        break;
                    }

                    var project = rbac.GetProject(resolvedProjectId);
                    if (project is null)
                    {
                        await WriteNotFound(
                                context,
                                $"Project '{resolvedProjectId}' was not found.")
                            .ConfigureAwait(false);
                        return;
                    }

                    if (!rbac.IsProjectVisible(principal, project))
                    {
                        await WriteNotFound(
                                context,
                                ResourceNotFoundMessage(
                                    projectId,
                                    runId,
                                    batchId,
                                    artifactId,
                                    version,
                                    revisionId,
                                    exportId,
                                    resolvedProjectId))
                            .ConfigureAwait(false);
                        return;
                    }

                    if (!rbac.HasProjectPermission(
                            principal,
                            project,
                            requirement.Permission!))
                    {
                        await Deny(
                                context,
                                rbac,
                                audit,
                                identity,
                                StatusCodes.Status403Forbidden,
                                "You do not have permission to perform this action.",
                                requirement.Permission)
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                }
                case RbacScopeKind.AnyOrganization:
                    if (!rbac.HasAnyPermission(principal, requirement.Permission!))
                    {
                        await Deny(
                                context,
                                rbac,
                                audit,
                                identity,
                                StatusCodes.Status403Forbidden,
                                "You do not have permission to perform this action.",
                                requirement.Permission)
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                case RbacScopeKind.ActiveOrganization:
                {
                    var activeOrganizationId = rbac.EffectiveActiveOrganizationId(principal);
                    var allowed = activeOrganizationId is not null
                        && rbac.HasOrganizationPermission(
                            principal,
                            activeOrganizationId,
                            requirement.Permission!);
                    if (!allowed
                        && activeOrganizationId is not null
                        && requirement.AgentProjectRead
                        && rbac.IsAgentLinked(principal)
                        && rbac.HasAnyPermission(principal, requirement.Permission!))
                    {
                        allowed = true;
                    }

                    if (!allowed)
                    {
                        await Deny(
                                context,
                                rbac,
                                audit,
                                identity,
                                StatusCodes.Status403Forbidden,
                                "You do not have permission to perform this action.",
                                requirement.Permission)
                            .ConfigureAwait(false);
                        return;
                    }

                    break;
                }
            }

            await next(context).ConfigureAwait(false);
        });
    }

    private static string ResourceNotFoundMessage(
        string? projectId,
        string? runId,
        string? batchId,
        string? artifactId,
        int? version,
        string? revisionId,
        string? exportId,
        string resolvedProjectId)
    {
        if (!string.IsNullOrWhiteSpace(runId))
        {
            return $"Run '{runId}' was not found.";
        }

        if (!string.IsNullOrWhiteSpace(batchId))
        {
            return $"Batch '{batchId}' was not found.";
        }

        if (!string.IsNullOrWhiteSpace(revisionId))
        {
            return $"Revision '{revisionId}' was not found.";
        }

        if (!string.IsNullOrWhiteSpace(artifactId))
        {
            return version is null
                ? $"Artifact '{artifactId}' was not found."
                : $"Artifact '{artifactId}@{version}' was not found.";
        }

        if (!string.IsNullOrWhiteSpace(exportId))
        {
            return $"Export '{exportId}' was not found.";
        }

        return $"Project '{projectId ?? resolvedProjectId}' was not found.";
    }

    private static async Task Deny(
        HttpContext context,
        RbacService rbac,
        AuditTrail? audit,
        AuthIdentity identity,
        int status,
        string message,
        string? permission)
    {
        RecordDenied(context, audit, identity, message, permission);
        await WriteError(context, status, message).ConfigureAwait(false);
    }

    private static void RecordDenied(
        HttpContext context,
        AuditTrail? audit,
        AuthIdentity identity,
        string reason,
        string? permission)
    {
        if (audit is null)
        {
            return;
        }

        var isService = string.Equals(
            identity.PrincipalType,
            RbacPrincipal.ServiceType,
            StringComparison.Ordinal);
        var actor = new AuditActorRef(
            isService ? "service" : "human",
            null,
            AuditQueryParser.Bound(identity.Actor, 128) ?? "anonymous");
        var path = AuditQueryParser.Bound(context.Request.Path.Value, 200) ?? "/";
        var method = AuditQueryParser.Bound(context.Request.Method, 16) ?? "GET";
        audit.RecordBestEffort(new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            "authorization.request.denied",
            "authorization",
            DateTimeOffset.UtcNow,
            "denied",
            "warning",
            actor,
            null,
            new AuditTargetRef("api_route", path),
            "access",
            reason,
            JsonSerializer.SerializeToElement(
                new { method, path, permission },
                AuditContract.Json),
            new AuditSourceRef(
                AuditService.HostProducer,
                null,
                null,
                null,
                AuditQueryParser.Bound(context.TraceIdentifier, 128),
                null,
                AuditQueryParser.Bound(
                    context.Connection.RemoteIpAddress?.ToString(),
                    128))));
    }

    private static async Task WriteNotFound(HttpContext context, string message) =>
        await WriteError(context, StatusCodes.Status404NotFound, message)
            .ConfigureAwait(false);

    private static async Task WriteError(HttpContext context, int status, string message)
    {
        context.Response.StatusCode = status;
        await context.Response.WriteAsJsonAsync(new { error = message })
            .ConfigureAwait(false);
    }

    private static string? RouteValue(HttpContext context, string name) =>
        context.Request.RouteValues.TryGetValue(name, out var value)
            ? value?.ToString()
            : null;
}

/// <summary>Handler-side authorization helpers for body-based and ambiguous resources.</summary>
internal static class RbacEndpointSupport
{
    public static AuthIdentity? Identity(HttpContext context) =>
        context.Items["storivara.identity"] as AuthIdentity;

    public static bool IsHuman(HttpContext context) =>
        Identity(context) is { PrincipalType: RbacPrincipal.HumanType };

    public static string? UserId(HttpContext context) =>
        IsHuman(context) ? Identity(context)?.UserId : null;

    public static RbacPrincipal? Principal(HttpContext context) =>
        Identity(context) is { } identity ? RbacPrincipal.From(identity) : null;

    public static IResult Forbidden() =>
        Results.Json(
            new { error = "You do not have permission to perform this action." },
            statusCode: StatusCodes.Status403Forbidden);

    public static IResult NotFound(string message) =>
        Results.NotFound(new { error = message });

    public static IResult? RequireOrganization(
        HttpContext context,
        RbacService rbac,
        string? organizationId,
        string permission)
    {
        if (Principal(context) is not { } principal)
        {
            return Results.Json(
                new { error = "Authentication required." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var organization = string.IsNullOrWhiteSpace(organizationId)
            ? null
            : rbac.Store.GetOrganization(organizationId);
        if (organization is null
            || !rbac.CanSeeOrganization(principal, organization.OrganizationId))
        {
            return Results.NotFound(new
            {
                error = $"Organization '{organizationId}' was not found.",
            });
        }

        if (!rbac.HasOrganizationPermission(
                principal,
                organization.OrganizationId,
                permission))
        {
            return Forbidden();
        }

        return null;
    }

    public static IResult? RequireProject(
        HttpContext context,
        RbacService rbac,
        string? projectId,
        string permission)
    {
        if (Principal(context) is not { } principal)
        {
            return Results.Json(
                new { error = "Authentication required." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var project = rbac.GetProject(projectId ?? string.Empty);
        if (project is null || !rbac.IsProjectVisible(principal, project))
        {
            return Results.NotFound(new
            {
                error = $"Project '{projectId}' was not found.",
            });
        }

        if (!rbac.HasProjectPermission(principal, project, permission))
        {
            return Forbidden();
        }

        return null;
    }

    public static IResult? ResolveOrganizationForCreate(
        HttpContext context,
        RbacService rbac,
        string? requestedOrganizationId,
        out string organizationId)
    {
        organizationId = string.Empty;
        if (Principal(context) is not { } principal)
        {
            return Results.Json(
                new { error = "Authentication required." },
                statusCode: StatusCodes.Status401Unauthorized);
        }

        var activeOrganizationId = rbac.EffectiveActiveOrganizationId(principal);
        if (!string.IsNullOrWhiteSpace(requestedOrganizationId))
        {
            if (RequireOrganization(
                    context,
                    rbac,
                    requestedOrganizationId,
                    RbacPermissions.ProjectCreate) is { } problem)
            {
                return problem;
            }

            if (activeOrganizationId is not null
                && !string.Equals(
                    requestedOrganizationId.Trim(),
                    activeOrganizationId,
                    StringComparison.Ordinal))
            {
                return Results.BadRequest(new
                {
                    error = "organizationId must match the active organization.",
                });
            }

            organizationId = requestedOrganizationId.Trim();
            return null;
        }

        if (activeOrganizationId is null
            || !rbac.HasOrganizationPermission(
                principal,
                activeOrganizationId,
                RbacPermissions.ProjectCreate))
        {
            return Forbidden();
        }

        organizationId = activeOrganizationId;
        return null;
    }

    public static string? OwnerIdOf(AuthIdentity? identity) =>
        identity is null
            ? null
            : string.Equals(identity.PrincipalType, RbacPrincipal.ServiceType,
                StringComparison.Ordinal)
                ? identity.DelegatedByUserId
                : identity.UserId;

    public static string? ExecutingServiceIdOf(AuthIdentity? identity) =>
        identity is not null
        && string.Equals(identity.PrincipalType, RbacPrincipal.ServiceType, StringComparison.Ordinal)
            ? identity.ServiceIdentityId
            : null;

    public static RunAgentAttribution RunAgentAttributionOf(
        RbacService? rbac,
        AuthIdentity? identity)
    {
        if (rbac is null
            || identity is null
            || string.IsNullOrWhiteSpace(identity.AgentId)
            || string.IsNullOrWhiteSpace(identity.ServiceIdentityId))
        {
            return RunAgentAttribution.Empty;
        }

        var agent = rbac.Store.GetAgentByServiceIdentityId(identity.ServiceIdentityId);
        if (agent is null
            || !string.Equals(agent.AgentId, identity.AgentId, StringComparison.Ordinal))
        {
            return RunAgentAttribution.Empty;
        }

        return new RunAgentAttribution(
            agent.AgentId,
            agent.Name,
            agent.CurrentInstructionRevision,
            agent.InstructionsSha256);
    }
}

public sealed record RunAgentAttribution(
    string? AgentId,
    string? AgentName,
    int? InstructionRevision,
    string? InstructionsSha256)
{
    public static readonly RunAgentAttribution Empty = new(null, null, null, null);
}
