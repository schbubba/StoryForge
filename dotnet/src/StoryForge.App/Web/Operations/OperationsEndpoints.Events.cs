using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;

namespace StoryForge.App.Web.Operations;

internal sealed record BusinessEventDto(
    long Sequence,
    string EventId,
    string EventType,
    string SubjectType,
    string SubjectId,
    string Source,
    string? CorrelationId,
    JsonElement Payload,
    DateTimeOffset OccurredAt,
    DateTimeOffset CreatedAt);

internal sealed record BusinessEventPageDto(
    IReadOnlyList<BusinessEventDto> Items,
    string? NextCursor);

/// <summary>
/// Read-only business event log: organization-scoped query with filters and
/// cursor pagination, plus a live SSE stream with Last-Event-ID replay. Both
/// routes require operations.read; polling stays the recovery path.
/// </summary>
internal static partial class OperationsEndpoints
{
    private static void MapEvents(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac)
    {
        group.MapGet("/events", (HttpContext context) =>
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
                long? afterSequence = null;
                var cursor = query["cursor"].ToString();
                if (!string.IsNullOrWhiteSpace(cursor))
                {
                    if (!BusinessEventCursor.TryDecode(cursor, out var decoded))
                    {
                        throw new OperationsValidationException(
                            "cursor is not a valid business event cursor.");
                    }

                    afterSequence = decoded;
                }

                var page = store.ListBusinessEventsPage(
                    scope.OrganizationId,
                    eventType: query["type"].ToString(),
                    subjectType: query["subjectType"].ToString(),
                    subjectId: query["subjectId"].ToString(),
                    source: query["source"].ToString(),
                    occurredAfter: ParseEventTime(
                        query["occurredAfter"].ToString(), "occurredAfter"),
                    occurredBefore: ParseEventTime(
                        query["occurredBefore"].ToString(), "occurredBefore"),
                    afterSequence: afterSequence,
                    limit: ParseEventLimit(query["limit"].ToString()));
                return OperationsEndpointSupport.Json(new BusinessEventPageDto(
                    page.Items.Select(MapBusinessEvent).ToArray(),
                    page.NextCursor));
            });
        });

        group.MapGet("/events/stream", async (
            HttpContext context,
            CancellationToken cancellationToken) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                await error!.ExecuteAsync(context).ConfigureAwait(false);
                return;
            }

            var cursor = 0L;
            var lastEventId = context.Request.Headers["Last-Event-ID"].ToString();
            if (!string.IsNullOrWhiteSpace(lastEventId)
                && long.TryParse(
                    lastEventId,
                    NumberStyles.Integer,
                    CultureInfo.InvariantCulture,
                    out var parsedId)
                && parsedId >= 0)
            {
                cursor = parsedId;
            }

            var queryCursor = context.Request.Query["cursor"].ToString();
            if (!string.IsNullOrWhiteSpace(queryCursor))
            {
                if (!BusinessEventCursor.TryDecode(queryCursor, out var decoded))
                {
                    var invalid = OperationsProblems.BadRequest(
                        context,
                        "operations.validation",
                        "cursor is not a valid business event cursor.");
                    await invalid.ExecuteAsync(context).ConfigureAwait(false);
                    return;
                }

                cursor = Math.Max(cursor, decoded);
            }

            context.Response.ContentType = "text/event-stream";
            context.Response.Headers.CacheControl = "no-cache";
            var idle = 0;
            try
            {
                await context.Response.Body.FlushAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (!cancellationToken.IsCancellationRequested)
                {
                    var page = store.ListBusinessEventsPage(
                        scope.OrganizationId,
                        afterSequence: cursor == 0 ? null : cursor,
                        limit: 200);
                    if (page.Items.Count == 0)
                    {
                        if (idle == 0 || idle % 15 == 0)
                        {
                            await context.Response.WriteAsync(
                                    ": keep-alive\n\n", cancellationToken)
                                .ConfigureAwait(false);
                            await context.Response.Body.FlushAsync(cancellationToken)
                                .ConfigureAwait(false);
                        }

                        idle++;
                        if (idle > 600)
                        {
                            break;
                        }

                        await Task.Delay(TimeSpan.FromSeconds(1), cancellationToken)
                            .ConfigureAwait(false);
                        continue;
                    }

                    idle = 0;
                    var frames = new StringBuilder();
                    foreach (var item in page.Items)
                    {
                        cursor = item.Sequence;
                        var dto = MapBusinessEvent(item);
                        frames
                            .Append("id: ").Append(item.Sequence).Append('\n')
                            .Append("data: ")
                            .Append(JsonSerializer.Serialize(dto, OperationsJson.Options))
                            .Append("\n\n");
                    }

                    await context.Response.WriteAsync(frames.ToString(), cancellationToken)
                        .ConfigureAwait(false);
                    await context.Response.Body.FlushAsync(cancellationToken)
                        .ConfigureAwait(false);
                }
            }
            catch (OperationCanceledException) when (cancellationToken.IsCancellationRequested)
            {
                // The caller closed the stream.
            }
        });
    }

    private static BusinessEventDto MapBusinessEvent(BusinessEventRecord record) =>
        new(
            record.Sequence,
            record.EventId,
            record.EventType,
            record.SubjectType,
            record.SubjectId,
            record.Source,
            record.CorrelationId,
            OperationsDtoMapper.ParseJson(record.PayloadJson),
            record.OccurredAt,
            record.CreatedAt);

    private static DateTimeOffset? ParseEventTime(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return null;
        }

        if (!DateTimeOffset.TryParse(
                value.Trim(),
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed))
        {
            throw new OperationsValidationException(
                $"{name} must be an ISO 8601 date-time with an optional offset.");
        }

        return parsed;
    }

    private static int ParseEventLimit(string? value)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            return 50;
        }

        if (!int.TryParse(
                value.Trim(),
                NumberStyles.Integer,
                CultureInfo.InvariantCulture,
                out var limit)
            || limit < 1
            || limit > 200)
        {
            throw new OperationsValidationException(
                "limit must be an integer between 1 and 200.");
        }

        return limit;
    }
}
