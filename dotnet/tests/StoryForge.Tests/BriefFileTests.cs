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
    public void Reads_cast_members_in_order_with_optional_parts()
    {
        const string Json =
            """
            {
              "title": "The Quiet Part",
              "premise": "A dispatcher takes a call.",
              "cast": [
                { "name": "Mara Vance", "role": "Dispatcher", "description": "Patient with strangers." },
                { "name": "Ellis" },
                { "name": "Ruth", "role": "Supervisor" }
              ]
            }
            """;

        var cast = BriefFile.Parse(Json).Cast;

        Assert.Equal(new[] { "Mara Vance", "Ellis", "Ruth" }, cast.Select(member => member.Name).ToArray());
        Assert.Equal("Dispatcher", cast[0].Role);
        Assert.Equal("Patient with strangers.", cast[0].Description);
        Assert.Null(cast[1].Role);
        Assert.Null(cast[1].Description);
        Assert.Equal("Supervisor", cast[2].Role);
    }

    [Fact]
    public void Reads_typed_constraints()
    {
        const string Json =
            """
            {
              "title": "Salt",
              "premise": "Two sisters and a jar.",
              "bannedTerms": ["ghost", "afterlife"],
              "requiredMentions": ["sea salt"],
              "maxScenes": 8
            }
            """;

        var brief = BriefFile.Parse(Json);

        Assert.Equal(new[] { "ghost", "afterlife" }, brief.BannedTerms.ToArray());
        Assert.Equal(new[] { "sea salt" }, brief.RequiredMentions.ToArray());
        Assert.Equal(8, brief.MaxScenes);
    }

    [Fact]
    public void Leaves_cast_empty_when_the_file_has_none()
    {
        Assert.Empty(BriefFile.Parse("""{ "title": "Solo", "premise": "One room." }""").Cast);
    }

    [Fact]
    public void Rejects_a_cast_entry_without_a_name()
    {
        const string Json =
            """{ "title": "Solo", "premise": "One room.", "cast": [ { "role": "Lead" } ] }""";

        var exception = Assert.Throws<ArgumentException>(() => BriefFile.Parse(Json));
        Assert.Contains("Cast member name is required", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_null_cast_entry()
    {
        const string Json =
            """{ "title": "Solo", "premise": "One room.", "cast": [ null ] }""";

        var exception = Assert.Throws<ArgumentException>(() => BriefFile.Parse(Json));
        Assert.Contains("must be an object", exception.Message, StringComparison.Ordinal);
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
    public void Rejects_a_runtime_above_the_supported_maximum()
    {
        var error = Assert.Throws<ArgumentOutOfRangeException>(() => BriefFile.Parse(
            """{ "title": "Solo", "premise": "One room.", "targetMinutes": 2147483647 }"""));

        Assert.Contains("24 hours", error.Message, StringComparison.Ordinal);
    }

    [Fact]
    public void Rejects_a_word_target_above_the_supported_maximum()
    {
        Assert.Throws<ArgumentOutOfRangeException>(() => BriefFile.Parse(
            """{ "title": "Solo", "premise": "One room.", "targetWords": 2147483647 }"""));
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

    [Fact]
    public async Task Rejects_a_brief_larger_than_the_limit()
    {
        var path = Path.Combine(
            Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        try
        {
            // Sparse, so the test does not write a megabyte to prove a cap.
            await using (var stream = new FileStream(path, FileMode.CreateNew))
            {
                stream.SetLength(BriefFile.MaxBytes + 1);
            }

            var error = await Assert.ThrowsAsync<ArgumentException>(
                () => BriefFile.ReadAsync(path));

            Assert.Contains("1 MiB", error.Message, StringComparison.Ordinal);
            Assert.Contains(path, error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Validator_rejects_the_same_oversized_brief()
    {
        var path = Path.Combine(
            Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        try
        {
            await using (var stream = new FileStream(path, FileMode.CreateNew))
            {
                stream.SetLength(BriefFile.MaxBytes + 1);
            }

            var error = await Assert.ThrowsAsync<ArgumentException>(
                () => new BriefValidator().ValidateFileAsync(path));

            Assert.Contains("1 MiB", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Reads_a_utf16_brief_like_a_whole_file_read_did()
    {
        var path = Path.Combine(
            Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(
                path,
                """{ "title": "Solo", "premise": "One room." }""",
                new System.Text.UnicodeEncoding(
                    bigEndian: false, byteOrderMark: true));

            var brief = await BriefFile.ReadAsync(path);
            var result = await new BriefValidator().ValidateFileAsync(path);

            Assert.Equal("Solo", brief.Title);
            Assert.True(result.IsValid);
        }
        finally
        {
            File.Delete(path);
        }
    }

    [Fact]
    public async Task Reads_a_file_with_a_byte_order_mark()
    {
        var path = Path.Combine(
            Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        try
        {
            await File.WriteAllTextAsync(
                path,
                """{ "title": "Solo", "premise": "One room." }""",
                new System.Text.UTF8Encoding(encoderShouldEmitUTF8Identifier: true));

            var brief = await BriefFile.ReadAsync(path);

            Assert.Equal("Solo", brief.Title);
        }
        finally
        {
            File.Delete(path);
        }
    }
}
