using StoryForge.App;

namespace StoryForge.Tests;

public sealed class BriefFileTests
{
    [Fact]
    public void Reads_every_supported_field()
    {
        const string Json =
            """
            {
              "title": "The Quiet Part",
              "premise": "A dispatcher takes a call.",
              "tone": "Grounded.",
              "targetMinutes": 8,
              "targetWords": 1200,
              "constraints": ["No ghosts.", "No resolution."]
            }
            """;

        var brief = BriefFile.Parse(Json);

        Assert.Equal("The Quiet Part", brief.Title);
        Assert.Equal("A dispatcher takes a call.", brief.Premise);
        Assert.Equal("Grounded.", brief.Tone);
        Assert.Equal(8, brief.Length!.TargetMinutes);
        Assert.Equal(1200, brief.Length.TargetWords);
        Assert.Equal(new[] { "No ghosts.", "No resolution." }, brief.Constraints.ToArray());
    }

    [Fact]
    public void Matches_property_names_case_insensitively_and_ignores_unknown_ones()
    {
        const string Json =
            """
            {
              "Title": "Solo",
              "Premise": "One room.",
              "unexpected": { "nested": true }
            }
            """;

        var brief = BriefFile.Parse(Json);

        Assert.Equal("Solo", brief.Title);
        Assert.Equal("One room.", brief.Premise);
    }

    [Fact]
    public void Tolerates_comments_and_trailing_commas()
    {
        const string Json =
            """
            {
              // The author's note stays in the file.
              "title": "Solo",
              "premise": "One room.",
            }
            """;

        Assert.Equal("Solo", BriefFile.Parse(Json).Title);
    }

    [Fact]
    public void Leaves_length_null_when_neither_form_is_given()
    {
        var brief = BriefFile.Parse("""{ "title": "Solo", "premise": "One room." }""");

        Assert.Null(brief.Length);
    }

    [Fact]
    public void Sets_only_the_length_field_that_was_given()
    {
        var brief = BriefFile.Parse(
            """{ "title": "Solo", "premise": "One room.", "targetWords": 600 }""");

        Assert.Null(brief.Length!.TargetMinutes);
        Assert.Equal(600, brief.Length.TargetWords);
    }

    [Theory]
    [InlineData("""{ "premise": "One room." }""")]
    [InlineData("""{ "title": "Solo" }""")]
    [InlineData("{}")]
    public void Rejects_a_brief_that_is_missing_a_required_field(string json)
    {
        Assert.Throws<ArgumentException>(() => BriefFile.Parse(json));
    }

    [Fact]
    public void Rejects_malformed_json()
    {
        Assert.Throws<System.Text.Json.JsonException>(() => BriefFile.Parse("{ not json"));
    }

    [Fact]
    public void Rejects_blank_input()
    {
        Assert.Throws<ArgumentException>(() => BriefFile.Parse("   "));
    }
}
