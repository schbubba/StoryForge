using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.AspNetCore.Http.Features;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Uploads;

/// <summary>The project upload route. It accepts one multipart file.</summary>
internal static class UploadEndpoints
{
    public static void Map(WebApplication app, UploadService uploads)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(uploads);

        app.MapPost(
                "/api/projects/{projectId}/uploads",
                async (HttpContext context, string projectId) =>
                {
                    // The host's global body limit covers JSON. An upload needs
                    // its own, larger limit for this request only.
                    var limit = context.Features.Get<IHttpMaxRequestBodySizeFeature>();
                    if (limit is { IsReadOnly: false })
                    {
                        limit.MaxRequestBodySize =
                            UploadService.MaxUploadBytes + UploadService.MultipartOverhead;
                    }

                    IFormCollection form;
                    try
                    {
                        form = await context.Request.ReadFormAsync(context.RequestAborted);
                    }
                    catch (BadHttpRequestException exception)
                        when (exception.StatusCode == StatusCodes.Status413PayloadTooLarge)
                    {
                        return TooLarge();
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
                        return uploads.Store(projectId, form.Files[0]) is { } stored
                            ? Results.Json(stored, statusCode: StatusCodes.Status201Created)
                            : Results.NotFound(new WorkflowErrorResponseDto(
                                $"Project '{projectId}' was not found.",
                                []));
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
                (string projectId, string artifactId) =>
                    uploads.Get(projectId, artifactId) is { } file
                        ? Results.File(file.Bytes, file.MediaType, file.FileName)
                        : Results.NotFound(new WorkflowErrorResponseDto(
                            $"Upload '{artifactId}' was not found.",
                            [])))
            .WithMetadata(new RequiredScope("read"));
    }

    private static IResult TooLarge() =>
        Results.Json(
            new WorkflowErrorResponseDto(
                $"The file is larger than {UploadService.MaxUploadBytes / (1024 * 1024)} MiB.",
                []),
            statusCode: StatusCodes.Status413PayloadTooLarge);
}
