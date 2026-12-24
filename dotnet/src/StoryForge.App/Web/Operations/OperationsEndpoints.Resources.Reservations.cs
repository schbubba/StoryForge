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
    private sealed record ReservationCommandCall(
        string Action,
        DateTimeOffset? StartAt,
        DateTimeOffset? EndAt,
        int? HoldMinutes,
        string? ReasonCode);

    private static void MapReservationRoutes(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/reservations", (HttpContext context) =>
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
                var resourceId = query["resourceId"].ToString();
                var from = OperationsRequestValues.OptionalQueryTimestamp(query["from"].ToString(), "from");
                var to = OperationsRequestValues.OptionalQueryTimestamp(query["to"].ToString(), "to");
                var asOf = OperationsRequestValues.OptionalQueryTimestamp(query["asOf"].ToString(), "asOf");
                var status = query["status"].ToString();
                var limit = OperationsRequestValues.OptionalQueryInt(query["limit"].ToString(), "limit") ?? 200;
                if (asOf is null)
                {
                    store.ExpireReservationHolds(scope.OrganizationId, DateTimeOffset.UtcNow);
                }

                var sets = store.ListReservationSets(
                    scope.OrganizationId,
                    string.IsNullOrWhiteSpace(resourceId) ? null : resourceId,
                    from,
                    to,
                    string.IsNullOrWhiteSpace(status) ? null : status,
                    asOf,
                    limit);
                return OperationsEndpointSupport.Json(new { items = sets });
            });
        });

        group.MapGet("/reservations/{reservationSetId}", (string reservationSetId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                if (string.IsNullOrWhiteSpace(context.Request.Query["asOf"].ToString()))
                {
                    store.ExpireReservationHolds(scope.OrganizationId, DateTimeOffset.UtcNow);
                }

                var set = store.GetReservationSet(scope.OrganizationId, reservationSetId);
                if (set is null)
                {
                    return OperationsProblems.NotFound(context, "reservation", reservationSetId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    set.ReservationSetId, set.Version);
                return OperationsEndpointSupport.Json(set);
            });
        });

        group.MapPost("/reservations", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsReservationsWrite,
                    out var scope, out var error))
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
                var input = ReadReservationCreateInput(body);
                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var created = store.HoldReservationSet(
                    scope.OrganizationId,
                    input,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                var metadata = ReservationAuditMetadata(created);
                metadata["resourceCount"] = created.Items.Count;
                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.ReservationCreated,
                        scope.OrganizationId,
                        "create",
                        "reservation",
                        created.ReservationSetId,
                        metadata),
                    rollback: () => store.RemoveReservationSetForRollback(
                        scope.OrganizationId, created.ReservationSetId));
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    created.ReservationSetId, created.Version);
                var location = $"{RoutePrefix}/reservations/{created.ReservationSetId}";
                var serialized = OperationsEndpointSupport.Serialize(created);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    serialized,
                    location,
                    created.ReservationSetId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapPost("/reservations/{reservationSetId}/confirm",
            (string reservationSetId, HttpContext context) =>
                ExecuteReservationCommandAsync(
                    context, store, rbac, audit, reservationSetId,
                    allowEmpty: true,
                    body => new ReservationCommandCall("confirm", null, null, null, null)));

        group.MapPost("/reservations/{reservationSetId}/move",
            (string reservationSetId, HttpContext context) =>
                ExecuteReservationCommandAsync(
                    context, store, rbac, audit, reservationSetId,
                    allowEmpty: false,
                    body => new ReservationCommandCall(
                        "move",
                        OperationsRequestValues.RequiredBodyTimestamp(body, "startAt"),
                        OperationsRequestValues.RequiredBodyTimestamp(body, "endAt"),
                        OperationsEndpointSupport.OptionalInt(body, "holdMinutes"),
                        null)));

        group.MapPost("/reservations/{reservationSetId}/cancel",
            (string reservationSetId, HttpContext context) =>
                ExecuteReservationCommandAsync(
                    context, store, rbac, audit, reservationSetId,
                    allowEmpty: true,
                    body => new ReservationCommandCall(
                        "cancel", null, null, null,
                        OperationsEndpointSupport.OptionalString(body, "reasonCode"))));

        group.MapPost("/reservations/{reservationSetId}/fulfill",
            (string reservationSetId, HttpContext context) =>
                ExecuteReservationCommandAsync(
                    context, store, rbac, audit, reservationSetId,
                    allowEmpty: true,
                    body => new ReservationCommandCall("fulfill", null, null, null, null)));

        group.MapPost("/reservations/{reservationSetId}/mark-no-show",
            (string reservationSetId, HttpContext context) =>
                ExecuteReservationCommandAsync(
                    context, store, rbac, audit, reservationSetId,
                    allowEmpty: true,
                    body => new ReservationCommandCall("no_show", null, null, null, null)));
    }

    private static async Task<IResult> ExecuteReservationCommandAsync(
        HttpContext context,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit,
        string reservationSetId,
        bool allowEmpty,
        Func<JsonElement, ReservationCommandCall> read)
    {
        if (!OperationsEndpointSupport.TryResolveScope(
                context, rbac, RbacPermissions.OperationsReservationsWrite,
                out var scope, out var error))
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
                context, bodyBytes, allowEmpty, out var body, out var parseError))
        {
            return parseError!;
        }

        return OperationsEndpointSupport.Execute(context, () =>
        {
            var current = store.GetReservationSet(scope.OrganizationId, reservationSetId);
            if (current is null)
            {
                return OperationsProblems.NotFound(context, "reservation", reservationSetId);
            }

            if (OperationsEndpointSupport.CheckIfMatchValue(
                    context,
                    OperationsEndpointSupport.WorkItemEtag(
                        current.ReservationSetId, current.Version)) is { } precondition)
            {
                return precondition;
            }

            var call = read(body);
            if (audit.Preflight() is { } unavailable)
            {
                return unavailable;
            }

            var actor = OperationsEndpointSupport.Actor(context);
            var now = DateTimeOffset.UtcNow;
            ReservationSetChangeResult? result = call.Action switch
            {
                "confirm" => store.ConfirmReservationSet(
                    scope.OrganizationId, reservationSetId, current.Version, actor, now),
                "move" => store.MoveReservationSet(
                    scope.OrganizationId, reservationSetId,
                    call.StartAt, call.EndAt, call.HoldMinutes,
                    current.Version, actor, now),
                "cancel" => store.CancelReservationSet(
                    scope.OrganizationId, reservationSetId,
                    call.ReasonCode, current.Version, actor, now),
                "fulfill" => store.FulfillReservationSet(
                    scope.OrganizationId, reservationSetId, current.Version, actor, now),
                "no_show" => store.MarkReservationSetNoShow(
                    scope.OrganizationId, reservationSetId, current.Version, actor, now),
                _ => throw new OperationsValidationException("Unknown reservation command."),
            };
            if (result is null)
            {
                return OperationsProblems.NotFound(context, "reservation", reservationSetId);
            }

            var updated = result.Current!;
            if (result.Changed)
            {
                var metadata = ReservationAuditMetadata(updated);
                metadata["version"] = updated.Version;
                var eventType = call.Action == "cancel"
                    ? OperationsAuditEvents.ReservationCancelled
                    : OperationsAuditEvents.ReservationChanged;
                var actionName = call.Action == "no_show" ? "mark_no_show" : call.Action;
                if (call.Action == "cancel")
                {
                    metadata["priorStatus"] = result.Previous!.Status;
                    metadata["status"] = updated.Status;
                    if (!string.IsNullOrWhiteSpace(call.ReasonCode))
                    {
                        metadata["reasonCode"] = call.ReasonCode.Trim();
                    }
                }
                else
                {
                    metadata.Remove("status");
                    metadata["priorStatus"] = result.Previous!.Status;
                    metadata["newStatus"] = updated.Status;
                    metadata["changeType"] = call.Action switch
                    {
                        "confirm" => "confirmed",
                        "move" => "moved",
                        "fulfill" => "fulfilled",
                        "no_show" => "no_show",
                        _ => "changed",
                    };
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        eventType,
                        scope.OrganizationId,
                        actionName,
                        "reservation",
                        updated.ReservationSetId,
                        metadata),
                    rollback: () => store.RestoreReservationSet(
                        scope.OrganizationId, result.Previous!));
            }

            context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                updated.ReservationSetId, updated.Version);
            var serialized = OperationsEndpointSupport.Serialize(updated);
            OperationsEndpointSupport.SaveIdempotency(
                store, scope, context, key, bodyBytes,
                StatusCodes.Status200OK,
                serialized,
                resourceId: updated.ReservationSetId);
            return OperationsEndpointSupport.Json(updated);
        });
    }
}
