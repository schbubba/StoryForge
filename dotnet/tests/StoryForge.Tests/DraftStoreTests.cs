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

            Assert.Equal(1, record.GetProperty("schemaVersion").GetInt32());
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
