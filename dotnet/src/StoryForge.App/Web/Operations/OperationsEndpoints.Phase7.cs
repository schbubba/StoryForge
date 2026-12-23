using System.Globalization;
using System.Text;
using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Routing;
using StoryForge.App.Security;
using StoryForge.Operations;
using StoryForge.Operations.Audit;

namespace StoryForge.App.Web.Operations;

internal sealed record OperationsHomeDto(
    DateTimeOffset AsOf,
    string TimeZone,
    OperationsPhase7Counts Counts);

internal sealed record OperationsReportSummaryDto(
    DateTimeOffset AsOf,
    string TimeZone,
    OperationsPhase7Counts Counts,
    IReadOnlyList<OperationsAgingRowRecord> Aging,
    IReadOnlyList<OperationsQueueSummaryRecord> ByQueue);

internal sealed record OperationsRelatedDto(
    IReadOnlyList<RelatedOperationRecord> Items);

internal sealed record OperationsExportDto(
    string Dataset,
    string Format,
    DateTimeOffset AsOf,
    DateTimeOffset? From,
    DateTimeOffset? To,
    int Limit,
    bool Truncated,
    IReadOnlyList<string> Columns,
    IReadOnlyList<Dictionary<string, object?>> Rows);

/// <summary>
/// Phase 7 operational reads: attention summary, accessible reports, related
/// operation links, saved views and bounded exports. All reads derive from
/// current state with an explicit asOf and are organization scoped.
/// </summary>
internal static partial class OperationsEndpoints
{
    private static void MapPhase7(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/home", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var window = ResolveDayWindow(
                    context, rbac, store, scope.OrganizationId,
                    context.Request.Query["asOf"].ToString());
                var metrics = store.GetPhase7Metrics(
                    scope.OrganizationId, window.AsOf, window.DayStart, window.DayEnd);
                return OperationsEndpointSupport.Json(new OperationsHomeDto(
                    window.AsOf, window.TimeZone, metrics.Counts));
            });
        });

        group.MapGet("/reports/summary", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var window = ResolveDayWindow(
                    context, rbac, store, scope.OrganizationId,
                    context.Request.Query["asOf"].ToString());
                var metrics = store.GetPhase7Metrics(
                    scope.OrganizationId, window.AsOf, window.DayStart, window.DayEnd);
                return OperationsEndpointSupport.Json(new OperationsReportSummaryDto(
                    window.AsOf,
                    window.TimeZone,
                    metrics.Counts,
                    metrics.Aging,
                    metrics.ByQueue));
            });
        });

        group.MapGet("/related", (HttpContext context) =>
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
                var targetType = query["targetType"].ToString();
                var targetId = query["targetId"].ToString();
                if (string.IsNullOrWhiteSpace(targetType) || string.IsNullOrWhiteSpace(targetId))
                {
                    return OperationsProblems.BadRequest(
                        context,
                        "operations.invalid-target",
                        "targetType and targetId are required.");
                }

                return OperationsEndpointSupport.Json(new OperationsRelatedDto(
                    store.ListRelatedOperations(scope.OrganizationId, targetType, targetId)));
            });
        });

        MapSavedViews(group, store, rbac);
        MapExport(group, store, rbac, audit);
    }

    private static void MapSavedViews(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac)
    {
        group.MapGet("/saved-views", (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var views = store.ListSavedViews(
                    scope.OrganizationId,
                    scope.Principal.Id,
                    context.Request.Query["viewType"].ToString());
                return OperationsEndpointSupport.Json(new { items = views });
            });
        });

        group.MapGet("/saved-views/{viewId}", (string viewId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
                    out var scope, out var error))
            {
                return error!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var view = store.GetSavedView(scope.OrganizationId, viewId);
                if (view is null
                    || (!view.Shared
                        && !string.Equals(
                            view.OwnerUserId, scope.Principal.Id, StringComparison.Ordinal)))
                {
                    return OperationsProblems.NotFound(context, "saved_view", viewId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    view.ViewId, view.Version);
                return OperationsEndpointSupport.Json(view);
            });
        });

        group.MapPost("/saved-views", async (HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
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
                var input = SavedViewInput(body);
                var created = store.CreateSavedView(
                    scope.OrganizationId,
                    scope.Principal.Id,
                    input,
                    DateTimeOffset.UtcNow);
                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    created.ViewId, created.Version);
                var serialized = OperationsEndpointSupport.Serialize(created);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status201Created, serialized,
                    resourceId: created.ViewId);
                return OperationsEndpointSupport.Json(created, StatusCodes.Status201Created);
            });
        });

        group.MapPatch("/saved-views/{viewId}", async (string viewId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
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
                    context, bodyBytes, allowEmpty: true, out var body, out var parseError))
            {
                return parseError!;
            }

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var current = store.GetSavedView(scope.OrganizationId, viewId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "saved_view", viewId);
                }

                if (!string.Equals(current.OwnerUserId, scope.Principal.Id, StringComparison.Ordinal))
                {
                    return OperationsProblems.Forbidden(context);
                }

                var etag = OperationsEndpointSupport.WorkItemEtag(
                    current.ViewId, current.Version);
                if (OperationsEndpointSupport.CheckIfMatchValue(context, etag) is { } precondition)
                {
                    return precondition;
                }

                var updated = store.UpdateSavedView(
                    scope.OrganizationId,
                    viewId,
                    scope.Principal.Id,
                    SavedViewInput(body),
                    DateTimeOffset.UtcNow);
                if (updated is null)
                {
                    return OperationsProblems.NotFound(context, "saved_view", viewId);
                }

                context.Response.Headers.ETag = OperationsEndpointSupport.WorkItemEtag(
                    updated.ViewId, updated.Version);
                var serialized = OperationsEndpointSupport.Serialize(updated);
                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status200OK, serialized,
                    resourceId: updated.ViewId);
                return OperationsEndpointSupport.Json(updated);
            });
        });

        group.MapDelete("/saved-views/{viewId}", async (string viewId, HttpContext context) =>
        {
            if (!OperationsEndpointSupport.TryResolveScope(
                    context, rbac, RbacPermissions.OperationsRead,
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

            return OperationsEndpointSupport.Execute(context, () =>
            {
                var current = store.GetSavedView(scope.OrganizationId, viewId);
                if (current is null)
                {
                    return OperationsProblems.NotFound(context, "saved_view", viewId);
                }

                if (!string.Equals(current.OwnerUserId, scope.Principal.Id, StringComparison.Ordinal))
                {
                    return OperationsProblems.Forbidden(context);
                }

                var etag = OperationsEndpointSupport.WorkItemEtag(
                    current.ViewId, current.Version);
                if (OperationsEndpointSupport.CheckIfMatchValue(context, etag) is { } precondition)
                {
                    return precondition;
                }

                if (!store.DeleteSavedView(scope.OrganizationId, viewId, scope.Principal.Id))
                {
                    return OperationsProblems.NotFound(context, "saved_view", viewId);
                }

                OperationsEndpointSupport.SaveIdempotency(
                    store, scope, context, key, bodyBytes,
                    StatusCodes.Status204NoContent, string.Empty,
                    resourceId: viewId);
                return Results.NoContent();
            });
        });
    }

    private static SavedViewWriteInput SavedViewInput(JsonElement body)
    {
        JsonElement? filters = body.TryGetProperty("filters", out var filterValue)
            ? filterValue
            : null;
        JsonElement? display = body.TryGetProperty("display", out var displayValue)
            ? displayValue
            : null;
        bool? shared = null;
        if (body.TryGetProperty("shared", out var sharedValue))
        {
            if (sharedValue.ValueKind is not (JsonValueKind.True or JsonValueKind.False))
            {
                throw new OperationsValidationException("shared must be a boolean.");
            }

            shared = sharedValue.GetBoolean();
        }

        return new SavedViewWriteInput(
            OperationsEndpointSupport.OptionalString(body, "name"),
            OperationsEndpointSupport.OptionalString(body, "viewType"),
            filters,
            display,
            shared);
    }

    private static void MapExport(
        RouteGroupBuilder group,
        OperationsStore store,
        RbacService rbac,
        OperationsAuditRecorder audit)
    {
        group.MapGet("/export", (HttpContext context) =>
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
                var dataset = query["dataset"].ToString().Trim().ToLowerInvariant();
                var format = query["format"].ToString().Trim().ToLowerInvariant();
                if (format.Length == 0)
                {
                    format = "json";
                }

                if (format is not ("json" or "csv"))
                {
                    return OperationsProblems.BadRequest(
                        context,
                        "operations.export-format",
                        "format must be json or csv.");
                }

                var from = ParseExportTime(query["from"].ToString(), "from");
                var to = ParseExportTime(query["to"].ToString(), "to");
                var limit = ParseQueryInt(query["limit"].ToString(), 1000, "limit");
                if (limit is < 1 or > 5000)
                {
                    throw new OperationsValidationException("limit must be between 1 and 5000.");
                }

                if (audit.Preflight() is { } unavailable)
                {
                    return unavailable;
                }

                var data = store.ExportPhase7Rows(
                    scope.OrganizationId, dataset, from, to, limit);
                var asOf = DateTimeOffset.UtcNow;
                var metadata = new Dictionary<string, object?>
                {
                    ["dataset"] = dataset,
                    ["format"] = format,
                    ["rowCount"] = data.Rows.Count,
                    ["truncated"] = data.Truncated,
                    ["limit"] = limit,
                };
                if (from is not null)
                {
                    metadata["from"] = AuditTimestamp(from.Value);
                }

                if (to is not null)
                {
                    metadata["to"] = AuditTimestamp(to.Value);
                }

                audit.RecordMandatory(
                    context,
                    new OperationsAuditEvent(
                        OperationsAuditEvents.OperationsDataExported,
                        scope.OrganizationId,
                        "export",
                        "operations_data",
                        dataset,
                        metadata));
                if (format == "csv")
                {
                    var csv = BuildCsv(data.Columns, data.Rows);
                    context.Response.Headers.ContentDisposition =
                        $"attachment; filename=\"operations-{dataset}.csv\"";
                    return Results.Text(csv, "text/csv; charset=utf-8", Encoding.UTF8);
                }

                return OperationsEndpointSupport.Json(new OperationsExportDto(
                    dataset,
                    format,
                    asOf,
                    from,
                    to,
                    limit,
                    data.Truncated,
                    data.Columns,
                    data.Rows));
            });
        });
    }

    private static string AuditTimestamp(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static DateTimeOffset? ParseExportTime(string? value, string name)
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

    private static string BuildCsv(
        IReadOnlyList<string> columns,
        IReadOnlyList<Dictionary<string, object?>> rows)
    {
        var builder = new StringBuilder();
        builder.AppendLine(string.Join(',', columns.Select(EscapeCsv)));
        foreach (var row in rows)
        {
            builder.AppendLine(string.Join(
                ',',
                columns.Select(column => EscapeCsv(
                    row.TryGetValue(column, out var value)
                        ? Convert.ToString(value, CultureInfo.InvariantCulture) ?? string.Empty
                        : string.Empty))));
        }

        return builder.ToString();
    }

    private static string EscapeCsv(string value)
    {
        if (value.Contains(',', StringComparison.Ordinal)
            || value.Contains('"', StringComparison.Ordinal)
            || value.Contains('\n', StringComparison.Ordinal)
            || value.Contains('\r', StringComparison.Ordinal))
        {
            return $"\"{value.Replace("\"", "\"\"", StringComparison.Ordinal)}\"";
        }

        return value;
    }
}
