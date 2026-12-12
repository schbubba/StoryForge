using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Story;

namespace StoryForge.App.Storage.Projects;

/// <summary>Where project directories live.</summary>
public sealed record ProjectStoreOptions
{
    /// <summary>Default projects directory, relative to the working directory.</summary>
    public const string DefaultDirectory = "projects";

    /// <summary>Absolute or relative projects root; relative paths resolve from the process directory.</summary>
    public string Directory { get; init; } = DefaultDirectory;
}

/// <summary>A project and where its database lives.</summary>
public sealed record StoredProject(
    Project Project,
    string Directory,
    string DatabasePath,
    int SchemaVersion);

/// <summary>A project and its artifact graph, read through one database open.</summary>
public sealed record StoredProjectGraph(StoredProject Details, ArtifactGraph Graph);

/// <summary>
/// Creates and opens project directories. Creation is staged in a temporary
/// directory and renamed into place so a failure cannot leave a half-project.
/// </summary>
public sealed class SqliteProjectStore
{
    private readonly string _root;
    private readonly TimeProvider _clock;

    public SqliteProjectStore(ProjectStoreOptions options, TimeProvider clock)
    {
        ArgumentNullException.ThrowIfNull(options);
        ArgumentNullException.ThrowIfNull(clock);

        if (string.IsNullOrWhiteSpace(options.Directory))
        {
            throw new ArgumentException("A projects directory is required.", nameof(options));
        }

        _root = Path.GetFullPath(options.Directory);
        _clock = clock;
    }

    /// <summary>Absolute projects root.</summary>
    public string Directory => _root;

    /// <summary>Creates a project directory and initializes the current schema.</summary>
    public async Task<StoredProject> CreateAsync(
        string id,
        string title,
        CancellationToken cancellationToken = default)
    {
        var project = Project.Create(id, title, _clock.GetUtcNow());
        System.IO.Directory.CreateDirectory(_root);

        var target = ProjectPath(project.Id);
        if (System.IO.Directory.Exists(target) || File.Exists(target))
        {
            throw new InvalidDataException(
                $"Project '{project.Id}' already exists at '{target}'.");
        }

        var temporary = Path.Combine(_root, $".tmp-{Guid.NewGuid():N}");
        System.IO.Directory.CreateDirectory(temporary);
        try
        {
            var database = new ProjectDatabase(temporary);
            await using (var connection = await database
                .OpenAsync(create: true, readOnly: false, cancellationToken)
                .ConfigureAwait(false))
            {
                await database
                    .InsertProjectAsync(connection, project, cancellationToken)
                    .ConfigureAwait(false);
            }

            System.IO.Directory.Move(temporary, target);
            return new StoredProject(
                project,
                target,
                Path.Combine(target, ProjectDatabase.FileName),
                ProjectDatabase.CurrentSchemaVersion);
        }
        catch
        {
            TryDelete(temporary);
            throw;
        }
    }

    /// <summary>Opens an existing project, migrating it if this build supports the migration.</summary>
    public async Task<StoredProject> OpenAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        await OpenCoreAsync(id, readOnly: false, cancellationToken).ConfigureAwait(false);

    /// <summary>Opens an existing project without allowing schema or data writes.</summary>
    public async Task<StoredProject> OpenReadOnlyAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        await OpenCoreAsync(id, readOnly: true, cancellationToken).ConfigureAwait(false);

    /// <summary>
    /// Lists projects by reading each immediate project database. Directories
    /// without a project database and names that are not valid project ids (a
    /// stale <c>.tmp-</c> creation staging directory) are skipped; an unreadable
    /// database fails the listing so a damaged project is not silently hidden.
    /// </summary>
    public async Task<IReadOnlyList<StoredProject>> ListAsync(
        CancellationToken cancellationToken = default)
    {
        if (!System.IO.Directory.Exists(_root))
        {
            return Array.Empty<StoredProject>();
        }

        var projects = new List<StoredProject>();
        foreach (var directory in System.IO.Directory.EnumerateDirectories(_root))
        {
            if (!File.Exists(Path.Combine(directory, ProjectDatabase.FileName)))
            {
                continue;
            }

            var id = Path.GetFileName(directory);
            if (!IsProjectId(id))
            {
                // A creation interrupted before its rename leaves .tmp-<guid>
                // behind; that is not a project and must not fail the listing.
                continue;
            }

            projects.Add(await OpenReadOnlyAsync(id, cancellationToken).ConfigureAwait(false));
        }

        return projects
            .OrderBy(project => project.Project.Id, StringComparer.Ordinal)
            .ToArray();
    }

