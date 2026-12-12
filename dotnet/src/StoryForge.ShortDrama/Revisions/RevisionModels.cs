using InferencePlatform.Contracts.Models;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Common;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.ShortDrama.Revisions;

/// <summary>Effective state of one revision request after its decisions.</summary>
public enum RevisionStatus
{
    Generated = 0,
    Accepted,
    Rejected,
    RolledBack,
}

/// <summary>A recorded decision on a generated revision.</summary>
public enum RevisionDecisionKind
{
    Accepted = 0,
    Rejected,
    RolledBack,
}

/// <summary>Creates and validates durable revision ids.</summary>
public static class RevisionIds
{
    public const int MaxLength = 100;
    public const string Prefix = "revision-";

    public static string Create(DateTimeOffset now)
    {
        var stamp = now.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'");
        var suffix = Guid.NewGuid().ToString("N")[..8];
        return $"{Prefix}{stamp}-{suffix}";
    }

    public static bool IsValid(string? revisionId)
    {
        if (string.IsNullOrWhiteSpace(revisionId))
        {
            return false;
        }

        var trimmed = revisionId.Trim();
        return trimmed.Length <= MaxLength
            && trimmed.StartsWith(Prefix, StringComparison.Ordinal)
            && trimmed.All(character =>
                char.IsAsciiLetterOrDigit(character) || character == '-');
    }

    public static string Validate(string? revisionId, string parameter = "revisionId")
    {
        if (!IsValid(revisionId))
        {
            throw new ArgumentException(
                "Revision id must start with 'revision-' and contain only letters, digits and hyphens.",
                parameter);
        }

        return revisionId!.Trim();
    }
}

/// <summary>
/// One immutable request to revise an existing artifact version. The request
/// records the target, the generated result version, and the provenance needed
/// to reproduce the generation; decisions are stored separately.
/// </summary>
public sealed record RevisionRequest
{
    public const int CurrentSchemaVersion = 1;
    public const int InstructionMaxLength = 4_000;
    public const int AuthorMaxLength = 200;
    public const int ReasonMaxLength = 2_000;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string RevisionId { get; init; }

    public required string ProjectId { get; init; }

    public required ArtifactRef Target { get; init; }

    public required ArtifactRef Result { get; init; }

    public required string ArtifactType { get; init; }

    /// <summary>The target's review status when this request was created.</summary>
    public required string TargetStatus { get; init; }

    /// <summary>The version approved when this request was created, if any.</summary>
    public ArtifactRef? PriorApproved { get; init; }

    public string? EpisodeId { get; init; }

    public required string Instruction { get; init; }

    public required string Author { get; init; }

    public required string Reason { get; init; }

    public required DateTimeOffset CreatedAt { get; init; }

    public required string ContentHash { get; init; }

    public required RevisionProvenance Provenance { get; init; }

    public static RevisionRequest Create(
        string revisionId,
        string projectId,
        ArtifactRef target,
        ArtifactRef result,
        string artifactType,
        string targetStatus,
        string? episodeId,
        string instruction,
        string author,
        string reason,
        DateTimeOffset createdAt,
        string contentHash,
        RevisionProvenance provenance,
        ArtifactRef? priorApproved = null)
    {
        var targetRef = ArtifactNode.RequireRef(target, nameof(target));
        var resultRef = ArtifactNode.RequireRef(result, nameof(result));
        if (!string.Equals(targetRef.ArtifactId, resultRef.ArtifactId, StringComparison.Ordinal)
            || resultRef.Version <= targetRef.Version)
        {
            throw new ArgumentException(
                "A revision result must be a later version of the target artifact.",
                nameof(result));
        }

        ArgumentNullException.ThrowIfNull(provenance);
        provenance.Validate();
        ArtifactRef? priorApprovedRef = null;
        if (priorApproved is ArtifactRef prior)
        {
            var reference = ArtifactNode.RequireRef(prior, nameof(priorApproved));
            if (!string.Equals(
                    reference.ArtifactId, resultRef.ArtifactId, StringComparison.Ordinal)
                || reference.Version >= resultRef.Version)
            {
                throw new ArgumentException(
                    "The prior approved version must belong to the same artifact family "
                    + "and be older than the result.",
                    nameof(priorApproved));
            }

            priorApprovedRef = reference;
        }

        return new RevisionRequest
        {
            RevisionId = RevisionIds.Validate(revisionId),
            ProjectId = SlugId.Validate(projectId, nameof(projectId), "Project id"),
            Target = targetRef,
            Result = resultRef,
            ArtifactType = ArtifactTypes.Validate(artifactType),
            TargetStatus = ArtifactStatus.Validate(targetStatus),
            PriorApproved = priorApprovedRef,
            EpisodeId = string.IsNullOrWhiteSpace(episodeId) ? null : episodeId.Trim(),
            Instruction = RevisionText.Required(
                instruction, InstructionMaxLength, nameof(instruction), "Instruction"),
            Author = RevisionText.Required(
                author, AuthorMaxLength, nameof(author), "Author"),
            Reason = RevisionText.Required(
                reason, ReasonMaxLength, nameof(reason), "Reason"),
            CreatedAt = createdAt,
            ContentHash = ValidateHash(contentHash),
            Provenance = provenance,
        };
    }

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Revision request uses schema {SchemaVersion}; this build reads {CurrentSchemaVersion}.");
        }

        _ = Create(
            RevisionId,
            ProjectId,
            Target,
            Result,
            ArtifactType,
            TargetStatus,
            EpisodeId,
            Instruction,
            Author,
            Reason,
            CreatedAt,
            ContentHash,
            Provenance,
            PriorApproved);
    }

    internal static string ValidateHash(string? contentHash)
    {
        if (contentHash is null || contentHash.Length != 64
            || !contentHash.All(character =>
                character is >= '0' and <= '9' or >= 'a' and <= 'f'))
        {
            throw new ArgumentException(
                "Content hash must be a lowercase SHA-256 hex digest.", nameof(contentHash));
        }

        return contentHash;
    }
}

