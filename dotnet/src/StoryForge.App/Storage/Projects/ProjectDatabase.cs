using System.Globalization;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Story;

namespace StoryForge.App.Storage.Projects;

/// <summary>
/// One project's SQLite database. The database filename is fixed, and its
/// <c>PRAGMA user_version</c> is the authoritative schema version.
/// </summary>
public sealed partial class ProjectDatabase
{
    /// <summary>Schema version that introduced ordered hierarchy rows.</summary>
    private const int HierarchySchemaVersion = 3;

    /// <summary>Schema version that introduced the artifact graph.</summary>
    private const int ArtifactSchemaVersion = 4;

    /// <summary>Schema version that introduced the story bible.</summary>
    private const int StoryBibleSchemaVersion = 5;

    /// <summary>Schema version that introduced persistent locations.</summary>
    private const int LocationsSchemaVersion = 6;

    /// <summary>Schema version that introduced canon facts.</summary>
    private const int CanonSchemaVersion = 7;

    /// <summary>
    /// Schema version that recorded which episode a location change belongs to.
    /// </summary>
    private const int LocationProvenanceSchemaVersion = 8;

    /// <summary>The only schema version this build understands.</summary>
    public const int CurrentSchemaVersion = LocationProvenanceSchemaVersion;

    /// <summary>Fixed database filename inside a project directory.</summary>
    public const string FileName = "project.db";

    private const string CreateProjectsTableSql = """
        CREATE TABLE projects (
            id         TEXT PRIMARY KEY NOT NULL,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL
        ) STRICT;
        """;

    private const string CreateSeriesV2TableSql = """
        CREATE TABLE series (
            id         TEXT PRIMARY KEY NOT NULL,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL
        ) STRICT;
        """;

    private const string CreateSeasonsV2TableSql = """
        CREATE TABLE seasons (
            id         TEXT PRIMARY KEY NOT NULL,
            series_id  TEXT NOT NULL REFERENCES series(id) ON DELETE CASCADE,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL,
            UNIQUE (series_id, id)
        ) STRICT;
        """;

    private const string CreateEpisodesV2TableSql = """
        CREATE TABLE episodes (
            id         TEXT PRIMARY KEY NOT NULL,
            series_id  TEXT,
            season_id  TEXT,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL,
            FOREIGN KEY (series_id) REFERENCES series(id) ON DELETE CASCADE,
            FOREIGN KEY (series_id, season_id)
                REFERENCES seasons(series_id, id) ON DELETE CASCADE,
            CHECK (season_id IS NULL OR series_id IS NOT NULL)
        ) STRICT;
        """;

    private const string CreateSeriesV3TableSql = """
        CREATE TABLE series (
            id         TEXT PRIMARY KEY NOT NULL,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL,
            position   INTEGER NOT NULL CHECK (position >= 1),
            UNIQUE (position)
        ) STRICT;
        """;

    private const string CreateSeasonsV3TableSql = """
        CREATE TABLE seasons (
            id         TEXT PRIMARY KEY NOT NULL,
            series_id  TEXT NOT NULL REFERENCES series(id) ON DELETE CASCADE,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL,
            position   INTEGER NOT NULL CHECK (position >= 1),
            UNIQUE (series_id, id),
            UNIQUE (series_id, position)
        ) STRICT;
        """;

    private const string CreateEpisodesV3TableSql = """
        CREATE TABLE episodes (
            id         TEXT PRIMARY KEY NOT NULL,
            series_id  TEXT,
            season_id  TEXT,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL,
            position   INTEGER NOT NULL CHECK (position >= 1),
            FOREIGN KEY (series_id) REFERENCES series(id) ON DELETE CASCADE,
            FOREIGN KEY (series_id, season_id)
                REFERENCES seasons(series_id, id) ON DELETE CASCADE,
            CHECK (season_id IS NULL OR series_id IS NOT NULL)
        ) STRICT;
        """;

    private const string CreateSeriesV3TempTableSql = """
        CREATE TABLE series_v3 (
            id         TEXT PRIMARY KEY NOT NULL,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL,
            position   INTEGER NOT NULL CHECK (position >= 1),
            UNIQUE (position)
        ) STRICT;
        """;

    private const string CreateSeasonsV3TempTableSql = """
        CREATE TABLE seasons_v3 (
            id         TEXT PRIMARY KEY NOT NULL,
            series_id  TEXT NOT NULL REFERENCES series_v3(id) ON DELETE CASCADE,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL,
            position   INTEGER NOT NULL CHECK (position >= 1),
            UNIQUE (series_id, id),
            UNIQUE (series_id, position)
        ) STRICT;
        """;

    private const string CreateEpisodesV3TempTableSql = """
        CREATE TABLE episodes_v3 (
            id         TEXT PRIMARY KEY NOT NULL,
            series_id  TEXT,
            season_id  TEXT,
            title      TEXT NOT NULL,
            created_at TEXT NOT NULL,
            position   INTEGER NOT NULL CHECK (position >= 1),
            FOREIGN KEY (series_id) REFERENCES series_v3(id) ON DELETE CASCADE,
            FOREIGN KEY (series_id, season_id)
                REFERENCES seasons_v3(series_id, id) ON DELETE CASCADE,
            CHECK (season_id IS NULL OR series_id IS NOT NULL)
        ) STRICT;
        """;

    private const string CreateEpisodePositionIndexesSql = """
        CREATE UNIQUE INDEX episodes_project_position
            ON episodes(position)
            WHERE series_id IS NULL AND season_id IS NULL;
        CREATE UNIQUE INDEX episodes_series_position
            ON episodes(series_id, position)
            WHERE series_id IS NOT NULL AND season_id IS NULL;
        CREATE UNIQUE INDEX episodes_season_position
            ON episodes(season_id, position)
            WHERE season_id IS NOT NULL;
        """;

    private const string CreateArtifactNodesV4TableSql = """
        CREATE TABLE artifact_nodes (
            project_id    TEXT NOT NULL REFERENCES projects(id) ON DELETE CASCADE,
            artifact_id   TEXT NOT NULL,
            version       INTEGER NOT NULL CHECK (version >= 1),
            artifact_type TEXT NOT NULL,
            episode_id    TEXT,
            status        TEXT NOT NULL,
            record_id     TEXT,
            content_hash  TEXT,
            created_at    TEXT NOT NULL,
            PRIMARY KEY (project_id, artifact_id, version)
        ) STRICT;
        """;

