using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;

namespace StoryForge.Tests;

public sealed class LegacyDraftImportPlannerTests
{
    [Fact]
    public async Task Accepts_a_valid_record_and_reports_its_hash()
    {
        var root = NewRoot();
        try
        {
            await WriteRecordAsync(root, "one", "A complete scene.");
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            Assert.Equal(1, plan.Scanned);
            var candidate = Assert.Single(plan.Importable);
            Assert.Empty(plan.Skipped);
            Assert.Empty(plan.Conflicts);
            Assert.Equal("one", candidate.RecordId);
            Assert.Equal("Record one", candidate.Title);
            Assert.Equal(
                Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes("A complete scene.")))
                    .ToLowerInvariant(),
                candidate.TextHash);
            Assert.Equal(17, candidate.TextBytes);
            Assert.Equal("mock", candidate.ProviderId);
            Assert.Equal("mock-7b", candidate.ModelId);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Skips_a_missing_draft_file()
    {
        var root = NewRoot();
        try
        {
            await WriteRecordAsync(root, "one", textFile: "missing.md", writeText: false);
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            var skip = Assert.Single(plan.Skipped);
            Assert.Contains("does not exist", skip.Reason, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Skips_a_record_larger_than_the_limit()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "huge");
            Directory.CreateDirectory(directory);
            await using (var stream = new FileStream(
                Path.Combine(directory, "record.json"), FileMode.CreateNew))
            {
                stream.SetLength(DraftStore.MaxRecordBytes + 1);
            }

            var plan = await new LegacyDraftImportPlanner().PlanAsync(root);

            var skip = Assert.Single(plan.Skipped);
            Assert.Contains("4 MiB", skip.Reason, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Skips_malformed_json_instead_of_throwing()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "broken");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "record.json"), "{");
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            Assert.Single(plan.Skipped);
            Assert.Empty(plan.Importable);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Skips_an_unsupported_record_schema()
    {
        var root = NewRoot();
        try
        {
            await WriteRecordAsync(root, "one", schemaVersion: 99);
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            var skip = Assert.Single(plan.Skipped);
            Assert.Contains("not supported", skip.Reason, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Treats_a_missing_schema_version_as_legacy_schema_one()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "legacy");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "draft.md"), "Legacy text.");
            await File.WriteAllTextAsync(
                Path.Combine(directory, "record.json"),
                """
                {
                  "id": "legacy",
                  "createdAt": "2026-12-06T09:30:00+00:00",
                  "brief": { "title": "Legacy" },
                  "draft": { "textFile": "draft.md" }
                }
                """);
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            Assert.Single(plan.Importable);
            Assert.Empty(plan.Skipped);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Skips_a_non_numeric_schema_version()
    {
        var root = NewRoot();
        try
        {
            await WriteRecordAsync(root, "one", schemaVersion: "five");
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            Assert.Empty(plan.Importable);
            var skip = Assert.Single(plan.Skipped);
            Assert.Contains("schemaVersion must be an integer", skip.Reason, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Skips_an_absolute_or_traversing_text_file()
    {
        var root = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            await File.WriteAllTextAsync(Path.Combine(root, "outside.md"), "outside");
            await WriteRecordAsync(root, "absolute", textFile: Path.Combine(root, "outside.md"), writeText: false);
            await WriteRecordAsync(root, "traversal", textFile: "../outside.md", writeText: false);
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            Assert.Equal(2, plan.Skipped.Count);
            Assert.All(plan.Skipped, skip =>
                Assert.Contains("inside", skip.Reason, StringComparison.OrdinalIgnoreCase));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Skips_a_record_whose_id_does_not_match_its_directory()
    {
        var root = NewRoot();
        try
        {
            await WriteRecordAsync(root, "wrong", recordId: "right");
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            var skip = Assert.Single(plan.Skipped);
            Assert.Contains("does not match directory", skip.Reason, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_duplicate_content_as_a_conflict()
    {
        var root = NewRoot();
        try
        {
            await WriteRecordAsync(root, "one", "Same text.");
            await WriteRecordAsync(root, "two", "Same text.");
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            Assert.Single(plan.Importable);
            var conflict = Assert.Single(plan.Conflicts);
            Assert.Contains("duplicates", conflict.Reason, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Skips_empty_draft_text()
    {
        var root = NewRoot();
        try
        {
            await WriteRecordAsync(root, "one", "   ");
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            var skip = Assert.Single(plan.Skipped);
            Assert.Contains("empty", skip.Reason, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_all_counts_for_a_mixed_directory()
    {
        var root = NewRoot();
        try
        {
            await WriteRecordAsync(root, "valid", "Valid text.");
            await WriteRecordAsync(root, "missing", textFile: "missing.md", writeText: false);
            var broken = Path.Combine(root, "broken");
            Directory.CreateDirectory(broken);
            await File.WriteAllTextAsync(Path.Combine(broken, "record.json"), "{");
            var planner = new LegacyDraftImportPlanner();

            var plan = await planner.PlanAsync(root);

            Assert.Equal(3, plan.Scanned);
            Assert.Single(plan.Importable);
            Assert.Equal(2, plan.Skipped.Count);
            Assert.Empty(plan.Conflicts);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_missing_drafts_directory()
    {
        var planner = new LegacyDraftImportPlanner();

        await Assert.ThrowsAsync<DirectoryNotFoundException>(
            () => planner.PlanAsync(Path.Combine(Path.GetTempPath(), $"missing-{Guid.NewGuid():N}")));
    }

    private static async Task WriteRecordAsync(
        string root,
        string directoryName,
        string text = "A scene.",
        object? schemaVersion = null,
        string? recordId = null,
        string? textFile = "draft.md",
        bool writeText = true)
    {
        var directory = Path.Combine(root, directoryName);
        Directory.CreateDirectory(directory);

        if (writeText && textFile is not null && !Path.IsPathRooted(textFile)
            && !textFile.Split('/', '\\').Any(part => part == ".."))
        {
            await File.WriteAllTextAsync(Path.Combine(directory, textFile), text);
        }

        var record = new
        {
            schemaVersion = schemaVersion ?? 5,
            id = recordId ?? directoryName,
            createdAt = "2026-12-06T09:30:00+00:00",
            promptVersion = "episode-v1",
            brief = new { title = $"Record {directoryName}", premise = "A premise." },
            draft = new
            {
                providerId = "mock",
                modelId = "mock-7b",
                textFile,
                finishReason = "Stop",
            },
            lint = new { passed = true, wordCount = 1, findings = Array.Empty<object>() },
            attempts = new[] { new { number = 1, kind = "initial" } },
            rating = new { score = 4 },
        };

        await File.WriteAllTextAsync(
            Path.Combine(directory, "record.json"),
            JsonSerializer.Serialize(record));
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-drafts-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
