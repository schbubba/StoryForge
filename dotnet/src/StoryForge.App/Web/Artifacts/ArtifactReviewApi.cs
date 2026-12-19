using StoryForge.App.Web.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;

namespace StoryForge.App.Web.Artifacts;

/// <summary>One approve or reject request for an artifact version.</summary>
public sealed record ArtifactDecisionRequestDto(
    string? Decision,
    string? Comment,
    string? Actor);

/// <summary>One stored decision for an artifact version.</summary>
public sealed record ArtifactDecisionDto(
    string ArtifactId,
    int Version,
    string Decision,
    string? Comment,
    string Actor,
    DateTimeOffset DecidedAt);

/// <summary>One rating request for an artifact version.</summary>
public sealed record ArtifactRatingRequestDto(
    int? Score,
    string? Note,
    string? Actor);

/// <summary>One stored human rating.</summary>
public sealed record ArtifactRatingDto(
    long RatingId,
    int Score,
    string? Note,
    string Actor,
    DateTimeOffset CreatedAt);

/// <summary>Every rating for one version, with a simple aggregate.</summary>
public sealed record ArtifactRatingListDto(
    IReadOnlyList<ArtifactRatingDto> Ratings,
    int Count,
    double? Average);

/// <summary>Raised when a request cannot choose one artifact safely.</summary>
public sealed class ArtifactReviewConflictException : Exception
{
    public ArtifactReviewConflictException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Records approve or reject decisions and human ratings for artifact
/// versions. An artifact id is scoped to a project, so a request without
/// <c>projectId</c> is refused when the id matches more than one project.
/// </summary>
public sealed class ArtifactReviewApi
{
    private const int MaxCommentLength = 1000;

    private readonly WorkflowRunStore _store;
    private readonly IProjectStore? _projects;

    public ArtifactReviewApi(WorkflowRunStore store, IProjectStore? projects = null)
    {
        ArgumentNullException.ThrowIfNull(store);

        _store = store;
        _projects = projects;
    }

    /// <summary>Stores a decision, or reports a conflict with an earlier one.</summary>
    public ArtifactDecisionDto? Decide(
        string artifactId,
        int version,
        string? projectId,
        ArtifactDecisionRequestDto request,
        string? ownerUserId = null,
        IReadOnlySet<string>? accessibleProjectIds = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var decision = request.Decision?.Trim().ToLowerInvariant();
        if (decision is not ("approved" or "rejected"))
        {
            throw new ArgumentException("decision must be 'approved' or 'rejected'.");
        }

        var actor = RequiredActor(request.Actor);
        var comment = OptionalText(request.Comment, "comment");
        var artifact = Resolve(artifactId, version, projectId, ownerUserId, accessibleProjectIds);
        if (artifact is null)
        {
            return null;
        }

        var (record, conflict) = _store.RecordArtifactDecision(
            artifact.ProjectId,
            artifact.ArtifactId,
            artifact.Version,
            decision,
            comment,
            actor);
        if (conflict)
        {
            throw new ArtifactReviewConflictException(
                $"Artifact '{artifactId}@{version}' already has a '{record.Decision}' decision.");
        }

        return new ArtifactDecisionDto(
            record.ArtifactId,
            record.Version,
            record.Decision,
            record.Comment,
            record.Actor,
            record.DecidedAt);
    }

    /// <summary>Ratings for one version, or null when the artifact is absent.</summary>
    public ArtifactRatingListDto? Ratings(
        string artifactId,
        int version,
        string? projectId,
        string? ownerUserId = null,
        IReadOnlySet<string>? accessibleProjectIds = null)
    {
        var artifact = Resolve(artifactId, version, projectId, ownerUserId, accessibleProjectIds);
        if (artifact is null)
        {
            return null;
        }

        var ratings = _store.ListArtifactRatings(
                artifact.ProjectId,
                artifact.ArtifactId,
                artifact.Version)
            .Select(rating => new ArtifactRatingDto(
                rating.RatingId,
                rating.Score,
                rating.Note,
                rating.Actor,
                rating.CreatedAt))
            .ToArray();
        return new ArtifactRatingListDto(
            ratings,
            ratings.Length,
            ratings.Length == 0 ? null : Math.Round(ratings.Average(rating => rating.Score), 2));
    }

    /// <summary>Stores one rating, or null when the artifact is absent.</summary>
    public ArtifactRatingDto? Rate(
        string artifactId,
        int version,
        string? projectId,
        ArtifactRatingRequestDto request,
        string? ownerUserId = null,
        IReadOnlySet<string>? accessibleProjectIds = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        if (request.Score is not (>= 1 and <= 5))
        {
            throw new ArgumentException("score must be a whole number from 1 to 5.");
        }

        var actor = RequiredActor(request.Actor);
        var note = OptionalText(request.Note, "note");
        var artifact = Resolve(artifactId, version, projectId, ownerUserId, accessibleProjectIds);
        if (artifact is null)
        {
            return null;
        }

        var rating = _store.AddArtifactRating(
            artifact.ProjectId,
            artifact.ArtifactId,
            artifact.Version,
            request.Score.Value,
            note,
            actor);
        return new ArtifactRatingDto(
            rating.RatingId,
            rating.Score,
            rating.Note,
            rating.Actor,
            rating.CreatedAt);
    }

    /// <summary>
    /// Returns the one matching artifact, or null when none exists. A request
    /// without a project is ambiguous when two projects hold the same id and
    /// version.
    /// </summary>
    private ProjectArtifactRecord? Resolve(
        string artifactId,
        int version,
        string? projectId,
        string? ownerUserId,
        IReadOnlySet<string>? accessibleProjectIds)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(artifactId);
        var artifacts = _store.FindArtifacts(
            artifactId,
            version,
            string.IsNullOrWhiteSpace(projectId) ? null : projectId);
        if (ownerUserId is not null)
        {
            artifacts = artifacts
                .Where(artifact => Owns(artifact.ProjectId, ownerUserId))
                .ToArray();
        }

        if (accessibleProjectIds is not null)
        {
            artifacts = artifacts
                .Where(artifact => accessibleProjectIds.Contains(artifact.ProjectId))
                .ToArray();
        }

        if (artifacts.Count > 1)
        {
            throw new ArtifactReviewConflictException(
                $"Artifact '{artifactId}@{version}' exists in more than one project."
                + " Pass projectId to choose one.");
        }

        return artifacts.Count == 0 ? null : artifacts[0];
    }

    private bool Owns(string projectId, string ownerUserId) =>
        _projects is not null
        && ProjectAccess.FindOwned(_projects, projectId, ownerUserId) is not null;

    private static string RequiredActor(string? actor)
    {
        if (string.IsNullOrWhiteSpace(actor))
        {
            throw new ArgumentException("actor is required.");
        }

        return actor.Trim();
    }

    private static string? OptionalText(string? value, string name)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length > MaxCommentLength)
        {
            throw new ArgumentException($"{name} must be 1000 characters or fewer.");
        }

        return text.Length == 0 ? null : text;
    }
}
