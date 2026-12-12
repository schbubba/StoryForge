using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class RateCommandTests
{
    [Fact]
    public async Task Writes_the_score_and_notes_and_reports_the_record()
    {
        var root = NewRoot();
        try
        {
            var store = Store(root);
            var stored = await SaveAsync(store);
            var output = new StringWriter();

            var exitCode = await new RateCommand(store)
                .ExecuteAsync(stored.Record.Id, 4, "Tight middle.", output);

            Assert.Equal(0, exitCode);
            var report = output.ToString();
            Assert.Contains("rated 4: ", report, StringComparison.Ordinal);
            Assert.Contains(stored.RecordPath, report, StringComparison.Ordinal);
            Assert.Contains("scope: project=- episode=-", report, StringComparison.Ordinal);
            Assert.Contains(
                $"artifact={DraftRecord.EpisodeDraftArtifactType} identity=- parent=-",
                report,
                StringComparison.Ordinal);
            Assert.Contains("notes: Tight middle.", report, StringComparison.Ordinal);

            var summary = Assert.Single(await store.ReadSummariesAsync());
            Assert.Equal(4, summary.Rating);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Prints_notes_with_a_control_sequence_as_inert_text()
    {
        var root = NewRoot();
        try
        {
            var store = Store(root);
            var stored = await SaveAsync(store);
            var output = new StringWriter();

            await new RateCommand(store).ExecuteAsync(
                stored.Record.Id,
                3,
                "clear\u001b[2J\u001b]52;c;ZXZpbA==\u0007 safe\rSPOOFED",
                output);

            var report = output.ToString();
            Assert.DoesNotContain('\u001b', report);
            Assert.DoesNotContain('\u0007', report);
            Assert.DoesNotContain("safe\rSPOOFED", report, StringComparison.Ordinal);
            Assert.Contains(
                "notes: clear[2J]52;c;ZXZpbA== safe SPOOFED",
                report,
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_scope_and_lineage_when_rating_a_project_draft()
    {
        var root = NewRoot();
        try
        {
            var store = Store(root);
            var directory = Path.Combine(root, "scoped");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "record.json"),
                """
                {
                  "schemaVersion": 8,
                  "id": "scoped",
                  "createdAt": "2026-12-06T09:30:00+00:00",
                  "promptVersion": "episode-v1",
                  "projectId": "demo",
                  "episodeId": "episode-1",
                  "artifactType": "episodeDraft",
                  "artifactId": "episode-1:episodeDraft",
                  "artifactVersion": 3,
                  "parentArtifactId": "outline-1",
                  "parentArtifactVersion": 2,
                  "brief": { "title": "Scoped" },
                  "draft": {
                    "providerId": "mock",
                    "modelId": "mock-7b",
                    "finishReason": "Stop"
                  },
                  "lint": { "passed": true, "wordCount": 10, "findings": [] }
                }
                """);
            var output = new StringWriter();

            var exitCode = await new RateCommand(store)
                .ExecuteAsync("scoped", 5, null, output);

            Assert.Equal(0, exitCode);
            Assert.Contains(
                "scope: project=demo episode=episode-1 artifact=episodeDraft "
                + "identity=episode-1:episodeDraft@v3 parent=outline-1@v2",
                output.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_parent_lineage_without_identity_when_rating_a_v7_draft()
    {
        var root = NewRoot();
        try
        {
            var store = Store(root);
            var directory = Path.Combine(root, "v7");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(
                Path.Combine(directory, "record.json"),
                """
                {
                  "schemaVersion": 7,
                  "id": "v7",
                  "createdAt": "2026-12-05T00:00:00+00:00",
                  "promptVersion": "episode-v3",
                  "projectId": "demo",
                  "episodeId": "episode-1",
                  "artifactType": "episodeDraft",
                  "parentArtifactId": "outline-1",
                  "parentArtifactVersion": 2,
                  "brief": { "title": "Legacy v7" },
                  "draft": {
                    "providerId": "mock",
                    "modelId": "mock-7b",
                    "finishReason": "Stop"
                  },
                  "lint": { "passed": true, "wordCount": 10, "findings": [] }
                }
                """);
            var output = new StringWriter();

            var exitCode = await new RateCommand(store)
                .ExecuteAsync("v7", 4, null, output);

            Assert.Equal(0, exitCode);
            Assert.Contains(
                "scope: project=demo episode=episode-1 artifact=episodeDraft "
                + "identity=- parent=outline-1@v2",
                output.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rates_a_legacy_record_without_lineage_fields()
    {
        var root = NewRoot();
        try
        {
            var store = Store(root);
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

            var exitCode = await new RateCommand(store)
                .ExecuteAsync("legacy", 3, null, output);

            Assert.Equal(0, exitCode);
            Assert.Contains(
                "scope: project=- episode=- artifact=- identity=- parent=-",
                output.ToString(),
                StringComparison.Ordinal);
            var summary = Assert.Single(await store.ReadSummariesAsync());
            Assert.Equal(3, summary.Rating);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reports_an_unknown_record_without_creating_one()
    {
        var root = NewRoot();
        try
        {
            var store = Store(root);

            await Assert.ThrowsAsync<FileNotFoundException>(
                () => new RateCommand(store).ExecuteAsync(
                    "missing", 3, null, new StringWriter()));

            Assert.False(Directory.Exists(root));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static DraftStore Store(string root) =>
        new(
            new DraftStoreOptions { Directory = root },
            new FixedTimeProvider(SampleData.Now));

    private static async Task<StoredDraft> SaveAsync(DraftStore store)
    {
        var brief = SampleData.Brief(length: new EpisodeLength());
        var draft = SampleData.Draft(brief);
        var lint = new DraftLinter().Lint(brief, draft);
        return await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-rate-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
