using System.Collections.Concurrent;
using System.Text.Json;
using System.Text.Json.Serialization;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Revisions;

namespace StoryForge.App.Storage;

/// <summary>A decision written before its graph effects are committed.</summary>
public sealed record PendingRevisionDecision(string Path, RevisionDecisionRecord Record);

/// <summary>One stored revision, its generated text and its append-only decisions.</summary>
public sealed record StoredRevision(
    string Directory,
    RevisionRequest Request,
    string TextPath,
    string Text,
    IReadOnlyList<RevisionDecisionRecord> Decisions)
{
    public RevisionStatus Status => new RevisionState(Request, Decisions).Status;
}

/// <summary>
/// Stores revision requests under <c>revisions/&lt;id&gt;/</c>: the immutable
/// request, the generated artifact text and an append-only decision log. The
/// original artifact record is never read or rewritten.
/// </summary>
public sealed class RevisionStore
{
    private const string RevisionsDirectoryName = "revisions";
    private const string RequestFileName = "request.json";
    private const string ArtifactFileName = "artifact.md";
    private const string DecisionsDirectoryName = "decisions";
    private const string PendingDecisionFileName = "pending-decision.json";
    private const string DecisionLockFileName = ".decision-lock";

    private static readonly JsonSerializerOptions JsonOptions = new()
    {
        WriteIndented = true,
        PropertyNamingPolicy = JsonNamingPolicy.CamelCase,
        DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull,
        Converters =
        {
            new JsonStringEnumConverter(JsonNamingPolicy.CamelCase),
            new ArtifactRefJsonConverter(),
        },
    };

    private static readonly ConcurrentDictionary<string, SemaphoreSlim> DecisionLocks =
        new(StringComparer.OrdinalIgnoreCase);

    public async Task<StoredRevision> WriteAsync(
        string projectDirectory,
        RevisionRequest request,
        string text,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(request);
        request.Validate();

        if (string.IsNullOrWhiteSpace(text))
        {
            throw new ArgumentException("Revision text is required.", nameof(text));
        }

        if (!string.Equals(
            ArtifactContentHash.OfText(text), request.ContentHash, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                "Revision text does not match the request content hash.", nameof(text));
        }

        var root = RevisionsRoot(projectDirectory);
        System.IO.Directory.CreateDirectory(root);
        var directory = RevisionDirectory(root, request.RevisionId);
        if (System.IO.Directory.Exists(directory))
        {
            throw new InvalidDataException(
                $"Revision '{request.RevisionId}' already exists at '{directory}'.");
        }

        var staging = directory + ".tmp-" + Guid.NewGuid().ToString("N");
        System.IO.Directory.CreateDirectory(staging);
        try
        {
            await File.WriteAllTextAsync(
                    Path.Combine(staging, RequestFileName),
                    JsonSerializer.Serialize(request, JsonOptions),
                    cancellationToken)
                .ConfigureAwait(false);
            await File.WriteAllTextAsync(
                    Path.Combine(staging, ArtifactFileName),
                    text,
                    cancellationToken)
                .ConfigureAwait(false);

            System.IO.Directory.Move(staging, directory);
            return await ReadAsync(projectDirectory, request.RevisionId, cancellationToken)
                .ConfigureAwait(false);
        }
        catch
        {
            if (System.IO.Directory.Exists(staging))
            {
                System.IO.Directory.Delete(staging, recursive: true);
            }

            throw;
        }
    }

    public async Task<IReadOnlyList<StoredRevision>> ReadAllAsync(
        string projectDirectory,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);

        var root = RevisionsRoot(projectDirectory);
        if (!System.IO.Directory.Exists(root))
        {
            return Array.Empty<StoredRevision>();
        }

        var revisions = new List<StoredRevision>();
        foreach (var directory in System.IO.Directory
            .EnumerateDirectories(root)
            .Where(directory => RevisionIds.IsValid(Path.GetFileName(directory)))
            .Where(directory => File.Exists(Path.Combine(directory, RequestFileName)))
            .Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            revisions.Add(await ReadDirectoryAsync(directory, cancellationToken)
                .ConfigureAwait(false));
        }

