using StoryForge.Core.Artifacts;

namespace StoryForge.App.Storage.Projects;

/// <summary>
/// Loads and saves one project's artifact lineage graph. Loading is read-only;
/// saving opens the project for writing so a v3 database migrates first.
/// </summary>
public sealed class ArtifactGraphRepository
{
    private readonly ProjectDatabase _database;

    public ArtifactGraphRepository(ProjectDatabase database)
    {
        ArgumentNullException.ThrowIfNull(database);
        _database = database;
    }

    /// <summary>Loads the graph without migrating or writing.</summary>
    /// <exception cref="InvalidDataException">
    /// The project is missing, not migrated to schema 4, or holds an invalid graph.
    /// </exception>
    public async Task<ArtifactGraph> LoadAsync(CancellationToken cancellationToken = default)
    {
        await using var connection = await _database
            .OpenAsync(create: false, readOnly: true, cancellationToken)
            .ConfigureAwait(false);
        var project = await _database
            .ReadProjectAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        return await _database
            .ReadArtifactGraphAsync(connection, project.Id, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Replaces the stored graph, migrating the project schema if needed.</summary>
    /// <exception cref="InvalidDataException">
    /// The project database belongs to a different project, or the graph cannot be written.
    /// </exception>
    public async Task SaveAsync(
        ArtifactGraph graph,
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

        await _database
            .ReplaceArtifactGraphAsync(connection, graph, cancellationToken)
            .ConfigureAwait(false);
    }
}
