using StoryForge.Calendar;
using StoryForge.Core.Projects;

namespace StoryForge.App.Security;

internal enum CalendarAccessOutcome
{
    Allowed,
    Forbidden,
    NotFound,
}

internal enum CalendarAccessLevel
{
    Read,
    Write,
    Manage,
}

internal sealed record CalendarAccessDecision(
    CalendarAccessOutcome Outcome,
    string Code)
{
    public bool IsAllowed => Outcome == CalendarAccessOutcome.Allowed;

    public int StatusCode => Outcome switch
    {
        CalendarAccessOutcome.Allowed => 200,
        CalendarAccessOutcome.Forbidden => 403,
        _ => 404,
    };

    public static CalendarAccessDecision Allow() =>
        new(CalendarAccessOutcome.Allowed, "calendar.allowed");

    public static CalendarAccessDecision Forbidden(string code) =>
        new(CalendarAccessOutcome.Forbidden, code);

    public static CalendarAccessDecision NotFound() =>
        new(CalendarAccessOutcome.NotFound, "calendar.not_found");
}

internal sealed record CalendarEventBusyProjection(
    string EventId,
    string CalendarId,
    CalendarEventStatus Status,
    CalendarEventTime Time,
    string TimeZone,
    int Sequence,
    int Version,
    DateTimeOffset UpdatedAt,
    DateTimeOffset? CancelledAt);

internal sealed record CalendarEventAccess(
    CalendarAccessDecision Decision,
    CalendarEventRecord? Event = null,
    CalendarRecord? Calendar = null,
    bool DetailsVisible = false,
    CalendarEventBusyProjection? Busy = null)
{
    public bool IsAllowed => Decision.IsAllowed;

    public bool IsBusyProjection => Decision.IsAllowed && !DetailsVisible;
}

/// <summary>
/// Resource-scope authorization for the platform calendar routes. Calendar
/// routes are human-only; personal calendars stay owner-only with no manager or
/// administrator backdoor; shared calendars require the caller's permission at
/// the owning organization or project; private shared events expose details
/// only to the organizer and invited internal participants. Cross-organization
/// and inaccessible ids resolve as not found.
/// </summary>
internal sealed class CalendarAccessPolicy
{
    private readonly RbacService _rbac;
    private readonly CalendarStore _calendars;

    public CalendarAccessPolicy(RbacService rbac, CalendarStore calendars)
    {
        ArgumentNullException.ThrowIfNull(rbac);
        ArgumentNullException.ThrowIfNull(calendars);
        _rbac = rbac;
        _calendars = calendars;
    }

    public CalendarAccessDecision AuthorizeCalendar(
        RbacPrincipal principal,
        string calendarId,
        CalendarAccessLevel level,
        bool allowArchived = false) =>
        AuthorizeCalendarCore(principal, calendarId, level, out _, allowArchived);

