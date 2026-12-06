using StoryForge.Core.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>A graph and the revision it was loaded at.</summary>
public sealed record ArtifactGraphSnapshot(ArtifactGraph Graph, string Revision);

/// <summary>The graph reads and writes a draft recorder needs.</summary>
public interface IArtifactGraphStore
{
    Task<ArtifactGraphSnapshot> LoadSnapshotAsync(CancellationToken cancellationToken = default);

    Task SaveAsync(
        ArtifactGraph graph,
        string? expectedRevision,
        CancellationToken cancellationToken = default);
}

/// <summary>The stored graph changed after the caller loaded it.</summary>
public sealed class ArtifactGraphConflictException : IOException
{
    public ArtifactGraphConflictException(
        string projectId,
        string expectedRevision,
        string actualRevision)
        : base(
            $"Project '{projectId}' artifact graph changed since it was loaded "
            + $"(expected revision {expectedRevision}, found {actualRevision}).")
    {
        ProjectId = projectId;
        ExpectedRevision = expectedRevision;
        ActualRevision = actualRevision;
    }

    public string ProjectId { get; }

    public string ExpectedRevision { get; }

    public string ActualRevision { get; }
}

/// <summary>
/// Loads and saves one project's artifact lineage graph. Loading is read-only;
/// saving opens the project for writing so a v3 database migrates first and
/// checks the graph revision before replacing anything.
/// </summary>
public sealed class ArtifactGraphRepository : IArtifactGraphStore
{
    private readonly ProjectDatabase _database;

    public ArtifactGraphRepository(ProjectDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
    }

    /// <summary>Loads the graph and its revision without migrating or writing.</summary>
    /// <exception cref="InvalidDataException">
    /// The project is missing, not migrated to schema 4, or holds an invalid graph.
    /// </exception>
    public async Task<ArtifactGraphSnapshot> LoadSnapshotAsync(
        CancellationToken cancellationToken = default)
    {
        await using var connection = await _database
            .OpenAsync(create: false, readOnly: true, cancellationToken)
            .ConfigureAwait(false);
        var project = await _database
            .ReadProjectAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        var graph = await _database
            .ReadArtifactGraphAsync(connection, project.Id, cancellationToken)
            .ConfigureAwait(false);
        return new ArtifactGraphSnapshot(graph, graph.Revision());
    }

    /// <summary>Loads the graph without migrating, writing, or exposing its revision.</summary>
    public async Task<ArtifactGraph> LoadAsync(CancellationToken cancellationToken = default) =>
        (await LoadSnapshotAsync(cancellationToken).ConfigureAwait(false)).Graph;

    /// <summary>Replaces the stored graph unconditionally.</summary>
    public Task SaveAsync(
        ArtifactGraph graph,
        CancellationToken cancellationToken = default) =>
        SaveAsync(graph, expectedRevision: null, cancellationToken);

    /// <summary>
    /// Replaces the stored graph after checking that it still has
    /// <paramref name="expectedRevision"/>. A null revision keeps the unconditional
    /// replacement behavior.
    /// </summary>
    /// <exception cref="ArtifactGraphConflictException">
    /// The stored graph changed since <paramref name="expectedRevision"/> was read.
    /// </exception>
    public async Task SaveAsync(
        ArtifactGraph graph,
        string? expectedRevision,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(graph);

        await using var connection = await _database
            .OpenAsync(create: false, readOnly: false, cancellationToken)
            .ConfigureAwait(false);
        var project = await _database
            .ReadProjectAsync(connection, cancellationToken)
            .ConfigureAwait(false);

        if (!string.Equals(project.Id, graph.ProjectId, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Project database '{_database.DatabasePath}' contains project "
                + $"'{project.Id}', not '{graph.ProjectId}'.");
        }

        using var transaction = connection.BeginTransaction(deferred: false);
        if (expectedRevision is not null)
        {
            var actualRevision = await ReadCurrentRevisionAsync(
                    project.Id, cancellationToken)
                .ConfigureAwait(false);
            if (!string.Equals(expectedRevision, actualRevision, StringComparison.Ordinal))
            {
                throw new ArtifactGraphConflictException(
                    project.Id, expectedRevision, actualRevision);
            }
        }

        await _database
            .ReplaceArtifactGraphAsync(connection, graph, transaction, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<string> ReadCurrentRevisionAsync(
        string projectId,
        CancellationToken cancellationToken)
    {
        await using var connection = await _database
            .OpenAsync(create: false, readOnly: true, cancellationToken)
            .ConfigureAwait(false);
        var graph = await _database
            .ReadArtifactGraphAsync(connection, projectId, cancellationToken)
            .ConfigureAwait(false);
        return graph.Revision();
    }
}
