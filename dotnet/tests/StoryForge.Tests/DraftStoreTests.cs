using System.Text.Json;
using StoryForge.App.Storage;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftStoreTests
{
    [Fact]
    public async Task Writes_the_text_and_a_record_describing_the_run()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);

            Assert.True(File.Exists(stored.TextPath));
            Assert.True(File.Exists(stored.RecordPath));
            Assert.Equal(draft.Text, await File.ReadAllTextAsync(stored.TextPath));
            Assert.Equal(
                Path.TrimEndingDirectorySeparator(Path.GetFullPath(root)),
                Path.GetDirectoryName(stored.Directory));
            Assert.StartsWith("20261206T093000Z-", Path.GetFileName(stored.Directory), StringComparison.Ordinal);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var record = document.RootElement;

            Assert.Equal(DraftRecord.CurrentSchemaVersion, record.GetProperty("schemaVersion").GetInt32());
            Assert.False(record.TryGetProperty("projectId", out _));
            Assert.False(record.TryGetProperty("episodeId", out _));
            Assert.Equal(Path.GetFileName(stored.Directory), record.GetProperty("id").GetString());
            Assert.Equal(
                EpisodePromptBuilder.Version,
                record.GetProperty("promptVersion").GetString());
            Assert.Equal(
                "The Quiet Part",
                record.GetProperty("brief").GetProperty("title").GetString());

            var storedDraft = record.GetProperty("draft");
            Assert.Equal("req_9", storedDraft.GetProperty("requestId").GetString());
            Assert.Equal("mock", storedDraft.GetProperty("providerId").GetString());
            Assert.Equal("mock-7b", storedDraft.GetProperty("modelId").GetString());
            Assert.Equal("Stop", storedDraft.GetProperty("finishReason").GetString());
            Assert.Equal("draft.md", storedDraft.GetProperty("textFile").GetString());
            Assert.Equal(25, storedDraft.GetProperty("usage").GetProperty("totalTokens").GetInt32());
            Assert.Equal(
                12345.6,
                storedDraft.GetProperty("timing").GetProperty("durationMs").GetDouble());
            Assert.Equal(
                456.7,
                storedDraft.GetProperty("timing").GetProperty("firstTokenMs").GetDouble());
            Assert.Equal(
                "2.3.0",
                storedDraft.GetProperty("engine").GetProperty("providerVersion").GetString());
            Assert.Equal(
                "vulkan",
                storedDraft.GetProperty("engine").GetProperty("backend").GetString());
            Assert.Equal(
                "cuda:0",
                storedDraft.GetProperty("engine").GetProperty("device").GetString());

            var storedRequest = record.GetProperty("request");
            Assert.Equal(1680, storedRequest.GetProperty("maxTokens").GetInt32());
            Assert.Equal("mock", storedRequest.GetProperty("providerId").GetString());
            Assert.Equal("mock-7b", storedRequest.GetProperty("modelId").GetString());
            Assert.Equal(0.7, storedRequest.GetProperty("temperature").GetDouble());
            Assert.Equal(42, storedRequest.GetProperty("seed").GetInt32());
            Assert.Equal("abc123", storedRequest.GetProperty("promptHash").GetString());

            var storedLint = record.GetProperty("lint");
            Assert.True(storedLint.GetProperty("passed").GetBoolean());
            Assert.Equal(3, storedLint.GetProperty("wordCount").GetInt32());
            Assert.Empty(storedLint.GetProperty("findings").EnumerateArray());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Writes_project_and_episode_scope_into_the_record()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                projectId: "demo",
                episodeId: "episode-1");

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var record = document.RootElement;

            Assert.Equal(6, record.GetProperty("schemaVersion").GetInt32());
            Assert.Equal("demo", record.GetProperty("projectId").GetString());
            Assert.Equal("episode-1", record.GetProperty("episodeId").GetString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Writes_a_rating_without_touching_the_rest_of_the_record()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var stored = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            var rated = await store.RateAsync(
                stored.Record.Id, 4, "  Tight middle, weak ending.  ");

            Assert.False(File.Exists(stored.RecordPath + ".tmp"));
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var record = document.RootElement;

            var rating = record.GetProperty("rating");
            Assert.Equal(4, rating.GetProperty("score").GetInt32());
            Assert.Equal(
                "Tight middle, weak ending.", rating.GetProperty("notes").GetString());
            Assert.Equal(
                SampleData.Now,
                rating.GetProperty("ratedAt").GetDateTimeOffset());
            Assert.Equal(4, rated.Rating.Score);

            Assert.Equal("The Quiet Part", record.GetProperty("brief").GetProperty("title").GetString());
            Assert.Equal(1680, record.GetProperty("request").GetProperty("maxTokens").GetInt32());
            Assert.Equal(3, record.GetProperty("lint").GetProperty("wordCount").GetInt32());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Replaces_an_existing_rating()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var stored = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            await store.RateAsync(stored.Record.Id, 2, null);
            await store.RateAsync(stored.Record.Id, 5, "On second read.");

            var summary = Assert.Single(await store.ReadSummariesAsync());
            Assert.Equal(5, summary.Rating);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            Assert.Equal(5, document.RootElement
                .GetProperty("rating").GetProperty("score").GetInt32());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_rating_an_unknown_record()
    {
        var store = new DraftStore(
            new DraftStoreOptions { Directory = NewRoot() },
            new FixedTimeProvider(SampleData.Now));

        var exception = await Assert.ThrowsAsync<FileNotFoundException>(
            () => store.RateAsync("missing", 3, null));

        Assert.Contains("missing", exception.Message, StringComparison.Ordinal);
    }

    [Theory]
    [InlineData("..")]
    [InlineData("../escape")]
    [InlineData("sub/dir")]
    public async Task Rejects_a_record_id_that_is_not_a_single_directory(string id)
    {
        var store = new DraftStore(
            new DraftStoreOptions { Directory = NewRoot() },
            new FixedTimeProvider(SampleData.Now));

        await Assert.ThrowsAsync<ArgumentException>(
            () => store.RateAsync(id, 3, null));
    }

    [Fact]
    public async Task Rejects_a_rating_score_outside_the_scale()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var stored = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            await Assert.ThrowsAsync<ArgumentOutOfRangeException>(
                () => store.RateAsync(stored.Record.Id, 6, null));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reads_written_records_as_summaries()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 100));
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);
            var summary = Assert.Single(await store.ReadSummariesAsync());

            Assert.Equal("The Quiet Part", summary.Title);
            Assert.Equal(3, summary.WordCount);
            Assert.Equal(100, summary.TargetWordCount);
            Assert.False(summary.LintPassed);
            Assert.Equal(1, summary.ErrorCount);
            Assert.Equal("Stop", summary.FinishReason);
            Assert.Equal(25, summary.TotalTokens);
            Assert.Equal(1680, summary.MaxTokens);
            Assert.Equal(12345.6, summary.DurationMs);
            Assert.Equal(456.7, summary.FirstTokenMs);
            Assert.Equal("2.3.0", summary.ProviderVersion);
            Assert.Equal("vulkan", summary.Backend);
            Assert.Equal("cuda:0", summary.Device);
            Assert.Equal("mock", summary.ProviderId);
            Assert.Equal("mock-7b", summary.ModelId);
            Assert.Equal(EpisodePromptBuilder.Version, summary.PromptVersion);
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
            Directory.CreateDirectory(root);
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
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var summary = Assert.Single(await store.ReadSummariesAsync());

            Assert.Equal("Legacy", summary.Title);
            Assert.Null(summary.MaxTokens);
            Assert.Null(summary.TotalTokens);
            Assert.Null(summary.TargetWordCount);
            Assert.Null(summary.DurationMs);
            Assert.Null(summary.FirstTokenMs);
            Assert.Null(summary.ProviderVersion);
            Assert.Null(summary.Backend);
            Assert.Null(summary.Device);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_malformed_record_with_its_path()
    {
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "broken");
            Directory.CreateDirectory(directory);
            var path = Path.Combine(directory, "record.json");
            await File.WriteAllTextAsync(path, "{}");
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.ReadSummariesAsync());

            Assert.Contains(path, exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Writes_typed_constraints_into_the_brief_snapshot()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(
                length: new EpisodeLength(),
                bannedTerms: new[] { "ghost" },
                requiredMentions: new[] { "sea salt" },
                maxScenes: 6);
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var storedBrief = document.RootElement.GetProperty("brief");

            Assert.Equal(
                "ghost",
                Assert.Single(storedBrief.GetProperty("bannedTerms").EnumerateArray()).GetString());
            Assert.Equal(
                "sea salt",
                Assert.Single(storedBrief.GetProperty("requiredMentions").EnumerateArray()).GetString());
            Assert.Equal(6, storedBrief.GetProperty("maxScenes").GetInt32());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Writes_lint_findings_into_the_record()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength(targetWords: 100));
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var storedLint = document.RootElement.GetProperty("lint");

            Assert.False(storedLint.GetProperty("passed").GetBoolean());
            var finding = Assert.Single(storedLint.GetProperty("findings").EnumerateArray());
            Assert.Equal("length_too_short", finding.GetProperty("code").GetString());
            Assert.Equal("Error", finding.GetProperty("severity").GetString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Keeps_same_second_runs_in_separate_directories()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var first = await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);
            var second = await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);

            Assert.NotEqual(first.Directory, second.Directory);
            Assert.EndsWith("-2", Path.GetFileName(second.Directory), StringComparison.Ordinal);
            Assert.NotEqual(first.Record.Id, second.Record.Id);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Uses_a_readable_name_when_the_request_id_has_no_letters_or_digits()
    {
        var root = NewRoot();
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief) with { RequestId = "!!!" };
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));

            var stored = await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);

            Assert.Equal("20261206T093000Z-draft", Path.GetFileName(stored.Directory));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void Rejects_an_empty_directory()
    {
        Assert.Throws<ArgumentException>(
            () => new DraftStore(
                new DraftStoreOptions { Directory = " " },
                new FixedTimeProvider(SampleData.Now)));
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
