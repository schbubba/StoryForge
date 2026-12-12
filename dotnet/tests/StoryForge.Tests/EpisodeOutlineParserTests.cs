using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class EpisodeOutlineParserTests
{
    [Fact]
    public void Parses_ordered_acts_and_scenes()
    {
        var outline = EpisodeOutlineParser.Parse(SampleData.OutlineJson());

        Assert.Equal("The Quiet Part", outline.Title);
        Assert.Single(outline.Acts);
        var scene = Assert.Single(outline.Acts[0].Scenes);
        Assert.Equal("scene-01", scene.Id);
        Assert.Equal("Mara takes the night call.", scene.Objective);
        Assert.Equal(new[] { "The switchboard hums." }, scene.Beats);
        Assert.Equal(new[] { "mara" }, scene.CharacterIds);
        Assert.Equal(new[] { "The voice is not supernatural." }, scene.Continuity);
    }

    [Fact]
    public void Renders_markdown_with_every_scene()
    {
        var markdown = SampleData.Outline().RenderMarkdown();

        Assert.Contains("# The Quiet Part", markdown, StringComparison.Ordinal);
        Assert.Contains("### scene-01", markdown, StringComparison.Ordinal);
        Assert.Contains("### scene-02", markdown, StringComparison.Ordinal);
        Assert.Contains("Characters: mara", markdown, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_duplicate_scene_ids()
    {
        var json = """
            {
              "title": "T",
              "logline": "L",
              "acts": [{
                "id": "act-01",
                "summary": "S",
                "scenes": [
                  {"id":"scene-01","objective":"A","beats":["b"]},
                  {"id":"scene-01","objective":"B","beats":["b"]}
                ]
              }]
            }
            """;

        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodeOutlineParser.Parse(json));

        Assert.Contains("scene-01", exception.Message, StringComparison.Ordinal);
        Assert.Contains("more than once", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_more_scenes_than_the_brief_allows()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodeOutlineParser.Parse(TwoScenes(), maxScenes: 1));

        Assert.Contains("more than 1", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_unknown_character_reference_with_the_scene_id()
    {
        var outline = EpisodeOutlineParser.Parse(SampleData.OutlineJson());

        var exception = Assert.Throws<InvalidDataException>(
            () => outline.ValidateReferences(
                new HashSet<string>(StringComparer.Ordinal),
                null));

        Assert.Contains("scene-01", exception.Message, StringComparison.Ordinal);
        Assert.Contains("unknown character", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_unknown_prop_reference_with_the_scene_id()
    {
        var outline = SampleData.Outline() with
        {
            Acts = new[]
            {
                SampleData.Outline().Acts[0] with
                {
                    Scenes = new[]
                    {
                        SampleData.Outline().Acts[0].Scenes[0] with
                        {
                            Props = new[] { "tape" },
                        },
                    },
                },
            },
        };

        var exception = Assert.Throws<InvalidDataException>(
            () => outline.ValidateReferences(
                null,
                null,
                new HashSet<string>(StringComparer.Ordinal)));

        Assert.Contains("scene-01", exception.Message, StringComparison.Ordinal);
        Assert.Contains("unknown prop", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_an_outline_without_acts()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodeOutlineParser.Parse(
                """{"title":"T","logline":"L","acts":[]}"""));

        Assert.Contains("acts", exception.Message, StringComparison.OrdinalIgnoreCase);
    }

    [Fact]
    public void Rejects_a_scene_without_beats()
    {
        var json = """
            {
              "title": "T",
              "logline": "L",
              "acts": [{
                "id": "act-01",
                "summary": "S",
                "scenes": [{"id":"scene-01","objective":"A","beats":[]}]
              }]
            }
            """;

        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodeOutlineParser.Parse(json));

        Assert.Contains("beats", exception.Message, StringComparison.Ordinal);
    }

    private static string TwoScenes() => """
        {
          "title": "T",
          "logline": "L",
          "acts": [{
            "id": "act-01",
            "summary": "S",
            "scenes": [
              {"id":"scene-01","objective":"A","beats":["b"]},
              {"id":"scene-02","objective":"B","beats":["b"]}
            ]
          }]
        }
        """;
}
