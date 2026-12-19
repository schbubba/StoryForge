using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.App.Web.Projects;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;
using StoryForge.Core.Workflows;

namespace StoryForge.App.Web.Artifacts;

/// <summary>One request for a complete replacement of an artifact version.</summary>
public sealed record ArtifactRevisionRequestDto(
    string? Instruction,
    string? Actor,
    string? Model);

/// <summary>One accept, reject or rollback request for a revision.</summary>
public sealed record ArtifactRevisionDecisionRequestDto(
    string? Actor,
    string? Note);

/// <summary>One stored revision request and its replacement version.</summary>
public sealed record ArtifactRevisionDto(
    string RevisionId,
    string ProjectId,
    string ArtifactId,
    int SourceVersion,
    int ResultVersion,
    string Instruction,
    string Actor,
    string Status,
    DateTimeOffset CreatedAt,
    DateTimeOffset? DecidedAt,
    string? DecidedBy,
    int? ActiveVersion);

/// <summary>Every revision request of one project, newest first.</summary>
public sealed record ArtifactRevisionListDto(
    IReadOnlyList<ArtifactRevisionDto> Revisions,
    int Count);

/// <summary>Raised when the runtime does not finish a revision in time.</summary>
public sealed class ArtifactRevisionTimeoutException : Exception
{
    public ArtifactRevisionTimeoutException(string message)
        : base(message)
    {
    }
}

/// <summary>
/// Raised when the stored content of a source version exists but cannot be
/// read. This is a local storage fault, so it stays a server error.
/// </summary>
public sealed class ArtifactRevisionSourceUnreadableException : Exception
{
    public ArtifactRevisionSourceUnreadableException(string message, Exception inner)
        : base(message, inner)
    {
    }
}

/// <summary>Raised when the runtime fails or returns an unusable replacement.</summary>
public sealed class ArtifactRevisionFailedException : Exception
{
    public ArtifactRevisionFailedException(string message)
        : base(message)
    {
    }
}

/// <summary>Produces the complete replacement for one artifact version.</summary>
public interface IArtifactReviser
{
    /// <summary>
    /// Returns the complete replacement, or null when the runtime gave nothing.
    /// The caller decides what a null replacement means.
    /// </summary>
    Task<string?> ReviseAsync(
        string revisionId,
        string artifactId,
        int version,
        string mediaType,
        string content,
        string instruction,
        string? model,
        CancellationToken cancellationToken);
}

/// <summary>Asks the workflow runtime for one text revision.</summary>
public sealed class RuntimeArtifactReviser : IArtifactReviser
{
    private const string Instruction =
        "Rewrite the artifact so it follows the change request. Return only the complete replacement.";

    private const string Template =
        "Change request:\n{{request.instruction}}\n\nArtifact:\n{{context}}";

    private readonly IWorkflowStepRuntime _runtime;

    public RuntimeArtifactReviser(IWorkflowStepRuntime runtime)
    {
        ArgumentNullException.ThrowIfNull(runtime);

        _runtime = runtime;
    }

    public async Task<string?> ReviseAsync(
        string revisionId,
        string artifactId,
        int version,
        string mediaType,
        string content,
        string instruction,
        string? model,
        CancellationToken cancellationToken)
    {
        var format = string.Equals(mediaType, "application/json", StringComparison.Ordinal)
            ? "json"
            : "text";
        var response = await _runtime.ExecuteAsync(
                new WorkflowStepRequest(
                    revisionId,
                    "artifact",
                    "1.0.0",
                    "revision",
                    "text.generate",
                    "1.0.0",
                    new Dictionary<string, string>(StringComparer.Ordinal)
                    {
                        ["instruction"] = Instruction,
                        ["system"] = Instruction,
                        ["template"] = Template,
                        ["format"] = format,
                    },
                    new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
                    {
                        ["request"] = JsonNode.Parse(
                            JsonSerializer.Serialize(new
                            {
                                artifactId,
                                version,
                                instruction,
                            })),
                        ["context"] = JsonValue.Create(content),
                    },
                    "text",
                    Model: model),
                cancellationToken)
            .ConfigureAwait(false);
        if (!response.Succeeded)
        {
            throw new ArtifactRevisionFailedException(
                response.Diagnostics.Count == 0
                    ? "The revision failed."
                    : response.Diagnostics[0]);
        }

        // A missing output is the caller's decision: one rule covers a missing,
        // empty or whitespace replacement.
        if (!response.Outputs.TryGetValue("text", out var text) || text is null)
        {
            return null;
        }

        return text is JsonValue value && value.TryGetValue<string>(out var plain)
            ? plain
            : text.ToJsonString();
    }
}

