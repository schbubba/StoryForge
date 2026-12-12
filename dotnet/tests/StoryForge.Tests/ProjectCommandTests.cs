using System.Globalization;
using System.Security.Cryptography;
using System.Text.Json;
using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Projects;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectCommandTests
{
    [Fact]
    public async Task Creates_and_opens_a_project_without_touching_inference()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            var created = new StringWriter();

            var createCode = await command.CreateAsync("demo", "Demo", created);

            Assert.Equal(0, createCode);
            Assert.Contains("project: demo", created.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                $"schema: {ProjectDatabase.CurrentSchemaVersion}",
                created.ToString(),
                StringComparison.Ordinal);

            var opened = new StringWriter();
            var openCode = await command.OpenAsync("demo", opened);

            Assert.Equal(0, openCode);
            Assert.Contains("title: Demo", opened.ToString(), StringComparison.Ordinal);
            Assert.Contains(
                Path.Combine(root, "demo", "project.db"),
                opened.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Lists_projects_in_id_order_and_ignores_non_project_directories()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await command.CreateAsync("zeta", "Zeta", TextWriter.Null);
            await command.CreateAsync("alpha", "Alpha", TextWriter.Null);
            var notes = Path.Combine(root, "notes");
            Directory.CreateDirectory(notes);
            await File.WriteAllTextAsync(Path.Combine(notes, "readme.txt"), "not a project");

            var output = new StringWriter();
            var code = await command.ListAsync(output);

            var text = output.ToString();
            Assert.Equal(0, code);
            Assert.Contains($"projects: {root}", text, StringComparison.Ordinal);
            Assert.Contains("count: 2", text, StringComparison.Ordinal);
            Assert.Contains("id\ttitle\tcreated\tpath", text, StringComparison.Ordinal);
            var alpha = text.IndexOf("alpha\tAlpha\t", StringComparison.Ordinal);
            var zeta = text.IndexOf("zeta\tZeta\t", StringComparison.Ordinal);
            Assert.True(alpha >= 0, "alpha row missing");
            Assert.True(zeta >= 0, "zeta row missing");
            Assert.True(alpha < zeta, "projects are not sorted by id");
            Assert.DoesNotContain("notes", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Lists_projects_despite_a_stale_creation_staging_directory()
    {
        // The issue's reproduction: an interrupted project creation left an
        // initialized database under .tmp-<guid> and `project list` exited 3.
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await command.CreateAsync("demo", "Demo", TextWriter.Null);
            var staging = Path.Combine(root, $".tmp-{Guid.NewGuid():N}");
            Directory.CreateDirectory(staging);
            File.Copy(
                Path.Combine(root, "demo", "project.db"),
                Path.Combine(staging, "project.db"));

            var output = new StringWriter();
            var code = await command.ListAsync(output);

            var text = output.ToString();
            Assert.Equal(0, code);
            Assert.Contains("count: 1", text, StringComparison.Ordinal);
            Assert.Contains("demo	Demo	", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Lists_an_empty_projects_root_without_creating_it()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            var output = new StringWriter();

            var code = await command.ListAsync(output);

            Assert.Equal(0, code);
            Assert.Contains("count: 0", output.ToString(), StringComparison.Ordinal);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_runs_project_list_and_show_end_to_end()
    {
        var root = NewRoot();
        try
        {
            await NewCommand(root).CreateAsync("demo", "Demo", TextWriter.Null);

            var listOutput = new StringWriter();
            var listError = new StringWriter();
            var listCode = await Application.RunAsync(
                new[] { "project", "list", "--projects", root },
                listOutput,
                listError);

            Assert.Equal(0, listCode);
            Assert.Contains("count: 1", listOutput.ToString(), StringComparison.Ordinal);
            Assert.Contains("demo\tDemo\t", listOutput.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, listError.ToString());

            var showOutput = new StringWriter();
            var showError = new StringWriter();
            var showCode = await Application.RunAsync(
                new[] { "project", "show", "--id", "demo", "--projects", root },
                showOutput,
                showError);

            Assert.Equal(0, showCode);
            Assert.Contains("title: Demo", showOutput.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, showError.ToString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_reports_a_corrupt_project_during_list_as_configuration_failure()
    {
        var root = NewRoot();
        try
        {
            await NewCommand(root).CreateAsync("demo", "Demo", TextWriter.Null);
            var databasePath = Path.Combine(root, "demo", "project.db");
            await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                $"Data Source={databasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                await using var update = connection.CreateCommand();
                update.CommandText = "UPDATE projects SET created_at = 'not-a-date';";
                await update.ExecuteNonQueryAsync();
            }

            var output = new StringWriter();
            var error = new StringWriter();
            var code = await Application.RunAsync(
                new[] { "project", "list", "--projects", root },
                output,
                error);

            Assert.Equal(3, code);
            Assert.Contains("invalid created_at", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Dry_run_reports_importable_records_and_leaves_the_database_unchanged()
    {
        var root = NewRoot();
        var drafts = NewRoot();
        try
        {
            var command = NewCommand(root);
            await command.CreateAsync("demo", "Demo", TextWriter.Null);
            await WriteRecordAsync(drafts, "one", "A scene.");
            var databasePath = Path.Combine(root, "demo", "project.db");
            var before = SHA256.HashData(await File.ReadAllBytesAsync(databasePath));
            var filesBefore = Directory.GetFiles(Path.Combine(root, "demo"), "*", SearchOption.AllDirectories);

            var output = new StringWriter();
            var code = await command.ImportAsync("demo", drafts, output);

            var after = SHA256.HashData(await File.ReadAllBytesAsync(databasePath));
            var filesAfter = Directory.GetFiles(Path.Combine(root, "demo"), "*", SearchOption.AllDirectories);
            Assert.Equal(0, code);
            Assert.Equal(before, after);
            Assert.DoesNotContain(
                filesAfter,
                path => path.EndsWith(".json", StringComparison.OrdinalIgnoreCase)
                    || path.EndsWith(".md", StringComparison.OrdinalIgnoreCase));
            Assert.Contains("importable: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("scanned: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("hash=", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
            DeleteRoot(drafts);
        }
    }

    [Fact]
    public async Task Dry_run_returns_three_when_a_record_is_skipped()
    {
        var root = NewRoot();
        var drafts = NewRoot();
        try
        {
            var command = NewCommand(root);
            await command.CreateAsync("demo", "Demo", TextWriter.Null);
            await WriteRecordAsync(drafts, "missing", "text", textFile: "missing.md");

            var output = new StringWriter();
            var code = await command.ImportAsync("demo", drafts, output);

            Assert.Equal(3, code);
            Assert.Contains("skipped: 1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("skip ", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
            DeleteRoot(drafts);
        }
    }

    [Fact]
    public async Task Dry_run_rejects_an_uninitialized_project_before_scanning()
    {
        var root = NewRoot();
        var drafts = NewRoot();
        try
        {
            var command = NewCommand(root);
            await command.CreateAsync("demo", "Demo", TextWriter.Null);
            var databasePath = Path.Combine(root, "demo", "project.db");
            await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                $"Data Source={databasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                await using var pragma = connection.CreateCommand();
                pragma.CommandText = "PRAGMA user_version = 0;";
                await pragma.ExecuteNonQueryAsync();
            }

            await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ImportAsync("demo", drafts, TextWriter.Null));
        }
        finally
        {
            DeleteRoot(root);
            DeleteRoot(drafts);
        }
    }

    [Fact]
    public async Task Application_reports_an_invalid_created_at_as_configuration_failure()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await command.CreateAsync("demo", "Demo", TextWriter.Null);
            var databasePath = Path.Combine(root, "demo", "project.db");
            await using (var connection = new Microsoft.Data.Sqlite.SqliteConnection(
                $"Data Source={databasePath};Pooling=False"))
            {
                await connection.OpenAsync();
                await using var update = connection.CreateCommand();
                update.CommandText = "UPDATE projects SET created_at = 'not-a-date';";
                await update.ExecuteNonQueryAsync();
            }

            var output = new StringWriter();
            var error = new StringWriter();
            var code = await Application.RunAsync(
                new[] { "project", "open", "--id", "demo", "--projects", root },
                output,
                error);

            Assert.Equal(3, code);
            Assert.Contains("invalid created_at", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_validates_a_project_and_episode_selection()
    {
        var root = NewRoot();
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        try
        {
            var store = new SqliteProjectStore(
                new ProjectStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var stored = await store.CreateAsync("demo", "Demo");
            var series = Series.Create("series-1", "Series One", SampleData.Now);
            var season = Season.Create("season-1", "series-1", "Season One", SampleData.Now);
            var episode = Episode.Create(
                "episode-1", "Episode One", "series-1", "season-1", SampleData.Now);
            await store.SaveHierarchyAsync(
                "demo",
                new ProjectHierarchy(
                    stored.Project,
                    new[] { series },
                    new[] { season },
                    new[] { episode }));
            await File.WriteAllTextAsync(
                briefPath,
                """{ "title": "The Quiet Part", "premise": "A dispatcher waits." }""");
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "validate", "--brief", briefPath, "--project", "demo",
                    "--episode", "episode-1", "--projects", root,
                },
                output,
                error);

            Assert.Equal(0, code);
            Assert.Contains("project: demo", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("episode: episode-1", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("validate: ok", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, error.ToString());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_validates_a_v1_project_without_an_episode_without_migrating()
    {
        var root = NewRoot();
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        try
        {
            await CreateV1ProjectAsync(root, "demo", "Demo");
            await File.WriteAllTextAsync(
                briefPath,
                """{ "title": "The Quiet Part", "premise": "A dispatcher waits." }""");
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "validate", "--brief", briefPath, "--project", "demo",
                    "--projects", root,
                },
                output,
                error);

            Assert.Equal(0, code);
            Assert.Contains("project: demo", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(1, await UserVersionAsync(root));
            Assert.Equal(string.Empty, error.ToString());
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_does_not_migrate_a_v1_project_when_the_brief_is_unusable()
    {
        var root = NewRoot();
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        try
        {
            await CreateV1ProjectAsync(root, "demo", "Demo");
            await File.WriteAllTextAsync(briefPath, """{ "title": "No premise" }""");
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "draft", "--brief", briefPath, "--project", "demo",
                    "--projects", root,
                },
                output,
                error);

            Assert.Equal(3, code);
            Assert.Contains("Cannot run 'draft'", error.ToString(), StringComparison.Ordinal);
            Assert.Equal(1, await UserVersionAsync(root));
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_rejects_an_unknown_project_for_validate()
    {
        var root = NewRoot();
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(
                briefPath,
                """{ "title": "The Quiet Part", "premise": "A dispatcher waits." }""");
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "validate", "--brief", briefPath, "--project", "missing",
                    "--projects", root,
                },
                output,
                error);

            Assert.Equal(3, code);
            Assert.Contains("Cannot run 'validate'", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("does not exist", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_runs_project_create_end_to_end()
    {
        var root = NewRoot();
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[] { "project", "create", "--id", "demo", "--title", "Demo", "--projects", root },
                output,
                error);

            Assert.Equal(0, code);
            Assert.True(File.Exists(Path.Combine(root, "demo", "project.db")));
            Assert.Contains("project: demo", output.ToString(), StringComparison.Ordinal);
            Assert.Equal(string.Empty, error.ToString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_reports_an_invalid_project_as_configuration_failure()
    {
        var root = NewRoot();
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[] { "project", "open", "--id", "missing", "--projects", root },
                output,
                error);

            Assert.Equal(3, code);
            Assert.Contains("Cannot run 'project'", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static ProjectCommand NewCommand(string root)
    {
        var store = new SqliteProjectStore(
            new ProjectStoreOptions { Directory = root },
            new FixedTimeProvider(SampleData.Now));
        return new ProjectCommand(store, new LegacyDraftImportPlanner());
    }

    private static async Task WriteRecordAsync(
        string root,
        string id,
        string text,
        string textFile = "draft.md")
    {
        var directory = Path.Combine(root, id);
        Directory.CreateDirectory(directory);

        if (textFile == "draft.md")
        {
            await File.WriteAllTextAsync(Path.Combine(directory, "draft.md"), text);
        }

        var record = new
        {
            schemaVersion = 5,
            id,
            createdAt = "2026-12-06T09:30:00+00:00",
            promptVersion = "episode-v1",
            brief = new { title = $"Record {id}" },
            draft = new { textFile, providerId = "mock", modelId = "mock-7b" },
            lint = new { passed = true, wordCount = 1, findings = Array.Empty<object>() },
        };

        await File.WriteAllTextAsync(
            Path.Combine(directory, "record.json"),
            JsonSerializer.Serialize(record));
    }

    private static async Task CreateV1ProjectAsync(string root, string id, string title)
    {
        var directory = Path.Combine(root, id);
        Directory.CreateDirectory(directory);
        var databasePath = Path.Combine(directory, ProjectDatabase.FileName);
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={databasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = $"""
            CREATE TABLE projects (
                id         TEXT PRIMARY KEY NOT NULL,
                title      TEXT NOT NULL,
                created_at TEXT NOT NULL
            ) STRICT;
            INSERT INTO projects (id, title, created_at)
            VALUES ('{id}', '{title}', '{SampleData.Now:O}');
            PRAGMA user_version = 1;
            """;
        await command.ExecuteNonQueryAsync();
    }

    private static async Task<int> UserVersionAsync(string root)
    {
        var databasePath = Path.Combine(root, "demo", ProjectDatabase.FileName);
        await using var connection = new Microsoft.Data.Sqlite.SqliteConnection(
            $"Data Source={databasePath};Pooling=False");
        await connection.OpenAsync();
        await using var command = connection.CreateCommand();
        command.CommandText = "PRAGMA user_version;";
        return Convert.ToInt32(await command.ExecuteScalarAsync(), CultureInfo.InvariantCulture);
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