        return revisions
            .OrderBy(stored => stored.Request.CreatedAt)
            .ThenBy(stored => stored.Request.RevisionId, StringComparer.Ordinal)
            .ToArray();
    }

    public async Task<StoredRevision> ReadAsync(
        string projectDirectory,
        string revisionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var directory = RevisionDirectory(RevisionsRoot(projectDirectory), revisionId);

        if (!File.Exists(Path.Combine(directory, RequestFileName)))
        {
            throw new InvalidDataException(
                $"Revision '{revisionId}' was not found under '{projectDirectory}'.");
        }

        return await ReadDirectoryAsync(directory, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Removes a revision directory that was never linked into the graph.</summary>
    public Task DeleteAsync(
        string projectDirectory,
        string revisionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        cancellationToken.ThrowIfCancellationRequested();
        var directory = RevisionDirectory(RevisionsRoot(projectDirectory), revisionId);
        if (System.IO.Directory.Exists(directory))
        {
            System.IO.Directory.Delete(directory, recursive: true);
        }

        return Task.CompletedTask;
    }

    /// <summary>
    /// Writes a pending decision after checking the current effective status.
    /// The caller applies its graph effects and then commits it, so a crash
    /// leaves a marker that <c>revision repair</c> can finish.
    /// </summary>
    public async Task<PendingRevisionDecision> BeginDecisionAsync(
        string projectDirectory,
        string revisionId,
        RevisionDecisionKind decision,
        string reviewer,
        string? notes,
        DateTimeOffset decidedAt,
        CancellationToken cancellationToken = default,
        bool lockProject = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var directory = RevisionDirectory(RevisionsRoot(projectDirectory), revisionId);
        var gate = DecisionLocks.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        FileStream? projectLock = null;
        try
        {
            if (lockProject)
            {
                projectLock = await AcquireProjectLockAsync(
                        projectDirectory, cancellationToken)
                    .ConfigureAwait(false);
            }

            var pendingPath = PendingDecisionPath(projectDirectory);
            if (File.Exists(pendingPath))
            {
                throw new InvalidDataException(
                    "The project has an unfinished revision decision; run 'revision repair'.");
            }

            var current = await ReadAsync(projectDirectory, revisionId, cancellationToken)
                .ConfigureAwait(false);
            _ = RevisionDecisionPolicy.Apply(current.Status, decision);

            var sequence = current.Decisions.Count == 0
                ? 1
                : current.Decisions.Max(item => item.Sequence) + 1;
            var record = RevisionDecisionRecord.Create(
                revisionId,
                decision,
                reviewer,
                decidedAt,
                notes,
                sequence);
            var temporary = pendingPath + ".tmp-" + Guid.NewGuid().ToString("N");
            try
            {
                await File.WriteAllTextAsync(
                        temporary,
                        JsonSerializer.Serialize(record, JsonOptions),
                        cancellationToken)
                    .ConfigureAwait(false);
                File.Move(temporary, pendingPath, overwrite: false);
            }
            finally
            {
                if (File.Exists(temporary))
                {
                    File.Delete(temporary);
                }
            }

            return new PendingRevisionDecision(pendingPath, record);
        }
        finally
        {
            if (projectLock is not null)
            {
                await projectLock.DisposeAsync().ConfigureAwait(false);
            }

            gate.Release();
        }
    }

    /// <summary>Moves a pending decision into the append-only log.</summary>
    public async Task<RevisionDecisionRecord> CommitDecisionAsync(
        string projectDirectory,
        string revisionId,
        PendingRevisionDecision pending,
        CancellationToken cancellationToken = default,
        bool lockProject = true)
    {
        ArgumentNullException.ThrowIfNull(pending);
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var directory = RevisionDirectory(RevisionsRoot(projectDirectory), revisionId);
        var gate = DecisionLocks.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        FileStream? projectLock = null;
        try
        {
            if (lockProject)
            {
                projectLock = await AcquireProjectLockAsync(
                        projectDirectory, cancellationToken)
                    .ConfigureAwait(false);
            }

            var current = await ReadPendingDecisionAsync(
                    projectDirectory, revisionId, cancellationToken)
                .ConfigureAwait(false);
            if (current is null
                || current.Record.Sequence != pending.Record.Sequence)
            {
                throw new InvalidDataException(
                    $"Revision '{revisionId}' no longer has that pending decision.");
            }

            var decisionsDirectory = Path.Combine(directory, DecisionsDirectoryName);
            System.IO.Directory.CreateDirectory(decisionsDirectory);
            var name =
                $"decision-{current.Record.Sequence:D4}-"
                + $"{current.Record.DecidedAt.UtcDateTime:yyyyMMdd'T'HHmmss'Z'}-"
                + $"{Guid.NewGuid():N}.json";
            File.Move(current.Path, Path.Combine(decisionsDirectory, name), overwrite: false);
            return current.Record;
        }
        finally
        {
            if (projectLock is not null)
            {
                await projectLock.DisposeAsync().ConfigureAwait(false);
            }

            gate.Release();
        }
    }

    /// <summary>Discards a pending decision after its graph write failed.</summary>
    /// <summary>Deletes a pending marker without parsing it, for recovery.</summary>
    public async Task<bool> DiscardPendingDecisionAsync(
        string projectDirectory,
        CancellationToken cancellationToken = default,
        bool lockProject = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        FileStream? projectLock = null;
        try
        {
            if (lockProject)
            {
                projectLock = await AcquireProjectLockAsync(
                        projectDirectory, cancellationToken)
                    .ConfigureAwait(false);
            }

            var path = PendingDecisionPath(projectDirectory);
            if (!File.Exists(path))
            {
                return false;
            }

            File.Delete(path);
            return true;
        }
        finally
        {
            if (projectLock is not null)
            {
                await projectLock.DisposeAsync().ConfigureAwait(false);
            }
        }
    }

    public async Task CancelDecisionAsync(
        string projectDirectory,
        string revisionId,
        CancellationToken cancellationToken = default,
        bool lockProject = true)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var directory = RevisionDirectory(RevisionsRoot(projectDirectory), revisionId);
        var gate = DecisionLocks.GetOrAdd(directory, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(cancellationToken).ConfigureAwait(false);
        FileStream? projectLock = null;
        try
        {
            if (lockProject)
            {
                projectLock = await AcquireProjectLockAsync(
                        projectDirectory, cancellationToken)
                    .ConfigureAwait(false);
            }

            var pending = await ReadPendingDecisionAsync(
                    projectDirectory, revisionId, cancellationToken)
                .ConfigureAwait(false);
            if (pending is not null)
            {
                File.Delete(pending.Path);
            }
        }
        finally
        {
            if (projectLock is not null)
            {
                await projectLock.DisposeAsync().ConfigureAwait(false);
            }

            gate.Release();
        }
    }

    public async Task<PendingRevisionDecision?> ReadPendingDecisionAsync(
        string projectDirectory,
        string? revisionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        var path = PendingDecisionPath(projectDirectory);
        if (!File.Exists(path))
        {
            return null;
        }

        try
        {
            var json = await File.ReadAllTextAsync(path, cancellationToken).ConfigureAwait(false);
            var record = JsonSerializer.Deserialize<RevisionDecisionRecord>(json, JsonOptions)
                ?? throw new InvalidDataException(
                    $"Pending revision decision '{path}' is empty.");
            record.Validate();
            if (revisionId is not null
                && !string.Equals(record.RevisionId, revisionId, StringComparison.Ordinal))
            {
                return null;
            }

            return new PendingRevisionDecision(path, record);
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read pending revision decision '{path}': {exception.Message}",
                exception);
        }
    }

    public async Task<StoredRevision?> TryReadAsync(
        string projectDirectory,
        string revisionId,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        if (!RevisionIds.IsValid(revisionId))
        {
            return null;
        }

        var directory = RevisionDirectory(RevisionsRoot(projectDirectory), revisionId);
        return File.Exists(Path.Combine(directory, RequestFileName))
            ? await ReadDirectoryAsync(directory, cancellationToken).ConfigureAwait(false)
            : null;
    }

    public static async Task<FileStream> AcquireProjectLockAsync(
        string projectDirectory,
        CancellationToken cancellationToken)
    {
        var root = RevisionsRoot(projectDirectory);
        System.IO.Directory.CreateDirectory(root);
        var path = Path.Combine(root, DecisionLockFileName);
        for (var attempt = 0; attempt < 50; attempt++)
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                return new FileStream(
                    path,
                    FileMode.OpenOrCreate,
                    FileAccess.ReadWrite,
                    FileShare.None,
                    bufferSize: 1,
                    FileOptions.Asynchronous);
            }
            catch (IOException) when (attempt < 49)
            {
                await Task.Delay(50, cancellationToken).ConfigureAwait(false);
            }
        }

        throw new IOException(
            $"Cannot lock revision decisions for '{projectDirectory}'.");
    }

    private static async Task<StoredRevision> ReadDirectoryAsync(
        string directory,
        CancellationToken cancellationToken)
    {
        var requestPath = Path.Combine(directory, RequestFileName);
        var textPath = Path.Combine(directory, ArtifactFileName);
        RevisionRequest request;
        try
        {
            var json = await File.ReadAllTextAsync(requestPath, cancellationToken)
                .ConfigureAwait(false);
            request = JsonSerializer.Deserialize<RevisionRequest>(json, JsonOptions)
                ?? throw new InvalidDataException($"Revision request '{requestPath}' is empty.");
            request.Validate();
        }
        catch (JsonException exception)
        {
            throw new InvalidDataException(
                $"Cannot read revision request '{requestPath}': {exception.Message}", exception);
        }

        if (!File.Exists(textPath))
        {
            throw new InvalidDataException(
                $"Revision '{request.RevisionId}' is missing '{ArtifactFileName}'.");
        }

        var text = await File.ReadAllTextAsync(textPath, cancellationToken).ConfigureAwait(false);
        if (!string.Equals(
            ArtifactContentHash.OfText(text), request.ContentHash, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Revision '{request.RevisionId}' does not match its content hash.");
        }

        var decisions = await ReadDecisionsAsync(
                directory, request.RevisionId, cancellationToken)
            .ConfigureAwait(false);
        return new StoredRevision(directory, request, textPath, text, decisions);
    }

    private static async Task<IReadOnlyList<RevisionDecisionRecord>> ReadDecisionsAsync(
        string directory,
        string revisionId,
        CancellationToken cancellationToken)
    {
        var decisionsDirectory = Path.Combine(directory, DecisionsDirectoryName);
        if (!System.IO.Directory.Exists(decisionsDirectory))
        {
            return Array.Empty<RevisionDecisionRecord>();
        }

        var decisions = new List<RevisionDecisionRecord>();
        foreach (var path in System.IO.Directory
            .EnumerateFiles(decisionsDirectory, "*.json", SearchOption.TopDirectoryOnly)
            .Order(StringComparer.Ordinal))
        {
            cancellationToken.ThrowIfCancellationRequested();
            try
            {
                var json = await File.ReadAllTextAsync(path, cancellationToken)
                    .ConfigureAwait(false);
                var record = JsonSerializer.Deserialize<RevisionDecisionRecord>(
                        json, JsonOptions)
                    ?? throw new InvalidDataException(
                        $"Revision decision '{path}' is empty.");
                record.Validate();
                if (!string.Equals(record.RevisionId, revisionId, StringComparison.Ordinal))
                {
                    throw new InvalidDataException(
                        $"Revision decision '{path}' belongs to '{record.RevisionId}'.");
                }

                decisions.Add(record);
            }
            catch (JsonException exception)
            {
                throw new InvalidDataException(
                    $"Cannot read revision decision '{path}': {exception.Message}",
                    exception);
            }
        }

        var ordered = decisions
            .OrderBy(record => record.Sequence)
            .ThenBy(record => record.DecidedAt)
            .ToArray();
        var status = RevisionStatus.Generated;
        long? previousSequence = null;
        foreach (var record in ordered)
        {
            if (record.Sequence < 1
                || (previousSequence is long previous && record.Sequence <= previous))
            {
                throw new InvalidDataException(
                    $"Revision '{revisionId}' has an invalid decision sequence.");
            }

            previousSequence = record.Sequence;
            status = RevisionDecisionPolicy.Apply(status, record.Decision);
        }

        return ordered;
    }

    private static string RevisionsRoot(string projectDirectory) =>
        Path.Combine(Path.GetFullPath(projectDirectory), RevisionsDirectoryName);

    private static string PendingDecisionPath(string projectDirectory) =>
        Path.Combine(RevisionsRoot(projectDirectory), PendingDecisionFileName);

    private sealed class ArtifactRefJsonConverter : JsonConverter<ArtifactRef>
    {
        public override ArtifactRef Read(
            ref Utf8JsonReader reader,
            Type typeToConvert,
            JsonSerializerOptions options)
        {
            using var document = JsonDocument.ParseValue(ref reader);
            var root = document.RootElement;
            return new ArtifactRef(
                root.GetProperty("artifactId").GetString()
                    ?? throw new JsonException("Artifact reference has no artifactId."),
                root.GetProperty("version").GetInt32());
        }

        public override void Write(
            Utf8JsonWriter writer,
            ArtifactRef value,
            JsonSerializerOptions options)
        {
            writer.WriteStartObject();
            writer.WriteString("artifactId", value.ArtifactId);
            writer.WriteNumber("version", value.Version);
            writer.WriteEndObject();
        }
    }

    private static string RevisionDirectory(string root, string revisionId)
    {
        var id = RevisionIds.Validate(revisionId);
        var path = Path.GetFullPath(Path.Combine(root, id));
        var prefix = root.EndsWith(Path.DirectorySeparatorChar)
            ? root
            : root + Path.DirectorySeparatorChar;
        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? path
            : throw new ArgumentException($"'{revisionId}' is not a revision id.", nameof(revisionId));
    }
}
