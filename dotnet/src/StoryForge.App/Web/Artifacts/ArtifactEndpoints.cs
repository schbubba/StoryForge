using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Projects;
using StoryForge.App.Web.Workflows;

namespace StoryForge.App.Web.Artifacts;

/// <summary>JSON, content and diff endpoints for project artifacts.</summary>
internal static class ArtifactEndpoints
{
    public static void Map(
        WebApplication app,
        ArtifactApi artifacts,
        ArtifactReviewApi reviews,
        ArtifactRevisionApi revisions,
        AuditTrail? audit = null,
        RbacService? rbac = null)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(reviews);
        ArgumentNullException.ThrowIfNull(revisions);

        app.MapGet(
            "/api/projects/{projectId}/artifacts",
            (string projectId, int? limit, int? offset) =>
            {
                var families = artifacts.List(projectId, limit ?? 200, offset ?? 0);
                return families is null
                    ? NotFound($"Project '{projectId}' was not found.")
                    : Results.Ok(families);
            });

        app.MapGet(
            "/api/artifacts/{artifactId}/versions/{version:int}",
            (string artifactId, int version, string? projectId) =>
            {
                if (MissingProject(projectId) is { } problem)
                {
                    return problem;
                }

                var detail = artifacts.Get(projectId!, artifactId, version);
                return detail is null
                    ? NotFound($"Artifact '{artifactId}@{version}' was not found.")
                    : Results.Ok(detail);
            });

        app.MapGet(
            "/api/artifacts/{artifactId}/versions/{version:int}/content",
            (string artifactId, int version, string? projectId, HttpContext context) =>
            {
                if (MissingProject(projectId) is { } problem)
                {
                    return problem;
                }

                if (AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var content = artifacts.Content(projectId!, artifactId, version);
                    if (content is null)
                    {
                        return NotFound($"Artifact '{artifactId}@{version}' was not found.");
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "artifact.content.read",
                        "data_access",
                        "read",
                        "success",
                        "info",
                        "artifact",
                        $"{artifactId}@{version}",
                        new
                        {
                            projectId,
                            artifactId,
                            version,
                            mediaType = content.MediaType,
                            byteLength = content.Bytes.Length,
                        });
                    return Results.File(
                        content.Bytes,
                        content.MediaType,
                        content.FileName,
                        enableRangeProcessing: true);
                }
                catch (ArtifactContentUnreadableException exception)
                {
                    return ContentUnreadable(exception);
                }
            });

