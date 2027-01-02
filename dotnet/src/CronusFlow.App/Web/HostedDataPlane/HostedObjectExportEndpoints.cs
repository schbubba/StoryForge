using CronusFlow.HostedData;
using CronusFlow.HostedData.Export;
using CronusFlow.HostedData.Storage;
using CronusFlow.Identity;
using CronusFlow.Platform;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Mvc;
using Microsoft.AspNetCore.Routing;

namespace CronusFlow.App.Web.HostedDataPlane;

internal sealed record HostedExportCreateInput(
    string? ExportId = null,
    double? LifetimeSeconds = null,
    double? DownloadLifetimeSeconds = null);

internal sealed record HostedExportRestoreInput(
    string RelativeObjectKey,
    string? IdempotencyKey = null);

/// <summary>
/// Minimal default-off host endpoints for tenant-bound hosted object download
/// and per-tenant `.sfexport` export/restore. Every operation derives the
/// tenant from the server-owned <see cref="TenantContext"/>; client-supplied
/// account or organization ids are never accepted for scope selection. When
/// the hosted plane or a feature is disabled, helper calls fail closed and the
/// routes are not mapped.
/// </summary>
internal static class HostedObjectExportEndpoints
{
    private static readonly TimeSpan MaxExportDownloadLifetime = TimeSpan.FromMinutes(15);

    public static void Map(
        WebApplication app,
        HostedDataPlaneHost host,
        Action<RouteHandlerBuilder>? authorize = null,
        string signedObjectPattern = "/objects/{signedToken}")
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(host);
        if (!host.Enabled)
        {
            return;
        }

        var objects = app.MapGet(
            signedObjectPattern,
            (HttpContext context, string signedToken) =>
                HandleDownloadSignedObjectAsync(context, signedToken, host));
        authorize?.Invoke(objects);

