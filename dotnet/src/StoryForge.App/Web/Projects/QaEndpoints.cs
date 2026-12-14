using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Projects;

/// <summary>QA report, gate, judgment, calibration and review endpoints.</summary>
internal static class QaEndpoints
{
    public static void Map(WebApplication app, QaApi qa)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(qa);

        app.MapGet(
            "/api/projects/{projectId}/qa",
            (string projectId) =>
                qa.ListReports(projectId) is { } reports
                    ? Results.Ok(reports)
                    : NotFound(projectId));

        app.MapGet(
            "/api/projects/{projectId}/qa/status",
            (string projectId) =>
                qa.Status(projectId) is { } status
                    ? Results.Ok(status)
                    : NotFound(projectId));

        app.MapPost(
            "/api/projects/{projectId}/qa/reports",
            (string projectId) =>
                qa.RunReport(projectId) is { } report
                    ? Results.Created($"/api/projects/{projectId}/qa", report)
                    : NotFound(projectId))
            .WithMetadata(new RequiredScope("run"));

        app.MapPost(
            "/api/projects/{projectId}/qa/gate",
            (string projectId) =>
                qa.EvaluateGate(projectId) is { } gate
                    ? Results.Ok(gate)
                    : NotFound(projectId))
            .WithMetadata(new RequiredScope("run"));

        app.MapPost(
            "/api/projects/{projectId}/qa/judgments",
            async (
                string projectId,
                QaJudgmentRequestDto request,
                CancellationToken cancellationToken) =>
            {
                try
                {
                    return await qa.JudgeAsync(projectId, request, cancellationToken)
                            .ConfigureAwait(false) is { } judgment
                        ? Results.Ok(judgment)
                        : NotFound(projectId);
                }
                catch (QaJudgeTimeoutException exception)
                {
                    return Results.Json(
                        new WorkflowErrorResponseDto(exception.Message, []),
                        statusCode: StatusCodes.Status504GatewayTimeout);
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Json(
                        new WorkflowErrorResponseDto(exception.Message, []),
                        statusCode: StatusCodes.Status502BadGateway);
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapPost(
            "/api/projects/{projectId}/qa/calibration",
            (string projectId, QaCalibrationRequestDto request) =>
            {
                try
                {
                    return qa.Calibrate(projectId, request) is { } calibration
                        ? Results.Created(
                            $"/api/projects/{projectId}/qa/status",
                            calibration)
                        : NotFound(projectId);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapPost(
            "/api/projects/{projectId}/qa/reviews",
            (string projectId, QaReviewRequestDto request) =>
            {
                try
                {
                    return qa.Review(projectId, request) is { } review
                        ? Results.Created(
                            $"/api/projects/{projectId}/qa/status",
                            review)
                        : NotFound(projectId);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("run"));
    }

    private static IResult NotFound(string projectId) =>
        Results.NotFound(new WorkflowErrorResponseDto(
            $"Project '{projectId}' was not found.",
            []));
}
