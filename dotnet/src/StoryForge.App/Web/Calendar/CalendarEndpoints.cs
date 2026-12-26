using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Calendar;
using StoryForge.Calendar.Audit;

namespace StoryForge.App.Web.Calendar;

/// <summary>Native calendar CRUD, archive and delete routes.</summary>
internal static class CalendarEndpoints
{
    public static void Map(
        WebApplication app,
        CalendarStore store,
        RbacService rbac,
        AuditTrail? auditTrail)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        var policy = new CalendarAccessPolicy(rbac, store);
        var audit = new CalendarAuditRecorder(auditTrail);
        var idempotency = new IdempotencyStore();

        app.MapGet("/api/calendar/calendars", (HttpContext context) =>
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

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var calendars = store.ListCalendars(scope.OrganizationId, limit: 500)
                    .Where(calendar => policy.AuthorizeCalendar(
                        scope.Principal,
                        calendar.CalendarId,
                        CalendarAccessLevel.Read).IsAllowed)
                    .Select(CalendarDtoMapper.Calendar)
                    .ToArray();
                return Results.Json(
                    new PlatformCalendarListDto(calendars),
                    CalendarEndpointSupport.JsonOptions);
            });
        });

        app.MapGet("/api/calendar/calendars/{calendarId}", (string calendarId, HttpContext context) =>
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

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var decision = policy.AuthorizeCalendar(
                    scope.Principal,
                    calendarId,
                    CalendarAccessLevel.Read);
                if (!decision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, decision);
                }

                var calendar = store.GetCalendar(scope.OrganizationId, calendarId);
                return calendar is null
                    ? CalendarProblems.NotFound(context)
                    : CalendarEndpointSupport.CalendarResult(context, calendar);
            });
        });

        app.MapPost("/api/calendar/calendars", async Task<IResult> (HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: false,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseCalendarCreate(json);
                var decision = policy.AuthorizeCreateCalendar(
                    scope.Principal,
                    input.Scope,
                    input.ProjectId);
                if (!decision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, decision);
                }

                var now = DateTimeOffset.UtcNow;
                var record = new CalendarRecord(
                    CalendarIds.NewCalendar(),
                    scope.OrganizationId,
                    input.Scope,
                    input.Scope == CalendarScope.Personal ? scope.Principal.Id : null,
                    input.Scope == CalendarScope.Project ? input.ProjectId : null,
                    input.Name,
                    input.Description,
                    input.TimeZone,
                    CalendarStatus.Active,
                    Version: 1,
                    now,
                    now);
                var created = store.CreateCalendar(record);
                var location = $"/api/calendar/calendars/{created.CalendarId}";
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status201Created,
                    CalendarDtoMapper.Calendar(created),
                    location,
                    CalendarEndpointSupport.CalendarEtag(created.CalendarId, created.Version));
            });
        });

        app.MapPatch("/api/calendar/calendars/{calendarId}",
            async Task<IResult> (string calendarId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            if (!CalendarEndpointSupport.TryParseObject(
                    context,
                    body!,
                    allowEmpty: false,
                    out var json,
                    out var parseError))
            {
                return parseError!;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var input = CalendarRequestParser.ParseCalendarUpdate(json);
                var decision = policy.AuthorizeCalendar(
                    scope.Principal,
                    calendarId,
                    CalendarAccessLevel.Manage,
                    allowArchived: true);
                if (!decision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, decision);
                }

                var current = store.GetCalendar(scope.OrganizationId, calendarId);
                if (current is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var currentEtag = CalendarEndpointSupport.CalendarEtag(
                    current.CalendarId,
                    current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                var now = DateTimeOffset.UtcNow;
                if (input.StatusSpecified)
                {
                    var target = input.Status!.Value;
                    if (current.Status == target)
                    {
                        return CalendarEndpointSupport.Complete(
                            context,
                            idempotency,
                            scopedKey,
                            fingerprint,
                            StatusCodes.Status200OK,
                            CalendarDtoMapper.Calendar(current),
                            etag: currentEtag);
                    }

                    if (target == CalendarStatus.Archived)
                    {
                        var activeFeeds = store.ListFeeds(
                            scope.OrganizationId,
                            calendarId,
                            CalendarFeedStatus.Active,
                            limit: 500);
                        if (activeFeeds.Count > 0 && audit.Preflight(context) is { } unavailable)
                        {
                            return unavailable;
                        }

                        var archived = store.ArchiveCalendar(
                            scope.OrganizationId,
                            calendarId,
                            current.Version,
                            now,
                            () =>
                            {
                                foreach (var feed in activeFeeds)
                                {
                                    audit.RecordMandatory(
                                        context,
                                        new CalendarAuditEvent(
                                            CalendarAuditEvents.FeedRevoked,
                                            scope.OrganizationId,
                                            "revoke",
                                            "calendar_feed",
                                            feed.FeedId,
                                            new Dictionary<string, object?>
                                            {
                                                ["feedId"] = feed.FeedId,
                                                ["reasonCode"] = "calendar_archived",
                                            }));
                                }
                            });

                        return CalendarEndpointSupport.Complete(
                            context,
                            idempotency,
                            scopedKey,
                            fingerprint,
                            StatusCodes.Status200OK,
                            CalendarDtoMapper.Calendar(archived),
                            etag: CalendarEndpointSupport.CalendarEtag(
                                archived.CalendarId,
                                archived.Version));
                    }

                    var unarchived = store.UnarchiveCalendar(
                        scope.OrganizationId,
                        calendarId,
                        current.Version,
                        now);
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        CalendarDtoMapper.Calendar(unarchived),
                        etag: CalendarEndpointSupport.CalendarEtag(
                            unarchived.CalendarId,
                            unarchived.Version));
                }

                if (current.Status == CalendarStatus.Archived)
                {
                    return CalendarProblems.Forbidden(
                        context,
                        "calendar.archived",
                        "An archived calendar cannot be changed.");
                }

                var name = input.NameSpecified ? input.Name! : current.Name;
                var description = input.DescriptionSpecified ? input.Description : current.Description;
                var timeZone = input.TimeZoneSpecified ? input.TimeZone! : current.TimeZone;
                if (string.Equals(name, current.Name, StringComparison.Ordinal)
                    && string.Equals(description, current.Description, StringComparison.Ordinal)
                    && string.Equals(timeZone, current.TimeZone, StringComparison.Ordinal))
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        CalendarDtoMapper.Calendar(current),
                        etag: currentEtag);
                }

                var updated = store.UpdateCalendar(current with
                {
                    Name = name,
                    Description = description,
                    TimeZone = timeZone,
                    Version = current.Version + 1,
                    UpdatedAt = now,
                });
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    CalendarDtoMapper.Calendar(updated),
                    etag: CalendarEndpointSupport.CalendarEtag(
                        updated.CalendarId,
                        updated.Version));
            });
        });

        app.MapDelete("/api/calendar/calendars/{calendarId}",
            async Task<IResult> (string calendarId, HttpContext context) =>
        {
            if (!CalendarEndpointSupport.TryResolveScope(
                    context,
                    rbac,
                    RbacPermissions.CalendarWrite,
                    out var scope,
                    out var error))
            {
                return error!;
            }

            if (CalendarEndpointSupport.RequireIdempotencyKey(context, out var key) is { } keyError)
            {
                return keyError;
            }

            var (body, bodyError) = await CalendarEndpointSupport.ReadBodyAsync(context);
            if (bodyError is not null)
            {
                return bodyError;
            }

            var scopedKey = CalendarEndpointSupport.ScopedIdempotencyKey(scope, context, key);
            using var gate = await idempotency.LockAsync(scopedKey, context.RequestAborted);
            if (CalendarEndpointSupport.TryReplay(
                    context,
                    idempotency,
                    scopedKey,
                    body!,
                    out var fingerprint) is { } replay)
            {
                return replay;
            }

            return CalendarEndpointSupport.Execute(context, () =>
            {
                var decision = policy.AuthorizeCalendar(
                    scope.Principal,
                    calendarId,
                    CalendarAccessLevel.Manage,
                    allowArchived: true);
                if (!decision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, decision);
                }

                var current = store.GetCalendar(scope.OrganizationId, calendarId);
                if (current is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                if (CalendarEndpointSupport.CheckIfMatch(
                        context,
                        CalendarEndpointSupport.CalendarEtag(current.CalendarId, current.Version))
                    is { } precondition)
                {
                    return precondition;
                }

                var activeFeeds = store.ListFeeds(
                    scope.OrganizationId,
                    calendarId,
                    CalendarFeedStatus.Active,
                    limit: 500);
                if (activeFeeds.Count > 0 && audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                if (!store.DeleteCalendar(
                        scope.OrganizationId,
                        calendarId,
                        DateTimeOffset.UtcNow,
                        () =>
                        {
                            foreach (var feed in activeFeeds)
                            {
                                audit.RecordMandatory(
                                    context,
                                    new CalendarAuditEvent(
                                        CalendarAuditEvents.FeedRevoked,
                                        scope.OrganizationId,
                                        "revoke",
                                        "calendar_feed",
                                        feed.FeedId,
                                        new Dictionary<string, object?>
                                        {
                                            ["feedId"] = feed.FeedId,
                                            ["reasonCode"] = "calendar_deleted",
                                        }));
                            }
                        }))
                {
                    return CalendarProblems.NotFound(context);
                }

                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    new PlatformCalendarDeletedDto(true, calendarId));
            });
        });
    }
}