    public CalendarAccessDecision AuthorizeCreateCalendar(
        RbacPrincipal principal,
        CalendarScope scope,
        string? projectId)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!principal.IsUser)
        {
            return CalendarAccessDecision.Forbidden("calendar.human_only");
        }

        if (!_rbac.IsActive(principal))
        {
            return CalendarAccessDecision.Forbidden("calendar.inactive");
        }

        var activeOrganization = _rbac.EffectiveActiveOrganizationId(principal);
        if (activeOrganization is null)
        {
            return CalendarAccessDecision.Forbidden("calendar.forbidden");
        }

        switch (scope)
        {
            case CalendarScope.Personal:
                if (!string.IsNullOrWhiteSpace(projectId)
                    || !_rbac.HasOrganizationPermission(
                        principal,
                        activeOrganization,
                        RbacPermissions.CalendarWrite))
                {
                    return CalendarAccessDecision.Forbidden("calendar.forbidden");
                }

                break;
            case CalendarScope.Organization:
                if (!string.IsNullOrWhiteSpace(projectId)
                    || !_rbac.HasOrganizationPermission(
                        principal,
                        activeOrganization,
                        RbacPermissions.CalendarManage))
                {
                    return CalendarAccessDecision.Forbidden("calendar.forbidden");
                }

                break;
            case CalendarScope.Project:
                var project = string.IsNullOrWhiteSpace(projectId)
                    ? null
                    : _rbac.GetProject(projectId);
                if (project is null
                    || !string.Equals(
                        RbacService.EffectiveOrganizationId(project),
                        activeOrganization,
                        StringComparison.Ordinal)
                    || !_rbac.IsProjectVisible(principal, project))
                {
                    return CalendarAccessDecision.NotFound();
                }

                if (!_rbac.HasProjectPermission(
                        principal,
                        project,
                        RbacPermissions.CalendarManage))
                {
                    return CalendarAccessDecision.Forbidden("calendar.forbidden");
                }

                if (string.Equals(
                        project.Status,
                        ProjectStatuses.Archived,
                        StringComparison.Ordinal))
                {
                    return CalendarAccessDecision.Forbidden("calendar.project_archived");
                }

                break;
            default:
                return CalendarAccessDecision.Forbidden("calendar.forbidden");
        }

        return CalendarAccessDecision.Allow();
    }

    public CalendarEventAccess AuthorizeEvent(
        RbacPrincipal principal,
        string eventId,
        CalendarAccessLevel level,
        bool includeCancelled = false)
    {
        ArgumentNullException.ThrowIfNull(principal);
        if (!principal.IsUser)
        {
            return Denied(CalendarAccessDecision.Forbidden("calendar.human_only"));
        }

        if (!_rbac.IsActive(principal))
        {
            return Denied(CalendarAccessDecision.Forbidden("calendar.inactive"));
        }

        var organizationId = _rbac.EffectiveActiveOrganizationId(principal);
        if (organizationId is null)
        {
            return Denied(CalendarAccessDecision.NotFound());
        }

        CalendarEventRecord? calendarEvent;
        try
        {
            calendarEvent = string.IsNullOrWhiteSpace(eventId)
                ? null
                : _calendars.GetEvent(organizationId, eventId, includeCancelled);
        }
        catch (CalendarValidationException)
        {
            return Denied(CalendarAccessDecision.NotFound());
        }

        if (calendarEvent is null)
        {
            return Denied(CalendarAccessDecision.NotFound());
        }

        var calendarDecision = AuthorizeCalendarCore(
            principal,
            calendarEvent.CalendarId,
            level,
            out var calendar);
        if (!calendarDecision.IsAllowed || calendar is null)
        {
            return Denied(calendarDecision);
        }

        var detailsVisible = CanViewDetails(calendar, calendarEvent, principal);
        if (level != CalendarAccessLevel.Read && !detailsVisible)
        {
            return Denied(CalendarAccessDecision.Forbidden("calendar.event.private"));
        }

        // Never expose the full event record to a busy-only reader. The
        // handler must use the minimal Busy projection when DetailsVisible is
        // false; hidden private details stay out of the access result.
        return new CalendarEventAccess(
            CalendarAccessDecision.Allow(),
            detailsVisible ? calendarEvent : null,
            calendar,
            detailsVisible,
            detailsVisible
                ? null
                : new CalendarEventBusyProjection(
                    calendarEvent.EventId,
                    calendarEvent.CalendarId,
                    calendarEvent.Status,
                    calendarEvent.Time,
                    calendarEvent.TimeZone,
                    calendarEvent.Sequence,
                    calendarEvent.Version,
                    calendarEvent.UpdatedAt,
                    calendarEvent.CancelledAt));
    }

    private CalendarAccessDecision AuthorizeCalendarCore(
        RbacPrincipal principal,
        string calendarId,
        CalendarAccessLevel level,
        out CalendarRecord? calendar,
        bool allowArchived = false)
    {
        calendar = null;
        ArgumentNullException.ThrowIfNull(principal);
        if (!principal.IsUser)
        {
            return CalendarAccessDecision.Forbidden("calendar.human_only");
        }

        if (!_rbac.IsActive(principal))
        {
            return CalendarAccessDecision.Forbidden("calendar.inactive");
        }

        var organizationId = _rbac.EffectiveActiveOrganizationId(principal);
        if (organizationId is null)
        {
            return CalendarAccessDecision.NotFound();
        }

        CalendarRecord? found;
        try
        {
            found = string.IsNullOrWhiteSpace(calendarId)
                ? null
                : _calendars.GetCalendar(organizationId, calendarId);
        }
        catch (CalendarValidationException)
        {
            return CalendarAccessDecision.NotFound();
        }

        if (found is null)
        {
            return CalendarAccessDecision.NotFound();
        }

        var permission = RequiredPermission(found.Scope, level);
        switch (found.Scope)
        {
            case CalendarScope.Personal:
                if (!string.Equals(
                        found.OwnerUserId,
                        principal.Id,
                        StringComparison.Ordinal))
                {
                    return CalendarAccessDecision.NotFound();
                }

                if (!_rbac.HasOrganizationPermission(
                        principal,
                        found.OrganizationId,
                        permission))
                {
                    return CalendarAccessDecision.Forbidden("calendar.forbidden");
                }

                break;
            case CalendarScope.Organization:
                if (!_rbac.HasOrganizationPermission(
                        principal,
                        found.OrganizationId,
                        permission))
                {
                    return CalendarAccessDecision.Forbidden("calendar.forbidden");
                }

                break;
            case CalendarScope.Project:
                var project = string.IsNullOrWhiteSpace(found.ProjectId)
                    ? null
                    : _rbac.GetProject(found.ProjectId);
                if (project is null
                    || !string.Equals(
                        RbacService.EffectiveOrganizationId(project),
                        found.OrganizationId,
                        StringComparison.Ordinal)
                    || !_rbac.IsProjectVisible(principal, project))
                {
                    return CalendarAccessDecision.NotFound();
                }

                if (!_rbac.HasProjectPermission(principal, project, permission))
                {
                    return CalendarAccessDecision.Forbidden("calendar.forbidden");
                }

                if (level != CalendarAccessLevel.Read
                    && string.Equals(
                        project.Status,
                        ProjectStatuses.Archived,
                        StringComparison.Ordinal))
                {
                    return CalendarAccessDecision.Forbidden("calendar.project_archived");
                }

                break;
            default:
                return CalendarAccessDecision.NotFound();
        }

        if (!allowArchived
            && level != CalendarAccessLevel.Read
            && found.Status == CalendarStatus.Archived)
        {
            return CalendarAccessDecision.Forbidden("calendar.archived");
        }

        calendar = found;
        return CalendarAccessDecision.Allow();
    }

    private static string RequiredPermission(
        CalendarScope scope,
        CalendarAccessLevel level) =>
        level switch
        {
            CalendarAccessLevel.Read => RbacPermissions.CalendarRead,
            CalendarAccessLevel.Write => RbacPermissions.CalendarWrite,
            CalendarAccessLevel.Manage =>
                scope == CalendarScope.Personal
                    ? RbacPermissions.CalendarWrite
                    : RbacPermissions.CalendarManage,
            _ => RbacPermissions.CalendarRead,
        };

    public bool CanViewEventDetails(
        RbacPrincipal principal,
        CalendarRecord calendar,
        CalendarEventRecord calendarEvent) =>
        CanViewDetails(calendar, calendarEvent, principal);

    private static bool CanViewDetails(
        CalendarRecord calendar,
        CalendarEventRecord calendarEvent,
        RbacPrincipal principal)
    {
        if (calendar.Scope == CalendarScope.Personal
            || calendarEvent.Visibility == CalendarEventVisibility.Default)
        {
            return true;
        }

        if (string.Equals(
                calendarEvent.OrganizerUserId,
                principal.Id,
                StringComparison.Ordinal))
        {
            return true;
        }

        return calendarEvent.Participants.Any(participant =>
            string.Equals(participant.UserId, principal.Id, StringComparison.Ordinal));
    }

    private static CalendarEventAccess Denied(CalendarAccessDecision decision) =>
        new(decision);
}
