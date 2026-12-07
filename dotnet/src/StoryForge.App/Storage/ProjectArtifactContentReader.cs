using StoryForge.Core.Artifacts;

namespace StoryForge.App.Storage;

/// <summary>One artifact version's exact stored text.</summary>
public sealed record ProjectArtifactContent(
    ArtifactNode Node,
    string Text,
    StoredRevision? Revision);

/// <summary>
/// Reads the text of one graph node. Revision results live in the revision
/// store; every other node names a draft record, and the file is selected by the
/// node's content hash so the exact version is returned even when a record holds
/// several artifacts.
/// </summary>
public sealed class ProjectArtifactContentReader
{
    private readonly RevisionStore _revisions;
    private readonly TimeProvider _clock;

    public ProjectArtifactContentReader(RevisionStore revisions, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(revisions);
        ArgumentNullException.ThrowIfNull(clock);
        _revisions = revisions;
        _clock = clock;
    }

    public async Task<ProjectArtifactContent> ReadAsync(
        string projectDirectory,
        ArtifactNode node,
        CancellationToken cancellationToken = default)
    {
        ArgumentException.ThrowIfNullOrWhiteSpace(projectDirectory);
        ArgumentNullException.ThrowIfNull(node);

        if (node.ContentHash is not string contentHash)
        {
            throw new InvalidDataException(
                $"Artifact '{node.Ref}' has no content hash and cannot be read.");
        }

        if (node.RecordId is not string recordId)
        {
            throw new InvalidDataException(
                $"Artifact '{node.Ref}' has no record or revision id.");
        }

        var revision = await _revisions
            .TryReadAsync(projectDirectory, recordId, cancellationToken)
            .ConfigureAwait(false);
        if (revision is not null)
        {
            if (revision.Request.Result != node.Ref)
            {
                throw new InvalidDataException(
                    $"Revision '{recordId}' holds '{revision.Request.Result}', not '{node.Ref}'.");
            }

            if (!string.Equals(revision.Request.ContentHash, contentHash, StringComparison.Ordinal))
            {
                throw new InvalidDataException(
                    $"Revision '{recordId}' does not match the graph content hash.");
            }

            return new ProjectArtifactContent(node, revision.Text, revision);
        }

        var drafts = new DraftStore(
            new DraftStoreOptions { Directory = Path.Combine(projectDirectory, "drafts") },
            _clock);
        var manifest = await drafts
            .ReadManifestAsync(recordId, cancellationToken)
            .ConfigureAwait(false);
        foreach (var file in manifest)
        {
            var text = await drafts
                .ReadArtifactFileAsync(recordId, file, cancellationToken)
                .ConfigureAwait(false);
            if (string.Equals(
                ArtifactContentHash.OfText(text), contentHash, StringComparison.Ordinal))
            {
                return new ProjectArtifactContent(node, text, Revision: null);
            }
        }

        throw new InvalidDataException(
            $"No file in record '{recordId}' matches artifact '{node.Ref}' content hash.");
    }
}
