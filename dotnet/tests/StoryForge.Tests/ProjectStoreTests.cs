using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Projects;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

/// <summary>The project store keeps projects and files old runs into one legacy project.</summary>
public sealed class ProjectStoreTests
{
    [Fact]
    public void Store_creates_lists_changes_and_archives_projects()
    {
        var root = TemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "data", "runs.db");
            var store = new ProjectStore(path);

            var created = store.Create("  First project  ", "  A description.  ");

            Assert.StartsWith("project_", created.ProjectId, StringComparison.Ordinal);
            Assert.Equal("First project", created.Name);
            Assert.Equal("A description.", created.Description);
            Assert.Equal(ProjectStatuses.Active, created.Status);
            Assert.Equal(path, store.DatabasePath);

            var listed = Assert.Single(store.List(includeArchived: false));
            Assert.Equal(created.ProjectId, listed.Project.ProjectId);
            Assert.Equal(0, listed.RunCount);

            var changed = store.Update(created.ProjectId, "Renamed", null);
            Assert.NotNull(changed);
            Assert.Equal("Renamed", changed.Name);
            Assert.Equal("A description.", changed.Description);

            var archived = store.SetStatus(created.ProjectId, ProjectStatuses.Archived);
            Assert.NotNull(archived);
            Assert.Equal(ProjectStatuses.Archived, archived.Status);
            Assert.Empty(store.List(includeArchived: false));
            Assert.Single(store.List(includeArchived: true));

            var restored = store.SetStatus(created.ProjectId, ProjectStatuses.Active);
            Assert.Equal(ProjectStatuses.Active, restored!.Status);
            Assert.Null(store.SetStatus("project_missing", ProjectStatuses.Archived));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Store_pages_the_project_list_with_an_offset()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new ProjectStore(Path.Combine(root, "runs.db"));
            var created = Enumerable.Range(1, 4)
                .Select(index => store.Create($"Project {index}", null).ProjectId)
                .ToArray();

            var first = store.List(includeArchived: true, limit: 2, offset: 0);
            var second = store.List(includeArchived: true, limit: 2, offset: 2);
            var beyond = store.List(includeArchived: true, limit: 2, offset: 10);
            var negative = store.List(includeArchived: true, limit: 2, offset: -1);

            Assert.Equal(2, first.Count);
            Assert.Equal(2, second.Count);
            Assert.Empty(beyond);
            Assert.Equal(
                created.OrderBy(id => id),
                first.Concat(second).Select(item => item.Project.ProjectId).OrderBy(id => id));
            Assert.Equal(
                first.Select(item => item.Project.ProjectId),
                negative.Select(item => item.Project.ProjectId));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Store_conditional_writes_refuse_a_stale_etag()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new ProjectStore(Path.Combine(root, "runs.db"));
            var created = store.Create("One", null);
            var etag = ProjectEtags.For(created);

            var changed = store.UpdateIfMatch(
                created.ProjectId,
                "Renamed",
                null,
                null,
                etag);
            Assert.Equal(ProjectConditionalOutcome.Success, changed.Outcome);
            var changedEtag = ProjectEtags.For(changed.Project!);
            Assert.NotEqual(etag, changedEtag);

            var stale = store.UpdateIfMatch(
                created.ProjectId,
                "Stale",
                null,
                null,
                etag);
            Assert.Equal(ProjectConditionalOutcome.PreconditionFailed, stale.Outcome);

            var archived = store.SetStatusIfMatch(
                created.ProjectId,
                ProjectStatuses.Archived,
                changedEtag);
            Assert.Equal(ProjectConditionalOutcome.Success, archived.Outcome);
            var archivedEtag = ProjectEtags.For(archived.Project!);
            Assert.NotEqual(changedEtag, archivedEtag);

