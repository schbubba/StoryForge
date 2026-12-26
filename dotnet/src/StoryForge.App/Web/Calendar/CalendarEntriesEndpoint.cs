using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Calendar;
using StoryForge.Core.Time;
using StoryForge.Core.Users;
using StoryForge.Operations;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// GET /api/calendar/entries: one read-only unified calendar query over
/// permitted native events and live operational overlays. No route here
/// mutates an operational record.
/// </summary>
internal static class CalendarEntriesEndpoints
{
    public static void Map(
        WebApplication app,
        CalendarStore calendarStore,
        OperationsStore operationsStore,
        RbacService rbac)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(calendarStore);
        ArgumentNullException.ThrowIfNull(operationsStore);
        ArgumentNullException.ThrowIfNull(rbac);
        var policy = new CalendarAccessPolicy(rbac, calendarStore);
        var service = new CalendarEntriesService(
        [
            new CalendarNativeEntryProvider(calendarStore, rbac, policy),
            new CalendarCommitmentEntryProvider(operationsStore, rbac),
            new CalendarWorkItemEntryProvider(operationsStore, rbac),
            new CalendarDecisionEntryProvider(operationsStore, rbac),
            new CalendarReservationEntryProvider(operationsStore, rbac),
            new CalendarAutomationTriggerEntryProvider(operationsStore, rbac),
        ]);

        app.MapGet("/api/calendar/entries", async Task<IResult> (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarRead,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            try
            {
                var request = CalendarEntriesQueryParser.Parse(context.Request.Query);
                var generatedAt = DateTimeOffset.UtcNow;
                var asOf = request.RequestedAsOf ?? generatedAt;
                var displayTimeZone = ResolveDisplayTimeZone(
                    context,
                    request.RequestedTimeZone,
                    rbac,
                    operationsStore,
                    scope.OrganizationId);
                ValidateFilters(
                    scope,
                    request,
                    policy,
                    rbac,
                    operationsStore);
                var fingerprint = CalendarEntriesFingerprint.Create(
                    scope.OrganizationId,
                    scope.Principal.Id,
                    request,
                    displayTimeZone);
                var offset = request.Cursor is null
                    ? 0
                    : CalendarEntryCursor.Decode(request.Cursor, fingerprint);
                var entriesContext = new CalendarEntriesContext(
                    scope.OrganizationId,
                    scope.Principal,
                    request.From,
                    request.To,
                    asOf,
                    displayTimeZone,
                    request.Sources,
                    request.CalendarIds,
                    request.ProjectId,
                    request.OperationId,
                    request.ResourceId,
                    request.IncludeCancelled);
                var response = await service.QueryAsync(
                        entriesContext,
                        offset,
                        request.Limit,
                        fingerprint,
                        generatedAt,
                        context.RequestAborted)
                    .ConfigureAwait(false);
                return Results.Json(response, CalendarEndpointSupport.JsonOptions);
            }
            catch (Exception exception) when (exception is not OperationCanceledException)
            {
                return CalendarProblems.FromException(context, exception);
            }
        });
    }

    private static string ResolveDisplayTimeZone(
        HttpContext context,
        string? requestedTimeZone,
        RbacService rbac,
        OperationsStore operationsStore,
        string organizationId)
    {
        if (requestedTimeZone is not null)
        {
            try
            {
                return PlatformTimeZones.RequireIana(requestedTimeZone);
            }
            catch (ArgumentException)
            {
                throw CalendarRequestException.Validation(
                    "timeZone",
                    "timeZone must be a known IANA time zone name.");
            }
        }

        var identity = RbacEndpointSupport.Identity(context);
        if (identity is not null && !string.IsNullOrWhiteSpace(identity.UserId))
        {
            try
            {
                var stored = rbac.Store.GetPreferences(identity.UserId);
                var zoneId = UserPreferences.Parse(stored.PreferencesJson).Timezone;
                if (!string.IsNullOrWhiteSpace(zoneId)
                    && TimeZoneInfo.TryFindSystemTimeZoneById(zoneId.Trim(), out _))
                {
                    return zoneId.Trim();
                }
            }
            catch (ArgumentException)
            {
                // An unreadable preference falls back to the organization default.
            }
        }

        var organizationZone = operationsStore
            .GetOrganizationTimeZone(organizationId)
            .TimeZone;
        if (!string.IsNullOrWhiteSpace(organizationZone)
            && TimeZoneInfo.TryFindSystemTimeZoneById(organizationZone, out _))
        {
            return organizationZone;
        }

        return "UTC";
    }

    private static void ValidateFilters(
        CalendarScopeContext scope,
        CalendarEntriesRequest request,
        CalendarAccessPolicy policy,
        RbacService rbac,
        OperationsStore operationsStore)
    {
        foreach (var calendarId in request.CalendarIds)
        {
            if (!policy.AuthorizeCalendar(
                    scope.Principal,
                    calendarId,
                    CalendarAccessLevel.Read).IsAllowed)
            {
                throw new CalendarNotFoundException("Calendar was not found.");
            }
        }

        if (request.ProjectId is not null)
        {
            var project = rbac.GetProject(request.ProjectId);
            if (project is null
                || !string.Equals(
                    RbacService.EffectiveOrganizationId(project),
                    scope.OrganizationId,
                    StringComparison.Ordinal)
                || !rbac.IsProjectVisible(scope.Principal, project))
            {
                throw new CalendarNotFoundException("Project was not found.");
            }
        }

        if (request.OperationId is not null)
        {
            if (!rbac.HasAnyPermission(
                    scope.Principal,
                    RbacPermissions.OperationsRead)
                || operationsStore.GetOperation(
                    scope.OrganizationId,
                    request.OperationId) is null)
            {
                throw new CalendarNotFoundException("Operation was not found.");
            }
        }

        if (request.ResourceId is not null)
        {
            if (!rbac.HasAnyPermission(
                    scope.Principal,
                    RbacPermissions.OperationsRead)
                || operationsStore.GetResource(
                    scope.OrganizationId,
                    request.ResourceId) is null)
            {
                throw new CalendarNotFoundException("Resource was not found.");
            }
        }
    }
}
