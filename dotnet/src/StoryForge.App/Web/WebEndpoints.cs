using System.Text.Json;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Jobs;
using StoryForge.Core.Qa;

namespace StoryForge.App.Web;

/// <summary>JSON endpoints backing the local review page.</summary>
internal static class WebEndpoints
{
    public static void Map(
        WebApplication app,
        SqliteProjectStore projects,
        TimeProvider clock,
        IWebArtifactContent content)
    {
        ArgumentNullException.ThrowIfNull(app);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(clock);
        ArgumentNullException.ThrowIfNull(content);

        app.MapGet("/", () => Results.Content(
            WebAssets.Html, "text/html; charset=utf-8"));
        app.MapGet("/app.css", () => Results.Content(
            WebAssets.Css, "text/css; charset=utf-8"));
        app.MapGet("/app.js", () => Results.Content(
            WebAssets.JavaScript, "application/javascript; charset=utf-8"));

        app.MapGet("/api/projects", async (CancellationToken cancellationToken) =>
        {
            var stored = await projects.ListAsync(cancellationToken).ConfigureAwait(false);
            return Results.Ok(stored.Select(ProjectSummary));
        });

        app.MapGet(
            "/api/projects/{projectId}",
            async (string projectId, CancellationToken cancellationToken) =>
            {
                var stored = await TryOpenProjectAsync(
                        projects, projectId, readOnly: true, cancellationToken)
                    .ConfigureAwait(false);
                if (stored is null)
                {
                    return Results.NotFound(new { error = $"Project '{projectId}' does not exist." });
                }

                var hierarchy = await projects
                    .LoadHierarchyAsync(stored.Project.Id, cancellationToken)
                    .ConfigureAwait(false);
                var graph = await TryLoadGraphAsync(projects, stored, cancellationToken)
                    .ConfigureAwait(false);
                var jobs = await TryLoadJobsAsync(stored, clock, cancellationToken)
                    .ConfigureAwait(false);
                var reports = await new QaReportStore(clock)
                    .ReadAllUnderAsync(Path.Combine(stored.Directory, "drafts"), cancellationToken)
                    .ConfigureAwait(false);

                return Results.Ok(new
                {
                    project = ProjectSummary(stored),
                    episodes = hierarchy.Episodes.Select(episode => new
                    {
                        id = episode.Id,
                        title = episode.Title,
                        seriesId = episode.SeriesId,
                        seasonId = episode.SeasonId,
                        position = episode.Position,
                    }),
                    artifacts = graph is null
                        ? Array.Empty<object>()
                        : graph.Nodes.Select(node => NodeSummary(node)).ToArray(),
                    jobs = jobs.Select(job => JobSummary(job)).ToArray(),
                    qa = reports.Select(report => QaSummary(report.Report)).ToArray(),
                });
            });

        app.MapGet(
            "/api/projects/{projectId}/artifacts/{artifactId}/{version:int}",
            async (
                string projectId,
                string artifactId,
                int version,
                CancellationToken cancellationToken) =>
            {
                var stored = await TryOpenProjectAsync(
                        projects, projectId, readOnly: true, cancellationToken)
                    .ConfigureAwait(false);
                if (stored is null)
                {
                    return Results.NotFound(new { error = $"Project '{projectId}' does not exist." });
                }

                var graph = await TryLoadGraphAsync(projects, stored, cancellationToken)
                    .ConfigureAwait(false);
                if (graph is null)
                {
                    return Results.NotFound(new { error = "The project has no artifact graph." });
                }

                ArtifactNode node;
                try
                {
                    node = graph.GetNode(new ArtifactRef(artifactId, version));
                }
                catch (ArgumentException exception)
                {
                    return Results.NotFound(new { error = exception.Message });
                }

                ProjectArtifactContent? artifact = null;
                string? contentError = null;
                try
                {
                    artifact = await content
                        .ReadAsync(stored.Directory, node, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is InvalidDataException or FileNotFoundException)
                {
                    contentError = exception.Message;
                }

                var report = await content
                    .ReadQaAsync(stored.Directory, node, cancellationToken)
                    .ConfigureAwait(false);

                return Results.Ok(new
                {
                    projectId,
                    artifact = NodeSummary(node),
                    text = artifact?.Text,
                    structured = artifact?.Structured,
                    contentError,
                    qa = report is null ? null : QaDetail(report.Report),
                });
            });

        app.MapGet(
            "/api/projects/{projectId}/diff",
            async (
                string projectId,
                string artifact,
                int from,
                int to,
                CancellationToken cancellationToken) =>
            {
                if (from < 1 || to < 1)
                {
                    return Results.BadRequest(new { error = "Versions must be positive." });
                }

                var stored = await projects
                    .OpenReadOnlyAsync(projectId, cancellationToken)
                    .ConfigureAwait(false);
                var graph = await TryLoadGraphAsync(projects, stored, cancellationToken)
                    .ConfigureAwait(false);
                if (graph is null)
                {
                    return Results.NotFound(new { error = "The project has no artifact graph." });
                }

                ArtifactNode fromNode;
                ArtifactNode toNode;
                try
                {
                    fromNode = graph.GetNode(new ArtifactRef(artifact, from));
                    toNode = graph.GetNode(new ArtifactRef(artifact, to));
                }
                catch (ArgumentException exception)
                {
                    return Results.NotFound(new { error = exception.Message });
                }

                ProjectArtifactContent fromContent;
                ProjectArtifactContent toContent;
                try
                {
                    fromContent = await content
                        .ReadAsync(stored.Directory, fromNode, cancellationToken)
                        .ConfigureAwait(false);
                    toContent = await content
                        .ReadAsync(stored.Directory, toNode, cancellationToken)
                        .ConfigureAwait(false);
                }
                catch (Exception exception) when (
                    exception is InvalidDataException or FileNotFoundException)
                {
                    return Results.UnprocessableEntity(new { error = exception.Message });
                }

                var fromQa = await content
                    .ReadQaAsync(stored.Directory, fromNode, cancellationToken)
                    .ConfigureAwait(false);
                var toQa = await content
                    .ReadQaAsync(stored.Directory, toNode, cancellationToken)
                    .ConfigureAwait(false);

                if (fromContent.Structured is JsonElement fromJson
                    && toContent.Structured is JsonElement toJson)
                {
                    var structured = ArtifactDiff.Structure(fromJson, toJson);
                    return Results.Ok(new
                    {
                        artifact,
                        type = fromNode.ArtifactType,
                        format = "structured",
                        added = structured.Added,
                        removed = structured.Removed,
                        changed = structured.Changed,
                        unchanged = structured.Unchanged,
                        lines = Array.Empty<object>(),
                        fields = structured.Changes.Select(change => new
                        {
                            kind = change.Kind.ToString().ToLowerInvariant(),
                            path = change.Path,
                            oldValue = change.OldValue,
                            newValue = change.NewValue,
                        }),
                        qa = new
                        {
                            from = fromQa is null ? null : QaSummary(fromQa.Report),
                            to = toQa is null ? null : QaSummary(toQa.Report),
                        },
                    });
                }

                var text = ArtifactDiff.Text(fromContent.Text, toContent.Text);
                return Results.Ok(new
                {
                    artifact,
                    type = fromNode.ArtifactType,
                    format = "text",
                    added = text.Added,
                    removed = text.Removed,
                    changed = 0,
                    unchanged = 0,
                    lines = text.Lines.Select(line => new
                    {
                        kind = line.Kind.ToString().ToLowerInvariant(),
                        text = line.Text,
                    }),
                    fields = Array.Empty<object>(),
                    qa = new
                    {
                        from = fromQa is null ? null : QaSummary(fromQa.Report),
                        to = toQa is null ? null : QaSummary(toQa.Report),
                    },
                });
            });

        app.MapPost(
            "/api/projects/{projectId}/artifacts/{artifactId}/{version:int}/review",
            async (
                string projectId,
                string artifactId,
                int version,
                ReviewRequest request,
                CancellationToken cancellationToken) =>
            {
                var decision = request.Decision?.Trim().ToLowerInvariant();
                if (decision is not ("approved" or "rejected"))
                {
                    return Results.BadRequest(
                        new { error = "decision must be 'approved' or 'rejected'." });
                }

                if (string.IsNullOrWhiteSpace(request.Reviewer)
                    || request.Reviewer.Trim().Length > 100)
                {
                    return Results.BadRequest(
                        new { error = "reviewer is required and must be at most 100 characters." });
                }

                var stored = await TryOpenProjectAsync(
                        projects, projectId, readOnly: false, cancellationToken)
                    .ConfigureAwait(false);
                if (stored is null)
                {
                    return Results.NotFound(new { error = $"Project '{projectId}' does not exist." });
                }

                var repository = new ArtifactGraphRepository(new ProjectDatabase(stored.Directory));
                try
                {
                    var snapshot = await repository
                        .LoadSnapshotAsync(cancellationToken)
                        .ConfigureAwait(false);
                    var node = snapshot.Graph.GetNode(new ArtifactRef(artifactId, version));
                    var updated = snapshot.Graph.SetStatus(node.Ref, decision);
                    await repository
                        .SaveAsync(snapshot.Graph, snapshot.Revision, cancellationToken)
                        .ConfigureAwait(false);
                    return Results.Ok(new
                    {
                        artifact = NodeSummary(updated),
                        reviewer = request.Reviewer.Trim(),
                        notes = request.Notes,
                    });
                }
                catch (ArgumentException exception)
                {
                    return Results.NotFound(new { error = exception.Message });
                }
                catch (ArtifactGraphConflictException exception)
                {
                    return Results.Conflict(new { error = exception.Message });
                }
            });

        app.MapGet(
            "/api/health",
            () => Results.Ok(new { status = "ok", projects = projects.Directory }));
    }

    private static object ProjectSummary(StoredProject stored) => new
    {
        id = stored.Project.Id,
        title = stored.Project.Title,
        createdAt = stored.Project.CreatedAt,
        schemaVersion = stored.SchemaVersion,
    };

    private static object NodeSummary(ArtifactNode node) => new
    {
        artifactId = node.Ref.ArtifactId,
        version = node.Ref.Version,
        type = node.ArtifactType,
        episodeId = node.EpisodeId,
        status = node.Status,
        recordId = node.RecordId,
        contentHash = node.ContentHash,
        createdAt = node.CreatedAt,
    };

    private static object JobSummary(DraftJob job) => new
    {
        id = job.Id,
        episodeId = job.EpisodeId,
        status = job.Status.ToString().ToLowerInvariant(),
        progress = job.Progress,
        currentStage = job.CurrentStage?.ToString().ToLowerInvariant(),
        batchId = job.BatchId,
        qaSampleStatus = job.QaSampleStatus.ToString().ToLowerInvariant(),
        qaSampleReason = job.QaSampleReason,
        error = job.Error,
        createdAt = job.CreatedAt,
        updatedAt = job.UpdatedAt,
    };

    private static object QaSummary(QaReport report) => new
    {
        reportId = report.ReportId,
        artifactId = report.Artifact.ArtifactId,
        artifactType = report.Artifact.ArtifactType,
        contentHash = report.Artifact.ContentHash,
        createdAt = report.CreatedAt,
        passed = report.Deterministic.Passed,
        errors = report.Deterministic.ErrorCount,
        warnings = report.Deterministic.WarningCount,
        wordCount = report.Deterministic.WordCount,
        judgeScore = report.Judgment?.Score,
    };

    private static object QaDetail(QaReport report) => new
    {
        reportId = report.ReportId,
        createdAt = report.CreatedAt,
        passed = report.Deterministic.Passed,
        errors = report.Deterministic.ErrorCount,
        warnings = report.Deterministic.WarningCount,
        wordCount = report.Deterministic.WordCount,
        targetWordCount = report.Deterministic.TargetWordCount,
        findings = report.Deterministic.Findings.Select(finding => new
        {
            code = finding.Code,
            severity = finding.Severity.ToString().ToLowerInvariant(),
            message = finding.Message,
            sceneId = finding.SceneId,
            evidence = finding.Evidence,
        }),
        judgment = report.Judgment is null
            ? null
            : new
            {
                summary = report.Judgment.Summary,
                score = report.Judgment.Score,
                providerId = report.Judgment.ProviderId,
                modelId = report.Judgment.ModelId,
                dimensions = report.Judgment.Dimensions.Select(dimension => new
                {
                    name = dimension.Name,
                    score = dimension.Score,
                    evidence = dimension.Evidence,
                }),
            },
    };

    private static async Task<ArtifactGraph?> TryLoadGraphAsync(
        SqliteProjectStore projects,
        StoredProject stored,
        CancellationToken cancellationToken)
    {
        try
        {
            return (await projects
                .LoadArtifactGraphAsync(stored.Project.Id, cancellationToken)
                .ConfigureAwait(false)).Graph;
        }
        catch (InvalidDataException)
        {
            return null;
        }
    }

    private static async Task<IReadOnlyList<DraftJob>> TryLoadJobsAsync(
        StoredProject stored,
        TimeProvider clock,
        CancellationToken cancellationToken)
    {
        try
        {
            return await new JobStore(stored.Directory, clock)
                .ListAsync(cancellationToken)
                .ConfigureAwait(false);
        }
        catch (InvalidDataException)
        {
            return Array.Empty<DraftJob>();
        }
    }

    private static async Task<StoredProject?> TryOpenProjectAsync(
        SqliteProjectStore projects,
        string projectId,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        try
        {
            return readOnly
                ? await projects.OpenReadOnlyAsync(projectId, cancellationToken).ConfigureAwait(false)
                : await projects.OpenAsync(projectId, cancellationToken).ConfigureAwait(false);
        }
        catch (Exception exception) when (
            exception is InvalidDataException or FileNotFoundException or ArgumentException)
        {
            return null;
        }
    }
}

/// <summary>Body for a review decision.</summary>
public sealed record ReviewRequest(string? Decision, string? Reviewer, string? Notes);
