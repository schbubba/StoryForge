using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Projects;

/// <summary>QA report, gate, judgment, calibration and review endpoints.</summary>
internal static class QaEndpoints
{
    public static void Map(
        WebApplication app,
        QaApi qa,
        AuditTrail? audit = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(qa);

        app.MapGet(
            "/api/projects/{projectId}/qa",
            (string projectId, HttpContext context) =>
            {
                var reports = qa.ListReports(projectId);
                if (reports is null)
                {
                    return NotFound(projectId);
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "qa.report.read",
                    "data_access",
                    "list",
                    "success",
                    "info",
                    "project",
                    projectId,
                    new { projectId, reportCount = reports.Reports.Count },
                    bestEffort: true);
                return Results.Ok(reports);
            });

        app.MapGet(
            "/api/projects/{projectId}/qa/status",
            (string projectId, HttpContext context) =>
            {
                var status = qa.Status(projectId);
                if (status is null)
                {
                    return NotFound(projectId);
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "qa.report.read",
                    "data_access",
                    "status",
                    "success",
                    "info",
                    "project",
                    projectId,
                    new { projectId, reportCount = status.Reports.Count },
                    bestEffort: true);
                return Results.Ok(status);
            });

        app.MapPost(
            "/api/projects/{projectId}/qa/reports",
            (string projectId, HttpContext context) =>
            {
                if (audit is not null
                    && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                var report = qa.RunReport(projectId);
                if (report is null)
                {
                    return NotFound(projectId);
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "qa.report.created",
                    "data_access",
                    "run",
                    "success",
                    "info",
                    "project",
                    projectId,
                    new
                    {
                        projectId,
                        reportId = report.ReportId,
                        artifactFamilies = report.Summary.ArtifactFamilies,
                        approved = report.Summary.Approved,
                        rejected = report.Summary.Rejected,
                        pending = report.Summary.Pending,
                        blockerCount = report.Summary.Blockers.Count,
                    });
                return Results.Created($"/api/projects/{projectId}/qa", report);
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapPost(
            "/api/projects/{projectId}/qa/gate",
            (string projectId, HttpContext context) =>
            {
                var gate = qa.EvaluateGate(projectId);
                if (gate is null)
                {
                    return NotFound(projectId);
                }

                AuditEndpointSupport.Record(
                    context,
                    audit,
                    "qa.gate.evaluated",
                    "data_access",
                    "evaluate_gate",
                    "success",
                    "info",
                    "project",
                    projectId,
                    new
                    {
                        projectId,
                        ready = gate.Ready,
                        blockerCount = gate.Blockers.Count,
                    },
                    bestEffort: true);
                return Results.Ok(gate);
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapPost(
            "/api/projects/{projectId}/qa/judgments",
            async (
                string projectId,
                QaJudgmentRequestDto request,
                HttpContext context,
                CancellationToken cancellationToken) =>
            {
                if (audit is not null
                    && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var judgment = await qa.JudgeAsync(projectId, request, cancellationToken)
                        .ConfigureAwait(false);
                    if (judgment is null)
                    {
                        return NotFound(projectId);
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "qa.judgment.recorded",
                        "data_access",
                        "record_judgment",
                        "success",
                        "info",
                        "project",
                        projectId,
                        new
                        {
                            projectId,
                            judgmentId = judgment.JudgmentId,
                            model = judgment.Model,
                        });
                    return Results.Ok(judgment);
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
            (string projectId, QaCalibrationRequestDto request, HttpContext context) =>
            {
                if (audit is not null
                    && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var calibration = qa.Calibrate(projectId, request);
                    if (calibration is null)
                    {
                        return NotFound(projectId);
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "qa.calibration.recorded",
                        "data_access",
                        "record_calibration",
                        "success",
                        "info",
                        "project",
                        projectId,
                        new
                        {
                            projectId,
                            calibrationId = calibration.CalibrationId,
                            value = calibration.Value,
                            hasActor = !string.IsNullOrWhiteSpace(request.Actor),
                        });
                    return Results.Created(
                        $"/api/projects/{projectId}/qa/status",
                        calibration);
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
            (string projectId, QaReviewRequestDto request, HttpContext context) =>
            {
                if (audit is not null
                    && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var review = qa.Review(projectId, request);
                    if (review is null)
                    {
                        return NotFound(projectId);
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "qa.review.recorded",
                        "data_access",
                        "record_review",
                        "success",
                        "info",
                        "project",
                        projectId,
                        new
                        {
                            projectId,
                            reviewId = review.ReviewId,
                            decision = review.Decision,
                            hasNote = !string.IsNullOrWhiteSpace(request.Note),
                        });
                    return Results.Created(
                        $"/api/projects/{projectId}/qa/status",
                        review);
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
