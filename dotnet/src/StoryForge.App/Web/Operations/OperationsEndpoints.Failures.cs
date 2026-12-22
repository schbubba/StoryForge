using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal sealed record OperationsFailuresViewDto(
    IReadOnlyList<RuleRunRecord> FailedRuleRuns,
    IReadOnlyList<RuleTriggerRecord> FailedTriggers,
    IReadOnlyList<OutboxRunRequestDto> FailedOutboxRequests,
    DateTimeOffset AsOf);

internal static partial class OperationsEndpoints
{
    private static void MapRuleFailures(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac)
    {
        group.MapGet("/failures", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRulesRead,
                    out var scope, out var error, humanOnly: true))
            {
                return error!;
            }

            return ExecuteRule(context, () =>
            {
                var failedRuns = store.ListRuleRuns(
                    scope.OrganizationId,
                    status: RuleRunStatuses.Failed,
                    limit: 100);
                var failedTriggers = store.ListTriggers(scope.OrganizationId)
                    .Where(trigger => string.Equals(
                        trigger.Status, TriggerStatuses.Failed, StringComparison.Ordinal))
                    .ToArray();
                var failedOutbox = store.ListFailedOutboxRequests(
                        scope.OrganizationId, 100)
                    .Select(request => MapOutbox(request, reused: false))
                    .ToArray();
                return OperationsEndpointSupport.Json(new OperationsFailuresViewDto(
                    failedRuns,
                    failedTriggers,
                    failedOutbox,
                    DateTimeOffset.UtcNow));
            });
        });
    }
}
