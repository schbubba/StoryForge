namespace StoryForge.App.Security;

/// <summary>
/// Platform calendar route policies. Every calendar route is human-only and
/// requires an active organization with a calendar permission. Handlers arrive
/// with later slices; scoped checks (personal owner, shared calendar and project
/// access) run through <see cref="CalendarAccessPolicy"/>. An unregistered
/// calendar route or method stays denied by default.
/// </summary>
internal static partial class RbacRoutePolicy
{
    private static void AddCalendarRoutes(Dictionary<string, RbacRequirement> map)
    {
        void Route(string method, string pattern, string permission) =>
            map[Key(method, pattern)] = new RbacRequirement(
                RbacScopeKind.ActiveOrganization,
                permission,
                HumanOnly: true);

        // Unified query.
        Route("GET", "/api/calendar/entries", RbacPermissions.CalendarRead);

        // Native calendars.
        Route("GET", "/api/calendar/calendars", RbacPermissions.CalendarRead);
        Route("POST", "/api/calendar/calendars", RbacPermissions.CalendarWrite);
        Route("GET", "/api/calendar/calendars/{calendarId}", RbacPermissions.CalendarRead);
        Route("PATCH", "/api/calendar/calendars/{calendarId}", RbacPermissions.CalendarWrite);
        Route("DELETE", "/api/calendar/calendars/{calendarId}", RbacPermissions.CalendarWrite);

        // Native events, occurrences and export.
        Route("GET", "/api/calendar/events/{eventId}", RbacPermissions.CalendarRead);
        Route("POST", "/api/calendar/events", RbacPermissions.CalendarWrite);
        Route("PATCH", "/api/calendar/events/{eventId}", RbacPermissions.CalendarWrite);
        Route("POST", "/api/calendar/events/{eventId}/cancel", RbacPermissions.CalendarWrite);
        Route("PATCH", "/api/calendar/events/{eventId}/occurrences/{occurrenceKey}",
            RbacPermissions.CalendarWrite);
        Route("DELETE", "/api/calendar/events/{eventId}/occurrences/{occurrenceKey}",
            RbacPermissions.CalendarWrite);
        Route("GET", "/api/calendar/events/{eventId}/export.ics",
            RbacPermissions.CalendarRead);

        // Read-only feed publication. Personal owners use calendar.write; shared
        // calendar publication requires calendar.manage in the handler.
        Route("GET", "/api/calendar/feeds", RbacPermissions.CalendarWrite);
        Route("POST", "/api/calendar/feeds", RbacPermissions.CalendarWrite);
        Route("POST", "/api/calendar/feeds/preview", RbacPermissions.CalendarWrite);
        Route("PATCH", "/api/calendar/feeds/{feedId}", RbacPermissions.CalendarWrite);
        Route("DELETE", "/api/calendar/feeds/{feedId}", RbacPermissions.CalendarWrite);
        Route("POST", "/api/calendar/feeds/{feedId}/rotate", RbacPermissions.CalendarWrite);

        // External connections and sync status. Personal owners use
        // calendar.write; organization-managed connections require
        // calendar.connections.manage in the handler.
        //
        // The public capability feed GET /calendar/feeds/{token}.ics is
        // intentionally not in this human-only route map. It is an anonymous
        // read-only feed authorized by its selector/token in the feed slice,
        // not an RBAC API route; do not register it here.
        Route("POST", "/api/calendar/connections/google/start", RbacPermissions.CalendarWrite);
        Route("GET", "/api/calendar/connections/google/callback", RbacPermissions.CalendarWrite);
        Route("GET", "/api/calendar/connections", RbacPermissions.CalendarWrite);
        Route("PATCH", "/api/calendar/connections/{connectionId}", RbacPermissions.CalendarWrite);
        Route("DELETE", "/api/calendar/connections/{connectionId}", RbacPermissions.CalendarWrite);
        Route("GET", "/api/calendar/connections/{connectionId}/bindings",
            RbacPermissions.CalendarWrite);
        Route("POST", "/api/calendar/connections/{connectionId}/bindings",
            RbacPermissions.CalendarWrite);
        Route("PATCH", "/api/calendar/sync/bindings/{bindingId}",
            RbacPermissions.CalendarWrite);
        Route("POST", "/api/calendar/connections/{connectionId}/sync",
            RbacPermissions.CalendarWrite);
        Route("GET", "/api/calendar/sync/status", RbacPermissions.CalendarWrite);
        Route("GET", "/api/calendar/sync/conflicts", RbacPermissions.CalendarWrite);
        Route("POST", "/api/calendar/sync/conflicts/{conflictId}/resolve",
            RbacPermissions.CalendarWrite);
    }
}
