using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

/// <summary>
/// Least-privilege rules for the organization automation identity. The same
/// checks run when a rule is enabled and when a rule run executes.
/// </summary>
internal static class RuleAutomationPolicy
{
    private static readonly HashSet<string> AllowedRoles = new(StringComparer.Ordinal)
    {
        RbacRoles.Viewer,
        RbacRoles.Contributor,
        RbacRoles.Manager,
    };

    private static readonly HashSet<string> AllowedTokenScopes = new(StringComparer.Ordinal)
    {
        "read",
        "run",
    };

    public static string? ValidateIdentityForDesignation(
        RbacService rbac,
        string organizationId,
        string serviceIdentityId)
    {
        var identity = rbac.Store.GetServiceIdentity(organizationId, serviceIdentityId);
        if (identity is null)
        {
            return "identity.missing";
        }

        if (!string.Equals(identity.Status, "active", StringComparison.Ordinal))
        {
            return "identity.inactive";
        }

        if (rbac.Store.GetAgentIdForServiceIdentity(identity.ServiceIdentityId) is not null)
        {
            return "identity.agent";
        }

        if (identity.OrganizationRoles.Count == 0
            || identity.OrganizationRoles.Any(role =>
                !RbacRoles.TryNormalize(role, out var normalized)
                || !AllowedRoles.Contains(normalized)))
        {
            return "identity.role";
        }

        var tokens = rbac.Store.ListServiceIdentityTokens(identity.ServiceIdentityId);
        if (tokens.Any(token =>
                !token.RevokedAt.HasValue
                && token.Scopes.Any(scope => !AllowedTokenScopes.Contains(scope))))
        {
            return "identity.scope";
        }

        return null;
    }

    public static string? ValidateRuleIdentity(
        OperationsStore store,
        RbacService rbac,
        string organizationId,
        RuleRecord rule,
        out string? identityProblem)
    {
        identityProblem = null;
        var designation = store.GetAutomationIdentityDesignation(organizationId);
        if (designation is null
            || !string.Equals(
                designation.ServiceIdentityId,
                rule.AutomationIdentityId,
                StringComparison.Ordinal))
        {
            identityProblem = "identity.not-designated";
            return "identity.not-designated";
        }

        identityProblem = ValidateIdentityForDesignation(
            rbac, organizationId, rule.AutomationIdentityId);
        if (identityProblem is not null)
        {
            return identityProblem;
        }

        var principal = new RbacPrincipal(
            RbacPrincipal.ServiceType,
            rule.AutomationIdentityId,
            null,
            organizationId);
        foreach (var action in rule.Actions)
        {
            var projectId = LiteralString(action.Target, "projectId");
            if (!CanPerformAction(
                    rbac, principal, organizationId, action.Kind, projectId,
                    out var reason, allowMappedProject: true))
            {
                identityProblem = reason;
                return reason;
            }
        }

        return null;
    }

    public static void EnsureRuleCanEnable(
        OperationsStore store,
        RbacService rbac,
        string organizationId,
        RuleRecord rule)
    {
        var problem = ValidateRuleIdentity(store, rbac, organizationId, rule, out _);
        if (problem is not null)
        {
            var code = problem == "identity.not-designated"
                ? "operations.automation-identity-required"
                : "operations.automation-identity-invalid";
            throw new OperationsValidationException(
                problem == "identity.not-designated"
                    ? "The rule requires the matching designated active automation identity."
                    : "The designated automation identity is not sufficient for the rule actions.",
                code);
        }
    }

    public static bool CanPerformAction(
        RbacService rbac,
        RbacPrincipal principal,
        string organizationId,
        string actionKind,
        string? projectId,
        out string reasonCode,
        bool allowMappedProject = false)
    {
        reasonCode = "permission.denied";
        if (!RuleCatalogue.IsValidActionKind(actionKind))
        {
            reasonCode = "action.unknown";
            return false;
        }

        if (string.Equals(actionKind, "workflow.run.request", StringComparison.Ordinal))
        {
            if (string.IsNullOrWhiteSpace(projectId))
            {
                if (allowMappedProject
                    && rbac.HasAnyPermission(principal, RbacPermissions.WorkflowExecute))
                {
                    return true;
                }

                reasonCode = "target.missing";
                return false;
            }

            var project = rbac.GetProject(projectId);
            if (project is null
                || !string.Equals(
                    RbacService.EffectiveOrganizationId(project),
                    organizationId,
                    StringComparison.Ordinal))
            {
                reasonCode = "project.denied";
                return false;
            }

            if (!rbac.HasProjectPermission(principal, projectId, RbacPermissions.WorkflowExecute))
            {
                reasonCode = "project.denied";
                return false;
            }

            return true;
        }

        var permission = RequiredPermission(actionKind);
        if (permission is null || !rbac.HasAnyPermission(principal, permission))
        {
            reasonCode = permission is null ? "action.unknown" : "permission.denied";
            return false;
        }

        return true;
    }

    public static string? RequiredPermission(string actionKind) => actionKind switch
    {
        "work_item.create" or "work_item.update" or "work_item.transition"
            or "work_item.set_priority" or "work_item.set_due" =>
            RbacPermissions.OperationsWorkWrite,
        "work_item.assign" => RbacPermissions.OperationsWorkAssign,
        "event.emit" => RbacPermissions.OperationsWorkWrite,
        "operation.transition" or "record.update" or "record.transition"
            or "commitment.create" or "commitment.change_due"
            or "commitment.fulfill" or "commitment.cancel"
            => RbacPermissions.OperationsWrite,
        "workflow.run.request" => RbacPermissions.WorkflowExecute,
        "reservation.request" => RbacPermissions.OperationsReservationsWrite,
        _ => null,
    };

    private static string? LiteralString(
        IReadOnlyDictionary<string, JsonElement>? mappings,
        string key)
    {
        if (mappings is null
            || !mappings.TryGetValue(key, out var value)
            || value.ValueKind != JsonValueKind.String)
        {
            return null;
        }

        return value.GetString();
    }
}
