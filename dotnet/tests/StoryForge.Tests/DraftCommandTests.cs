using StoryForge.App;
using StoryForge.Core.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftCommandTests
{
    private const string BriefJson = """{ "title": "The Quiet Part", "premise": "A dispatcher waits." }""";

    [Fact]
    public async Task Writes_streamed_text_and_reports_the_completed_draft()
    {
        var path = await WriteBriefAsync(BriefJson);
        try
        {
            var brief = BriefFile.Parse(BriefJson);
            var drafting = new FakeDraftingService(new EpisodeDraftEvent[]
            {
                new EpisodeDraftDelta("Hello "),
                new EpisodeDraftDelta("world"),
                new EpisodeDraftCompleted(SampleData.Draft(brief)),
            });
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await new DraftCommand(drafting)
                .ExecuteAsync(path, output, error);

            Assert.Equal(0, exitCode);
            Assert.Equal($"Hello world{Environment.NewLine}", output.ToString());
            Assert.Contains("request=req_9", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("provider=mock", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("model=mock-7b", error.ToString(), StringComparison.Ordinal);
            Assert.Contains("tokens=25", error.ToString(), StringComparison.Ordinal);
            Assert.Equal("The Quiet Part", drafting.LastBrief!.Title);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Fails_when_the_stream_never_reports_a_completed_draft()
    {
        var path = await WriteBriefAsync(BriefJson);
        try
        {
            var drafting = new FakeDraftingService(new EpisodeDraftEvent[]
            {
                new EpisodeDraftDelta("Half a scene"),
            });
            var output = new StringWriter();
            var error = new StringWriter();

            var exitCode = await new DraftCommand(drafting)
                .ExecuteAsync(path, output, error);

            Assert.Equal(1, exitCode);
            Assert.Contains("completed draft", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Rejects_an_unusable_brief_before_drafting()
    {
        var path = await WriteBriefAsync("""{ "title": "No premise" }""");
        try
        {
            var drafting = new FakeDraftingService(Array.Empty<EpisodeDraftEvent>());

            await Assert.ThrowsAsync<ArgumentException>(
                () => new DraftCommand(drafting).ExecuteAsync(path, new StringWriter(), new StringWriter()));
            Assert.Null(drafting.LastBrief);
        }
        finally
        {
            File.Delete(path);
        }
    }

    private static async Task<string> WriteBriefAsync(string json)
    {
        var path = Path.Combine(Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, json);
        return path;
    }
}
