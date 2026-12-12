using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class CompareCommandTests
{
    [Fact]
    public async Task Prints_one_row_per_record_oldest_first()
    {
        var root = NewRoot();
        try
        {
            var firstBrief = EpisodeBrief.Create(
                "First", "One room.", length: new EpisodeLength(targetWords: 100));
            var firstDraft = SampleData.Draft(firstBrief);
            await SaveAsync(
                root,
                SampleData.Now.AddHours(-1),
                firstBrief,
                firstDraft);

            var secondBrief = EpisodeBrief.Create("Second", "One room.");
            await SaveAsync(root, SampleData.Now, secondBrief, SampleData.Draft(secondBrief));

            var output = new StringWriter();

            var exitCode = await new CompareCommand(Store(root)).ExecuteAsync(output);

            Assert.Equal(0, exitCode);
            var report = output.ToString();
            Assert.Contains("drafts:", report, StringComparison.Ordinal);
            Assert.Contains("3/100", report, StringComparison.Ordinal);
            Assert.Contains("fail 1e/0w", report, StringComparison.Ordinal);
            Assert.Contains("mock/mock-7b", report, StringComparison.Ordinal);
            Assert.Contains("2.3.0", report, StringComparison.Ordinal);
            Assert.Contains("vulkan", report, StringComparison.Ordinal);
            Assert.Contains("cuda:0", report, StringComparison.Ordinal);
            Assert.Contains("12.3s", report, StringComparison.Ordinal);
            Assert.Contains("0.5s", report, StringComparison.Ordinal);
            Assert.Contains(EpisodePromptBuilder.Version, report, StringComparison.Ordinal);
            Assert.Contains("records: 2, lint failures: 1", report, StringComparison.Ordinal);
            Assert.True(
                report.IndexOf("First", StringComparison.Ordinal)
                < report.IndexOf("Second", StringComparison.Ordinal));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Shows_a_human_rating()
    {
        var root = NewRoot();
        try
        {
            var brief = EpisodeBrief.Create("First", "One room.");
            var store = Store(root);
            var stored = await SaveAsync(store, brief, SampleData.Draft(brief));
            await store.RateAsync(stored.Record.Id, 3, "Solid.");

            var output = new StringWriter();

            var exitCode = await new CompareCommand(store).ExecuteAsync(output);

            Assert.Equal(0, exitCode);
            var report = output.ToString();
            Assert.Contains("rating", report, StringComparison.Ordinal);
            var row = report
                .Split('\n')
                .Single(line => line.Contains("First", StringComparison.Ordinal));
            var cells = row.Split("  ", StringSplitOptions.RemoveEmptyEntries);
            Assert.Contains("3", cells);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Compares_schema_6_v7_and_8_records_with_scope_identity_and_lineage()
    {
        var root = NewRoot();
        try
        {
            var store = Store(root);
            var newDirectory = Path.Combine(root, "new");
            Directory.CreateDirectory(newDirectory);
            await File.WriteAllTextAsync(
                Path.Combine(newDirectory, "record.json"),
                """
                {
                  "schemaVersion": 8,
                  "id": "new",
                  "createdAt": "2026-12-06T09:30:00+00:00",
                  "promptVersion": "episode-v1",
                  "projectId": "demo",
                  "episodeId": "episode-1",
                  "artifactType": "episodeDraft",
                  "artifactId": "episode-1:episodeDraft",
                  "artifactVersion": 3,
                  "parentArtifactId": "outline-1",
                  "parentArtifactVersion": 2,
                  "brief": { "title": "New Scoped" },
                  "draft": {
                    "providerId": "mock",
                    "modelId": "mock-7b",
                    "finishReason": "Stop"
                  },
                  "lint": { "passed": true, "wordCount": 10, "findings": [] }
                }
                """);

            var v7Directory = Path.Combine(root, "v7");
            Directory.CreateDirectory(v7Directory);
            await File.WriteAllTextAsync(
                Path.Combine(v7Directory, "record.json"),
                """
                {
                  "schemaVersion": 7,
                  "id": "v7",
                  "createdAt": "2026-12-05T00:00:00+00:00",
                  "promptVersion": "episode-v3",
                  "projectId": "demo",
                  "episodeId": "episode-7",
                  "artifactType": "episodeDraft",
                  "parentArtifactId": "outline-7",
                  "parentArtifactVersion": 1,
                  "brief": { "title": "Schema 7" },
                  "draft": {
                    "providerId": "mock",
                    "modelId": "mock-7b",
                    "finishReason": "Stop"
                  },
                  "lint": { "passed": true, "wordCount": 10, "findings": [] }
                }
                """);

            var legacyDirectory = Path.Combine(root, "legacy");
            Directory.CreateDirectory(legacyDirectory);
            await File.WriteAllTextAsync(
                Path.Combine(legacyDirectory, "record.json"),
                """
                {
                  "schemaVersion": 6,
                  "id": "legacy",
                  "createdAt": "2026-12-01T00:00:00+00:00",
                  "promptVersion": "episode-v0",
                  "projectId": "demo",
                  "episodeId": "old-episode",
                  "brief": { "title": "Legacy" },
                  "draft": {
                    "providerId": "mock",
                    "modelId": "mock-7b",
                    "finishReason": "Stop"
                  },
                  "lint": { "passed": true, "wordCount": 10, "findings": [] }
                }
                """);

            var output = new StringWriter();

            var exitCode = await new CompareCommand(store).ExecuteAsync(output);

            Assert.Equal(0, exitCode);
            var lines = output.ToString()
                .Split('\n')
                .Select(line => line.TrimEnd('\r'))
                .ToArray();
            var headers = Cells(lines.Single(line => line.StartsWith("id ", StringComparison.Ordinal)));
            var oldCells = Cells(lines.Single(line => line.Contains("Legacy", StringComparison.Ordinal)));
            var v7Cells = Cells(lines.Single(line => line.Contains("Schema 7", StringComparison.Ordinal)));
            var newCells = Cells(lines.Single(line => line.Contains("New Scoped", StringComparison.Ordinal)));

            Assert.Equal("demo", oldCells[Column(headers, "project")]);
            Assert.Equal("old-episode", oldCells[Column(headers, "episode")]);
            Assert.Equal("-", oldCells[Column(headers, "artifact")]);
            Assert.Equal("-", oldCells[Column(headers, "identity")]);
            Assert.Equal("-", oldCells[Column(headers, "parent")]);
            Assert.Equal(
                DraftRecord.EpisodeDraftArtifactType,
                v7Cells[Column(headers, "artifact")]);
            Assert.Equal("-", v7Cells[Column(headers, "identity")]);
            Assert.Equal("outline-7@v1", v7Cells[Column(headers, "parent")]);
            Assert.Equal("demo", newCells[Column(headers, "project")]);
            Assert.Equal("episode-1", newCells[Column(headers, "episode")]);
            Assert.Equal(
                DraftRecord.EpisodeDraftArtifactType,
                newCells[Column(headers, "artifact")]);
            Assert.Equal("episode-1:episodeDraft@v3", newCells[Column(headers, "identity")]);
            Assert.Equal("outline-1@v2", newCells[Column(headers, "parent")]);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_an_empty_directory_without_failing()
    {
        var root = NewRoot();
        try
        {
            var output = new StringWriter();

            var exitCode = await new CompareCommand(Store(root)).ExecuteAsync(output);

            Assert.Equal(0, exitCode);
            Assert.Contains("No draft records found.", output.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reads_a_record_written_before_request_parameters_existed()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "legacy");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "record.json"),
                """
                {
                  "schemaVersion": 1,
                  "id": "legacy",
                  "createdAt": "2026-12-01T00:00:00+00:00",
                  "promptVersion": "episode-v0",
                  "brief": { "title": "Legacy" },
                  "draft": {
                    "providerId": "mock",
                    "modelId": "mock-7b",
                    "finishReason": "Stop"
                  },
                  "lint": { "passed": true, "wordCount": 10, "findings": [] }
                }
                """);
            var output = new StringWriter();

            var exitCode = await new CompareCommand(Store(root)).ExecuteAsync(output);

            Assert.Equal(0, exitCode);
            var report = output.ToString();
            Assert.Contains("Legacy", report, StringComparison.Ordinal);
            Assert.Contains("episode-v0", report, StringComparison.Ordinal);
            Assert.Contains("records: 1", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Prints_a_control_sequence_in_a_title_as_inert_text()
    {
        var root = NewRoot();
        try
        {
            var brief = EpisodeBrief.Create(
                "\u001b]0;pwned\u0007Title", "One room.");
            await SaveAsync(root, SampleData.Now, brief, SampleData.Draft(brief));
            var output = new StringWriter();

            var exitCode = await new CompareCommand(Store(root)).ExecuteAsync(output);

            Assert.Equal(0, exitCode);
            var report = output.ToString();
            Assert.DoesNotContain('\u001b', report);
            Assert.DoesNotContain('\u0007', report);
            Assert.Contains("Title", report, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static async Task SaveAsync(
        string root,
        DateTimeOffset now,
        EpisodeBrief brief,
        EpisodeDraft draft)
    {
        await SaveAsync(Store(root, now), brief, draft);
    }

    private static async Task<StoredDraft> SaveAsync(
        DraftStore store,
        EpisodeBrief brief,
        EpisodeDraft draft)
    {
        var lint = new DraftLinter().Lint(brief, draft);
        return await store.SaveAsync(
            brief, draft, lint, EpisodePromptBuilder.Version);
    }

    private static DraftStore Store(string root, DateTimeOffset? now = null) =>
        new(
            new DraftStoreOptions { Directory = root },
            new FixedTimeProvider(now ?? SampleData.Now));

    private static string[] Cells(string line) =>
        line.Split("  ", StringSplitOptions.RemoveEmptyEntries)
            .Select(cell => cell.Trim())
            .ToArray();

    private static int Column(string[] headers, string name) =>
        Array.IndexOf(headers, name) is int index && index >= 0
            ? index
            : throw new InvalidOperationException($"The report has no '{name}' column.");

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-compare-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
