using System.Globalization;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Core.Users;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal sealed record TodayViewDto(
    DateTimeOffset AsOf,
    string TimeZone,
    DateTimeOffset DayStart,
    DateTimeOffset DayEnd,
    IReadOnlyList<WorkItemDto> DueToday,
    IReadOnlyList<CommitmentRecord> DueCommitments,
    IReadOnlyList<WorkItemDecisionInboxItemDto> WaitingDecisions);

internal sealed record OverdueViewDto(
    DateTimeOffset AsOf,
    string TimeZone,
    IReadOnlyList<WorkItemDto> WorkItems,
    IReadOnlyList<CommitmentRecord> Commitments,
    IReadOnlyList<WorkItemDecisionInboxItemDto> Decisions);

/// <summary>
/// Phase 1 operational visibility: today, overdue and the standalone decision
/// inbox. Views read current state and never store a second alert source. The
/// display day uses the caller's stored time zone preference, or UTC.
/// </summary>
internal static partial class OperationsEndpoints
{
    private sealed record ViewWindow(
        DateTimeOffset AsOf,
        string TimeZone,
        DateTimeOffset DayStart,
        DateTimeOffset DayEnd);

    private static void MapViews(RouteGroupBuilder group, OperationsStore store, RbacService rbac)
    {
        group.MapGet("/today", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var window = ResolveDayWindow(
                    context, rbac, store, scope.OrganizationId,
                    context.Request.Query["asOf"].ToString());
                var dueToday = store
                    .ListWorkItemsDueBetween(scope.OrganizationId, window.DayStart, window.DayEnd)
                    .Select(item => ToWorkItemDto(store, scope, item))
                    .ToArray();
                var commitments = store.ListCommitmentsDueBetween(
                    scope.OrganizationId,
                    window.DayStart,
                    window.DayEnd);
                var decisions = store
                    .ListOrganizationDecisions(scope.OrganizationId, DecisionStatuses.Open, null, 200)
                    .Select(OperationsWorkDtoMapper.DecisionInbox)
                    .ToArray();
                return OperationsEndpointSupport.Json(new TodayViewDto(
                    window.AsOf,
                    window.TimeZone,
                    window.DayStart,
                    window.DayEnd,
                    dueToday,
                    commitments,
                    decisions));
            });
        });

        group.MapGet("/overdue", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var asOf = ParseAsOf(context.Request.Query["asOf"].ToString());
                var (timeZone, _) = ResolveUserTimeZone(
                    context, rbac, store, scope.OrganizationId);
                var workItems = store
                    .ListOverdueWorkItems(scope.OrganizationId, asOf)
                    .Select(item => ToWorkItemDto(store, scope, item))
                    .ToArray();
                var commitments = store.ListOverdueCommitments(scope.OrganizationId, asOf);
                var decisions = store
                    .ListOrganizationDecisions(
                        scope.OrganizationId,
                        DecisionStatuses.Open,
                        asOf,
                        200)
                    .Select(OperationsWorkDtoMapper.DecisionInbox)
                    .ToArray();
                return OperationsEndpointSupport.Json(new OverdueViewDto(
                    asOf,
                    timeZone,
                    workItems,
                    commitments,
                    decisions));
            });
        });

        group.MapGet("/views/at-risk", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var asOf = ParseAsOf(context.Request.Query["asOf"].ToString());
                return OperationsEndpointSupport.Json(
                    store.GetAtRiskView(scope.OrganizationId, asOf));
            });
        });

        group.MapGet("/views/bottlenecks", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var asOf = ParseAsOf(context.Request.Query["asOf"].ToString());
                return OperationsEndpointSupport.Json(
                    store.GetBottleneckView(scope.OrganizationId, asOf));
            });
        });

        group.MapGet("/decisions", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var query = context.Request.Query;
                var items = store.ListOrganizationDecisions(
                        scope.OrganizationId,
                        NullIfBlank(query["status"].ToString()),
                        ParseQueryDate(query["dueBefore"].ToString(), "dueBefore"),
                        ParseQueryInt(query["limit"].ToString(), 100, "limit"),
                        ParseQueryInt(query["offset"].ToString(), 0, "offset"))
                    .Select(OperationsWorkDtoMapper.DecisionInbox)
                    .ToArray();
                return OperationsEndpointSupport.Json(new { items });
            });
        });
    }

    private static DateTimeOffset ParseAsOf(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return DateTimeOffset.UtcNow;
        }

        if (!DateTimeOffset.TryParse(
                value.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            throw new OperationsValidationException(
                "asOf must be an ISO 8601 date-time with an optional offset.");
        }

        return parsed;
    }

    private static ViewWindow ResolveDayWindow(
        HttpContext context,
        RbacService rbac,
        OperationsStore store,
        string organizationId,
        string? asOfRaw)
    {
        var asOf = ParseAsOf(asOfRaw);
        var (zoneId, zone) = ResolveUserTimeZone(
            context, rbac, store, organizationId);
        var localDate = TimeZoneInfo.ConvertTime(asOf, zone).Date;
        var dayStart = LocalMidnightUtc(localDate, zone);
        var dayEnd = LocalMidnightUtc(localDate.AddDays(1), zone);
        return new ViewWindow(asOf, zoneId, dayStart, dayEnd);
    }

    private static (string Id, TimeZoneInfo Zone) ResolveUserTimeZone(
        HttpContext context,
        RbacService rbac,
        OperationsStore store,
        string organizationId)
    {
        var identity = RbacEndpointSupport.Identity(context);
        if (identity is not null && !string.IsNullOrWhiteSpace(identity.UserId))
        {
            try
            {
                var stored = rbac.Store.GetPreferences(identity.UserId);
                var zoneId = UserPreferences.Parse(stored.PreferencesJson).Timezone;
                if (!string.IsNullOrWhiteSpace(zoneId)
                    && TimeZoneInfo.TryFindSystemTimeZoneById(zoneId.Trim(), out var zone))
                {
                    return (zoneId.Trim(), zone);
                }
            }
            catch (ArgumentException)
            {
                // An unreadable preference falls back to the organization default.
            }
        }

        var organizationZone = store.GetOrganizationTimeZone(organizationId).TimeZone;
        if (TimeZoneInfo.TryFindSystemTimeZoneById(organizationZone, out var organization))
        {
            return (organizationZone, organization);
        }

        return ("UTC", TimeZoneInfo.Utc);
    }

    private static DateTimeOffset LocalMidnightUtc(DateTime localDate, TimeZoneInfo zone)
    {
        var unspecified = DateTime.SpecifyKind(localDate, DateTimeKind.Unspecified);
        if (zone.IsInvalidTime(unspecified))
        {
            // The skipped local midnight uses the offset just after the gap.
            return new DateTimeOffset(
                TimeZoneInfo.ConvertTimeToUtc(unspecified.AddHours(1), zone));
        }

        if (zone.IsAmbiguousTime(unspecified))
        {
            var offset = zone.GetAmbiguousTimeOffsets(unspecified).Max();
            return new DateTimeOffset(unspecified, offset).ToUniversalTime();
        }

        return new DateTimeOffset(
            TimeZoneInfo.ConvertTimeToUtc(unspecified, zone));
    }
}