/// <summary>Model provenance for one generated revision.</summary>
public sealed record RevisionProvenance
{
    public required string ProviderId { get; init; }

    public required string ModelId { get; init; }

    public required string RequestId { get; init; }

    public required string PromptVersion { get; init; }

    public required string PromptHash { get; init; }

    public TokenUsage? Usage { get; init; }

    public void Validate()
    {
        if (string.IsNullOrWhiteSpace(ProviderId)
            || string.IsNullOrWhiteSpace(ModelId)
            || string.IsNullOrWhiteSpace(RequestId)
            || string.IsNullOrWhiteSpace(PromptVersion)
            || string.IsNullOrWhiteSpace(PromptHash))
        {
            throw new ArgumentException("The revision provenance is incomplete.");
        }
    }
}

/// <summary>One append-only decision on a revision request.</summary>
public sealed record RevisionDecisionRecord
{
    public const int CurrentSchemaVersion = 1;
    public const int ReviewerMaxLength = 200;
    public const int NotesMaxLength = 2_000;

    public int SchemaVersion { get; init; } = CurrentSchemaVersion;

    public required string RevisionId { get; init; }

    public required RevisionDecisionKind Decision { get; init; }

    public required string Reviewer { get; init; }

    public required DateTimeOffset DecidedAt { get; init; }

    public string? Notes { get; init; }

    /// <summary>Append order within one revision directory; higher is newer.</summary>
    public long Sequence { get; init; }

    public static RevisionDecisionRecord Create(
        string revisionId,
        RevisionDecisionKind decision,
        string reviewer,
        DateTimeOffset decidedAt,
        string? notes = null,
        long sequence = 0)
    {
        if (!Enum.IsDefined(decision))
        {
            throw new ArgumentOutOfRangeException(nameof(decision));
        }

        var trimmedNotes = string.IsNullOrWhiteSpace(notes) ? null : notes.Trim();
        if (trimmedNotes is { Length: > NotesMaxLength })
        {
            throw new ArgumentException(
                $"Notes must be at most {NotesMaxLength} characters.", nameof(notes));
        }

        if (decision == RevisionDecisionKind.Rejected && trimmedNotes is null)
        {
            throw new ArgumentException(
                "A rejected revision requires notes.", nameof(notes));
        }

        return new RevisionDecisionRecord
        {
            RevisionId = RevisionIds.Validate(revisionId),
            Decision = decision,
            Reviewer = RevisionText.Required(
                reviewer, ReviewerMaxLength, nameof(reviewer), "Reviewer"),
            DecidedAt = decidedAt,
            Notes = trimmedNotes,
            Sequence = sequence,
        };
    }

    public void Validate()
    {
        if (SchemaVersion != CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Revision decision uses schema {SchemaVersion}; this build reads {CurrentSchemaVersion}.");
        }

        _ = Create(RevisionId, Decision, Reviewer, DecidedAt, Notes, Sequence);
    }

}

/// <summary>Shared required-text validation for revision records.</summary>
internal static class RevisionText
{
    public static string Required(
        string? value, int maxLength, string parameter, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{name} is required.", parameter);
        }

        var trimmed = value.Trim();
        if (trimmed.Length > maxLength)
        {
            throw new ArgumentException(
                $"{name} must be at most {maxLength} characters.", parameter);
        }

        return trimmed;
    }
}

/// <summary>A request and the effective decision state of its append-only log.</summary>
public sealed record RevisionState(
    RevisionRequest Request,
    IReadOnlyList<RevisionDecisionRecord> Decisions)
{
    public RevisionStatus Status => RevisionDecisionPolicy.StatusOf(Decisions);
}
