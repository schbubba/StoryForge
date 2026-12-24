using System.Text.Json;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void ValidateRuleReferences(
        OperationsScope scope,
        RuleRecord rule,
        OperationsStore store,
        RbacService rbac,
        OperationsReferenceResolver resolver,
        WorkflowCatalog? workflowCatalog)
    {
        var identity = rbac.Store.GetServiceIdentity(
            scope.OrganizationId, rule.AutomationIdentityId);
        if (identity is null
            || !string.Equals(identity.Status, "active", StringComparison.Ordinal))
        {
            throw RuleInvalid(
                "automationIdentityId must reference an active service identity in the organization.");
        }

        if (rbac.Store.GetAgentIdForServiceIdentity(identity.ServiceIdentityId) is not null)
        {
            throw RuleInvalid(
                "automationIdentityId must reference a service identity that is not an agent.");
        }

        if (identity.OrganizationRoles.Any(role =>
                string.Equals(role, RbacRoles.Owner, StringComparison.Ordinal)
                || string.Equals(role, RbacRoles.Administrator, StringComparison.Ordinal)))
        {
            throw RuleInvalid(
                "The automation service identity cannot hold an Owner or Administrator role.");
        }

        for (var index = 0; index < rule.Actions.Count; index++)
        {
            var action = rule.Actions[index];
            ValidateActionReferences(
                scope,
                index,
                action,
                rule.AutomationIdentityId,
                store,
                rbac,
                resolver,
                workflowCatalog);
        }
    }

    private static void ValidateActionReferences(
        OperationsScope scope,
        int index,
        RuleActionDefinition action,
        string automationIdentityId,
        OperationsStore store,
        RbacService rbac,
        OperationsReferenceResolver resolver,
        WorkflowCatalog? workflowCatalog)
    {
        var targetTypes = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["operationId"] = "operation",
            ["workItemId"] = "work_item",
            ["recordId"] = "record",
            ["commitmentId"] = "commitment",
            ["queueId"] = "queue",
        };
        foreach (var (key, type) in targetTypes)
        {
            var literal = LiteralMapping(action.Target, key);
            if (literal is null)
            {
                continue;
            }

            var id = RuleDefinitionValidator.LiteralString(
                literal.Value, $"actions[{index}].target.{key}");
            if (!store.RuleTargetExists(scope.OrganizationId, type, id))
            {
                throw RuleInvalid(
                    $"actions[{index}].target.{key} references a {type} "
                    + "that does not exist in the organization.");
            }
        }

        var targetState = LiteralMapping(action.Fields, "targetState") is { } stateValue
            ? RuleDefinitionValidator.LiteralString(
                stateValue, $"actions[{index}].fields.targetState")
            : null;
        if (string.Equals(action.Kind, "operation.transition", StringComparison.Ordinal))
        {
            var operationLiteral = LiteralMapping(action.Target, "operationId");
            if (operationLiteral is not null && targetState is not null)
            {
                var operationId = RuleDefinitionValidator.LiteralString(
                    operationLiteral.Value, $"actions[{index}].target.operationId");
                if (!store.RuleOperationTransitionAllowed(
                        scope.OrganizationId, operationId, targetState))
                {
                    throw RuleInvalid(
                        $"actions[{index}].fields.targetState '{targetState}' is not "
                        + "an allowed transition for the operation.");
                }
            }
        }

        if (string.Equals(action.Kind, "record.transition", StringComparison.Ordinal))
        {
            var recordLiteral = LiteralMapping(action.Target, "recordId");
            if (recordLiteral is not null && targetState is not null)
            {
                var recordId = RuleDefinitionValidator.LiteralString(
                    recordLiteral.Value, $"actions[{index}].target.recordId");
                if (!store.RuleRecordTransitionAllowed(
                        scope.OrganizationId, recordId, targetState))
                {
                    throw RuleInvalid(
                        $"actions[{index}].fields.targetState '{targetState}' is not "
                        + "an allowed transition for the record.");
                }
            }
        }

        var assigneeType = LiteralMapping(action.Fields, "assigneeType") is { } typeValue
            ? RuleDefinitionValidator.LiteralString(
                typeValue, $"actions[{index}].fields.assigneeType")
            : null;
        var assigneeId = LiteralMapping(action.Fields, "assigneeId") is { } idValue
            ? RuleDefinitionValidator.LiteralString(
                idValue, $"actions[{index}].fields.assigneeId")
            : null;
        if (assigneeType is not null && assigneeId is not null)
        {
            switch (assigneeType)
            {
                case "person":
                    try
                    {
                        OperationsEndpointSupport.ValidateCoordinator(rbac, scope, assigneeId);
                    }
                    catch (OperationsValidationException exception)
                    {
                        throw RuleInvalid(
                            $"actions[{index}].fields.assigneeId is invalid: {exception.Message}");
                    }

                    break;
                case "team":
                    if (!store.RuleTargetExists(scope.OrganizationId, "team", assigneeId))
                    {
                        throw RuleInvalid(
                            $"actions[{index}].fields.assigneeId references a team "
                            + "that does not exist in the organization.");
                    }

                    break;
                case "queue":
                    if (!store.RuleTargetExists(scope.OrganizationId, "queue", assigneeId))
                    {
                        throw RuleInvalid(
                            $"actions[{index}].fields.assigneeId references a queue "
                            + "that does not exist in the organization.");
                    }

                    break;
            }
        }

        var responsiblePartyId = LiteralMapping(action.Fields, "responsiblePartyId");
        if (responsiblePartyId is not null)
        {
            var partyId = RuleDefinitionValidator.LiteralString(
                responsiblePartyId.Value, $"actions[{index}].fields.responsiblePartyId");
            if (!store.RuleTargetExists(scope.OrganizationId, "party", partyId))
            {
                throw RuleInvalid(
                    $"actions[{index}].fields.responsiblePartyId references a party "
                    + "that does not exist in the organization.");
            }
        }

        if (string.Equals(action.Kind, "workflow.run.request", StringComparison.Ordinal))
        {
            ValidateWorkflowAction(
                scope, index, action, automationIdentityId,
                rbac, resolver, workflowCatalog);
        }

        if (string.Equals(action.Kind, "event.emit", StringComparison.Ordinal))
        {
            var subjectType = LiteralMapping(action.Fields, "subjectType") is { } subjectTypeValue
                ? RuleDefinitionValidator.LiteralString(
                    subjectTypeValue, $"actions[{index}].fields.subjectType")
                : null;
            var subjectId = LiteralMapping(action.Fields, "subjectId") is { } subjectIdValue
                ? RuleDefinitionValidator.LiteralString(
                    subjectIdValue, $"actions[{index}].fields.subjectId")
                : null;
            if (subjectType is not null && subjectId is not null)
            {
                var exists = subjectType switch
                {
                    "operation" => store.RuleTargetExists(
                        scope.OrganizationId, "operation", subjectId),
                    "work_item" => store.RuleTargetExists(
                        scope.OrganizationId, "work_item", subjectId),
                    "commitment" => store.RuleTargetExists(
                        scope.OrganizationId, "commitment", subjectId),
                    "record" => store.RuleTargetExists(
                        scope.OrganizationId, "record", subjectId),
                    "run" => resolver.TargetExists(scope, "run", subjectId),
                    _ => false,
                };
                if (!exists)
                {
                    throw RuleInvalid(
                        $"actions[{index}].fields.subjectId references a {subjectType} "
                        + "that is not visible to the caller.");
                }
            }
        }
    }

    private static void ValidateWorkflowAction(
        OperationsScope scope,
        int index,
        RuleActionDefinition action,
        string automationIdentityId,
        RbacService rbac,
        OperationsReferenceResolver resolver,
        WorkflowCatalog? workflowCatalog)
    {
        var projectLiteral = LiteralMapping(action.Target, "projectId");
        var workflowLiteral = LiteralMapping(action.Fields, "workflowId");
        var versionLiteral = LiteralMapping(action.Fields, "workflowVersion");
        if (workflowLiteral is null || versionLiteral is null)
        {
            throw RuleInvalid(
                $"actions[{index}]: workflow.run.request requires literal "
                + "workflowId and workflowVersion values.");
        }

        var projectId = projectLiteral is null
            ? null
            : RuleDefinitionValidator.LiteralString(
                projectLiteral.Value, $"actions[{index}].target.projectId");
        if (projectId is not null)
        {
            if (!resolver.TargetExists(scope, "project", projectId))
            {
                throw RuleInvalid(
                    $"actions[{index}].target.projectId references a project "
                    + "that is not visible to the caller.");
            }

            var identityPrincipal = new RbacPrincipal(
                RbacPrincipal.ServiceType,
                automationIdentityId,
                null,
                scope.OrganizationId);
            if (!rbac.HasProjectPermission(
                    identityPrincipal, projectId, RbacPermissions.WorkflowExecute))
            {
                throw RuleInvalid(
                    $"actions[{index}]: the automation identity lacks workflow.execute "
                    + "permission on the project.");
            }
        }

        var workflowId = RuleDefinitionValidator.LiteralString(
            workflowLiteral.Value, $"actions[{index}].fields.workflowId");
        var workflowVersion = RuleDefinitionValidator.LiteralString(
            versionLiteral.Value, $"actions[{index}].fields.workflowVersion");
        if (workflowCatalog is null)
        {
            throw RuleInvalid(
                "The workflow catalogue is not available to validate "
                + "workflow.run.request.");
        }

        var package = workflowCatalog.FindPackage(
            scope.OrganizationId, workflowId, workflowVersion);
        if (package is null)
        {
            throw RuleInvalid(
                $"actions[{index}]: workflow '{workflowId}' version "
                + $"'{workflowVersion}' is not visible in the organization.");
        }

        var inputNames = package.Inputs
            .Select(input => input.Name)
            .ToHashSet(StringComparer.Ordinal);
        IEnumerable<string> inputKeys = action.Inputs?.Keys ?? Enumerable.Empty<string>();
        foreach (var key in inputKeys)
        {
            if (!inputNames.Contains(key))
            {
                throw RuleInvalid(
                    $"actions[{index}].inputs.{key} is not a declared input "
                    + "of the workflow version.");
            }
        }

        foreach (var input in package.Inputs.Where(input => input.Required))
        {
            if (action.Inputs is null || !action.Inputs.ContainsKey(input.Name))
            {
                throw RuleInvalid(
                    $"actions[{index}].inputs.{input.Name} is required "
                    + "by the workflow version.");
            }
        }
    }

    private static JsonElement? LiteralMapping(
        IReadOnlyDictionary<string, JsonElement>? mappings,
        string key)
    {
        if (mappings is null
            || !mappings.TryGetValue(key, out var value)
            || value.ValueKind == JsonValueKind.Object)
        {
            return null;
        }

        return value;
    }

    private static OperationsValidationException RuleInvalid(string message) =>
        new(message, "operations.rule-invalid");
}