        app.MapGet(
            "/api/artifacts/{artifactId}/versions/{version:int}/diff",
            (string artifactId, int version, string? projectId) =>
            {
                if (MissingProject(projectId) is { } problem)
                {
                    return problem;
                }

                try
                {
                    var diff = artifacts.Diff(projectId!, artifactId, version);
                    return diff is null
                        ? NotFound($"Artifact '{artifactId}@{version}' was not found.")
                        : Results.Ok(diff);
                }
                catch (ArtifactContentUnreadableException exception)
                {
                    return ContentUnreadable(exception);
                }
                catch (InvalidOperationException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            });

        app.MapPost(
            "/api/artifacts/{artifactId}/versions/{version:int}/decision",
            (
                string artifactId,
                int version,
                string? projectId,
                ArtifactDecisionRequestDto request,
                HttpContext context) =>
            {
                if (audit is not null
                    && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var decision = reviews.Decide(
                        artifactId,
                        version,
                        projectId,
                        request,
                        ScopeOwner(context, rbac),
                        ScopeAccessible(context, rbac));
                    if (decision is null)
                    {
                        return NotFound($"Artifact '{artifactId}@{version}' was not found.");
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "artifact.review.decided",
                        "data_access",
                        decision.Decision,
                        "success",
                        "info",
                        "artifact",
                        $"{artifactId}@{version}",
                        new
                        {
                            artifactId,
                            version,
                            decision = decision.Decision,
                            hasComment = !string.IsNullOrWhiteSpace(request.Comment),
                        });
                    return Results.Ok(decision);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
                catch (KeyNotFoundException exception)
                {
                    return NotFound(exception.Message);
                }
                catch (ArtifactReviewConflictException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("approve"));

        app.MapGet(
            "/api/artifacts/{artifactId}/versions/{version:int}/ratings",
            (string artifactId, int version, string? projectId, HttpContext context) =>
            {
                try
                {
                    return reviews.Ratings(
                        artifactId,
                        version,
                        projectId,
                        ScopeOwner(context, rbac),
                        ScopeAccessible(context, rbac)) is { } ratings
                        ? Results.Ok(ratings)
                        : NotFound($"Artifact '{artifactId}@{version}' was not found.");
                }
                catch (KeyNotFoundException exception)
                {
                    return NotFound(exception.Message);
                }
                catch (ArtifactReviewConflictException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            });

        app.MapPost(
            "/api/artifacts/{artifactId}/versions/{version:int}/ratings",
            (
                string artifactId,
                int version,
                string? projectId,
                ArtifactRatingRequestDto request,
                HttpContext context) =>
            {
                try
                {
                    var rating = reviews.Rate(
                        artifactId,
                        version,
                        projectId,
                        request,
                        ScopeOwner(context, rbac),
                        ScopeAccessible(context, rbac));
                    if (rating is null)
                    {
                        return NotFound($"Artifact '{artifactId}@{version}' was not found.");
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "artifact.rating.recorded",
                        "data_access",
                        "rate",
                        "success",
                        "info",
                        "artifact",
                        $"{artifactId}@{version}",
                        new
                        {
                            artifactId,
                            version,
                            ratingId = rating.RatingId,
                            score = rating.Score,
                            hasNote = !string.IsNullOrWhiteSpace(request.Note),
                        },
                        bestEffort: true);
                    return Results.Created(
                        $"/api/artifacts/{artifactId}/versions/{version}/ratings",
                        rating);
                }
                catch (ArgumentException exception)
                {
                    return Results.BadRequest(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
                catch (KeyNotFoundException exception)
                {
                    return NotFound(exception.Message);
                }
                catch (ArtifactReviewConflictException exception)
                {
                    return Results.Conflict(new WorkflowErrorResponseDto(
                        exception.Message,
                        []));
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapGet(
            "/api/projects/{projectId}/revisions",
            (string projectId, HttpContext context) =>
            {
                return revisions.List(projectId, rbac is null ? ProjectAccess.UserId(context) : null) is { } list
                    ? Results.Ok(list)
                    : NotFound($"Project '{projectId}' was not found.");
            });

        app.MapPost(
            "/api/artifacts/{artifactId}/versions/{version:int}/revisions",
            async (
                string artifactId,
                int version,
                string? projectId,
                ArtifactRevisionRequestDto request,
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
                    var revision = await revisions.RequestAsync(
                            artifactId,
                            version,
                            projectId,
                            request,
                            cancellationToken,
                            ScopeOwner(context, rbac),
                            ScopeAccessible(context, rbac))
                        .ConfigureAwait(false);
                    if (revision is null)
                    {
                        return NotFound($"Artifact '{artifactId}@{version}' was not found.");
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "artifact.revision.requested",
                        "workflows",
                        "request_revision",
                        "success",
                        "info",
                        "artifact_revision",
                        revision.RevisionId,
                        new
                        {
                            projectId = revision.ProjectId,
                            artifactId = revision.ArtifactId,
                            sourceVersion = revision.SourceVersion,
                            resultVersion = revision.ResultVersion,
                            status = revision.Status,
                            hasInstruction = !string.IsNullOrWhiteSpace(
                                revision.Instruction),
                        });
                    return Results.Ok(revision);
                }
                catch (Exception exception) when (IsRevisionError(exception))
                {
                    return RevisionError(exception);
                }
            })
            .WithMetadata(new RequiredScope("run"));

        app.MapPost(
            "/api/revisions/{revisionId}/accept",
            (string revisionId, ArtifactRevisionDecisionRequestDto request, HttpContext context) =>
            {
                if (audit is not null
                    && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var revision = revisions.Accept(
                        revisionId,
                        request,
                        rbac is null ? ProjectAccess.UserId(context) : null);
                    if (revision is null)
                    {
                        return NotFound($"Revision '{revisionId}' was not found.");
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "artifact.revision.accepted",
                        "workflows",
                        "accept_revision",
                        "success",
                        "info",
                        "artifact_revision",
                        revision.RevisionId,
                        RevisionMetadata(revision, hasNote: !string.IsNullOrWhiteSpace(request.Note)));
                    return Results.Ok(revision);
                }
                catch (Exception exception) when (IsRevisionError(exception))
                {
                    return RevisionError(exception);
                }
            })
            .WithMetadata(new RequiredScope("approve"));

        app.MapPost(
            "/api/revisions/{revisionId}/reject",
            (string revisionId, ArtifactRevisionDecisionRequestDto request, HttpContext context) =>
            {
                if (audit is not null
                    && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var revision = revisions.Reject(
                        revisionId,
                        request,
                        rbac is null ? ProjectAccess.UserId(context) : null);
                    if (revision is null)
                    {
                        return NotFound($"Revision '{revisionId}' was not found.");
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "artifact.revision.rejected",
                        "workflows",
                        "reject_revision",
                        "success",
                        "info",
                        "artifact_revision",
                        revision.RevisionId,
                        RevisionMetadata(revision, hasNote: !string.IsNullOrWhiteSpace(request.Note)));
                    return Results.Ok(revision);
                }
                catch (Exception exception) when (IsRevisionError(exception))
                {
                    return RevisionError(exception);
                }
            })
            .WithMetadata(new RequiredScope("approve"));

        app.MapPost(
            "/api/revisions/{revisionId}/rollback",
            (string revisionId, ArtifactRevisionDecisionRequestDto request, HttpContext context) =>
            {
                if (audit is not null
                    && AuditEndpointSupport.EnsureAvailable(audit) is { } unavailable)
                {
                    return unavailable;
                }

                try
                {
                    var revision = revisions.Rollback(
                        revisionId,
                        request,
                        rbac is null ? ProjectAccess.UserId(context) : null);
                    if (revision is null)
                    {
                        return NotFound($"Revision '{revisionId}' was not found.");
                    }

                    AuditEndpointSupport.Record(
                        context,
                        audit,
                        "artifact.revision.rolled_back",
                        "workflows",
                        "rollback_revision",
                        "success",
                        "info",
                        "artifact_revision",
                        revision.RevisionId,
                        RevisionMetadata(revision, hasNote: !string.IsNullOrWhiteSpace(request.Note)));
                    return Results.Ok(revision);
                }
                catch (Exception exception) when (IsRevisionError(exception))
                {
                    return RevisionError(exception);
                }
            })
            .WithMetadata(new RequiredScope("approve"));
    }

    private static object RevisionMetadata(
        ArtifactRevisionDto revision,
        bool hasNote) => new
    {
        projectId = revision.ProjectId,
        artifactId = revision.ArtifactId,
        sourceVersion = revision.SourceVersion,
        resultVersion = revision.ResultVersion,
        status = revision.Status,
        activeVersion = revision.ActiveVersion,
        hasNote,
    };

    private static string? ScopeOwner(HttpContext context, RbacService? rbac) =>
        rbac is null ? ProjectAccess.UserId(context) : null;

    private static IReadOnlySet<string>? ScopeAccessible(
        HttpContext context,
        RbacService? rbac)
    {
        var principal = RbacEndpointSupport.Principal(context);
        return rbac is not null && principal is not null
            ? rbac.AccessibleProjectIds(principal, RbacPermissions.ArtifactRead)
            : null;
    }

    private static bool IsRevisionError(Exception exception) =>
        exception is ArgumentException
            or KeyNotFoundException
            or ArtifactReviewConflictException
            or ArtifactRevisionTimeoutException
            or ArtifactRevisionFailedException
            or ArtifactRevisionSourceUnreadableException;

    private static IResult RevisionError(Exception exception) =>
        exception switch
        {
            ArgumentException => Results.BadRequest(new WorkflowErrorResponseDto(
                exception.Message,
                [])),
            KeyNotFoundException => NotFound(exception.Message),
            ArtifactReviewConflictException => Results.Conflict(new WorkflowErrorResponseDto(
                exception.Message,
                [])),
            ArtifactRevisionTimeoutException => Results.Json(
                new WorkflowErrorResponseDto(exception.Message, []),
                statusCode: StatusCodes.Status504GatewayTimeout),
            ArtifactRevisionSourceUnreadableException => Results.Json(
                new WorkflowErrorResponseDto(exception.Message, []),
                statusCode: StatusCodes.Status500InternalServerError),
            _ => Results.Json(
                new WorkflowErrorResponseDto(exception.Message, []),
                statusCode: StatusCodes.Status502BadGateway),
        };

    private static IResult ContentUnreadable(ArtifactContentUnreadableException exception) =>
        Results.Json(
            new WorkflowErrorResponseDto(exception.Message, []),
            statusCode: StatusCodes.Status500InternalServerError);

    private static IResult? MissingProject(string? projectId) =>
        string.IsNullOrWhiteSpace(projectId)
            ? Results.BadRequest(new WorkflowErrorResponseDto(
                "A projectId query value is required.",
                []))
            : null;

    private static IResult NotFound(string message) =>
        Results.NotFound(new WorkflowErrorResponseDto(message, []));
}
