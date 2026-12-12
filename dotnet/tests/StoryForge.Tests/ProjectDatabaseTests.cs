using Microsoft.Data.Sqlite;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectDatabaseTests
{
    [Fact]
    public async Task Creates_the_current_schema_and_stores_the_project_row()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await using (var connection = await database.OpenAsync(create: true, readOnly: false))
            {
                await database.InsertProjectAsync(connection, project);

                Assert.Equal(8, ProjectDatabase.CurrentSchemaVersion);
                Assert.Equal(ProjectDatabase.CurrentSchemaVersion, await UserVersionAsync(connection));
                Assert.Equal("wal", await ScalarAsync(connection, "PRAGMA journal_mode;"));
                Assert.Equal(
                    "3",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('series', 'seasons', 'episodes');"));
                Assert.Equal(
                    "3",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' "
                        + "AND name IN ('episodes_project_position', "
                        + "'episodes_series_position', 'episodes_season_position');"));
                Assert.Equal(
                    "2",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('artifact_nodes', 'artifact_edges');"));
                Assert.Equal(
                    "2",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' "
                        + "AND name IN ('artifact_nodes_episode', 'artifact_edges_parent');"));
                Assert.Equal(
                    "4",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('story_bible_meta', 'characters', "
                        + "'character_relationships', 'character_states');"));
                Assert.Equal(
                    "1",
                    await ScalarAsync(
                        connection,
                        "SELECT schema_version FROM story_bible_meta WHERE id = 1;"));
                Assert.Equal(
                    "2",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('locations', 'location_changes');"));
                Assert.Equal(
                    "1",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name = 'canon_facts';"));
            }

            await using (var connection = await database.OpenAsync(create: false, readOnly: false))
            {
                var stored = await database.ReadProjectAsync(connection);
                Assert.Equal("demo", stored.Id);
                Assert.Equal("Demo", stored.Title);
                Assert.Equal(SampleData.Now, stored.CreatedAt);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Migrates_schema_v1_to_v5_and_preserves_the_project()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV1DatabaseAsync(root, project);

            await using (var connection = await database.OpenAsync(create: false, readOnly: false))
            {
                Assert.Equal(
                    ProjectDatabase.CurrentSchemaVersion,
                    await UserVersionAsync(connection));
                Assert.Equal("demo", (await database.ReadProjectAsync(connection)).Id);
                Assert.Equal(
                    "3",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('series', 'seasons', 'episodes');"));
                Assert.Equal(
                    "2",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('artifact_nodes', 'artifact_edges');"));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rolls_back_a_failed_v1_migration()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await CreateV1DatabaseAsync(root, Project.Create("demo", "Demo", SampleData.Now));
            await using (var connection = new SqliteConnection(
                $"Data Source={database.DatabasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection, "CREATE TABLE series (id TEXT);");
            }

            await Assert.ThrowsAsync<InvalidDataException>(
                () => database.OpenAsync(create: false, readOnly: false));

            await using (var connection = new SqliteConnection(
                $"Data Source={database.DatabasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                Assert.Equal(1, await UserVersionAsync(connection));
                Assert.Equal(
                    "0",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('seasons', 'episodes');"));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task V1_read_only_open_reads_identity_but_not_hierarchy()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await CreateV1DatabaseAsync(root, Project.Create("demo", "Demo", SampleData.Now));

            await using (var connection = await database.OpenAsync(create: false, readOnly: true))
            {
                Assert.Equal(1, await UserVersionAsync(connection));
                var project = await database.ReadProjectAsync(connection);
                Assert.Equal("demo", project.Id);

                var exception = await Assert.ThrowsAsync<InvalidDataException>(
                    () => database.ReadHierarchyAsync(connection, project));
                Assert.Contains("open the project", exception.Message, StringComparison.Ordinal);
            }

            await using (var connection = new SqliteConnection(
                $"Data Source={database.DatabasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                Assert.Equal(1, await UserVersionAsync(connection));
                Assert.Equal(
                    "0",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('series', 'seasons', 'episodes');"));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reads_and_replaces_the_hierarchy()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(connection, project);

            var hierarchy = new ProjectHierarchy(
                project,
                new[] { Series.Create("s1", "Series One", SampleData.Now) },
                new[] { Season.Create("season-1", "s1", "Season One", SampleData.Now) },
                new[]
                {
                    Episode.Create("e-project", "Standalone", null, null, SampleData.Now),
                    Episode.Create("e-series", "Series episode", "s1", null, SampleData.Now),
                    Episode.Create(
                        "e-season", "Season episode", "s1", "season-1", SampleData.Now),
                });

            await database.ReplaceHierarchyAsync(connection, hierarchy);
            var loaded = await database.ReadHierarchyAsync(connection, project);

            Assert.Equal("s1", Assert.Single(loaded.Series).Id);
            Assert.Equal("season-1", Assert.Single(loaded.Seasons).Id);
            Assert.Equal(new[] { "e-project", "e-season", "e-series" },
                loaded.Episodes.Select(item => item.Id));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Round_trips_each_supported_hierarchy_shape()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(connection, project);

            var series = Series.Create("s1", "Series One", SampleData.Now);
            var season = Season.Create("season-1", "s1", "Season One", SampleData.Now);
            var projectEpisode = Episode.Create(
                "e-project", "Standalone", null, null, SampleData.Now);
            var seriesEpisode = Episode.Create(
                "e-series", "Series episode", "s1", null, SampleData.Now);
            var seasonEpisode = Episode.Create(
                "e-season", "Season episode", "s1", "season-1", SampleData.Now);

            var shapes = new[]
            {
                new ProjectHierarchy(project, [], [], []),
                new ProjectHierarchy(project, new[] { series }, [], new[] { seriesEpisode }),
                new ProjectHierarchy(
                    project, new[] { series }, new[] { season }, new[] { seasonEpisode }),
                new ProjectHierarchy(project, [], [], new[] { projectEpisode }),
            };

            foreach (var shape in shapes)
            {
                await database.ReplaceHierarchyAsync(connection, shape);
                var loaded = await database.ReadHierarchyAsync(connection, project);

                Assert.Equal(shape.Series.Count, loaded.Series.Count);
                Assert.Equal(shape.Seasons.Count, loaded.Seasons.Count);
                Assert.Equal(shape.Episodes.Count, loaded.Episodes.Count);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Migrates_schema_v2_to_v5_and_preserves_created_at_order()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV2DatabaseAsync(root, project);

            await using (var connection = await database.OpenAsync(create: false, readOnly: false))
            {
                Assert.Equal(
                    ProjectDatabase.CurrentSchemaVersion,
                    await UserVersionAsync(connection));
                var loaded = await database.ReadHierarchyAsync(connection, project);

                Assert.Equal(new[] { "s2", "s1" },
                    loaded.Series.Select(item => item.Id));
                Assert.Equal(new[] { 1, 2 },
                    loaded.Series.Select(item => item.Position));
                Assert.Equal(new[] { "season-early", "season-late", "season-s2" },
                    loaded.Seasons.Select(item => item.Id));
                Assert.Equal(new[] { "s1", "s1", "s2" },
                    loaded.Seasons.Select(item => item.SeriesId));
                Assert.Equal(new[] { 1, 2, 1 },
                    loaded.Seasons.Select(item => item.Position));
                Assert.Equal(
                    new[] { "project-early", "project-late" },
                    loaded.Episodes
                        .Where(item => item.SeriesId is null)
                        .Select(item => item.Id));
                Assert.Equal(
                    new[] { "s1-direct-early", "s1-direct-late" },
                    loaded.Episodes
                        .Where(item => item.SeasonId is null && item.SeriesId == "s1")
                        .Select(item => item.Id));
                Assert.Equal(
                    new[] { "s1-season-early", "s1-season-late" },
                    loaded.Episodes
                        .Where(item => item.SeasonId == "season-early")
                        .Select(item => item.Id));

                Assert.Equal(
                    "3",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'index' "
                        + "AND name IN ('episodes_project_position', "
                        + "'episodes_series_position', 'episodes_season_position');"));
                await Assert.ThrowsAsync<SqliteException>(
                    () => ExecuteAsync(connection, """
                        INSERT INTO series (id, title, created_at, position)
                        VALUES ('bad-position', 'Bad', '2026-12-06T09:30:00+00:00', 0);
                        """));

                await Assert.ThrowsAsync<SqliteException>(
                    () => ExecuteAsync(connection, """
                        INSERT INTO seasons (id, series_id, title, created_at, position)
                        VALUES ('missing-parent', 'missing', 'Bad', '2026-12-06T09:30:00+00:00', 9);
                        """));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Migrates_schema_v3_to_current_and_preserves_the_hierarchy()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV3DatabaseAsync(root, project);

            await using (var connection = await database.OpenAsync(create: false, readOnly: false))
            {
                Assert.Equal(
                    ProjectDatabase.CurrentSchemaVersion,
                    await UserVersionAsync(connection));
                Assert.Equal(
                    "2",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('artifact_nodes', 'artifact_edges');"));

                var loaded = await database.ReadHierarchyAsync(connection, project);
                Assert.Equal("s1", Assert.Single(loaded.Series).Id);
                Assert.Equal("season-1", Assert.Single(loaded.Seasons).Id);
                Assert.Equal(
                    new[] { "e-project", "e-season" },
                    loaded.Episodes.Select(item => item.Id));
                Assert.Equal(new[] { 1, 1 }, loaded.Episodes.Select(item => item.Position));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Migrates_schema_v4_to_current_and_creates_story_bible_tables()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV4DatabaseAsync(root, project);

            await using (var connection = await database.OpenAsync(create: false, readOnly: false))
            {
                Assert.Equal(
                    ProjectDatabase.CurrentSchemaVersion,
                    await UserVersionAsync(connection));
                Assert.Equal(
                    "7",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('story_bible_meta', 'characters', "
                        + "'character_relationships', 'character_states', "
                        + "'locations', 'location_changes', 'canon_facts');"));
                var bible = await database.ReadStoryBibleAsync(connection);
                Assert.Empty(bible.Characters);
                Assert.Empty(bible.Locations);
                Assert.Empty(bible.CanonFacts);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Migrates_schema_v5_to_current_and_creates_location_and_canon_tables()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV5DatabaseAsync(root, project);

            await using (var connection = await database.OpenAsync(create: false, readOnly: false))
            {
                Assert.Equal(
                    ProjectDatabase.CurrentSchemaVersion,
                    await UserVersionAsync(connection));
                Assert.Equal(
                    "2",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('locations', 'location_changes');"));
                Assert.Equal(
                    "1",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name = 'canon_facts';"));
                var bible = await database.ReadStoryBibleAsync(connection);
                Assert.Empty(bible.Locations);
                Assert.Empty(bible.CanonFacts);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Migrates_schema_v6_to_v7_and_creates_canon_tables()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV6DatabaseAsync(root, project);

            await using (var connection = await database.OpenAsync(create: false, readOnly: false))
            {
                Assert.Equal(
                    ProjectDatabase.CurrentSchemaVersion,
                    await UserVersionAsync(connection));
                Assert.Equal(
                    "1",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name = 'canon_facts';"));
                Assert.Empty((await database.ReadStoryBibleAsync(connection)).CanonFacts);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task V4_read_only_open_does_not_create_story_bible_tables()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV4DatabaseAsync(root, project);

            await using (var connection = await database.OpenAsync(create: false, readOnly: true))
            {
                Assert.Equal(4, await UserVersionAsync(connection));
                Assert.Equal(
                    "0",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('story_bible_meta', 'characters', "
                        + "'character_relationships', 'character_states');"));

                var exception = await Assert.ThrowsAsync<InvalidDataException>(
                    () => database.ReadStoryBibleAsync(connection));
                Assert.Contains("open the project", exception.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task V4_read_only_open_still_reads_the_artifact_graph()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV4DatabaseAsync(root, project);

            await using (var connection = await database.OpenAsync(create: false, readOnly: true))
            {
                Assert.Equal(4, await UserVersionAsync(connection));
                var graph = await database.ReadArtifactGraphAsync(connection, "demo");
                Assert.Equal("demo", graph.ProjectId);
                Assert.Empty(graph.Nodes);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task V3_read_only_open_does_not_create_artifact_tables()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV3DatabaseAsync(root, project);

            await using (var connection = await database.OpenAsync(create: false, readOnly: true))
            {
                Assert.Equal(3, await UserVersionAsync(connection));
                Assert.Equal(
                    "0",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name IN ('artifact_nodes', 'artifact_edges');"));

                Assert.Equal("s1", Assert.Single(
                    (await database.ReadHierarchyAsync(connection, project)).Series).Id);

                var exception = await Assert.ThrowsAsync<InvalidDataException>(
                    () => database.ReadArtifactGraphAsync(connection, "demo"));
                Assert.Contains("open the project", exception.Message, StringComparison.Ordinal);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reads_an_empty_artifact_graph_for_a_new_project()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(connection, project);

            var graph = await database.ReadArtifactGraphAsync(connection, "demo");

            Assert.Equal("demo", graph.ProjectId);
            Assert.Empty(graph.Nodes);
            Assert.Empty(graph.Edges);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Enforces_artifact_foreign_keys()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(
                connection, Project.Create("demo", "Demo", SampleData.Now));
            await ExecuteAsync(connection, """
                INSERT INTO artifact_nodes
                    (project_id, artifact_id, version, artifact_type, episode_id,
                     status, record_id, content_hash, created_at)
                VALUES
                    ('demo', 'brief', 1, 'brief', NULL, 'draft', NULL, NULL,
                     '2026-12-06T09:30:00+00:00');
                """);

            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO artifact_edges
                        (project_id, child_artifact_id, child_version,
                         parent_artifact_id, parent_version, role)
                    VALUES
                        ('demo', 'brief', 1, 'missing', 1, 'primary');
                    """));
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO artifact_nodes
                        (project_id, artifact_id, version, artifact_type, episode_id,
                         status, record_id, content_hash, created_at)
                    VALUES
                        ('missing', 'brief', 1, 'brief', NULL, 'draft', NULL, NULL,
                         '2026-12-06T09:30:00+00:00');
                    """));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task V2_read_only_open_derives_positions_without_migrating()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV2DatabaseAsync(root, project);

            await using (var connection = await database.OpenAsync(create: false, readOnly: true))
            {
                Assert.Equal(2, await UserVersionAsync(connection));
                var loaded = await database.ReadHierarchyAsync(connection, project);
                Assert.Equal(new[] { "s2", "s1" },
                    loaded.Series.Select(item => item.Id));
                Assert.Equal(new[] { 1, 2 },
                    loaded.Series.Select(item => item.Position));
                Assert.Equal(new[] { "season-early", "season-late", "season-s2" },
                    loaded.Seasons.Select(item => item.Id));
                Assert.Equal(new[] { 1, 2, 1 },
                    loaded.Seasons.Select(item => item.Position));
                Assert.Equal(
                    new[] { "project-early", "project-late" },
                    loaded.Episodes
                        .Where(item => item.SeriesId is null)
                        .Select(item => item.Id));
                Assert.Equal(
                    new[] { "s1-direct-early", "s1-direct-late" },
                    loaded.Episodes
                        .Where(item => item.SeasonId is null && item.SeriesId == "s1")
                        .Select(item => item.Id));
                Assert.Equal(
                    new[] { "s1-season-early", "s1-season-late" },
                    loaded.Episodes
                        .Where(item => item.SeasonId == "season-early")
                        .Select(item => item.Id));
            }

            await using (var connection = new SqliteConnection(
                $"Data Source={database.DatabasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                Assert.Equal(2, await UserVersionAsync(connection));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rolls_back_a_failed_v2_migration()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            var project = Project.Create("demo", "Demo", SampleData.Now);
            await CreateV2DatabaseAsync(root, project);
            await using (var connection = new SqliteConnection(
                $"Data Source={database.DatabasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection, "CREATE TABLE series_v3 (id TEXT);");
            }

            await Assert.ThrowsAsync<InvalidDataException>(
                () => database.OpenAsync(create: false, readOnly: false));

            await using (var connection = new SqliteConnection(
                $"Data Source={database.DatabasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                Assert.Equal(2, await UserVersionAsync(connection));
                Assert.Equal(
                    "1",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM sqlite_master WHERE type = 'table' "
                        + "AND name = 'series_v3';"));
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Enforces_position_uniqueness_and_positive_positions()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(
                connection, Project.Create("demo", "Demo", SampleData.Now));

            await ExecuteAsync(connection, """
                INSERT INTO series (id, title, created_at, position)
                VALUES ('s1', 'Series One', '2026-12-06T09:30:00+00:00', 1);
                """);
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO series (id, title, created_at, position)
                    VALUES ('s2', 'Series Two', '2026-12-06T09:31:00+00:00', 1);
                    """));
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO series (id, title, created_at, position)
                    VALUES ('s2', 'Series Two', '2026-12-06T09:31:00+00:00', 0);
                    """));

            await ExecuteAsync(connection, """
                INSERT INTO seasons (id, series_id, title, created_at, position)
                VALUES ('season-1', 's1', 'Season One', '2026-12-06T09:30:00+00:00', 1);
                """);
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO seasons (id, series_id, title, created_at, position)
                    VALUES ('season-2', 's1', 'Season Two', '2026-12-06T09:31:00+00:00', 1);
                    """));
            await ExecuteAsync(connection, """
                INSERT INTO series (id, title, created_at, position)
                VALUES ('s2', 'Series Two', '2026-12-06T09:32:00+00:00', 2);
                INSERT INTO seasons (id, series_id, title, created_at, position)
                VALUES ('season-2', 's2', 'Season Two', '2026-12-06T09:32:00+00:00', 1);
                """);

            await ExecuteAsync(connection, """
                INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                VALUES ('episode-project', NULL, NULL, 'Project', '2026-12-06T09:30:00+00:00', 1);
                """);
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                    VALUES ('episode-project-2', NULL, NULL, 'Project 2', '2026-12-06T09:31:00+00:00', 1);
                    """));
            await ExecuteAsync(connection, """
                INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                VALUES ('episode-series', 's1', NULL, 'Series', '2026-12-06T09:30:00+00:00', 1);
                """);
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                    VALUES ('episode-series-2', 's1', NULL, 'Series 2', '2026-12-06T09:31:00+00:00', 1);
                    """));
            await ExecuteAsync(connection, """
                INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                VALUES ('episode-series-3', 's2', NULL, 'Series 3', '2026-12-06T09:32:00+00:00', 1);
                """);
            await ExecuteAsync(connection, """
                INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                VALUES ('episode-season', 's1', 'season-1', 'Season', '2026-12-06T09:30:00+00:00', 1);
                """);
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                    VALUES ('episode-season-2', 's1', 'season-1', 'Season 2', '2026-12-06T09:31:00+00:00', 1);
                    """));
            await ExecuteAsync(connection, """
                INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                VALUES ('episode-season-3', 's2', 'season-2', 'Season 3', '2026-12-06T09:32:00+00:00', 1);
                """);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Enforces_hierarchy_foreign_keys_and_the_season_series_check()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(
                connection, Project.Create("demo", "Demo", SampleData.Now));
            await ExecuteAsync(connection, """
                INSERT INTO series (id, title, created_at, position) VALUES
                    ('s1', 'Series One', '2026-12-06T09:30:00+00:00', 1),
                    ('s2', 'Series Two', '2026-12-06T09:30:00+00:00', 2);
                INSERT INTO seasons (id, series_id, title, created_at, position) VALUES
                    ('season-1', 's1', 'Season One', '2026-12-06T09:30:00+00:00', 1);
                """);

            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                    VALUES ('bad-check', NULL, 'season-1', 'Bad', '2026-12-06T09:30:00+00:00', 1);
                    """));
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                    VALUES ('bad-parent', 's2', 'season-1', 'Bad', '2026-12-06T09:30:00+00:00', 1);
                    """));
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO episodes (id, series_id, season_id, title, created_at, position)
                    VALUES ('missing-series', 'missing', NULL, 'Bad', '2026-12-06T09:30:00+00:00', 1);
                    """));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Enforces_story_bible_uniqueness_and_shape_constraints()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(
                connection, Project.Create("demo", "Demo", SampleData.Now));
            await ExecuteAsync(connection, """
                INSERT INTO characters
                    (id, name, motivations, knowledge, created_at, position)
                VALUES
                    ('mara', 'Mara Vance', '[]', '[]',
                     '2026-12-06T09:30:00+00:00', 1);
                """);

            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO characters
                        (id, name, motivations, knowledge, created_at, position)
                    VALUES
                        ('other', 'mara vance', '[]', '[]',
                         '2026-12-06T09:31:00+00:00', 2);
                    """));
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO characters
                        (id, name, motivations, knowledge, created_at, position)
                    VALUES
                        ('mara', 'Another Mara', '[]', '[]',
                         '2026-12-06T09:31:00+00:00', 2);
                    """));
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO characters
                        (id, name, motivations, knowledge, created_at, position)
                    VALUES
                        ('second', 'Second Mara', '[]', '[]',
                         '2026-12-06T09:31:00+00:00', 1);
                    """));
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO character_relationships
                        (character_id, position, target_character_id, kind, description)
                    VALUES
                        ('mara', 1, 'mara', 'self', NULL);
                    """));
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO character_relationships
                        (character_id, position, target_character_id, kind, description)
                    VALUES
                        ('mara', 1, 'missing', 'sister', NULL);
                    """));
            await Assert.ThrowsAsync<SqliteException>(
                () => ExecuteAsync(connection, """
                    INSERT INTO character_states
                        (character_id, position, episode_id, scene_number,
                         clothing, injuries, temporary_knowledge)
                    VALUES
                        ('mara', 1, 'episode-1', 0, '[]', '[]', '[]');
                    """));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_invalid_created_at_with_a_data_error()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(
                connection, Project.Create("demo", "Demo", SampleData.Now));
            await ExecuteAsync(
                connection,
                "UPDATE projects SET created_at = 'not-a-date' WHERE id = 'demo';");

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => database.ReadProjectAsync(connection));

            Assert.Contains("invalid created_at", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Applies_foreign_keys_and_a_busy_timeout()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);

            Assert.Equal("1", await ScalarAsync(connection, "PRAGMA foreign_keys;"));
            Assert.Equal("5000", await ScalarAsync(connection, "PRAGMA busy_timeout;"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_database_with_a_newer_schema()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var database = new ProjectDatabase(root);
            await using (var connection = await database.OpenAsync(create: true, readOnly: false))
            {
                await ExecuteAsync(connection, "PRAGMA user_version = 99;");
            }

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => database.OpenAsync(create: false, readOnly: false));

            Assert.Contains("schema 99", exception.Message, StringComparison.Ordinal);
            Assert.Contains("Upgrade StoryForge", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_uninitialized_database_on_open()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var database = new ProjectDatabase(root);
            await using (var connection = new SqliteConnection($"Data Source={database.DatabasePath};Pooling=False"))
            {
                await connection.OpenAsync();
            }

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => database.OpenAsync(create: false, readOnly: false));

            Assert.Contains("not an initialized", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_database_without_a_projects_table()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var database = new ProjectDatabase(root);
            await using (var connection = new SqliteConnection($"Data Source={database.DatabasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                await ExecuteAsync(connection, "CREATE TABLE other (id TEXT); PRAGMA user_version = 1;");
            }

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => database.OpenAsync(create: false, readOnly: false));

            Assert.Contains("no projects table", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Read_only_open_does_not_create_a_missing_database()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            var database = new ProjectDatabase(root);

            await Assert.ThrowsAsync<InvalidDataException>(
                () => database.OpenAsync(create: false, readOnly: true));

            Assert.False(File.Exists(database.DatabasePath));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_more_than_one_project_row()
    {
        var root = NewRoot();
        try
        {
            var database = new ProjectDatabase(root);
            await using var connection = await database.OpenAsync(create: true, readOnly: false);
            await database.InsertProjectAsync(
                connection, Project.Create("one", "One", SampleData.Now));
            await ExecuteAsync(
                connection,
                "INSERT INTO projects (id, title, created_at) "
                + "VALUES ('two', 'Two', '2026-12-06T09:30:00+00:00');");

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => database.ReadProjectAsync(connection));

            Assert.Contains("more than one", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static async Task CreateV4DatabaseAsync(string root, Project project)
    {
        var database = new ProjectDatabase(root);
        await using var connection = await database.OpenAsync(create: true, readOnly: false);
        await database.InsertProjectAsync(connection, project);
        await ExecuteAsync(connection, """
            DROP TABLE canon_facts;
            DROP TABLE location_changes;
            DROP TABLE locations;
            DROP TABLE character_states;
            DROP TABLE character_relationships;
            DROP TABLE characters;
            DROP TABLE story_bible_meta;
            PRAGMA user_version = 4;
            """);
    }

    private static async Task CreateV5DatabaseAsync(string root, Project project)
    {
        var database = new ProjectDatabase(root);
        await using var connection = await database.OpenAsync(create: true, readOnly: false);
        await database.InsertProjectAsync(connection, project);
        await ExecuteAsync(connection, """
            DROP TABLE canon_facts;
            DROP TABLE location_changes;
            DROP TABLE locations;
            PRAGMA user_version = 5;
            """);
    }

    [Fact]
    public async Task Migrates_schema_v7_to_v8_and_keeps_legacy_location_history()
    {
        var root = NewRoot();
        try
        {
            var store = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));
            await store.CreateAsync("demo", "Demo");
            await store.SaveStoryBibleAsync(
                "demo",
                StoryBible.Create(
                    Array.Empty<Character>(),
                    new[]
                    {
                        Location.Create(
                            "mill",
                            "The Mill",
                            SampleData.Now,
                            changes: new[]
                            {
                                LocationChange.Create(
                                    SampleData.Now, "The east window was broken"),
                            }),
                    },
                    Array.Empty<CanonFact>()));
            var database = new ProjectDatabase(Path.Combine(root, "demo"));

            await using (var connection = await database.OpenAsync(create: false, readOnly: false))
            {
                await ExecuteAsync(connection, """
                    ALTER TABLE location_changes DROP COLUMN episode_id;
                    PRAGMA user_version = 7;
                    """);
            }

            await using (var connection = await database.OpenAsync(create: false, readOnly: false))
            {
                Assert.Equal(
                    ProjectDatabase.CurrentSchemaVersion,
                    await UserVersionAsync(connection));
                Assert.Equal(
                    "1",
                    await ScalarAsync(
                        connection,
                        "SELECT COUNT(*) FROM pragma_table_info('location_changes') "
                        + "WHERE name = 'episode_id';"));
                var bible = await database.ReadStoryBibleAsync(connection);
                var change = bible.Locations.Single().Changes.Single();
                Assert.Null(change.EpisodeId);
                Assert.Equal("The east window was broken", change.Summary);
            }
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static async Task CreateV6DatabaseAsync(string root, Project project)
    {
        var database = new ProjectDatabase(root);
        await using var connection = await database.OpenAsync(create: true, readOnly: false);
        await database.InsertProjectAsync(connection, project);
        await ExecuteAsync(connection, """
            DROP TABLE canon_facts;
            ALTER TABLE location_changes DROP COLUMN episode_id;
            PRAGMA user_version = 6;
            """);
    }

    private static async Task CreateV1DatabaseAsync(string root, Project project)
    {
        Directory.CreateDirectory(root);
        var database = new ProjectDatabase(root);
        await using var connection = new SqliteConnection(
            $"Data Source={database.DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"""
            CREATE TABLE projects (
                id         TEXT PRIMARY KEY NOT NULL,
                title      TEXT NOT NULL,
                created_at TEXT NOT NULL
            ) STRICT;
            INSERT INTO projects (id, title, created_at)
            VALUES ('{project.Id}', '{project.Title}', '{project.CreatedAt:O}');
            PRAGMA user_version = 1;
            """);
    }

    private static async Task CreateV3DatabaseAsync(string root, Project project)
    {
        Directory.CreateDirectory(root);
        var database = new ProjectDatabase(root);
        await using var connection = new SqliteConnection(
            $"Data Source={database.DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"""
            CREATE TABLE projects (
                id         TEXT PRIMARY KEY NOT NULL,
                title      TEXT NOT NULL,
                created_at TEXT NOT NULL
            ) STRICT;
            CREATE TABLE series (
                id         TEXT PRIMARY KEY NOT NULL,
                title      TEXT NOT NULL,
                created_at TEXT NOT NULL,
                position   INTEGER NOT NULL CHECK (position >= 1),
                UNIQUE (position)
            ) STRICT;
            CREATE TABLE seasons (
                id         TEXT PRIMARY KEY NOT NULL,
                series_id  TEXT NOT NULL REFERENCES series(id) ON DELETE CASCADE,
                title      TEXT NOT NULL,
                created_at TEXT NOT NULL,
                position   INTEGER NOT NULL CHECK (position >= 1),
                UNIQUE (series_id, id),
                UNIQUE (series_id, position)
            ) STRICT;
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
            CREATE UNIQUE INDEX episodes_project_position
                ON episodes(position)
                WHERE series_id IS NULL AND season_id IS NULL;
            CREATE UNIQUE INDEX episodes_series_position
                ON episodes(series_id, position)
                WHERE series_id IS NOT NULL AND season_id IS NULL;
            CREATE UNIQUE INDEX episodes_season_position
                ON episodes(season_id, position)
                WHERE season_id IS NOT NULL;
            INSERT INTO projects (id, title, created_at)
            VALUES ('{project.Id}', '{project.Title}', '{project.CreatedAt:O}');
            INSERT INTO series (id, title, created_at, position)
            VALUES ('s1', 'Series One', '2026-12-06T09:00:00+00:00', 1);
            INSERT INTO seasons (id, series_id, title, created_at, position)
            VALUES ('season-1', 's1', 'Season One', '2026-12-06T09:00:00+00:00', 1);
            INSERT INTO episodes
                (id, series_id, season_id, title, created_at, position) VALUES
                ('e-project', NULL, NULL, 'Project',
                 '2026-12-06T09:00:00+00:00', 1),
                ('e-season', 's1', 'season-1', 'Season',
                 '2026-12-06T09:00:00+00:00', 1);
            PRAGMA user_version = 3;
            """);
    }

    private static async Task CreateV2DatabaseAsync(string root, Project project)
    {
        Directory.CreateDirectory(root);
        var database = new ProjectDatabase(root);
        await using var connection = new SqliteConnection(
            $"Data Source={database.DatabasePath};Pooling=False");
        await connection.OpenAsync();
        await ExecuteAsync(connection, $"""
            CREATE TABLE projects (
                id         TEXT PRIMARY KEY NOT NULL,
                title      TEXT NOT NULL,
                created_at TEXT NOT NULL
            ) STRICT;
            CREATE TABLE series (
                id         TEXT PRIMARY KEY NOT NULL,
                title      TEXT NOT NULL,
                created_at TEXT NOT NULL
            ) STRICT;
            CREATE TABLE seasons (
                id         TEXT PRIMARY KEY NOT NULL,
                series_id  TEXT NOT NULL REFERENCES series(id) ON DELETE CASCADE,
                title      TEXT NOT NULL,
                created_at TEXT NOT NULL,
                UNIQUE (series_id, id)
            ) STRICT;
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
            INSERT INTO projects (id, title, created_at)
            VALUES ('{project.Id}', '{project.Title}', '{project.CreatedAt:O}');
            INSERT INTO series (id, title, created_at) VALUES
                ('s1', 'Series One', '2026-12-06T10:00:00+00:00'),
                ('s2', 'Series Two', '2026-12-06T09:00:00+00:00');
            INSERT INTO seasons (id, series_id, title, created_at) VALUES
                ('season-late', 's1', 'Late', '2026-12-06T10:00:00+00:00'),
                ('season-early', 's1', 'Early', '2026-12-06T09:00:00+00:00'),
                ('season-s2', 's2', 'S2', '2026-12-06T09:00:00+00:00');
            INSERT INTO episodes
                (id, series_id, season_id, title, created_at) VALUES
                ('project-late', NULL, NULL, 'Project Late', '2026-12-06T10:00:00+00:00'),
                ('project-early', NULL, NULL, 'Project Early', '2026-12-06T09:00:00+00:00'),
                ('s1-direct-late', 's1', NULL, 'Direct Late', '2026-12-06T10:00:00+00:00'),
                ('s1-direct-early', 's1', NULL, 'Direct Early', '2026-12-06T09:00:00+00:00'),
                ('s1-season-late', 's1', 'season-early', 'Season Late', '2026-12-06T10:00:00+00:00'),
                ('s1-season-early', 's1', 'season-early', 'Season Early', '2026-12-06T09:00:00+00:00'),
                ('s2-season', 's2', 'season-s2', 'S2 Season', '2026-12-06T09:00:00+00:00');
            PRAGMA user_version = 2;
            """);
    }

    private static async Task<int> UserVersionAsync(SqliteConnection connection) =>
        Convert.ToInt32(await ScalarAsync(connection, "PRAGMA user_version;"), System.Globalization.CultureInfo.InvariantCulture);

    private static async Task<string?> ScalarAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(
            await command.ExecuteScalarAsync(),
            System.Globalization.CultureInfo.InvariantCulture);
    }

    private static async Task ExecuteAsync(SqliteConnection connection, string sql)
    {
        await using var command = connection.CreateCommand();
        command.CommandText = sql;
        await command.ExecuteNonQueryAsync();
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-project-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