            var staleRestore = store.SetStatusIfMatch(
                created.ProjectId,
                ProjectStatuses.Active,
                changedEtag);
            Assert.Equal(ProjectConditionalOutcome.PreconditionFailed, staleRestore.Outcome);
            Assert.Equal(
                ProjectConditionalOutcome.NotFound,
                store.UpdateIfMatch("project_missing", "Missing", null, null, etag).Outcome);
            Assert.Equal(
                ProjectConditionalOutcome.NotFound,
                store.SetStatusIfMatch("project_missing", ProjectStatuses.Archived, null).Outcome);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Store_refuses_an_empty_name_and_an_unknown_status()
    {
        var root = TemporaryDirectory();
        try
        {
            var store = new ProjectStore(Path.Combine(root, "runs.db"));

            Assert.Throws<ArgumentException>(() => store.Create("   ", null));
            Assert.Empty(store.List(includeArchived: true));

            var project = store.Create("One", null);
            Assert.Throws<ArgumentException>(
                () => store.SetStatus(project.ProjectId, "deleted"));
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Store_backfills_runs_that_predate_projects_once()
    {
        var root = TemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "data", "runs.db");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            CreatePreProjectDatabase(path);

            var runs = new WorkflowRunStore(path);
            var before = runs.GetRun("run_old");
            Assert.NotNull(before);
            Assert.Null(before.ProjectId);

            var store = new ProjectStore(path);

            var migrated = runs.GetRun("run_old");
            Assert.NotNull(migrated);
            Assert.Equal(ProjectStore.LegacyProjectId, migrated.ProjectId);

            var legacy = store.Get(ProjectStore.LegacyProjectId);
            Assert.NotNull(legacy);
            Assert.Equal("Unfiled runs", legacy.Name);
            Assert.Equal(ProjectStatuses.Active, legacy.Status);
            Assert.Equal(UserIds.LocalOwner, legacy.OwnerUserId);
            var summary = Assert.Single(store.List(includeArchived: true));
            Assert.Equal(1, summary.RunCount);

            // A second open keeps one legacy project and the same backfill.
            var reopened = new ProjectStore(path);
            Assert.Single(reopened.List(includeArchived: true));
            Assert.Equal(
                ProjectStore.LegacyProjectId,
                new WorkflowRunStore(path).GetRun("run_old")!.ProjectId);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Store_adds_owner_to_projects_from_an_older_database()
    {
        var root = TemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "data", "runs.db");
            Directory.CreateDirectory(Path.GetDirectoryName(path)!);
            using (var connection = new SqliteConnection($"Data Source={path}"))
            {
                connection.Open();
                using var command = connection.CreateCommand();
                command.CommandText = """
                    CREATE TABLE projects (
                        project_id TEXT PRIMARY KEY,
                        name TEXT NOT NULL,
                        description TEXT NULL,
                        status TEXT NOT NULL,
                        settings_json TEXT NOT NULL,
                        root_directory TEXT NOT NULL,
                        created_at TEXT NOT NULL,
                        updated_at TEXT NOT NULL
                    );
                    INSERT INTO projects (
                        project_id, name, description, status, settings_json,
                        root_directory, created_at, updated_at)
                    VALUES (
                        'project_old', 'Old project', NULL, 'active',
                        '{"version":1}', '/tmp/old',
                        '2026-12-01T00:00:00.0000000+00:00',
                        '2026-12-01T00:00:00.0000000+00:00');
                    """;
                command.ExecuteNonQuery();
            }

            var store = new ProjectStore(path);

            var existing = store.Get("project_old");
            Assert.NotNull(existing);
            Assert.Equal(UserIds.LocalOwner, existing.OwnerUserId);
            var created = store.Create("New project", null);
            Assert.Equal(UserIds.LocalOwner, created.OwnerUserId);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public void Store_leaves_a_fresh_database_without_a_legacy_project()
    {
        var root = TemporaryDirectory();
        try
        {
            var path = Path.Combine(root, "data", "runs.db");
            _ = new WorkflowRunStore(path);
            var store = new ProjectStore(path);

            Assert.Empty(store.List(includeArchived: true));
        }
        finally
        {
            Delete(root);
        }
    }

    /// <summary>The runs and approvals schema that existed before projects.</summary>
    private static void CreatePreProjectDatabase(string path)
    {
        using var connection = new SqliteConnection($"Data Source={path}");
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = """
            CREATE TABLE runs (
                run_id TEXT PRIMARY KEY,
                workflow_id TEXT NOT NULL,
                workflow_version TEXT NOT NULL,
                package_path TEXT NOT NULL,
                status TEXT NOT NULL,
                provider TEXT NULL,
                model TEXT NULL,
                inputs_json TEXT NOT NULL,
                error TEXT NULL,
                created_at TEXT NOT NULL,
                updated_at TEXT NOT NULL
            );
            CREATE TABLE approvals (
                run_id TEXT NOT NULL,
                step_id TEXT NOT NULL,
                round INTEGER NOT NULL DEFAULT 1,
                decision TEXT NOT NULL,
                actor TEXT NOT NULL,
                note TEXT NULL,
                decided_at TEXT NOT NULL,
                PRIMARY KEY (run_id, step_id, round)
            );
            INSERT INTO runs (
                run_id, workflow_id, workflow_version, package_path, status,
                provider, model, inputs_json, error, created_at, updated_at)
            VALUES (
                'run_old', 'example', '1.0.0', 'workflows/example', 'succeeded',
                NULL, NULL, '{}', NULL,
                '2026-12-01T00:00:00.0000000+00:00',
                '2026-12-01T00:00:00.0000000+00:00');
            """;
        command.ExecuteNonQuery();
    }

    private static string TemporaryDirectory() =>
        Directory.CreateDirectory(
            Path.Combine(Path.GetTempPath(), "storyforge-projectstore", Guid.NewGuid().ToString("N")))
            .FullName;

    private static void Delete(string directory)
    {
        SqliteConnection.ClearAllPools();
        try
        {
            if (Directory.Exists(directory))
            {
                Directory.Delete(directory, recursive: true);
            }
        }
        catch (IOException)
        {
            // A pooled handle can outlive the test on Windows; the temp folder is disposable.
        }
        catch (UnauthorizedAccessException)
        {
        }
    }
}