    private const string CreateArtifactEdgesV4TableSql = """
        CREATE TABLE artifact_edges (
            project_id         TEXT NOT NULL,
            child_artifact_id  TEXT NOT NULL,
            child_version      INTEGER NOT NULL CHECK (child_version >= 1),
            parent_artifact_id TEXT NOT NULL,
            parent_version     INTEGER NOT NULL CHECK (parent_version >= 1),
            role               TEXT NOT NULL,
            PRIMARY KEY (
                project_id, child_artifact_id, child_version,
                parent_artifact_id, parent_version),
            FOREIGN KEY (project_id, child_artifact_id, child_version)
                REFERENCES artifact_nodes(project_id, artifact_id, version)
                ON DELETE CASCADE,
            FOREIGN KEY (project_id, parent_artifact_id, parent_version)
                REFERENCES artifact_nodes(project_id, artifact_id, version)
                ON DELETE CASCADE
        ) STRICT;
        """;

    private const string CreateArtifactIndexesSql = """
        CREATE INDEX artifact_nodes_episode
            ON artifact_nodes(project_id, episode_id)
            WHERE episode_id IS NOT NULL;
        CREATE INDEX artifact_edges_parent
            ON artifact_edges(project_id, parent_artifact_id, parent_version);
        """;

    private const string CreateStoryBibleMetaV5TableSql = """
        CREATE TABLE story_bible_meta (
            id             INTEGER PRIMARY KEY NOT NULL CHECK (id = 1),
            schema_version INTEGER NOT NULL CHECK (schema_version >= 1)
        ) STRICT;
        """;

    private const string CreateCharactersV5TableSql = """
        CREATE TABLE characters (
            id          TEXT PRIMARY KEY NOT NULL,
            name        TEXT NOT NULL COLLATE NOCASE UNIQUE,
            appearance  TEXT,
            voice       TEXT,
            personality TEXT,
            background  TEXT,
            motivations TEXT NOT NULL,
            knowledge   TEXT NOT NULL,
            created_at  TEXT NOT NULL,
            position    INTEGER NOT NULL CHECK (position >= 1),
            UNIQUE (position)
        ) STRICT;
        """;

    private const string CreateCharacterRelationshipsV5TableSql = """
        CREATE TABLE character_relationships (
            character_id        TEXT NOT NULL
                REFERENCES characters(id) ON DELETE CASCADE,
            position            INTEGER NOT NULL CHECK (position >= 1),
            target_character_id TEXT NOT NULL
                REFERENCES characters(id) ON DELETE CASCADE,
            kind                TEXT NOT NULL,
            description         TEXT,
            PRIMARY KEY (character_id, target_character_id, kind),
            UNIQUE (character_id, position),
            CHECK (character_id <> target_character_id)
        ) STRICT;
        """;

    private const string CreateCharacterStatesV5TableSql = """
        CREATE TABLE character_states (
            character_id        TEXT NOT NULL
                REFERENCES characters(id) ON DELETE CASCADE,
            position            INTEGER NOT NULL CHECK (position >= 1),
            episode_id          TEXT NOT NULL,
            scene_number        INTEGER,
            clothing            TEXT NOT NULL,
            injuries            TEXT NOT NULL,
            temporary_knowledge TEXT NOT NULL,
            UNIQUE (character_id, position),
            CHECK (scene_number IS NULL OR scene_number >= 1)
        ) STRICT;
        CREATE UNIQUE INDEX character_states_scope
            ON character_states(character_id, episode_id, COALESCE(scene_number, 0));
        """;

    private const string CreateLocationsV6TableSql = """
        CREATE TABLE locations (
            id            TEXT PRIMARY KEY NOT NULL,
            name          TEXT NOT NULL COLLATE NOCASE UNIQUE,
            description   TEXT,
            layout        TEXT,
            atmosphere    TEXT,
            props         TEXT NOT NULL,
            conditions    TEXT NOT NULL,
            character_ids TEXT NOT NULL,
            created_at    TEXT NOT NULL,
            position      INTEGER NOT NULL CHECK (position >= 1),
            UNIQUE (position)
        ) STRICT;
        """;

    private const string CreateLocationChangesV6TableSql = """
        CREATE TABLE location_changes (
            location_id TEXT NOT NULL
                REFERENCES locations(id) ON DELETE CASCADE,
            position    INTEGER NOT NULL CHECK (position >= 1),
            changed_at  TEXT NOT NULL,
            summary     TEXT NOT NULL,
            PRIMARY KEY (location_id, position)
        ) STRICT;
        """;

    private const string AddLocationChangeEpisodeSql =
        "ALTER TABLE location_changes ADD COLUMN episode_id TEXT;";

    private const string CreateCanonFactsV7TableSql = """
        CREATE TABLE canon_facts (
            id            TEXT PRIMARY KEY NOT NULL,
            statement     TEXT NOT NULL,
            subject       TEXT NOT NULL,
            source        TEXT NOT NULL,
            status        TEXT NOT NULL,
            supersedes_id TEXT,
            created_at    TEXT NOT NULL,
            decided_at    TEXT,
            decision_note TEXT,
            position      INTEGER NOT NULL CHECK (position >= 1),
            UNIQUE (position)
        ) STRICT;
        """;

    private readonly string _directory;

    public ProjectDatabase(string directory)
    {
        if (string.IsNullOrWhiteSpace(directory))
        {
            throw new ArgumentException("A project directory is required.", nameof(directory));
        }

        _directory = Path.GetFullPath(directory);
    }

    /// <summary>Absolute directory that owns this database.</summary>
    public string Directory => _directory;

    /// <summary>Absolute database path.</summary>
    public string DatabasePath => Path.Combine(_directory, FileName);

