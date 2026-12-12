using StoryForge.ShortDrama.Episodes;

namespace StoryForge.Tests;

public sealed class EpisodePlanParserTests
{
    [Fact]
    public void Parses_a_plan_wrapped_in_a_code_fence()
    {
        var plan = EpisodePlanParser.Parse(
            """
            ```json
            {
              "outline": "  A concise outline.  ",
              "scenes": ["  First scene.  ", "Second scene."]
            }
            ```
            """);

        Assert.Equal("A concise outline.", plan.Outline);
        Assert.Equal(new[] { "First scene.", "Second scene." }, plan.Scenes);
    }

    [Fact]
    public void Rejects_invalid_json()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodePlanParser.Parse("not json"));

        Assert.Contains("not valid JSON", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_plan_without_an_outline()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodePlanParser.Parse("""{ "scenes": ["One."] }"""));

        Assert.Contains("no outline", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_plan_with_too_many_scenes()
    {
        var scenes = string.Join(
            ",",
            Enumerable.Repeat("\"One.\"", EpisodePlanParser.MaxScenes + 1));

        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodePlanParser.Parse(
                $"{{ \"outline\": \"Outline.\", \"scenes\": [{scenes}] }}"));

        Assert.Contains("at most", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_plan_without_scene_text()
    {
        var exception = Assert.Throws<InvalidDataException>(
            () => EpisodePlanParser.Parse("""{ "outline": "Outline.", "scenes": ["One.", " "] }"""));

        Assert.Contains("scene 2", exception.Message, StringComparison.Ordinal);
    }
}
