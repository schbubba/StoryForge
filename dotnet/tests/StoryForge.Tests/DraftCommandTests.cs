using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftCommandTests
{
    private const string BriefJson = """{ "title": "The Quiet Part", "premise": "A dispatcher waits." }""";

    [Fact]
    public async Task Writes_streamed_text_saves_a_record_and_reports_lint()
    {
        var briefPath = await WriteBriefAsync(BriefJson);
        var (command, root) = CreateCommand(new FakeDraftingService(new EpisodeDraftEvent[]
        {
            new EpisodeDraftDelta("Hello "),
            new EpisodeDraftDelta("world"),
            new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
        }));
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal($"Hello world{Environment.NewLine}", output.ToString());

            var diagnostics = error.ToString();
            Assert.Contains("record=", diagnostics, StringComparison.Ordinal);
            Assert.Contains(
                "lint: passed words=3 target=none findings=0",
                diagnostics,
                StringComparison.Ordinal);
            Assert.Contains("request=req_9", diagnostics, StringComparison.Ordinal);
            Assert.Contains("provider=mock", diagnostics, StringComparison.Ordinal);
            Assert.Contains("model=mock-7b", diagnostics, StringComparison.Ordinal);
            Assert.Contains("tokens=25", diagnostics, StringComparison.Ordinal);

            var draftDirectory = Assert.Single(Directory.GetDirectories(root));
            Assert.True(File.Exists(Path.Combine(draftDirectory, "draft.md")));
            Assert.True(File.Exists(Path.Combine(draftDirectory, "record.json")));
            Assert.Contains(
                draftDirectory,
                diagnostics,
                StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Passes_provider_and_model_selection_to_the_drafting_service()
    {
        var briefPath = await WriteBriefAsync(BriefJson);
        var drafting = new FakeDraftingService(new EpisodeDraftEvent[]
        {
            new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
        });
        var (command, root) = CreateCommand(drafting);
        try
        {
            var target = new InferenceTarget("colibri", "inkling-2-mini-colibri");

            var exitCode = await command.ExecuteAsync(
                briefPath, target, new StringWriter(), new StringWriter());

            Assert.Equal(0, exitCode);
            Assert.Equal("colibri", drafting.LastTarget!.ProviderId);
            Assert.Equal("inkling-2-mini-colibri", drafting.LastTarget.ModelId);
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Saves_a_record_even_when_lint_fails()
    {
        var briefPath = await WriteBriefAsync(
            """{ "title": "The Quiet Part", "premise": "A dispatcher waits.", "cast": [ { "name": "Sam Okafor" } ] }""");
        var (command, root) = CreateCommand(new FakeDraftingService(new EpisodeDraftEvent[]
        {
            new EpisodeDraftCompleted(SampleData.Draft(BriefFile.Parse(BriefJson))),
        }));
        try
        {
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, new StringWriter(), error);

            Assert.Equal(0, exitCode);
            Assert.Contains("lint: failed", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("cast_missing", error.ToString(), StringComparison.Ordinal);
            Assert.Single(Directory.GetDirectories(root));
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Fails_when_the_stream_never_reports_a_completed_draft()
    {
        var briefPath = await WriteBriefAsync(BriefJson);
        var (command, root) = CreateCommand(new FakeDraftingService(new EpisodeDraftEvent[]
        {
            new EpisodeDraftDelta("Half a scene"),
        }));
        try
        {
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await command.ExecuteAsync(briefPath, output, error);

            Assert.Equal(1, exitCode);
            Assert.Contains("completed draft", error.ToString(), StringComparison.Ordinal);
            Assert.False(Directory.Exists(root));
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_unusable_brief_before_drafting()
    {
        var briefPath = await WriteBriefAsync("""{ "title": "No premise" }""");
        var drafting = new FakeDraftingService(Array.Empty<EpisodeDraftEvent>());
        var (command, root) = CreateCommand(drafting);
        try
        {
            await Assert.ThrowsAsync<ArgumentException>(
                () => command.ExecuteAsync(briefPath, new StringWriter(), new StringWriter()));
            Assert.Null(drafting.LastBrief);
        }
        finally
        {
            File.Delete(briefPath);
            DeleteRoot(root);
        }
    }

    private static (DraftCommand Command, string Root) CreateCommand(
        FakeDraftingService drafting)
    {
        var root = Path.Combine(Path.GetTempPath(), $"storyforge-drafts-{Guid.NewGuid():N}");
        var store = new DraftStore(
            new DraftStoreOptions { Directory = root },
            new FixedTimeProvider(SampleData.Now));

        return (new DraftCommand(drafting, new DraftLinter(), store), root);
    }

    private static async Task<string> WriteBriefAsync(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, json);
        return path;
    }

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
