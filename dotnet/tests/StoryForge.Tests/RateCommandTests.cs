using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;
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