    private static bool IsProjectId(string id)
    {
        try
        {
            // ValidateId trims, so require the directory that passed to be the
            // exact id that will be opened.
            return string.Equals(Project.ValidateId(id), id, StringComparison.Ordinal);
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    /// <summary>Loads a project's artifact graph through one read-only open.</summary>
    public async Task<StoredProjectGraph> LoadArtifactGraphAsync(
        string id,
        CancellationToken cancellationToken = default)
    {
        var safeId = Project.ValidateId(id);
        var directory = ProjectPath(safeId);
        if (!System.IO.Directory.Exists(directory))
        {
            throw new InvalidDataException(
                $"Project '{safeId}' does not exist at '{directory}'.");
        }

        var database = new ProjectDatabase(directory);
        await using var connection = await database
            .OpenAsync(create: false, readOnly: true, cancellationToken)
            .ConfigureAwait(false);
        var project = await database
            .ReadProjectAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        var schemaVersion = await database
            .ReadSchemaVersionAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        var graph = await database
            .ReadArtifactGraphAsync(connection, project.Id, cancellationToken)
            .ConfigureAwait(false);

        return new StoredProjectGraph(
            new StoredProject(
                project,
                directory,
                database.DatabasePath,
                schemaVersion),
            graph);
    }

    /// <summary>Loads a project hierarchy without writing or migrating.</summary>
    public Task<ProjectHierarchy> LoadHierarchyAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        LoadHierarchyCoreAsync(id, readOnly: true, cancellationToken);

    /// <summary>Loads a hierarchy after opening the project for writing and migration.</summary>
    public Task<ProjectHierarchy> LoadHierarchyForWritingAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        LoadHierarchyCoreAsync(id, readOnly: false, cancellationToken);

    private async Task<ProjectHierarchy> LoadHierarchyCoreAsync(
        string id,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        var safeId = Project.ValidateId(id);
        var directory = ProjectPath(safeId);
        if (!System.IO.Directory.Exists(directory))
        {
            throw new InvalidDataException(
                $"Project '{safeId}' does not exist at '{directory}'.");
        }

        var database = new ProjectDatabase(directory);
        await using var connection = await database
            .OpenAsync(create: false, readOnly, cancellationToken)
            .ConfigureAwait(false);
        var project = await database
            .ReadProjectAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        return await database
            .ReadHierarchyAsync(connection, project, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Saves a project hierarchy, migrating the database if needed.</summary>
    public async Task SaveHierarchyAsync(
        string id,
        ProjectHierarchy hierarchy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(hierarchy);

        var safeId = Project.ValidateId(id);
        if (!string.Equals(hierarchy.Project.Id, safeId, StringComparison.Ordinal))
        {
            throw new ArgumentException(
                $"Hierarchy project id '{hierarchy.Project.Id}' does not match '{safeId}'.",
                nameof(hierarchy));
        }

        var directory = ProjectPath(safeId);
        if (!System.IO.Directory.Exists(directory))
        {
            throw new InvalidDataException(
                $"Project '{safeId}' does not exist at '{directory}'.");
        }

        var database = new ProjectDatabase(directory);
        await using var connection = await database
            .OpenAsync(create: false, readOnly: false, cancellationToken)
            .ConfigureAwait(false);
        var project = await database
            .ReadProjectAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(project.Id, safeId, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Project database '{database.DatabasePath}' contains project '{project.Id}'.");
        }

        await database
            .ReplaceHierarchyAsync(connection, hierarchy, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>
    /// Loads the project story bible without writing or migrating. A project
    /// behind the current schema must be opened for writing first.
    /// </summary>
    public Task<StoryBible> LoadStoryBibleAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        LoadStoryBibleCoreAsync(id, readOnly: true, cancellationToken);

    /// <summary>Loads the story bible after opening the project for writing and migration.</summary>
    public Task<StoryBible> LoadStoryBibleForWritingAsync(
        string id,
        CancellationToken cancellationToken = default) =>
        LoadStoryBibleCoreAsync(id, readOnly: false, cancellationToken);

    private async Task<StoryBible> LoadStoryBibleCoreAsync(
        string id,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        var safeId = Project.ValidateId(id);
        var directory = ProjectPath(safeId);
        if (!System.IO.Directory.Exists(directory))
        {
            throw new InvalidDataException(
                $"Project '{safeId}' does not exist at '{directory}'.");
        }

        var database = new ProjectDatabase(directory);
        await using var connection = await database
            .OpenAsync(create: false, readOnly, cancellationToken)
            .ConfigureAwait(false);
        var project = await database
            .ReadProjectAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(project.Id, safeId, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Project database '{database.DatabasePath}' contains project '{project.Id}'.");
        }

        return await database
            .ReadStoryBibleAsync(connection, cancellationToken)
            .ConfigureAwait(false);
    }

    /// <summary>Saves the story bible as a unit, migrating the database if needed.</summary>
    public async Task SaveStoryBibleAsync(
        string id,
        StoryBible bible,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(bible);

        var safeId = Project.ValidateId(id);
        var directory = ProjectPath(safeId);
        if (!System.IO.Directory.Exists(directory))
        {
            throw new InvalidDataException(
                $"Project '{safeId}' does not exist at '{directory}'.");
        }

        var database = new ProjectDatabase(directory);
        await using var connection = await database
            .OpenAsync(create: false, readOnly: false, cancellationToken)
            .ConfigureAwait(false);
        var project = await database
            .ReadProjectAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        if (!string.Equals(project.Id, safeId, StringComparison.Ordinal))
        {
            throw new InvalidDataException(
                $"Project database '{database.DatabasePath}' contains project '{project.Id}'.");
        }

        await database
            .ReplaceStoryBibleAsync(connection, bible, cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task<StoredProject> OpenCoreAsync(
        string id,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        var directory = ProjectPath(id);
        if (!System.IO.Directory.Exists(directory))
        {
            throw new InvalidDataException(
                $"Project '{id}' does not exist at '{directory}'.");
        }

        var database = new ProjectDatabase(directory);
        await using var connection = await database
            .OpenAsync(create: false, readOnly: readOnly, cancellationToken)
            .ConfigureAwait(false);
        var project = await database
            .ReadProjectAsync(connection, cancellationToken)
            .ConfigureAwait(false);
        var schemaVersion = await database
            .ReadSchemaVersionAsync(connection, cancellationToken)
            .ConfigureAwait(false);

        return new StoredProject(
            project,
            directory,
            database.DatabasePath,
            schemaVersion);
    }

    private string ProjectPath(string id)
    {
        var safe = Project.ValidateId(id);
        var path = Path.GetFullPath(Path.Combine(_root, safe));
        var prefix = _root.EndsWith(Path.DirectorySeparatorChar)
            ? _root
            : _root + Path.DirectorySeparatorChar;

        return path.StartsWith(prefix, StringComparison.OrdinalIgnoreCase)
            ? path
            : throw new ArgumentException(
                $"Project id '{id}' resolves outside the projects directory.",
                nameof(id));
    }

    private static void TryDelete(string directory)
    {
        try
        {
            if (System.IO.Directory.Exists(directory))
            {
                System.IO.Directory.Delete(directory, recursive: true);
            }
        }
        catch (Exception exception) when (
            exception is IOException or UnauthorizedAccessException)
        {
            // Best-effort cleanup; the original failure is more useful.
        }
    }
}
