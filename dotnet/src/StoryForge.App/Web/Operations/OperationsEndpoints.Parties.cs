using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static void MapParties(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        _ = audit;
        group.MapGet("/parties", (HttpContext context) =>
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
                    items = store.ListParties(scope.OrganizationId),
                }));
        });

        group.MapPost("/parties", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWrite,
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
                var created = store.CreateParty(
                    scope.OrganizationId,
                    OperationsEndpointSupport.OptionalString(body, "displayName"),
                    OperationsEndpointSupport.OptionalString(body, "kind"),
                    OperationsEndpointSupport.OptionalString(body, "contactReference"),
                    OperationsEndpointSupport.OptionalString(body, "linkedRecordId"),
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    created.PartyId,
                    created.UpdatedAt);
                var location = $"{RoutePrefix}/parties/{created.PartyId}";
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created,
                    OperationsEndpointSupport.Serialize(created),
                    location,
                    created.PartyId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapGet("/parties/{partyId}", (string partyId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var party = store.GetParty(scope.OrganizationId, partyId);
                if (party is null)
                {
                    return OperationsProblems.NotFound(context, "party", partyId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    party.PartyId,
                    party.UpdatedAt);
                return OperationsEndpointSupport.Json(party);
            });
        });

        group.MapPatch("/parties/{partyId}", async (string partyId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsWrite,
                    out var scope, out var error))
            {
                return error!;
            }

            var bodyBytes = await OperationsEndpointSupport.ReadBodyAsync(context);
            if (!OperationsEndpointSupport.TryParseObject(
                    context, bodyBytes, allowEmpty: false, out var body, out var parseError))
            {
                return parseError!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var current = store.GetParty(scope.OrganizationId, partyId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "party", partyId);
                }

                if (OperationsEndpointSupport.CheckIfMatch(
                        context,
                        current.PartyId,
                        current.UpdatedAt,
                        out var expected) is { } precondition)
                {
                    return precondition;
                }

                var result = store.UpdateParty(
                    scope.OrganizationId,
                    partyId,
                    OperationsRequestValues.PatchText(body, "displayName"),
                    OperationsRequestValues.PatchText(body, "kind"),
                    OperationsRequestValues.PatchText(body, "contactReference"),
                    OperationsRequestValues.PatchText(body, "linkedRecordId"),
                    expected,
                    OperationsEndpointSupport.Actor(context),
                    DateTimeOffset.UtcNow);
                if (result is null)
                {
                    return OperationsProblems.NotFound(context, "party", partyId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.Etag(
                    result.Current.PartyId,
                    result.Current.UpdatedAt);
                return OperationsEndpointSupport.Json(result.Current);
            });
        });
    }
}