        var create = app.MapPost(
            "/api/internal/hosted/exports",
            (HttpContext context, [FromBody] HostedExportCreateInput? input) =>
                HandleCreateExportAsync(context, input, host));
        authorize?.Invoke(create);
        var status = app.MapGet(
            "/api/internal/hosted/exports/{exportId}",
            (HttpContext context, string exportId) =>
                HandleGetExportStatusAsync(context, exportId, host));
        authorize?.Invoke(status);
        var cancel = app.MapPost(
            "/api/internal/hosted/exports/{exportId}/cancel",
            (HttpContext context, string exportId) =>
                HandleCancelExportAsync(context, exportId, host));
        authorize?.Invoke(cancel);
        var download = app.MapGet(
            "/api/internal/hosted/exports/{exportId}/download-url",
            (HttpContext context, string exportId, int? lifetimeSeconds) =>
                HandleCreateExportDownloadUrlAsync(context, exportId, lifetimeSeconds, host));
        authorize?.Invoke(download);
        var restore = app.MapPost(
            "/api/internal/hosted/exports/restore",
            (HttpContext context, [FromBody] HostedExportRestoreInput input) =>
                HandleRestoreExportAsync(context, input, host));
        authorize?.Invoke(restore);
    }

    internal static ObjectStorageScope RequireCallerScope(TenantContext? tenant)
    {
        if (tenant is null
            || string.IsNullOrWhiteSpace(tenant.AccountId)
            || string.IsNullOrWhiteSpace(tenant.OrganizationId))
        {
            throw new HostedDataException(
                "Hosted object and export routes require a verified tenant context.",
                "tenant_scope_missing");
        }

        return new ObjectStorageScope(tenant.AccountId, tenant.OrganizationId);
    }

    internal static async Task<ObjectStorageRead?> ReadSignedObjectAsync(
        HostedDataPlaneHost host,
        TenantContext? caller,
        string signedUrl,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!host.Enabled || host.ObjectStorage is null)
        {
            throw new HostedDataException(
                "Hosted object storage is not enabled.",
                "hosted_object_storage_disabled");
        }

        var callerScope = RequireCallerScope(caller);
        return await host.ObjectStorage
            .ReadSignedUrlAsync(signedUrl, callerScope, now, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task<HostedTenantExportResult> CreateExportAsync(
        HostedDataPlaneHost host,
        TenantContext? caller,
        string? exportId,
        TimeSpan? lifetime,
        TimeSpan? downloadLifetime,
        CancellationToken cancellationToken = default)
    {
        var tenant = RequireCallerTenant(host, caller);
        return await host.TenantExport!.ExportAsync(
                new HostedTenantExportRequest(
                    tenant.AccountId,
                    tenant.OrganizationId,
                    ExportId: exportId,
                    Lifetime: lifetime,
                    DownloadLifetime: downloadLifetime),
                cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task<HostedTenantExportJob?> GetExportJobAsync(
        HostedDataPlaneHost host,
        TenantContext? caller,
        string exportId,
        CancellationToken cancellationToken = default)
    {
        var tenant = RequireCallerTenant(host, caller);
        var job = await host.TenantExport!
            .GetJobAsync(exportId, cancellationToken)
            .ConfigureAwait(false);
        return IsOwned(job, tenant) ? job : null;
    }

    internal static async Task<bool> CancelExportAsync(
        HostedDataPlaneHost host,
        TenantContext? caller,
        string exportId,
        CancellationToken cancellationToken = default)
    {
        var tenant = RequireCallerTenant(host, caller);
        var job = await host.TenantExport!
            .GetJobAsync(exportId, cancellationToken)
            .ConfigureAwait(false);
        if (!IsOwned(job, tenant))
        {
            return false;
        }

        return await host.TenantExport!
            .CancelAsync(exportId, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task<HostedSignedUrl> CreateExportDownloadUrlAsync(
        HostedDataPlaneHost host,
        TenantContext? caller,
        string exportId,
        TimeSpan lifetime,
        DateTimeOffset now,
        CancellationToken cancellationToken = default)
    {
        var tenant = RequireCallerTenant(host, caller);
        if (host.ObjectStorage is null)
        {
            throw new HostedDataException(
                "Hosted object storage is not enabled.",
                "hosted_object_storage_disabled");
        }

        if (lifetime <= TimeSpan.Zero || lifetime > MaxExportDownloadLifetime)
        {
            throw new HostedDataException(
                "The export download URL lifetime is outside the allowed range.",
                "signed_url_lifetime_invalid");
        }

        var job = await host.TenantExport!
            .GetJobAsync(exportId, cancellationToken)
            .ConfigureAwait(false);
        if (!IsOwned(job, tenant))
        {
            throw new HostedDataException("The export was not found.", "export_not_found");
        }

        if (!string.Equals(job!.State, "ready", StringComparison.Ordinal)
            || string.IsNullOrWhiteSpace(job.RelativeObjectKey))
        {
            throw new HostedDataException(
                "The export is not ready for download.",
                "export_not_ready");
        }

        var scope = RequireCallerScope(tenant);
        return await host.ObjectStorage
            .CreateDownloadUrlAsync(scope, job.RelativeObjectKey, now, lifetime, cancellationToken)
            .ConfigureAwait(false);
    }

    internal static async Task<HostedTenantRestoreResult> RestoreExportAsync(
        HostedDataPlaneHost host,
        TenantContext? caller,
        string relativeObjectKey,
        string? idempotencyKey,
        CancellationToken cancellationToken = default)
    {
        var tenant = RequireCallerTenant(host, caller);
        return await host.TenantExport!.RestoreAsync(
                new HostedTenantRestoreRequest(
                    tenant.AccountId,
                    tenant.OrganizationId,
                    relativeObjectKey,
                    idempotencyKey),
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static TenantContext RequireCallerTenant(HostedDataPlaneHost host, TenantContext? caller)
    {
        ArgumentNullException.ThrowIfNull(host);
        if (!host.Enabled || host.TenantExport is null)
        {
            throw new HostedDataException(
                "Hosted tenant export is not enabled.",
                "hosted_export_disabled");
        }

        _ = RequireCallerScope(caller);
        return caller!;
    }

    private static bool IsOwned(HostedTenantExportJob? job, TenantContext tenant) =>
        job is not null
        && string.Equals(job.AccountId, tenant.AccountId, StringComparison.Ordinal)
        && string.Equals(job.OrganizationId, tenant.OrganizationId, StringComparison.Ordinal);

    private static async Task<IResult> HandleDownloadSignedObjectAsync(
        HttpContext context,
        string signedToken,
        HostedDataPlaneHost host)
    {
        ArgumentNullException.ThrowIfNull(context);
        var signedUrl = $"{context.Request.Scheme}://{context.Request.Host}/objects/{signedToken}";
        try
        {
            var read = await ReadSignedObjectAsync(
                    host,
                    TenantContextScope.Current,
                    signedUrl,
                    host.TimeProvider.GetUtcNow(),
                    context.RequestAborted)
                .ConfigureAwait(false);
            if (read is null)
            {
                return Results.Json(new { error = "object_not_found" }, statusCode: StatusCodes.Status404NotFound);
            }

            context.Response.ContentType = read.Info.ContentType;
            context.Response.ContentLength = read.Content.LongLength;
            await context.Response.Body.WriteAsync(read.Content, context.RequestAborted)
                .ConfigureAwait(false);
            return Results.Empty;
        }
        catch (HostedDataException exception)
        {
            return ToError(exception);
        }
    }

    private static async Task<IResult> HandleCreateExportAsync(
        HttpContext context,
        HostedExportCreateInput? input,
        HostedDataPlaneHost host)
    {
        try
        {
            var lifetime = input?.LifetimeSeconds is > 0
                ? TimeSpan.FromSeconds(input.LifetimeSeconds.Value)
                : (TimeSpan?)null;
            var downloadLifetime = input?.DownloadLifetimeSeconds is > 0
                ? TimeSpan.FromSeconds(input.DownloadLifetimeSeconds.Value)
                : (TimeSpan?)null;
            var result = await CreateExportAsync(
                    host,
                    TenantContextScope.Current,
                    input?.ExportId,
                    lifetime,
                    downloadLifetime,
                    context.RequestAborted)
                .ConfigureAwait(false);
            return Results.Json(new
            {
                exportId = result.ExportId,
                format = result.Format,
                formatVersion = result.FormatVersion,
                accountId = result.AccountId,
                organizationId = result.OrganizationId,
                relativeObjectKey = result.RelativeKey,
                sizeBytes = result.SizeBytes,
                packageSha256 = result.PackageSha256,
                createdAt = result.CreatedAt,
                expiresAt = result.ExpiresAt,
                signedUrl = result.SignedUrl.Url,
                stores = result.Manifest.Stores.Select(store => new
                {
                    storeName = store.StoreName,
                    schemaVersion = store.SchemaVersion,
                    recordCount = store.RecordCount,
                }),
            }, statusCode: StatusCodes.Status201Created);
        }
        catch (HostedDataException exception)
        {
            return ToError(exception);
        }
    }

    private static async Task<IResult> HandleGetExportStatusAsync(
        HttpContext context,
        string exportId,
        HostedDataPlaneHost host)
    {
        try
        {
            var job = await GetExportJobAsync(
                    host,
                    TenantContextScope.Current,
                    exportId,
                    context.RequestAborted)
                .ConfigureAwait(false);
            return job is null
                ? Results.Json(new { error = "export_not_found" }, statusCode: StatusCodes.Status404NotFound)
                : Results.Json(new
                {
                    exportId = job.ExportId,
                    state = job.State,
                    createdAt = job.CreatedAt,
                    expiresAt = job.ExpiresAt,
                    relativeObjectKey = job.RelativeObjectKey,
                    errorCode = job.ErrorCode,
                });
        }
        catch (HostedDataException exception)
        {
            return ToError(exception);
        }
    }

    private static async Task<IResult> HandleCancelExportAsync(
        HttpContext context,
        string exportId,
        HostedDataPlaneHost host)
    {
        try
        {
            var cancelled = await CancelExportAsync(
                    host,
                    TenantContextScope.Current,
                    exportId,
                    context.RequestAborted)
                .ConfigureAwait(false);
            return cancelled
                ? Results.NoContent()
                : Results.Json(new { error = "export_not_found" }, statusCode: StatusCodes.Status404NotFound);
        }
        catch (HostedDataException exception)
        {
            return ToError(exception);
        }
    }

    private static async Task<IResult> HandleCreateExportDownloadUrlAsync(
        HttpContext context,
        string exportId,
        int? lifetimeSeconds,
        HostedDataPlaneHost host)
    {
        try
        {
            var lifetime = lifetimeSeconds is > 0
                ? TimeSpan.FromSeconds(Math.Min(lifetimeSeconds.Value, 900))
                : TimeSpan.FromMinutes(5);
            var signed = await CreateExportDownloadUrlAsync(
                    host,
                    TenantContextScope.Current,
                    exportId,
                    lifetime,
                    host.TimeProvider.GetUtcNow(),
                    context.RequestAborted)
                .ConfigureAwait(false);
            return Results.Json(new
            {
                url = signed.Url,
                issuedAt = signed.IssuedAt,
                expiresAt = signed.ExpiresAt,
            });
        }
        catch (HostedDataException exception)
        {
            return ToError(exception);
        }
    }

    private static async Task<IResult> HandleRestoreExportAsync(
        HttpContext context,
        HostedExportRestoreInput input,
        HostedDataPlaneHost host)
    {
        try
        {
            var result = await RestoreExportAsync(
                    host,
                    TenantContextScope.Current,
                    input.RelativeObjectKey,
                    input.IdempotencyKey,
                    context.RequestAborted)
                .ConfigureAwait(false);
            return Results.Json(new
            {
                restored = result.Restored,
                idempotentReplay = result.IdempotentReplay,
                exportId = result.ExportId,
                accountId = result.AccountId,
                organizationId = result.OrganizationId,
                storesRestored = result.StoresRestored,
                recordsRestored = result.RecordsRestored,
                objectsRestored = result.ObjectsRestored,
                manifestHash = result.ManifestHash,
            });
        }
        catch (HostedDataException exception)
        {
            return ToError(exception);
        }
    }

    private static IResult ToError(HostedDataException exception)
    {
        var status = exception.Code switch
        {
            "tenant_scope_missing" or "signed_url_tenant_mismatch" => StatusCodes.Status403Forbidden,
            "hosted_object_storage_disabled" or "hosted_export_disabled" =>
                StatusCodes.Status503ServiceUnavailable,
            "object_not_found" or "export_not_found" => StatusCodes.Status404NotFound,
            "hosted_data_plane_disabled" or "hosted_shared_state_disabled" =>
                StatusCodes.Status503ServiceUnavailable,
            "signed_url_lifetime_invalid" or "export_lifetime_invalid"
                or "restore_object_key_invalid" or "restore_idempotency_invalid" =>
                StatusCodes.Status400BadRequest,
            "export_not_ready" => StatusCodes.Status409Conflict,
            _ => StatusCodes.Status400BadRequest,
        };
        return Results.Json(new { error = exception.Code }, statusCode: status);
    }
}
