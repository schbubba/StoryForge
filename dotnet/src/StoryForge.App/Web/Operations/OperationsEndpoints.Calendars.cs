using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapCalendars(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/organization-time-zone", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var current = store.GetOrganizationTimeZone(scope.OrganizationId);
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    scope.OrganizationId,
                    current.UpdatedAt ?? DateTimeOffset.UnixEpoch);
                return OperationsEndpointSupport.Json(current);
            });
        });

        group.MapPut("/organization-time-zone", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsResourcesManage,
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

            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: false, out var body, out var parseError))
            {
                return parseError!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var timeZone = OperationsEndpointSupport.OptionalString(body, "timeZone");
                if (string.IsNullOrWhiteSpace(timeZone))
                {
                    throw new OperationsValidationException("timeZone is required.");
                }

                var current = store.GetOrganizationTimeZone(scope.OrganizationId);
                if (OperationsEndpointSupport.CheckIfMatch(
                        context,
                        scope.OrganizationId,
                        current.UpdatedAt ?? DateTimeOffset.UnixEpoch,
                        out _) is { } precondition)
                {
                    return precondition;
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var result = store.SetOrganizationTimeZone(
                    scope.OrganizationId,
                    timeZone,
                    OperationsEndpointSupport.Actor(context),
                    now);
                if (result.Changed)
                {
                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.OrganizationTimeZoneChanged,
                            scope.OrganizationId,
                            "change",
                            "organization_time_zone",
                            scope.OrganizationId,
                            new Dictionary<string, object?>
                            {
                                ["priorTimeZone"] = result.Previous.TimeZone,
                                ["timeZone"] = result.Current.TimeZone,
                            }),
                        rollback: () => store.RestoreOrganizationTimeZone(
                            scope.OrganizationId, result.Previous));
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    scope.OrganizationId,
                    result.Current.UpdatedAt ?? DateTimeOffset.UnixEpoch);
                var serialized = OperationsEndpointSupport.Serialize(result.Current);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    serialized,
                    resourceId: scope.OrganizationId);
                return OperationsEndpointSupport.Json(result.Current);
            });
        });

        group.MapGet("/calendars", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
                OperationsEndpointSupport.Json(new
                {
                    items = store.ListCalendars(scope.OrganizationId),
                }));
        });

        group.MapPost("/calendars", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsResourcesManage,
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

            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: false, out var body, out var parseError))
            {
                return parseError!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var input = ReadCalendarInput(body);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var now = DateTimeOffset.UtcNow;
                var result = store.CreateCalendar(
                    scope.OrganizationId,
                    input,
                    OperationsEndpointSupport.Actor(context),
                    now);
                var created = result.Current!;
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.CalendarChanged,
                        scope.OrganizationId,
                        "create",
                        "calendar",
                        created.CalendarId,
                        new Dictionary<string, object?>
                        {
                            ["calendarId"] = created.CalendarId,
                            ["changeType"] = "created",
                            ["timeZone"] = created.TimeZone,
                            ["changedFields"] = result.ChangedFields,
                        }),
                    rollback: () => store.RemoveCalendarForRollback(
                        scope.OrganizationId, created.CalendarId));
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    created.CalendarId, created.UpdatedAt);
                var location = $"{RoutePrefix}/calendars/{created.CalendarId}";
                var serialized = OperationsEndpointSupport.Serialize(created);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    serialized,
                    location,
                    created.CalendarId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/calendars/{calendarId}", (string calendarId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var calendar = store.GetCalendar(scope.OrganizationId, calendarId);
                if (calendar is null)
                {
                    return OperationsProblems.NotFound(context, "calendar", calendarId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    calendar.CalendarId, calendar.UpdatedAt);
                return OperationsEndpointSupport.Json(calendar);
            });
        });

        group.MapPatch("/calendars/{calendarId}",
            async (string calendarId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsResourcesManage,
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

                if (!OperationsEndpointSupport.TryParseObject(
                        context, bodyBytes, allowEmpty: false, out var body, out var parseError))
                {
                    return parseError!;
                }

                return OperationsEndpointSupport.Execute(context, () =>
                {
                    var current = store.GetCalendar(scope.OrganizationId, calendarId);
                    if (current is null)
                    {
                        return OperationsProblems.NotFound(context, "calendar", calendarId);
                    }

                    if (OperationsEndpointSupport.CheckIfMatch(
                            context,
                            current.CalendarId,
                            current.UpdatedAt,
                            out var expected) is { } precondition)
                    {
                        return precondition;
                    }

                    var input = ReadCalendarInput(body);
                    if (audit.Preflight() is { } unavailable)
                    {
                        return unavailable;
                    }

                    var result = store.UpdateCalendar(
                        scope.OrganizationId,
                        calendarId,
                        input,
                        expected ?? current.UpdatedAt,
                        OperationsEndpointSupport.Actor(context),
                        DateTimeOffset.UtcNow);
                    if (result is null)
                    {
                        return OperationsProblems.NotFound(context, "calendar", calendarId);
                    }

                    var updated = result.Current!;
                    if (result.Changed)
                    {
                        audit.RecordMandatory(
                            context,
                            new OperationsAuditEvent(
                                OperationsAuditEvents.CalendarChanged,
                                scope.OrganizationId,
                                "update",
                                "calendar",
                                updated.CalendarId,
                                new Dictionary<string, object?>
                                {
                                    ["calendarId"] = updated.CalendarId,
                                    ["changeType"] = "updated",
                                    ["timeZone"] = updated.TimeZone,
                                    ["changedFields"] = result.ChangedFields,
                                }),
                            rollback: () => store.RestoreCalendar(
                                scope.OrganizationId, result.Previous!));
                    }

                    context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                        updated.CalendarId, updated.UpdatedAt);
                    var serialized = OperationsEndpointSupport.Serialize(updated);
                    OperationsEndpointSupport.SaveIdempotency(
                        store, scope, context, key, bodyBytes,
                        StatusCodes.Status200OK,
                        serialized,
                        resourceId: updated.CalendarId);
                    return OperationsEndpointSupport.Json(updated);
                });
            });

        group.MapDelete("/calendars/{calendarId}",
            async (string calendarId, HttpContext context) =>
            {
                if (!OperationsEndpointSupport.TryResolveScope(
                        context, rbac, RbacPermissions.OperationsResourcesManage,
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

                return OperationsEndpointSupport.Execute(context, () =>
                {
                    var current = store.GetCalendar(scope.OrganizationId, calendarId);
                    if (current is null)
                    {
                        return OperationsProblems.NotFound(context, "calendar", calendarId);
                    }

                    if (OperationsEndpointSupport.CheckIfMatch(
                            context,
                            current.CalendarId,
                            current.UpdatedAt,
                            out var expected) is { } precondition)
                    {
                        return precondition;
                    }

                    if (audit.Preflight() is { } unavailable)
                    {
                        return unavailable;
                    }

                    var result = store.DeleteCalendar(
                        scope.OrganizationId,
                        calendarId,
                        expected ?? current.UpdatedAt,
                        OperationsEndpointSupport.Actor(context),
                        DateTimeOffset.UtcNow);
                    if (result is null)
                    {
                        return OperationsProblems.NotFound(context, "calendar", calendarId);
                    }

                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.CalendarChanged,
                            scope.OrganizationId,
                            "delete",
                            "calendar",
                            calendarId,
                            new Dictionary<string, object?>
                            {
                                ["calendarId"] = calendarId,
                                ["changeType"] = "deleted",
                                ["timeZone"] = current.TimeZone,
                            }),
                        rollback: () => store.RestoreCalendar(
                            scope.OrganizationId, result.Previous!));
                    var response = new { deleted = true, calendarId };
                    var serialized = OperationsEndpointSupport.Serialize(response);
                    OperationsEndpointSupport.SaveIdempotency(
                        store, scope, context, key, bodyBytes,
                        StatusCodes.Status200OK,
                        serialized,
                        resourceId: calendarId);
                    return OperationsEndpointSupport.Json(response);
                });
            });

        group.MapGet("/risk-policy", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
                OperationsEndpointSupport.Json(store.GetRiskPolicyView(scope.OrganizationId)));
        });

        group.MapPut("/risk-policy", async (HttpContext context) =>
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

            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: false, out var body, out var parseError))
            {
                return parseError!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var operationTypeKey = OperationsEndpointSupport.OptionalString(
                    body, "operationTypeKey");
                var leadValue = OperationsEndpointSupport.OptionalInt(
                    body, "atRiskLeadSeconds")
                    ?? throw new OperationsValidationException(
                        "atRiskLeadSeconds is required.");
                var requireIncomplete = body.TryGetProperty(
                        "requireIncompleteWork", out var requireElement)
                    && requireElement.ValueKind is JsonValueKind.True or JsonValueKind.False
                        ? requireElement.GetBoolean()
                        : body.TryGetProperty("requireIncompleteWork", out requireElement)
                          && requireElement.ValueKind == JsonValueKind.Null
                            ? false
                            : throw new OperationsValidationException(
                                "requireIncompleteWork must be a boolean.");
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var result = store.UpsertCommitmentRiskPolicy(
                    scope.OrganizationId,
                    operationTypeKey,
                    leadValue,
                    requireIncomplete,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result.Changed)
                {
                    audit.RecordMandatory(
                        context,
                        new OperationsAuditEvent(
                            OperationsAuditEvents.CommitmentRiskPolicyChanged,
                            scope.OrganizationId,
                            "change",
                            "commitment_risk_policy",
                            operationTypeKey ?? "default",
                            new Dictionary<string, object?>
                            {
                                ["operationTypeKey"] = operationTypeKey ?? "default",
                                ["atRiskLeadSeconds"] = result.Current.AtRiskLeadSeconds,
                                ["requireIncompleteWork"] = result.Current.RequireIncompleteWork,
                                ["changedFields"] = result.ChangedFields,
                            }),
                        rollback: () => store.RestoreCommitmentRiskPolicy(
                            scope.OrganizationId,
                            operationTypeKey,
                            result.Previous));
                }

                var serialized = OperationsEndpointSupport.Serialize(result.Current);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK,
                    serialized,
                    resourceId: operationTypeKey ?? "default");
                return OperationsEndpointSupport.Json(result.Current);
            });
        });
    }

    private static OperationsCalendarWriteInput ReadCalendarInput(JsonElement body)
    {
        try
        {
            var input = OperationsEndpointSupport.Deserialize<OperationsCalendarWriteInput>(body)
                ?? throw new OperationsValidationException(
                    "The calendar request body is required.");
            return input with
            {
                DescriptionSpecified = body.TryGetProperty("description", out _),
            };
        }
        catch (JsonException)
        {
            throw new OperationsValidationException(
                "The calendar request body has an invalid shape.");
        }
    }
}