/// <summary>
/// Requests a complete replacement for one artifact version, stores it as a
/// linked version, and accepts, rejects or rolls it back. The replacement names
/// the revision as its producer, so no run is invented for it.
/// </summary>
public sealed class ArtifactRevisionApi
{
    private const int MaxInstructionLength = 2000;

    private readonly WorkflowRunStore _store;
    private readonly IProjectStore _projects;
    private readonly ArtifactApi _artifacts;
    private readonly IArtifactReviser _reviser;
    private readonly TimeSpan _timeout;

    public ArtifactRevisionApi(
        WorkflowRunStore store,
        IProjectStore projects,
        ArtifactApi artifacts,
        IArtifactReviser reviser,
        TimeSpan runtimeTimeout)
    {
        ArgumentNullException.ThrowIfNull(store);
        ArgumentNullException.ThrowIfNull(projects);
        ArgumentNullException.ThrowIfNull(artifacts);
        ArgumentNullException.ThrowIfNull(reviser);
        if (runtimeTimeout <= TimeSpan.Zero
            && runtimeTimeout != Timeout.InfiniteTimeSpan)
        {
            throw new ArgumentOutOfRangeException(
                nameof(runtimeTimeout),
                "The runtime timeout must be positive or infinite.");
        }

        _store = store;
        _projects = projects;
        _artifacts = artifacts;
        _reviser = reviser;
        _timeout = runtimeTimeout;
    }

    /// <summary>Revision requests for a project, or null for an unknown project.</summary>
    public ArtifactRevisionListDto? List(string projectId, string? ownerUserId = null)
    {
        if (ownerUserId is not null
            && ProjectAccess.FindOwned(_projects, projectId, ownerUserId) is null)
        {
            return null;
        }

        if (_projects.Get(projectId) is null)
        {
            return null;
        }

        var revisions = _store.ListArtifactRevisions(projectId)
            .Select(revision => Map(revision))
            .ToArray();
        return new ArtifactRevisionListDto(revisions, revisions.Length);
    }

    /// <summary>
    /// Runs one revision to the runtime timeout and stores it, or returns null
    /// when the artifact version is absent.
    /// </summary>
    public async Task<ArtifactRevisionDto?> RequestAsync(
        string artifactId,
        int version,
        string? projectId,
        ArtifactRevisionRequestDto request,
        CancellationToken cancellationToken,
        string? ownerUserId = null,
        IReadOnlySet<string>? accessibleProjectIds = null)
    {
        ArgumentNullException.ThrowIfNull(request);

        var instruction = RequiredText(request.Instruction, "instruction");
        var actor = RequiredActor(request.Actor);
        var artifact = Resolve(artifactId, version, projectId, ownerUserId, accessibleProjectIds);
        if (artifact is null)
        {
            return null;
        }

        ArtifactContent? content;
        try
        {
            content = _artifacts.Content(artifact.ProjectId, artifact.ArtifactId, version);
        }
        catch (ArtifactContentUnreadableException exception)
        {
            throw new ArtifactRevisionSourceUnreadableException(
                exception.Message,
                exception);
        }

        if (content is null)
        {
            throw new KeyNotFoundException(
                $"Artifact '{artifactId}@{version}' has no stored content.");
        }

        var revisionId = $"qrev_{Guid.NewGuid():N}"[..35];
        string? text;
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken);
        if (_timeout != Timeout.InfiniteTimeSpan)
        {
            timeout.CancelAfter(_timeout);
        }

        try
        {
            text = await _reviser
                .ReviseAsync(
                    revisionId,
                    artifact.ArtifactId,
                    artifact.Version,
                    artifact.MediaType,
                    Encoding.UTF8.GetString(content.Bytes),
                    instruction,
                    request.Model,
                    timeout.Token)
                .ConfigureAwait(false);
        }
        catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
        {
            throw new ArtifactRevisionTimeoutException(
                "The revision did not finish inside the runtime timeout.");
        }

