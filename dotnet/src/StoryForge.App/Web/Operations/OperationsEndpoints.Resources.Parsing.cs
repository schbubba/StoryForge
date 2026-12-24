using System.Text.Json;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal static partial class OperationsEndpoints
{
    private static Dictionary<string, object?> ReservationAuditMetadata(ReservationSetRecord set)
    {
        var metadata = new Dictionary<string, object?>
        {
            ["reservationSetId"] = set.ReservationSetId,
            ["status"] = set.Status,
        };
        if (set.OperationId is not null)
        {
            metadata["operationId"] = set.OperationId;
        }

        if (set.CommitmentId is not null)
        {
            metadata["commitmentId"] = set.CommitmentId;
        }

        if (set.WorkItemId is not null)
        {
            metadata["workItemId"] = set.WorkItemId;
        }

        return metadata;
    }

    private static ResourceTypeWriteInput ReadResourceTypeInput(JsonElement body)
    {
        try
        {
            var input = OperationsEndpointSupport.Deserialize<ResourceTypeWriteInput>(body)
                ?? throw new OperationsValidationException(
                    "The resource type request body is required.");
            return input with
            {
                DescriptionSpecified = body.TryGetProperty("description", out _),
            };
        }
        catch (JsonException)
        {
            throw new OperationsValidationException(
                "The resource type request body has an invalid shape.");
        }
    }

    private static ResourceWriteInput ReadResourceInput(JsonElement body)
    {
        try
        {
            var input = OperationsEndpointSupport.Deserialize<ResourceWriteInput>(body)
                ?? throw new OperationsValidationException(
                    "The resource request body is required.");
            return input with
            {
                DescriptionSpecified = body.TryGetProperty("description", out _),
                CalendarIdSpecified = body.TryGetProperty("calendarId", out _),
                ReferenceSpecified = body.TryGetProperty("referenceType", out _)
                    || body.TryGetProperty("referenceId", out _),
                LocationSpecified = body.TryGetProperty("location", out _),
            };
        }
        catch (JsonException)
        {
            throw new OperationsValidationException(
                "The resource request body has an invalid shape.");
        }
    }

    private static ReservationSetCreateInput ReadReservationCreateInput(JsonElement body)
    {
        var operationId = OperationsEndpointSupport.OptionalString(body, "operationId");
        var commitmentId = OperationsEndpointSupport.OptionalString(body, "commitmentId");
        var workItemId = OperationsEndpointSupport.OptionalString(body, "workItemId");
        var holdMinutes = OperationsEndpointSupport.OptionalInt(body, "holdMinutes");
        DateTimeOffset? topStart = OperationsRequestValues.OptionalBodyTimestamp(body, "startAt");
        DateTimeOffset? topEnd = OperationsRequestValues.OptionalBodyTimestamp(body, "endAt");
        var topQuantity = OperationsEndpointSupport.OptionalInt(body, "quantity");
        var items = new List<ReservationItemInput>();
        if (body.TryGetProperty("items", out var itemsElement))
        {
            if (itemsElement.ValueKind != JsonValueKind.Array)
            {
                throw new OperationsValidationException("items must be a JSON array.");
            }

            foreach (var item in itemsElement.EnumerateArray())
            {
                if (item.ValueKind != JsonValueKind.Object)
                {
                    throw new OperationsValidationException(
                        "Each reservation item must be a JSON object.");
                }

                items.Add(new ReservationItemInput(
                    OperationsEndpointSupport.OptionalString(item, "resourceId"),
                    OperationsRequestValues.OptionalBodyTimestamp(item, "startAt") ?? topStart,
                    OperationsRequestValues.OptionalBodyTimestamp(item, "endAt") ?? topEnd,
                    OperationsEndpointSupport.OptionalInt(item, "quantity") ?? topQuantity));
            }
        }
        else
        {
            items.Add(new ReservationItemInput(
                OperationsEndpointSupport.OptionalString(body, "resourceId"),
                topStart,
                topEnd,
                topQuantity));
        }

        return new ReservationSetCreateInput(
            items,
            operationId,
            commitmentId,
            workItemId,
            holdMinutes);
    }
}
