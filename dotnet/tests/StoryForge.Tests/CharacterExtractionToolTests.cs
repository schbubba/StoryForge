using System.Text.Json;
using StoryForge.ShortDrama.Story;
using StoryForge.ShortDrama.Tools;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class CharacterExtractionToolTests
{
    [Fact]
    public async Task Extracts_canon_names_with_mention_counts_and_evidence()
    {
        var tool = new CharacterExtractionTool();
        var request = Request(
            "Mara waits at the switchboard. Marathon is not a name. Jonas calls Mara.");

        var output = await tool.RunAsync(request);

        using var document = JsonDocument.Parse(output.ResultJson);
        var characters = document.RootElement.GetProperty("characters")
            .EnumerateArray()
            .ToArray();
        Assert.Equal(2, characters.Length);
        Assert.Equal("mara", characters[0].GetProperty("id").GetString());
        Assert.Equal(2, characters[0].GetProperty("mentions").GetInt32());
        Assert.Equal(2, characters[0].GetProperty("evidence").GetArrayLength());
        Assert.Equal("jonas", characters[1].GetProperty("id").GetString());
        Assert.Equal(1, characters[1].GetProperty("mentions").GetInt32());
        Assert.Contains("Found 2 canon character(s)", output.Summary);
    }

    [Fact]
    public async Task Reports_when_no_canon_character_is_mentioned()
    {
        var output = await new CharacterExtractionTool().RunAsync(Request("The room is empty."));

        using var document = JsonDocument.Parse(output.ResultJson);
        Assert.Equal(0, document.RootElement.GetProperty("characters").GetArrayLength());
        Assert.Equal("No canon characters were mentioned.", output.Summary);
    }

    [Fact]
    public async Task Runner_returns_a_failed_result_instead_of_throwing()
    {
        var runner = new StoryToolRunner(new FixedTimeProvider(SampleData.Now));

        var run = await runner.RunAsync(
            new ThrowingTool(), Request("Mara waits."));
        var result = run.Result;

        Assert.Equal(StoryToolStatus.Failed, result.Status);
        Assert.NotNull(result.Error);
        Assert.Equal("tool_failed", result.Error!.Code);
        Assert.Equal("character-extraction", result.Provenance.ToolId);
    }

    internal static StoryToolRequest Request(string text) =>
        new()
        {
            ProjectId = "demo",
            EpisodeId = "episode-1",
            Inputs = new[]
            {
                new StoryToolInput
                {
                    ArtifactId = "episode-1:episodeDraft",
                    Version = 1,
                    ArtifactType = "episodeDraft",
                    ContentHash = new string('a', 64),
                },
            },
            Text = text,
            Bible = StoryBible.Create(new[]
            {
                Character.Create("mara", "Mara", SampleData.Now),
                Character.Create("jonas", "Jonas", SampleData.Now),
            }),
        };

    private sealed class ThrowingTool : IStoryTool
    {
        public StoryToolDescriptor Descriptor { get; } = StoryToolDescriptor.Create(
            "character-extraction",
            "1",
            "A test tool that fails.",
            new[] { "read-only" });

        public Task<StoryToolOutput> RunAsync(
            StoryToolRequest request,
            CancellationToken cancellationToken = default) =>
            throw new InvalidOperationException("synthetic failure");
    }
}
