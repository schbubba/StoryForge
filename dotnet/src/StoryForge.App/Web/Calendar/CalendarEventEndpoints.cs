using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.SystemApi;
using StoryForge.Calendar;
using StoryForge.Calendar.Audit;

namespace StoryForge.App.Web.Calendar;

/// <summary>Native event create, read, update, cancel, occurrence and export routes.</summary>
internal static partial class CalendarEventEndpoints
{
    public static void Map(
        WebApplication app,
        CalendarStore store,
        RbacService rbac,
        AuditTrail? auditTrail,
        CalendarConnectionRuntime? connections = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(rbac);
        var policy = new CalendarAccessPolicy(rbac, store);
        var audit = new CalendarAuditRecorder(auditTrail);
        var idempotency = new IdempotencyStore();

        app.MapPost("/api/calendar/events", async Task<IResult> (HttpContext context) =>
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
                var input = CalendarRequestParser.ParseEventCreate(json);
                var calendarDecision = policy.AuthorizeCalendar(
                    scope.Principal,
                    input.CalendarId,
                    CalendarAccessLevel.Write);
                if (!calendarDecision.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, calendarDecision);
                }

                var calendar = store.GetCalendar(scope.OrganizationId, input.CalendarId);
                if (calendar is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var recurrence = CalendarRequestParser.ParseRecurrence(
                    input.RecurrenceElement,
                    input.Time.IsAllDay);
                var now = DateTimeOffset.UtcNow;
                var record = new CalendarEventRecord(
                    CalendarIds.NewEvent(),
                    calendar.CalendarId,
                    scope.OrganizationId,
                    scope.Principal.Id,
                    input.Title,
                    input.Description,
                    input.Location,
                    input.MeetingUrl,
                    input.Visibility,
                    input.Status,
                    input.Time,
                    input.TimeZone,
                    recurrence,
                    [],
                    input.Participants,
                    input.Reminders,
                    Sequence: 0,
                    Version: 1,
                    now,
                    now,
                    CancelledAt: null);
                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var created = store.CreateEvent(record, now);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.EventCreated,
                        scope.OrganizationId,
                        "create",
                        "calendar_event",
                        created.EventId,
                        new Dictionary<string, object?>
                        {
                            ["eventId"] = created.EventId,
                            ["calendarId"] = created.CalendarId,
                            ["scope"] = CalendarDtoMapper.ScopeToken(calendar.Scope),
                            ["version"] = created.Version,
                            ["hasRecurrence"] = created.Recurrence is not null,
                            ["visibility"] = CalendarDtoMapper.VisibilityToken(created.Visibility),
                            ["hasParticipants"] = created.Participants.Count > 0,
                            ["hasReminders"] = created.Reminders.Count > 0,
                        }),
                    rollback: () => store.DeleteEventForRollback(
                        scope.OrganizationId,
                        created.EventId));
                connections?.EnqueueEvent(created);
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status201Created,
                    CalendarDtoMapper.Event(created),
                    $"/api/calendar/events/{created.EventId}",
                    CalendarEndpointSupport.EventEtag(created.EventId, created.Version));
            });
        });

        app.MapGet("/api/calendar/events/{eventId}", (string eventId, HttpContext context) =>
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
                var access = policy.AuthorizeEvent(
                    scope.Principal,
                    eventId,
                    CalendarAccessLevel.Read);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access.Decision);
                }

                if (access.DetailsVisible && access.Event is not null)
                {
                    return CalendarEndpointSupport.EventResult(context, access.Event);
                }

                if (access.Busy is not null)
                {
                    var busy = CalendarDtoMapper.Busy(access.Busy);
                    context.Response.Headers.ETag = CalendarEndpointSupport.EventEtag(
                        busy.EventId,
                        busy.Version);
                    return Results.Json(busy, CalendarEndpointSupport.JsonOptions);
                }

                return CalendarProblems.NotFound(context);
            });
        });

        app.MapPatch("/api/calendar/events/{eventId}",
            async Task<IResult> (string eventId, HttpContext context) =>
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
                var input = CalendarRequestParser.ParseEventPatch(json);
                var access = policy.AuthorizeEvent(
                    scope.Principal,
                    eventId,
                    CalendarAccessLevel.Write,
                    includeCancelled: true);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access.Decision);
                }

                if (access.Event is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var current = access.Event;
                if (current.Status == CalendarEventStatus.Cancelled)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.event.cancelled",
                        "A cancelled event cannot be updated.");
                }

                var currentEtag = CalendarEndpointSupport.EventEtag(
                    current.EventId,
                    current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                var updatedTime = CalendarRequestParser.ApplyTimePatch(
                    input.Time,
                    current.Time);
                var updatedRecurrence = input.RecurrenceSpecified
                    ? CalendarRequestParser.ParseRecurrence(
                        input.RecurrenceElement,
                        updatedTime.IsAllDay)
                    : current.Recurrence;
                var updated = current with
                {
                    Title = input.TitleSpecified ? input.Title! : current.Title,
                    Description = input.DescriptionSpecified
                        ? input.Description
                        : current.Description,
                    Location = input.LocationSpecified ? input.Location : current.Location,
                    MeetingUrl = input.MeetingUrlSpecified ? input.MeetingUrl : current.MeetingUrl,
                    Visibility = input.VisibilitySpecified ? input.Visibility : current.Visibility,
                    Status = input.StatusSpecified ? input.Status : current.Status,
                    Time = updatedTime,
                    TimeZone = input.TimeZoneSpecified ? input.TimeZone! : current.TimeZone,
                    Recurrence = updatedRecurrence,
                    Participants = input.ParticipantsSpecified
                        ? input.Participants
                        : current.Participants,
                    Reminders = input.RemindersSpecified ? input.Reminders : current.Reminders,
                    Sequence = current.Sequence + 1,
                    Version = current.Version + 1,
                    UpdatedAt = DateTimeOffset.UtcNow,
                };
                var changedFields = SeriesChangedFields(current, updated);
                if (changedFields.Count == 0)
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        CalendarDtoMapper.Event(current),
                        etag: currentEtag);
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpdateEvent(updated, updated.UpdatedAt);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.EventUpdated,
                        scope.OrganizationId,
                        "update",
                        "calendar_event",
                        result.EventId,
                        new Dictionary<string, object?>
                        {
                            ["eventId"] = result.EventId,
                            ["calendarId"] = result.CalendarId,
                            ["changeType"] = "series",
                            ["changedFields"] = changedFields.ToArray(),
                            ["version"] = result.Version,
                        }),
                    rollback: () => store.RestoreEventForRollback(current));
                connections?.EnqueueEvent(result);
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    CalendarDtoMapper.Event(result),
                    etag: CalendarEndpointSupport.EventEtag(result.EventId, result.Version));
            });
        });

        app.MapPost("/api/calendar/events/{eventId}/cancel",
            async Task<IResult> (string eventId, HttpContext context) =>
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
                var access = policy.AuthorizeEvent(
                    scope.Principal,
                    eventId,
                    CalendarAccessLevel.Write,
                    includeCancelled: true);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access.Decision);
                }

                if (access.Event is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var current = access.Event;
                var currentEtag = CalendarEndpointSupport.EventEtag(
                    current.EventId,
                    current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (current.Status == CalendarEventStatus.Cancelled)
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        CalendarDtoMapper.Event(current),
                        etag: currentEtag);
                }

                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var cancelled = store.CancelEvent(
                    scope.OrganizationId,
                    eventId,
                    current.Version,
                    DateTimeOffset.UtcNow);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.EventCancelled,
                        scope.OrganizationId,
                        "cancel",
                        "calendar_event",
                        cancelled.EventId,
                        new Dictionary<string, object?>
                        {
                            ["eventId"] = cancelled.EventId,
                            ["calendarId"] = cancelled.CalendarId,
                            ["version"] = cancelled.Version,
                            ["reasonCode"] = "user_requested",
                        }),
                    rollback: () => store.RestoreEventForRollback(current));
                connections?.EnqueueEvent(cancelled);
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    CalendarDtoMapper.Event(cancelled),
                    etag: CalendarEndpointSupport.EventEtag(cancelled.EventId, cancelled.Version));
            });
        });

        app.MapPatch("/api/calendar/events/{eventId}/occurrences/{occurrenceKey}",
            async Task<IResult> (string eventId, string occurrenceKey, HttpContext context) =>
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
                var access = policy.AuthorizeEvent(
                    scope.Principal,
                    eventId,
                    CalendarAccessLevel.Write,
                    includeCancelled: true);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access.Decision);
                }

                if (access.Event is null || access.Calendar is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var current = access.Event;
                if (current.Status == CalendarEventStatus.Cancelled)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.event.cancelled",
                        "A cancelled event cannot be updated.");
                }

                var currentEtag = CalendarEndpointSupport.EventEtag(
                    current.EventId,
                    current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (!CalendarRecurrenceExpander.IsOccurrenceKeyInSeries(
                        access.Calendar,
                        current,
                        occurrenceKey))
                {
                    return OccurrenceNotFound(context);
                }

                var input = CalendarRequestParser.ParseOccurrencePatch(json, current.Time);
                var existing = current.Exceptions.FirstOrDefault(exception =>
                    string.Equals(
                        exception.OccurrenceKey,
                        occurrenceKey,
                        StringComparison.Ordinal));
                var exceptionRecord = new CalendarOccurrenceException(
                    current.EventId,
                    occurrenceKey,
                    CalendarOccurrenceExceptionAction.Modified,
                    input.ReplacementTime,
                    input.TitleSpecified ? input.Title : existing?.Title,
                    input.DescriptionSpecified ? input.Description : existing?.Description,
                    input.LocationSpecified ? input.Location : existing?.Location,
                    input.MeetingUrlSpecified ? input.MeetingUrl : existing?.MeetingUrl,
                    input.RemindersSpecified ? input.Reminders : existing?.Reminders);
                var exceptions = current.Exceptions
                    .Where(exception => !string.Equals(
                        exception.OccurrenceKey,
                        occurrenceKey,
                        StringComparison.Ordinal))
                    .Append(exceptionRecord)
                    .ToArray();
                var updated = current with
                {
                    Exceptions = exceptions,
                    Sequence = current.Sequence + 1,
                    Version = current.Version + 1,
                    UpdatedAt = DateTimeOffset.UtcNow,
                };
                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpdateEvent(updated, updated.UpdatedAt);
                var changedFields = OccurrenceChangedFields(existing, exceptionRecord);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.EventUpdated,
                        scope.OrganizationId,
                        "update",
                        "calendar_event",
                        result.EventId,
                        new Dictionary<string, object?>
                        {
                            ["eventId"] = result.EventId,
                            ["calendarId"] = result.CalendarId,
                            ["changeType"] = "occurrence",
                            ["changedFields"] = changedFields.ToArray(),
                            ["version"] = result.Version,
                            ["occurrenceId"] = occurrenceKey,
                        }),
                    rollback: () => store.RestoreEventForRollback(current));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    CalendarDtoMapper.Event(result),
                    etag: CalendarEndpointSupport.EventEtag(result.EventId, result.Version));
            });
        });

        app.MapDelete("/api/calendar/events/{eventId}/occurrences/{occurrenceKey}",
            async Task<IResult> (string eventId, string occurrenceKey, HttpContext context) =>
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
                var access = policy.AuthorizeEvent(
                    scope.Principal,
                    eventId,
                    CalendarAccessLevel.Write,
                    includeCancelled: true);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access.Decision);
                }

                if (access.Event is null || access.Calendar is null)
                {
                    return CalendarProblems.NotFound(context);
                }

                var current = access.Event;
                if (current.Status == CalendarEventStatus.Cancelled)
                {
                    return CalendarProblems.Conflict(
                        context,
                        "calendar.event.cancelled",
                        "A cancelled event cannot be updated.");
                }

                var currentEtag = CalendarEndpointSupport.EventEtag(
                    current.EventId,
                    current.Version);
                if (CalendarEndpointSupport.CheckIfMatch(context, currentEtag) is { } precondition)
                {
                    return precondition;
                }

                if (!CalendarRecurrenceExpander.IsOccurrenceKeyInSeries(
                        access.Calendar,
                        current,
                        occurrenceKey))
                {
                    return OccurrenceNotFound(context);
                }

                var existing = current.Exceptions.FirstOrDefault(exception =>
                    string.Equals(
                        exception.OccurrenceKey,
                        occurrenceKey,
                        StringComparison.Ordinal));
                if (existing?.Action == CalendarOccurrenceExceptionAction.Cancelled)
                {
                    return CalendarEndpointSupport.Complete(
                        context,
                        idempotency,
                        scopedKey,
                        fingerprint,
                        StatusCodes.Status200OK,
                        CalendarDtoMapper.Event(current),
                        etag: currentEtag);
                }

                var exceptions = current.Exceptions
                    .Where(exception => !string.Equals(
                        exception.OccurrenceKey,
                        occurrenceKey,
                        StringComparison.Ordinal))
                    .Append(new CalendarOccurrenceException(
                        current.EventId,
                        occurrenceKey,
                        CalendarOccurrenceExceptionAction.Cancelled))
                    .ToArray();
                var updated = current with
                {
                    Exceptions = exceptions,
                    Sequence = current.Sequence + 1,
                    Version = current.Version + 1,
                    UpdatedAt = DateTimeOffset.UtcNow,
                };
                if (audit.Preflight(context) is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpdateEvent(updated, updated.UpdatedAt);
                audit.RecordMandatory(
                    context,
                    new CalendarAuditEvent(
                        CalendarAuditEvents.EventCancelled,
                        scope.OrganizationId,
                        "cancel",
                        "calendar_event",
                        result.EventId,
                        new Dictionary<string, object?>
                        {
                            ["eventId"] = result.EventId,
                            ["calendarId"] = result.CalendarId,
                            ["version"] = result.Version,
                            ["occurrenceId"] = occurrenceKey,
                            ["reasonCode"] = "user_requested",
                        }),
                    rollback: () => store.RestoreEventForRollback(current));
                return CalendarEndpointSupport.Complete(
                    context,
                    idempotency,
                    scopedKey,
                    fingerprint,
                    StatusCodes.Status200OK,
                    CalendarDtoMapper.Event(result),
                    etag: CalendarEndpointSupport.EventEtag(result.EventId, result.Version));
            });
        });
        app.MapGet("/api/calendar/events/{eventId}/export.ics",
            (string eventId, HttpContext context) =>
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
                var access = policy.AuthorizeEvent(
                    scope.Principal,
                    eventId,
                    CalendarAccessLevel.Read);
                if (!access.IsAllowed)
                {
                    return CalendarEndpointSupport.FromDecision(context, access.Decision);
                }
                if (!access.DetailsVisible
                    || access.Event is null
                    || access.Calendar is null)
                {
                    return CalendarProblems.Forbidden(
                        context,
                        "calendar.event.private",
                        "Event details are private.");
                }
                return CalendarEventExport.Build(context, access.Calendar, access.Event);
            });
        });
    }

}
