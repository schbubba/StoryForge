using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapRuleRuns(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/automation-identity", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return ExecuteRule(context, () =>
            {
                var designation = store.GetAutomationIdentityDesignation(scope.OrganizationId);
                if (designation is null)
                {
                    return OperationsProblems.NotFound(
                        context, "automation identity", scope.OrganizationId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    designation.OrganizationId, designation.UpdatedAt);
                return OperationsEndpointSupport.Json(designation);
            });
        });

        group.MapPut("/automation-identity", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesManage,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            if (!rbac.HasAnyPermission(
                    scope.Principal, RbacPermissions.OrganizationServiceIdentitiesManage))
            {
                return OperationsProblems.Forbidden(context);
            }

            if (OperationsEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
            if (OperationsEndpointSupport.TryReplay(context, store, scope, key, bodyBytes) is { } replay)
            {
                return replay;
            }

            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: false, out var body, out var parseError))
            {
                return parseError!;
            }

            return ExecuteRule(context, () =>
            {
                if (body.ValueKind != System.Text.Json.JsonValueKind.Object
                    || !body.TryGetProperty("serviceIdentityId", out var identityElement)
                    || identityElement.ValueKind != System.Text.Json.JsonValueKind.String
                    || string.IsNullOrWhiteSpace(identityElement.GetString()))
                {
                    throw RuleInvalid("serviceIdentityId is required.");
                }

                var serviceIdentityId = identityElement.GetString()!.Trim();
                var problem = RuleAutomationPolicy.ValidateIdentityForDesignation(
                    rbac, scope.OrganizationId, serviceIdentityId);
                if (problem is not null)
                {
                    throw new OperationsValidationException(
                        problem switch
                        {
                            "identity.missing" => "automation identity was not found in the organization.",
                            "identity.inactive" => "automation identity must be active.",
                            "identity.agent" => "automation identity must not be an agent.",
                            "identity.role" => "automation identity roles must be viewer, contributor or manager only.",
                            "identity.scope" => "automation identity token scopes must stay limited to read and run.",
                            _ => "automation identity is not valid.",
                        },
                        "operations.automation-identity-invalid");
                }

                var previous = store.GetAutomationIdentityDesignation(scope.OrganizationId);
                if (previous is not null)
                {
                    if (OperationsEndpointSupport.CheckIfMatch(
                            context, previous.OrganizationId, previous.UpdatedAt,
                            out _) is { } precondition)
                    {
                        return precondition;
                    }
                }

                if (previous is not null
                    && string.Equals(
                        previous.ServiceIdentityId,
                        serviceIdentityId,
                        StringComparison.Ordinal))
                {
                    context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                        previous.OrganizationId, previous.UpdatedAt);
                    return OperationsEndpointSupport.Json(previous);
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var record = store.SetAutomationIdentityDesignation(
                    scope.OrganizationId,
                    serviceIdentityId,
                    scope.Principal.IsUser ? scope.Principal.Id : null,
                    now);
                var state = previous is null ? "designated" : "changed";
                var metadata = new Dictionary<string, object?>
                {
                    ["state"] = state,
                    ["newIdentityId"] = serviceIdentityId,
                };
                if (previous is not null)
                {
                    metadata["priorIdentityId"] = previous.ServiceIdentityId;
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.AutomationIdentityChanged,
                        scope.OrganizationId,
                        "designate",
                        "automation_identity",
                        serviceIdentityId,
                        metadata),
                    rollback: () => store.RollbackAutomationIdentityDesignation(
                        scope.OrganizationId, previous));
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    record.OrganizationId, record.UpdatedAt);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    OperationsEndpointSupport.Serialize(record),
                    resourceId: serviceIdentityId);
                return OperationsEndpointSupport.Json(record);
            });
        });

        group.MapDelete("/automation-identity", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesManage,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            if (!rbac.HasAnyPermission(
                    scope.Principal, RbacPermissions.OrganizationServiceIdentitiesManage))
            {
                return OperationsProblems.Forbidden(context);
            }

            if (OperationsEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
            if (OperationsEndpointSupport.TryReplay(context, store, scope, key, bodyBytes) is { } replay)
            {
                return replay;
            }

            return ExecuteRule(context, () =>
            {
                var previous = store.GetAutomationIdentityDesignation(scope.OrganizationId);
                if (previous is null)
                {
                    return OperationsProblems.NotFound(
                        context, "automation identity", scope.OrganizationId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context, previous.OrganizationId, previous.UpdatedAt,
                        out _) is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                store.ClearAutomationIdentityDesignation(scope.OrganizationId);
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.AutomationIdentityChanged,
                        scope.OrganizationId,
                        "clear",
                        "automation_identity",
                        previous.ServiceIdentityId,
                        new Dictionary<string, object?>
                        {
                            ["state"] = "cleared",
                            ["priorIdentityId"] = previous.ServiceIdentityId,
                        }),
                    rollback: () => store.RollbackAutomationIdentityDesignation(
                        scope.OrganizationId, previous));
                var result = new { cleared = true };
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    OperationsEndpointSupport.Serialize(result),
                    resourceId: previous.ServiceIdentityId);
                return OperationsEndpointSupport.Json(result);
            });
        });

        group.MapGet("/rule-runs", (
            string? ruleId,
            string? status,
            int? limit,
            HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return ExecuteRule(context, () =>
            {
                var items = store.ListRuleRuns(
                    scope.OrganizationId, ruleId, status, limit ?? 50);
                return OperationsEndpointSupport.Json(new { items });
            });
        });

        group.MapGet("/rule-runs/{ruleRunId}", (string ruleRunId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return ExecuteRule(context, () =>
            {
                var run = store.GetRuleRun(scope.OrganizationId, ruleRunId);
                if (run is null)
                {
                    return OperationsProblems.NotFound(context, "rule run", ruleRunId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    run.RuleRunId, run.UpdatedAt);
                return OperationsEndpointSupport.Json(run);
            });
        });

        group.MapPost("/rule-runs/{ruleRunId}/retry",
            async (string ruleRunId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsRulesManage,
                        out var scope, out var error, humanOnly: true))
                {
                    return error!;
                }

                if (OperationsEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
                {
                    return keyError;
                }

                var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
                if (OperationsEndpointSupport.TryReplay(context, store, scope, key, bodyBytes) is { } replay)
                {
                    return replay;
                }

                return ExecuteRule(context, () =>
                {
                    var current = store.GetRuleRun(scope.OrganizationId, ruleRunId);
                    if (current is null)
                    {
                        return OperationsProblems.NotFound(context, "rule run", ruleRunId);
                    }

                    if (!string.Equals(
                            current.Status, RuleRunStatuses.Failed, StringComparison.Ordinal))
                    {
                        throw new OperationsValidationException(
                            "Only a failed rule run can be retried.",
                            "operations.rule-run-not-retryable");
                    }

                    var retried = store.RetryRuleRun(
                        scope.OrganizationId, ruleRunId, DateTimeOffset.UtcNow)
                        ?? throw new OperationsConflictException(
                            "The rule run could not be retried.");
                    OperationsEndpointSupport.SaveIdempotency(
                        store, scope, context, key, bodyBytes,
                        StatusCodes.Status200OK,
                        OperationsEndpointSupport.Serialize(retried),
                        resourceId: ruleRunId);
                    return OperationsEndpointSupport.Json(retried);
                });
            });
    }
}