        // The one rule for a replacement with nothing in it. An empty text
        // version is unusable, and a text artifact has no JSON check.
        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArtifactRevisionFailedException(
                "The revision returned no usable text.");
        }

        if (string.Equals(
                artifact.MediaType,
                "application/json",
                StringComparison.Ordinal))
        {
            try
            {
                _ = JsonNode.Parse(text);
            }
            catch (JsonException)
            {
                throw new ArtifactRevisionFailedException(
                    "The revision did not return valid JSON.");
            }
        }

        var bytes = Encoding.UTF8.GetBytes(text);
        var contentHash = Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();
        var extension = string.Equals(
                artifact.MediaType,
                "application/json",
                StringComparison.Ordinal)
            ? ".json"
            : ".txt";
        var relativePath = ProjectStorage.ArtifactRelativePath(
            artifact.ProjectId,
            contentHash + extension);
        var data = ProjectStorage.DataDirectory(_store.DatabasePath);
        var path = Path.Combine(
            data,
            relativePath.Replace('/', Path.DirectorySeparatorChar));
        Directory.CreateDirectory(Path.GetDirectoryName(path)!);
        if (!File.Exists(path))
        {
            File.WriteAllBytes(path, bytes);
        }

        _store.AddArtifactRevision(
            revisionId,
            artifact.ProjectId,
            artifact.ArtifactId,
            artifact.Version,
            instruction,
            actor,
            artifact.MediaType,
            relativePath,
            bytes.LongLength,
            contentHash);
        return Map(_store.GetArtifactRevision(revisionId)!);
    }

    /// <summary>Accepts one requested revision, or null when it does not exist.</summary>
    public ArtifactRevisionDto? Accept(
        string revisionId,
        ArtifactRevisionDecisionRequestDto request,
        string? ownerUserId = null) =>
        Decide(
            revisionId,
            request,
            ownerUserId,
            (id, actor, note) => _store.AcceptArtifactRevision(id, actor, note),
            "accepted");

    /// <summary>Rejects one requested revision, or null when it does not exist.</summary>
    public ArtifactRevisionDto? Reject(
        string revisionId,
        ArtifactRevisionDecisionRequestDto request,
        string? ownerUserId = null) =>
        Decide(
            revisionId,
            request,
            ownerUserId,
            (id, actor, note) => _store.RejectArtifactRevision(id, actor, note),
            "rejected");

    /// <summary>Rolls back one accepted revision, or null when it does not exist.</summary>
    public ArtifactRevisionDto? Rollback(
        string revisionId,
        ArtifactRevisionDecisionRequestDto request,
        string? ownerUserId = null)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = RequiredActor(request.Actor);
        if (_store.GetArtifactRevision(revisionId) is not { } existing
            || ProjectAccess.FindOwned(_projects, existing.ProjectId, ownerUserId) is null)
        {
            return null;
        }

        var (record, conflict) = _store.RollbackArtifactRevision(revisionId, actor);
        if (record is null)
        {
            return null;
        }

        if (conflict)
        {
            throw new ArtifactReviewConflictException(
                record.PreviousVersion is null
                    ? $"Revision '{revisionId}' has no earlier version to roll back to."
                    : $"Revision '{revisionId}' is '{record.Status}', so it cannot be rolled back.");
        }

        return Map(record);
    }

    private ArtifactRevisionDto? Decide(
        string revisionId,
        ArtifactRevisionDecisionRequestDto request,
        string? ownerUserId,
        Func<string, string, string?, (ArtifactRevisionRecord Record, bool Conflict)> decide,
        string action)
    {
        ArgumentNullException.ThrowIfNull(request);
        var actor = RequiredActor(request.Actor);
        var note = OptionalText(request.Note);
        if (_store.GetArtifactRevision(revisionId) is not { } existing
            || ProjectAccess.FindOwned(_projects, existing.ProjectId, ownerUserId) is null)
        {
            return null;
        }

        var (record, conflict) = decide(revisionId, actor, note);
        if (record is null)
        {
            return null;
        }

        if (conflict)
        {
            throw new ArtifactReviewConflictException(
                $"Revision '{revisionId}' is '{record.Status}', so it cannot be {action}.");
        }

        return Map(record);
    }

    private ArtifactRevisionDto Map(ArtifactRevisionRecord revision) => new(
        revision.RevisionId,
        revision.ProjectId,
        revision.ArtifactId,
        revision.SourceVersion,
        revision.ResultVersion,
        revision.Instruction,
        revision.Actor,
        revision.Status,
        revision.CreatedAt,
        revision.DecidedAt,
        revision.DecidedBy,
        _store.GetActiveArtifactVersion(revision.ProjectId, revision.ArtifactId));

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
                .Where(artifact =>
                    ProjectAccess.FindOwned(_projects, artifact.ProjectId, ownerUserId) is not null)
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

    private static string RequiredActor(string? actor)
    {
        if (string.IsNullOrWhiteSpace(actor))
        {
            throw new ArgumentException("actor is required.");
        }

        return actor.Trim();
    }

    private static string RequiredText(string? value, string name)
    {
        if (string.IsNullOrWhiteSpace(value))
        {
            throw new ArgumentException($"{name} is required.");
        }

        var text = value.Trim();
        if (text.Length > MaxInstructionLength)
        {
            throw new ArgumentException(
                $"{name} must be {MaxInstructionLength} characters or fewer.");
        }

        return text;
    }

    private static string? OptionalText(string? value)
    {
        if (value is null)
        {
            return null;
        }

        var text = value.Trim();
        if (text.Length > 1000)
        {
            throw new ArgumentException("note must be 1000 characters or fewer.");
        }

        return text.Length == 0 ? null : text;
    }
}
