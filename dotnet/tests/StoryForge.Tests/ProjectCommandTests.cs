using System.Security.Cryptography;
using System.Text.Json;
using StoryForge.App;
using StoryForge.App.Storage.Projects;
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
            Assert.Contains("schema: 1", created.ToString(), StringComparison.Ordinal);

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