    /// <summary>
    /// Opens the database and verifies or creates the current schema. Read-only
    /// opens never migrate and never write; a read-only v1 open is limited to
    /// identity reads, a read-only v2 open derives positions in memory, a
    /// read-only v3 open has no artifact graph tables, a read-only v4 open has no
    /// story-bible tables, and a read-only v5 open has no location tables.
    /// </summary>
    public async Task<SqliteConnection> OpenAsync(
        bool create,
        bool readOnly,
        CancellationToken cancellationToken = default)
    {
        if (create && !readOnly)
        {
            System.IO.Directory.CreateDirectory(_directory);
        }

        var builder = new SqliteConnectionStringBuilder
        {
            DataSource = DatabasePath,
            // A project directory is moved into place and deleted as a unit; a
            // pooled handle would keep the database locked on Windows.
            Pooling = false,
            Mode = readOnly
                ? SqliteOpenMode.ReadOnly
                : create
                    ? SqliteOpenMode.ReadWriteCreate
                    : SqliteOpenMode.ReadWrite,
        };

        var connection = new SqliteConnection(builder.ToString());
        try
        {
            await connection.OpenAsync(cancellationToken).ConfigureAwait(false);
            await ApplyPragmasAsync(connection, readOnly, cancellationToken).ConfigureAwait(false);
            await EnsureSchemaAsync(connection, create, readOnly, cancellationToken).ConfigureAwait(false);
            return connection;
        }
        catch (SqliteException exception)
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw new InvalidDataException(
                $"Cannot open project database '{DatabasePath}': {exception.Message}",
                exception);
        }
        catch
        {
            await connection.DisposeAsync().ConfigureAwait(false);
            throw;
        }
    }

    /// <summary>Inserts the project row into an already-initialized database.</summary>
    public async Task InsertProjectAsync(
        SqliteConnection connection,
        Project project,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(project);

        await using var command = connection.CreateCommand();
        command.CommandText = """
            INSERT INTO projects (id, title, created_at)
            VALUES ($id, $title, $createdAt);
            """;
        command.Parameters.AddWithValue("$id", project.Id);
        command.Parameters.AddWithValue("$title", project.Title);
        command.Parameters.AddWithValue(
            "$createdAt",
            project.CreatedAt.ToString("O", CultureInfo.InvariantCulture));

        try
        {
            await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
        }
        catch (SqliteException exception) when (exception.SqliteErrorCode == 19)
        {
            throw new InvalidDataException(
                $"Project '{project.Id}' already exists in '{DatabasePath}'.",
                exception);
        }
    }

    /// <summary>Reads the one project row, or throws when the database is unusable.</summary>
    public async Task<Project> ReadProjectAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT id, title, created_at FROM projects LIMIT 2;";
        await using var reader = await command.ExecuteReaderAsync(cancellationToken).ConfigureAwait(false);

        if (!await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' contains no project row.");
        }

        var createdAtText = reader.GetString(2);
        if (!DateTimeOffset.TryParse(
            createdAtText,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var createdAt))
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has an invalid created_at value "
                + $"'{createdAtText}'.");
        }

        var project = Project.Create(
            reader.GetString(0),
            reader.GetString(1),
            createdAt);

        if (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' contains more than one project row.");
        }

        return project;
    }

    /// <summary>Reads the authoritative database schema version.</summary>
    public async Task<int> ReadSchemaVersionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        return await ReadUserVersionAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    /// <summary>Reads the full hierarchy from a v2 or v3 database.</summary>
    public async Task<ProjectHierarchy> ReadHierarchyAsync(
        SqliteConnection connection,
        Project project,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(project);

        var version = await ReadUserVersionAsync(connection, cancellationToken).ConfigureAwait(false);
        if (version < 2)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' uses schema {version}; open the project "
                + "to migrate before reading its hierarchy.");
        }

        var hasPositions = version >= 3;
        var series = new List<Series>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = hasPositions
                ? "SELECT id, title, created_at, position FROM series ORDER BY position, id;"
                : "SELECT id, title, created_at FROM series ORDER BY created_at, id;";
            await using var reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                series.Add(Series.Create(
                    reader.GetString(0),
                    reader.GetString(1),
                    ReadTimestamp(reader, 2),
                    hasPositions ? reader.GetInt32(3) : 0));
            }
        }

        var seasons = new List<Season>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = hasPositions
                ? """
                    SELECT id, series_id, title, created_at, position
                    FROM seasons
                    ORDER BY position, id;
                    """
                : """
                    SELECT id, series_id, title, created_at
                    FROM seasons
                    ORDER BY created_at, id;
                    """;
            await using var reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                seasons.Add(Season.Create(
                    reader.GetString(0),
                    reader.GetString(1),
                    reader.GetString(2),
                    ReadTimestamp(reader, 3),
                    hasPositions ? reader.GetInt32(4) : 0));
            }
        }

        var episodes = new List<Episode>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = hasPositions
                ? """
                    SELECT id, series_id, season_id, title, created_at, position
                    FROM episodes
                    ORDER BY position, id;
                    """
                : """
                    SELECT id, series_id, season_id, title, created_at
                    FROM episodes
                    ORDER BY created_at, id;
                    """;
            await using var reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                episodes.Add(Episode.Create(
                    reader.GetString(0),
                    reader.GetString(3),
                    reader.IsDBNull(1) ? null : reader.GetString(1),
                    reader.IsDBNull(2) ? null : reader.GetString(2),
                    ReadTimestamp(reader, 4),
                    hasPositions ? reader.GetInt32(5) : 0));
            }
        }

        try
        {
            return new ProjectHierarchy(project, series, seasons, episodes);
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' contains an invalid hierarchy: "
                + exception.Message,
                exception);
        }
    }

    /// <summary>
    /// Reads the artifact lineage graph for one project. A database older than
    /// schema 4 must be opened for writing to migrate first.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The schema is too old, or a stored node or edge is not a valid graph row.
    /// </exception>
    public async Task<ArtifactGraph> ReadArtifactGraphAsync(
        SqliteConnection connection,
        string projectId,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        var project = Project.ValidateId(projectId);

        var version = await ReadUserVersionAsync(connection, cancellationToken).ConfigureAwait(false);
        if (version < ArtifactSchemaVersion)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' uses schema {version}; open the project "
                + "to migrate before reading its artifact graph.");
        }

        var nodes = new List<ArtifactNode>();
        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT artifact_id, version, artifact_type, episode_id, status,
                       record_id, content_hash, created_at
                FROM artifact_nodes
                WHERE project_id = $projectId
                ORDER BY artifact_id, version;
                """;
            command.Parameters.AddWithValue("$projectId", project);
            await using var reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    nodes.Add(ArtifactNode.Create(
                        project,
                        new ArtifactRef(reader.GetString(0), reader.GetInt32(1)),
                        reader.GetString(2),
                        reader.GetString(4),
                        ReadTimestamp(reader, 7),
                        NullableString(reader, 3),
                        NullableString(reader, 5),
                        NullableString(reader, 6)));
                }
                catch (ArgumentException exception)
                {
                    throw new InvalidDataException(
                        $"Project database '{DatabasePath}' contains an invalid artifact node: "
                        + exception.Message,
                        exception);
                }
            }
        }

        var graph = new ArtifactGraph(project);
        try
        {
            foreach (var node in nodes)
            {
                graph.AddNode(node);
            }
        }
        catch (ArgumentException exception)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' contains an invalid artifact graph: "
                + exception.Message,
                exception);
        }

        await using (var command = connection.CreateCommand())
        {
            command.CommandText = """
                SELECT child_artifact_id, child_version,
                       parent_artifact_id, parent_version, role
                FROM artifact_edges
                WHERE project_id = $projectId
                ORDER BY child_artifact_id, child_version,
                         parent_artifact_id, parent_version;
                """;
            command.Parameters.AddWithValue("$projectId", project);
            await using var reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                try
                {
                    graph.AddEdge(ArtifactEdge.Create(
                        project,
                        new ArtifactRef(reader.GetString(0), reader.GetInt32(1)),
                        new ArtifactRef(reader.GetString(2), reader.GetInt32(3)),
                        reader.GetString(4)));
                }
                catch (ArgumentException exception)
                {
                    throw new InvalidDataException(
                        $"Project database '{DatabasePath}' contains an invalid artifact edge: "
                        + exception.Message,
                        exception);
                }
            }
        }

        return graph;
    }

    /// <summary>
    /// Reads the project story bible. A database older than the current schema
    /// must be opened for writing to migrate first.
    /// </summary>
    /// <exception cref="InvalidDataException">
    /// The schema is too old, the story-bible schema is unsupported, or a stored
    /// character is not valid.
    /// </exception>
    public async Task<StoryBible> ReadStoryBibleAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);

        var version = await ReadUserVersionAsync(connection, cancellationToken).ConfigureAwait(false);
        if (version < LocationProvenanceSchemaVersion)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' uses schema {version}; open the project "
                + "to migrate before reading its story bible.");
        }

        try
        {
            var bibleVersion = await ReadStoryBibleSchemaVersionAsync(connection, cancellationToken)
                .ConfigureAwait(false);
            if (bibleVersion != StoryBible.CurrentSchemaVersion)
            {
                throw new InvalidDataException(
                    $"Project database '{DatabasePath}' uses story-bible schema "
                    + $"{bibleVersion}, but this StoryForge build supports schema "
                    + $"{StoryBible.CurrentSchemaVersion}. Upgrade StoryForge.");
            }

            var relationships = new Dictionary<string, List<CharacterRelationship>>(
                StringComparer.Ordinal);
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT character_id, target_character_id, kind, description
                    FROM character_relationships
                    ORDER BY character_id, position;
                    """;
                await using var reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    Add(relationships, reader.GetString(0), CharacterRelationship.Create(
                        reader.GetString(1),
                        reader.GetString(2),
                        NullableString(reader, 3)));
                }
            }

            var states = new Dictionary<string, List<CharacterState>>(StringComparer.Ordinal);
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT character_id, episode_id, scene_number,
                           clothing, injuries, temporary_knowledge
                    FROM character_states
                    ORDER BY character_id, position;
                    """;
                await using var reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    Add(states, reader.GetString(0), CharacterState.Create(
                        reader.GetString(1),
                        reader.IsDBNull(2) ? null : reader.GetInt32(2),
                        ReadStringList(reader.GetString(3)),
                        ReadStringList(reader.GetString(4)),
                        ReadStringList(reader.GetString(5))));
                }
            }

            var characters = new List<Character>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT id, name, appearance, voice, personality, background,
                           motivations, knowledge, created_at
                    FROM characters
                    ORDER BY position;
                    """;
                await using var reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var id = reader.GetString(0);
                    characters.Add(Character.Create(
                        id,
                        reader.GetString(1),
                        ReadTimestamp(reader, 8),
                        NullableString(reader, 2),
                        NullableString(reader, 3),
                        NullableString(reader, 4),
                        NullableString(reader, 5),
                        ReadStringList(reader.GetString(6)),
                        ReadStringList(reader.GetString(7)),
                        relationships.GetValueOrDefault(id),
                        states.GetValueOrDefault(id)));
                }
            }

            var changes = new Dictionary<string, List<LocationChange>>(StringComparer.Ordinal);
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT location_id, changed_at, summary, episode_id
                    FROM location_changes
                    ORDER BY location_id, position;
                    """;
                await using var reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    Add(changes, reader.GetString(0), LocationChange.Create(
                        ReadTimestamp(reader, 1),
                        reader.GetString(2),
                        NullableString(reader, 3)));
                }
            }

            var locations = new List<Location>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT id, name, description, layout, atmosphere,
                           props, conditions, character_ids, created_at
                    FROM locations
                    ORDER BY position;
                    """;
                await using var reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var id = reader.GetString(0);
                    locations.Add(Location.Create(
                        id,
                        reader.GetString(1),
                        ReadTimestamp(reader, 8),
                        NullableString(reader, 2),
                        NullableString(reader, 3),
                        NullableString(reader, 4),
                        ReadStringList(reader.GetString(5)),
                        ReadStringList(reader.GetString(6)),
                        ReadStringList(reader.GetString(7)),
                        changes.GetValueOrDefault(id)));
                }
            }

            var facts = new List<CanonFact>();
            await using (var command = connection.CreateCommand())
            {
                command.CommandText = """
                    SELECT id, statement, subject, source, status,
                           supersedes_id, created_at, decided_at, decision_note
                    FROM canon_facts
                    ORDER BY position;
                    """;
                await using var reader = await command
                    .ExecuteReaderAsync(cancellationToken)
                    .ConfigureAwait(false);
                while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
                {
                    var status = ParseCanonStatus(reader.GetString(4));
                    var fact = CanonFact.Create(
                        reader.GetString(0),
                        reader.GetString(1),
                        reader.GetString(2),
                        reader.GetString(3),
                        ReadTimestamp(reader, 6),
                        NullableString(reader, 5));
                    if (status != CanonFactStatus.Proposed)
                    {
                        if (reader.IsDBNull(7))
                        {
                            throw new InvalidDataException(
                                $"Stored canon fact '{fact.Id}' has no decision time.");
                        }

                        fact = fact.Decide(
                            status,
                            ReadTimestamp(reader, 7),
                            NullableString(reader, 8));
                    }

                    facts.Add(fact);
                }
            }

            return StoryBible.Create(characters, locations, facts);
        }
        catch (InvalidDataException)
        {
            throw;
        }
        catch (Exception exception) when (exception is ArgumentException or JsonException)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' contains an invalid story bible: "
                + exception.Message,
                exception);
        }
    }

    /// <summary>
    /// Replaces the whole story bible in one transaction. Characters are written
    /// before relationships and states, so every reference points at a stored row,
    /// and every list keeps the position it was supplied with.
    /// </summary>
    /// <exception cref="InvalidDataException">The database has not been migrated to the current schema.</exception>
    public async Task ReplaceStoryBibleAsync(
        SqliteConnection connection,
        StoryBible bible,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(bible);

        var version = await ReadUserVersionAsync(connection, cancellationToken).ConfigureAwait(false);
        if (version < LocationProvenanceSchemaVersion)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' uses schema {version}; open the project "
                + "to migrate before writing its story bible.");
        }

        using var transaction = connection.BeginTransaction();
        await ExecuteAsync(
                connection, transaction, "DELETE FROM canon_facts;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection, transaction, "DELETE FROM location_changes;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection, transaction, "DELETE FROM locations;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection, transaction, "DELETE FROM character_states;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection, transaction, "DELETE FROM character_relationships;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection, transaction, "DELETE FROM characters;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                $"""
                INSERT INTO story_bible_meta (id, schema_version)
                VALUES (1, {StoryBible.CurrentSchemaVersion})
                ON CONFLICT(id) DO UPDATE
                SET schema_version = excluded.schema_version;
                """,
                cancellationToken)
            .ConfigureAwait(false);

        var characters = bible.Characters;
        for (var index = 0; index < characters.Count; index++)
        {
            await InsertCharacterAsync(
                    connection, transaction, characters[index], index + 1, cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (var character in characters)
        {
            for (var index = 0; index < character.Relationships.Count; index++)
            {
                await InsertCharacterRelationshipAsync(
                        connection,
                        transaction,
                        character.Id,
                        character.Relationships[index],
                        index + 1,
                        cancellationToken)
                    .ConfigureAwait(false);
            }

            for (var index = 0; index < character.States.Count; index++)
            {
                await InsertCharacterStateAsync(
                        connection,
                        transaction,
                        character.Id,
                        character.States[index],
                        index + 1,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        for (var index = 0; index < bible.Locations.Count; index++)
        {
            var location = bible.Locations[index];
            await InsertLocationAsync(
                    connection, transaction, location, index + 1, cancellationToken)
                .ConfigureAwait(false);
            for (var changeIndex = 0; changeIndex < location.Changes.Count; changeIndex++)
            {
                await InsertLocationChangeAsync(
                        connection,
                        transaction,
                        location.Id,
                        location.Changes[changeIndex],
                        changeIndex + 1,
                        cancellationToken)
                    .ConfigureAwait(false);
            }
        }

        for (var index = 0; index < bible.CanonFacts.Count; index++)
        {
            await InsertCanonFactAsync(
                    connection, transaction, bible.CanonFacts[index], index + 1, cancellationToken)
                .ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task<int> ReadStoryBibleSchemaVersionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "SELECT schema_version FROM story_bible_meta WHERE id = 1;";
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        if (value is null)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has no story-bible schema version.");
        }

        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static void Add<T>(Dictionary<string, List<T>> index, string key, T value)
    {
        if (!index.TryGetValue(key, out var list))
        {
            list = new List<T>();
            index[key] = list;
        }

        list.Add(value);
    }

    private static IReadOnlyList<string> ReadStringList(string json)
    {
        var values = JsonSerializer.Deserialize<string[]>(json);
        return values is not null
            ? Array.AsReadOnly(values)
            : throw new JsonException("A stored story-bible list is null.");
    }

    /// <summary>
    /// Replaces the whole artifact graph in one transaction. Nodes are written
    /// before edges, so every stored edge points at a stored node.
    /// </summary>
    /// <exception cref="InvalidDataException">The database has not been migrated to schema 4.</exception>
    public async Task ReplaceArtifactGraphAsync(
        SqliteConnection connection,
        ArtifactGraph graph,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(graph);

        var version = await ReadUserVersionAsync(connection, cancellationToken).ConfigureAwait(false);
        if (version < ArtifactSchemaVersion)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' uses schema {version}; open the project "
                + "to migrate before writing its artifact graph.");
        }

        using var transaction = connection.BeginTransaction();
        await ReplaceArtifactGraphAsync(connection, graph, transaction, cancellationToken)
            .ConfigureAwait(false);
        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    internal async Task ReplaceArtifactGraphAsync(
        SqliteConnection connection,
        ArtifactGraph graph,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(graph);
        ArgumentNullException.ThrowIfNull(transaction);

        await ExecuteAsync(connection, transaction, "DELETE FROM artifact_edges;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "DELETE FROM artifact_nodes;", cancellationToken)
            .ConfigureAwait(false);

        foreach (var node in graph.Nodes)
        {
            await InsertArtifactNodeAsync(connection, transaction, node, cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (var edge in graph.Edges)
        {
            await InsertArtifactEdgeAsync(connection, transaction, edge, cancellationToken)
                .ConfigureAwait(false);
        }
    }

    /// <summary>Replaces the hierarchy rows in one transaction.</summary>
    public async Task ReplaceHierarchyAsync(
        SqliteConnection connection,
        ProjectHierarchy hierarchy,
        CancellationToken cancellationToken = default)
    {
        ArgumentNullException.ThrowIfNull(connection);
        ArgumentNullException.ThrowIfNull(hierarchy);

        var version = await ReadUserVersionAsync(connection, cancellationToken).ConfigureAwait(false);
        if (version < HierarchySchemaVersion)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' uses schema {version}; open the project "
                + "to migrate before writing its hierarchy.");
        }

        using var transaction = connection.BeginTransaction();
        await ExecuteAsync(connection, transaction, "DELETE FROM episodes;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "DELETE FROM seasons;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "DELETE FROM series;", cancellationToken)
            .ConfigureAwait(false);

        foreach (var item in hierarchy.Series)
        {
            await InsertSeriesAsync(connection, transaction, item, cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (var item in hierarchy.Seasons)
        {
            await InsertSeasonAsync(connection, transaction, item, cancellationToken)
                .ConfigureAwait(false);
        }

        foreach (var item in hierarchy.Episodes)
        {
            await InsertEpisodeAsync(connection, transaction, item, cancellationToken)
                .ConfigureAwait(false);
        }

        await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
    }

    private DateTimeOffset ReadTimestamp(SqliteDataReader reader, int ordinal)
    {
        var text = reader.GetString(ordinal);
        if (!DateTimeOffset.TryParse(
            text,
            CultureInfo.InvariantCulture,
            DateTimeStyles.RoundtripKind,
            out var value))
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has an invalid timestamp '{text}'.");
        }

        return value;
    }

    private static string? NullableString(SqliteDataReader reader, int ordinal) =>
        reader.IsDBNull(ordinal) ? null : reader.GetString(ordinal);

    private static async Task InsertArtifactNodeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ArtifactNode node,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO artifact_nodes
                (project_id, artifact_id, version, artifact_type, episode_id,
                 status, record_id, content_hash, created_at)
            VALUES
                ($projectId, $artifactId, $version, $artifactType, $episodeId,
                 $status, $recordId, $contentHash, $createdAt);
            """;
        command.Parameters.AddWithValue("$projectId", node.ProjectId);
        command.Parameters.AddWithValue("$artifactId", node.Ref.ArtifactId);
        command.Parameters.AddWithValue("$version", node.Ref.Version);
        command.Parameters.AddWithValue("$artifactType", node.ArtifactType);
        command.Parameters.AddWithValue(
            "$episodeId", (object?)node.EpisodeId ?? DBNull.Value);
        command.Parameters.AddWithValue("$status", node.Status);
        command.Parameters.AddWithValue(
            "$recordId", (object?)node.RecordId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$contentHash", (object?)node.ContentHash ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$createdAt",
            node.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertArtifactEdgeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        ArtifactEdge edge,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO artifact_edges
                (project_id, child_artifact_id, child_version,
                 parent_artifact_id, parent_version, role)
            VALUES
                ($projectId, $childArtifactId, $childVersion,
                 $parentArtifactId, $parentVersion, $role);
            """;
        command.Parameters.AddWithValue("$projectId", edge.ProjectId);
        command.Parameters.AddWithValue("$childArtifactId", edge.Child.ArtifactId);
        command.Parameters.AddWithValue("$childVersion", edge.Child.Version);
        command.Parameters.AddWithValue("$parentArtifactId", edge.Parent.ArtifactId);
        command.Parameters.AddWithValue("$parentVersion", edge.Parent.Version);
        command.Parameters.AddWithValue("$role", edge.Role);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertSeriesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Series series,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO series (id, title, created_at, position)
            VALUES ($id, $title, $createdAt, $position);
            """;
        command.Parameters.AddWithValue("$id", series.Id);
        command.Parameters.AddWithValue("$title", series.Title);
        command.Parameters.AddWithValue(
            "$createdAt",
            series.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$position", series.Position);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertSeasonAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Season season,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO seasons (id, series_id, title, created_at, position)
            VALUES ($id, $seriesId, $title, $createdAt, $position);
            """;
        command.Parameters.AddWithValue("$id", season.Id);
        command.Parameters.AddWithValue("$seriesId", season.SeriesId);
        command.Parameters.AddWithValue("$title", season.Title);
        command.Parameters.AddWithValue(
            "$createdAt",
            season.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$position", season.Position);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertCharacterAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Character character,
        int position,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO characters
                (id, name, appearance, voice, personality, background,
                 motivations, knowledge, created_at, position)
            VALUES
                ($id, $name, $appearance, $voice, $personality, $background,
                 $motivations, $knowledge, $createdAt, $position);
            """;
        command.Parameters.AddWithValue("$id", character.Id);
        command.Parameters.AddWithValue("$name", character.Name);
        command.Parameters.AddWithValue(
            "$appearance", (object?)character.Appearance ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$voice", (object?)character.Voice ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$personality", (object?)character.Personality ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$background", (object?)character.Background ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$motivations", JsonSerializer.Serialize(character.Motivations));
        command.Parameters.AddWithValue(
            "$knowledge", JsonSerializer.Serialize(character.Knowledge));
        command.Parameters.AddWithValue(
            "$createdAt",
            character.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$position", position);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertCharacterRelationshipAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string characterId,
        CharacterRelationship relationship,
        int position,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO character_relationships
                (character_id, position, target_character_id, kind, description)
            VALUES
                ($characterId, $position, $targetCharacterId, $kind, $description);
            """;
        command.Parameters.AddWithValue("$characterId", characterId);
        command.Parameters.AddWithValue("$position", position);
        command.Parameters.AddWithValue(
            "$targetCharacterId", relationship.TargetCharacterId);
        command.Parameters.AddWithValue("$kind", relationship.Kind);
        command.Parameters.AddWithValue(
            "$description", (object?)relationship.Description ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertCharacterStateAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string characterId,
        CharacterState state,
        int position,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO character_states
                (character_id, position, episode_id, scene_number,
                 clothing, injuries, temporary_knowledge)
            VALUES
                ($characterId, $position, $episodeId, $sceneNumber,
                 $clothing, $injuries, $temporaryKnowledge);
            """;
        command.Parameters.AddWithValue("$characterId", characterId);
        command.Parameters.AddWithValue("$position", position);
        command.Parameters.AddWithValue("$episodeId", state.EpisodeId);
        command.Parameters.AddWithValue(
            "$sceneNumber", (object?)state.SceneNumber ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$clothing", JsonSerializer.Serialize(state.Clothing));
        command.Parameters.AddWithValue(
            "$injuries", JsonSerializer.Serialize(state.Injuries));
        command.Parameters.AddWithValue(
            "$temporaryKnowledge", JsonSerializer.Serialize(state.TemporaryKnowledge));
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertCanonFactAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CanonFact fact,
        int position,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO canon_facts
                (id, statement, subject, source, status, supersedes_id,
                 created_at, decided_at, decision_note, position)
            VALUES
                ($id, $statement, $subject, $source, $status, $supersedesId,
                 $createdAt, $decidedAt, $decisionNote, $position);
            """;
        command.Parameters.AddWithValue("$id", fact.Id);
        command.Parameters.AddWithValue("$statement", fact.Statement);
        command.Parameters.AddWithValue("$subject", fact.Subject);
        command.Parameters.AddWithValue("$source", fact.Source);
        command.Parameters.AddWithValue("$status", fact.Status.ToString());
        command.Parameters.AddWithValue(
            "$supersedesId", (object?)fact.SupersedesId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$createdAt", fact.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue(
            "$decidedAt",
            (object?)fact.DecidedAt?.ToString("O", CultureInfo.InvariantCulture) ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$decisionNote", (object?)fact.DecisionNote ?? DBNull.Value);
        command.Parameters.AddWithValue("$position", position);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertLocationAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Location location,
        int position,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO locations
                (id, name, description, layout, atmosphere,
                 props, conditions, character_ids, created_at, position)
            VALUES
                ($id, $name, $description, $layout, $atmosphere,
                 $props, $conditions, $characterIds, $createdAt, $position);
            """;
        command.Parameters.AddWithValue("$id", location.Id);
        command.Parameters.AddWithValue("$name", location.Name);
        command.Parameters.AddWithValue(
            "$description", (object?)location.Description ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$layout", (object?)location.Layout ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$atmosphere", (object?)location.Atmosphere ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$props", JsonSerializer.Serialize(location.Props));
        command.Parameters.AddWithValue(
            "$conditions", JsonSerializer.Serialize(location.Conditions));
        command.Parameters.AddWithValue(
            "$characterIds", JsonSerializer.Serialize(location.CharacterIds));
        command.Parameters.AddWithValue(
            "$createdAt",
            location.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$position", position);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertLocationChangeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        string locationId,
        LocationChange change,
        int position,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO location_changes
                (location_id, position, changed_at, summary, episode_id)
            VALUES ($locationId, $position, $changedAt, $summary, $episodeId);
            """;
        command.Parameters.AddWithValue("$locationId", locationId);
        command.Parameters.AddWithValue("$position", position);
        command.Parameters.AddWithValue(
            "$changedAt", change.ChangedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$summary", change.Summary);
        command.Parameters.AddWithValue(
            "$episodeId", (object?)change.EpisodeId ?? DBNull.Value);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private static async Task InsertEpisodeAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        Episode episode,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.Transaction = transaction;
        command.CommandText = """
            INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
            VALUES ($id, $seriesId, $seasonId, $title, $createdAt, $position);
            """;
        command.Parameters.AddWithValue("$id", episode.Id);
        command.Parameters.AddWithValue(
            "$seriesId", (object?)episode.SeriesId ?? DBNull.Value);
        command.Parameters.AddWithValue(
            "$seasonId", (object?)episode.SeasonId ?? DBNull.Value);
        command.Parameters.AddWithValue("$title", episode.Title);
        command.Parameters.AddWithValue(
            "$createdAt",
            episode.CreatedAt.ToString("O", CultureInfo.InvariantCulture));
        command.Parameters.AddWithValue("$position", episode.Position);
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }

    private async Task EnsureSchemaAsync(
        SqliteConnection connection,
        bool create,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        var version = await ReadUserVersionAsync(connection, cancellationToken).ConfigureAwait(false);

        if (version == 0)
        {
            if (!create)
            {
                throw new InvalidDataException(
                    $"'{DatabasePath}' is not an initialized StoryForge project database.");
            }

            using var transaction = connection.BeginTransaction();
            await ExecuteAsync(
                    connection,
                    transaction,
                    CreateProjectsTableSql,
                    cancellationToken)
                .ConfigureAwait(false);
            await CreateHierarchyV3TablesAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await CreateArtifactV4TablesAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await CreateStoryBibleV5TablesAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await CreateLocationV6TablesAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await CreateCanonV7TablesAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await MigrateV7ToV8Async(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await SetUserVersionAsync(connection, transaction, CurrentSchemaVersion, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            version = CurrentSchemaVersion;
        }

        if (version > CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' uses schema {version}, but this "
                + $"StoryForge build supports schema {CurrentSchemaVersion}. Upgrade StoryForge.");
        }

        if (version == 1)
        {
            await VerifyProjectsTableAsync(connection, cancellationToken).ConfigureAwait(false);
            if (readOnly)
            {
                return;
            }

            using var transaction = connection.BeginTransaction();
            await CreateHierarchyV2TablesAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await SetUserVersionAsync(connection, transaction, 2, cancellationToken)
                .ConfigureAwait(false);
            await MigrateV2ToV3Async(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            version = HierarchySchemaVersion;
        }

        if (version == 2)
        {
            await VerifyProjectsTableAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyHierarchyTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            if (readOnly)
            {
                return;
            }

            using var transaction = connection.BeginTransaction();
            await MigrateV2ToV3Async(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            version = HierarchySchemaVersion;
        }

        if (version == HierarchySchemaVersion)
        {
            await VerifyProjectsTableAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyHierarchyTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyPositionColumnsAsync(connection, cancellationToken).ConfigureAwait(false);
            if (readOnly)
            {
                return;
            }

            using var transaction = connection.BeginTransaction();
            await CreateArtifactV4TablesAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await SetUserVersionAsync(connection, transaction, ArtifactSchemaVersion, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            version = ArtifactSchemaVersion;
        }

        if (version == ArtifactSchemaVersion)
        {
            await VerifyProjectsTableAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyHierarchyTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyPositionColumnsAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyArtifactTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            if (readOnly)
            {
                return;
            }

            using var transaction = connection.BeginTransaction();
            await CreateStoryBibleV5TablesAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await SetUserVersionAsync(
                    connection, transaction, StoryBibleSchemaVersion, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            version = StoryBibleSchemaVersion;
        }

        if (version == StoryBibleSchemaVersion)
        {
            await VerifyProjectsTableAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyHierarchyTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyPositionColumnsAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyArtifactTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyStoryBibleTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            if (readOnly)
            {
                return;
            }

            using var transaction = connection.BeginTransaction();
            await CreateLocationV6TablesAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await SetUserVersionAsync(
                    connection, transaction, LocationsSchemaVersion, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            version = LocationsSchemaVersion;
        }

        if (version == LocationsSchemaVersion)
        {
            await VerifyProjectsTableAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyHierarchyTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyPositionColumnsAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyArtifactTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyStoryBibleTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyLocationTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            if (readOnly)
            {
                return;
            }

            using var transaction = connection.BeginTransaction();
            await CreateCanonV7TablesAsync(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await SetUserVersionAsync(connection, transaction, CanonSchemaVersion, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            version = CanonSchemaVersion;
        }

        if (version == CanonSchemaVersion)
        {
            await VerifyProjectsTableAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyHierarchyTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyPositionColumnsAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyArtifactTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyStoryBibleTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyLocationTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            await VerifyCanonTablesAsync(connection, cancellationToken).ConfigureAwait(false);
            if (readOnly)
            {
                return;
            }

            using var transaction = connection.BeginTransaction();
            await MigrateV7ToV8Async(connection, transaction, cancellationToken)
                .ConfigureAwait(false);
            await SetUserVersionAsync(
                    connection, transaction, LocationProvenanceSchemaVersion, cancellationToken)
                .ConfigureAwait(false);
            await transaction.CommitAsync(cancellationToken).ConfigureAwait(false);
            version = LocationProvenanceSchemaVersion;
        }

        if (version < CurrentSchemaVersion)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' uses schema {version}, which this "
                + "build cannot migrate. Restore a backup or use the matching StoryForge build.");
        }

        await VerifyProjectsTableAsync(connection, cancellationToken).ConfigureAwait(false);
        await VerifyHierarchyTablesAsync(connection, cancellationToken).ConfigureAwait(false);
        await VerifyPositionColumnsAsync(connection, cancellationToken).ConfigureAwait(false);
        await VerifyArtifactTablesAsync(connection, cancellationToken).ConfigureAwait(false);
        await VerifyStoryBibleTablesAsync(connection, cancellationToken).ConfigureAwait(false);
        await VerifyLocationTablesAsync(connection, cancellationToken).ConfigureAwait(false);
        await VerifyCanonTablesAsync(connection, cancellationToken).ConfigureAwait(false);
    }

    private static async Task CreateHierarchyV2TablesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction, CreateSeriesV2TableSql, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateSeasonsV2TableSql, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateEpisodesV2TableSql, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task CreateHierarchyV3TablesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, transaction, CreateSeriesV3TableSql, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateSeasonsV3TableSql, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, CreateEpisodesV3TableSql, cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                CreateEpisodePositionIndexesSql,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task CreateArtifactV4TablesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
                connection,
                transaction,
                CreateArtifactNodesV4TableSql,
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                CreateArtifactEdgesV4TableSql,
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                CreateArtifactIndexesSql,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task CreateStoryBibleV5TablesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
                connection,
                transaction,
                CreateStoryBibleMetaV5TableSql,
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                $"INSERT INTO story_bible_meta (id, schema_version) "
                + $"VALUES (1, {StoryBible.CurrentSchemaVersion});",
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                CreateCharactersV5TableSql,
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                CreateCharacterRelationshipsV5TableSql,
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                CreateCharacterStatesV5TableSql,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task CreateCanonV7TablesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
                connection,
                transaction,
                CreateCanonFactsV7TableSql,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static CanonFactStatus ParseCanonStatus(string value)
    {
        foreach (var status in Enum.GetValues<CanonFactStatus>())
        {
            if (string.Equals(status.ToString(), value, StringComparison.OrdinalIgnoreCase))
            {
                return status;
            }
        }

        throw new InvalidDataException($"Stored canon status '{value}' is not known.");
    }

    private static async Task MigrateV7ToV8Async(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
                connection,
                transaction,
                AddLocationChangeEpisodeSql,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task CreateLocationV6TablesAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
                connection,
                transaction,
                CreateLocationsV6TableSql,
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                CreateLocationChangesV6TableSql,
                cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task MigrateV2ToV3Async(
        SqliteConnection connection,
        SqliteTransaction transaction,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
                connection,
                transaction,
                CreateSeriesV3TempTableSql,
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                CreateSeasonsV3TempTableSql,
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                CreateEpisodesV3TempTableSql,
                cancellationToken)
            .ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, """
            INSERT INTO series_v3 (id, title, created_at, position)
            SELECT id, title, created_at,
                   ROW_NUMBER() OVER (ORDER BY created_at, id)
            FROM series;
            """, cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, """
            INSERT INTO seasons_v3 (id, series_id, title, created_at, position)
            SELECT id, series_id, title, created_at,
                   ROW_NUMBER() OVER (
                       PARTITION BY series_id
                       ORDER BY created_at, id)
            FROM seasons;
            """, cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, """
            INSERT INTO episodes_v3
                (id, series_id, season_id, title, created_at, position)
            SELECT id, series_id, season_id, title, created_at,
                   ROW_NUMBER() OVER (
                       PARTITION BY series_id, season_id
                       ORDER BY created_at, id)
            FROM episodes;
            """, cancellationToken).ConfigureAwait(false);

        await ExecuteAsync(connection, transaction, "DROP TABLE episodes;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "DROP TABLE seasons;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, transaction, "DROP TABLE series;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                "ALTER TABLE series_v3 RENAME TO series;",
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                "ALTER TABLE seasons_v3 RENAME TO seasons;",
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                "ALTER TABLE episodes_v3 RENAME TO episodes;",
                cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(
                connection,
                transaction,
                CreateEpisodePositionIndexesSql,
                cancellationToken)
            .ConfigureAwait(false);
        await SetUserVersionAsync(connection, transaction, HierarchySchemaVersion, cancellationToken)
            .ConfigureAwait(false);
    }

    private static async Task SetUserVersionAsync(
        SqliteConnection connection,
        SqliteTransaction transaction,
        int version,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(
                connection,
                transaction,
                $"PRAGMA user_version = {version};",
                cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task VerifyHierarchyTablesAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'table' AND name IN ('series', 'seasons', 'episodes');
            """;
        var count = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        if (count != 3)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has an incomplete hierarchy schema.");
        }
    }

    private async Task VerifyArtifactTablesAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'table' AND name IN ('artifact_nodes', 'artifact_edges');
            """;
        var count = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        if (count != 2)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has an incomplete artifact schema.");
        }
    }

    private async Task VerifyStoryBibleTablesAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'table' AND name IN (
                'story_bible_meta', 'characters',
                'character_relationships', 'character_states');
            """;
        var count = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        if (count != 4)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has an incomplete story-bible schema.");
        }
    }

    private async Task VerifyLocationTablesAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'table' AND name IN ('locations', 'location_changes');
            """;
        var count = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        if (count != 2)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has an incomplete location schema.");
        }
    }

    private async Task VerifyCanonTablesAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'table' AND name = 'canon_facts';
            """;
        var count = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        if (count != 1)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has an incomplete canon schema.");
        }
    }

    private async Task VerifyPositionColumnsAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        foreach (var table in new[] { "series", "seasons", "episodes" })
        {
            await using var command = connection.CreateCommand();
            command.CommandText = $"PRAGMA table_info({table});";
            await using var reader = await command
                .ExecuteReaderAsync(cancellationToken)
                .ConfigureAwait(false);
            var found = false;
            while (await reader.ReadAsync(cancellationToken).ConfigureAwait(false))
            {
                if (string.Equals(reader.GetString(1), "position", StringComparison.Ordinal))
                {
                    found = true;
                    break;
                }
            }

            if (!found)
            {
                throw new InvalidDataException(
                    $"Project database '{DatabasePath}' has no position column on '{table}'.");
            }
        }
    }

    private async Task ApplyPragmasAsync(
        SqliteConnection connection,
        bool readOnly,
        CancellationToken cancellationToken)
    {
        await ExecuteAsync(connection, null, "PRAGMA foreign_keys = ON;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, null, "PRAGMA busy_timeout = 5000;", cancellationToken)
            .ConfigureAwait(false);

        if (readOnly)
        {
            await ExecuteAsync(connection, null, "PRAGMA query_only = ON;", cancellationToken)
                .ConfigureAwait(false);
            return;
        }

        await ExecuteAsync(connection, null, "PRAGMA journal_mode = WAL;", cancellationToken)
            .ConfigureAwait(false);
        await ExecuteAsync(connection, null, "PRAGMA synchronous = FULL;", cancellationToken)
            .ConfigureAwait(false);
    }

    private async Task VerifyProjectsTableAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = """
            SELECT COUNT(*) FROM sqlite_master
            WHERE type = 'table' AND name = 'projects';
            """;
        var count = Convert.ToInt32(
            await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false),
            CultureInfo.InvariantCulture);

        if (count == 0)
        {
            throw new InvalidDataException(
                $"Project database '{DatabasePath}' has no projects table.");
        }
    }

    private static async Task<int> ReadUserVersionAsync(
        SqliteConnection connection,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        var value = await command.ExecuteScalarAsync(cancellationToken).ConfigureAwait(false);
        return Convert.ToInt32(value, CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(
        SqliteConnection connection,
        SqliteTransaction? transaction,
        string sql,
        CancellationToken cancellationToken)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        command.Transaction = transaction;
        await command.ExecuteNonQueryAsync(cancellationToken).ConfigureAwait(false);
    }
}
