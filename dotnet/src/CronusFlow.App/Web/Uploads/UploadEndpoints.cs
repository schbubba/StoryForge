using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using CronusFlow.App.Audit;
using CronusFlow.App.Security;
using CronusFlow.App.Web.Workflows;

namespace CronusFlow.App.Web.Uploads;

/// <summary>The project upload route. It accepts one multipart file.</summary>
internal static class UploadEndpoints
{
    public static void Map(
        WebApplication app,
        UploadService uploads,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(uploads);

        app.MapPost(
                "/api/projects/{projectId}/uploads",
                async (HttpContext context, string projectId) =>
                {
                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    // The host's global body limit covers JSON. An upload needs
                    // its own, larger limit for this request only. Keep the
                    // default 25 MiB parse ceiling when the saved limit is
                    // smaller, so an oversized file reaches UploadService and
                    // gets a normal 413 response instead of a dropped connection.
                    var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
                    if (limit is { IsReadOnly: false })
                    {
                        limit.MaxRequestBodySize =
                            Math.Max(
                                uploads.MaxUploadBytes,
                                UploadService.DefaultMaxUploadBytes)
                            + UploadService.MultipartOverhead;
                    }

                    IFormCollection form;
                    try
                    {
                        form = await context.Request.ReadFormAsync(context.RequestAborted);
                    }
                    catch (BadHttpRequestException exception)
                        when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
                    {
                        return TooLarge(uploads.MaxUploadBytes);
                    }
                    catch (InvalidDataException)
                    {
                        return Results.BadRequest(new WorkflowErrorResponseDto(
                            "The multipart body is invalid.",
                            []));
                    }
                    catch (InvalidOperationException)
                    {
                        return Results.Json(
                            new WorkflowErrorResponseDto(
                                "The request must be multipart form data.",
                                []),
                            statusCode: StatusCodes.Status415UnsupportedMediaType);
                    }

                    if (form.Files.Count != 1)
                    {
                        return Results.BadRequest(new WorkflowErrorResponseDto(
                            "Send exactly one file.",
                            []));
                    }

                    try
                    {
                        var stored = await uploads.StoreAsync(
                            projectId,
                            form.Files[0],
                            context.RequestAborted);
                        if (stored is null)
                        {
                            return Results.NotFound(new WorkflowErrorResponseDto(
                                $"Project '{projectId}' was not found.",
                                []));
                        }

                        AuditEndpointSupport.Record(
                            context,
                            audit,
                            "project.file.uploaded",
                            "data_access",
                            "upload",
                            "success",
                            "info",
                            "artifact",
                            stored.ArtifactId,
                            new
                            {
                                projectId,
                                artifactId = stored.ArtifactId,
                                contentType = stored.ContentType,
                                sizeBytes = stored.SizeBytes,
                            });
                        return Results.Json(stored, statusCode: StatusCodes.Status201Created);
                    }
                    catch (UploadRejectedException exception)
                    {
                        return Results.Json(
                            new WorkflowErrorResponseDto(exception.Message, []),
                            statusCode: exception.StatusCode);
                    }
                })
            .WithMetadata(new RequiredScope("run"));

        app.MapGet(
                "/api/projects/{projectId}/uploads/{artifactId}",
                async (string projectId, string artifactId, HttpContext context) =>
                {
                    if (audit is not null
                        && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                    {
                        return unavailable;
                    }

                    var file = await uploads.GetAsync(
                        projectId,
                        artifactId,
                        context.RequestAborted);
                    if (file is null)
                    {
                        return Results.NotFound(new WorkflowErrorResponseDto(
                            $"Upload '{artifactId}' was not found.",
                            []));
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "project.file.downloaded",
                        "data_access",
                        "download",
                        "success",
                        "info",
                        "artifact",
                        artifactId,
                        new
                        {
                            projectId,
                            artifactId,
                            mediaType = file.MediaType,
                            byteLength = file.Bytes.Length,
                        });
                    return Results.File(file.Bytes, file.MediaType, file.FileName);
                })
            .WithMetadata(new RequiredScope("read"));
    }

    private static IResult TooLarge(int maxUploadBytes) =>
        Results.Json(
            new WorkflowErrorResponseDto(
                $"The file is larger than {maxUploadBytes / (1024 * 1024)} MiB.",
                []),
            statusCode: StatusCodes.Status413PayloadTooLarge);
}
