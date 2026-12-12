using StoryForge.App;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.Tests;

public sealed class ValidateCommandTests
{
    [Fact]
    public async Task Prints_a_control_sequence_in_a_term_as_inert_text()
    {
        var briefPath = Path.Combine(
            Path.GetTempPath(), $"storyforge-brief-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(
            briefPath,
            "{ \"title\": \"Solo\", \"premise\": \"One room.\", "
            + "\"bannedTerms\": [\"evil\\u001b[2J\"], "
            + "\"requiredMentions\": [\"evil\\u001b[2J\"] }");
        try
        {
            var output = new StringWriter();

            var exitCode = await new ValidateCommand(new BriefValidator())
                .ExecuteAsync(briefPath, output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.DoesNotContain('\u001b', report);
            Assert.Contains("evil[2J", report, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Reports_every_bad_field_with_its_path()
    {
        var briefPath = await WriteBriefAsync(
            """
            {
              "title": "",
              "premise": "A dispatcher waits.",
              "targetMinutes": 0,
              "constraints": ["Fine", "  "],
              "cast": [{ "role": "Lead" }],
              "bannedTerms": ["ghost"],
              "requiredMentions": ["GHOST"],
              "maxScenes": 201
            }
            """);
        try
        {
            var output = new StringWriter();

            var exitCode = await new ValidateCommand(new BriefValidator())
                .ExecuteAsync(briefPath, output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains("  title: Title is required.", report, StringComparison.Ordinal);
            Assert.Contains(
                "  targetMinutes: must be a positive integer.",
                report,
                StringComparison.Ordinal);
            Assert.Contains(
                "  constraints[1]: must not be empty.",
                report,
                StringComparison.Ordinal);
            Assert.Contains(
                "  cast[0].name: Cast member name is required.",
                report,
                StringComparison.Ordinal);
            Assert.Contains(
                "  requiredMentions: 'GHOST' cannot be both banned and required.",
                report,
                StringComparison.Ordinal);
            Assert.Contains(
                "  maxScenes: must be between 1 and 200.",
                report,
                StringComparison.Ordinal);
            Assert.Contains("validate: failed (6 errors)", report, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Reports_an_over_limit_length_under_the_written_field()
    {
        var briefPath = await WriteBriefAsync(
            """
            {
              "title": "Solo",
              "premise": "One room.",
              "targetMinutes": 2147483647
            }
            """);
        try
        {
            var output = new StringWriter();

            var exitCode = await new ValidateCommand(new BriefValidator())
                .ExecuteAsync(briefPath, output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains(
                "  targetMinutes: TargetMinutes must be 1440 or less",
                report,
                StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Reports_an_over_limit_word_target_under_the_written_field()
    {
        var briefPath = await WriteBriefAsync(
            """
            {
              "title": "Solo",
              "premise": "One room.",
              "targetWords": 2147483647
            }
            """);
        try
        {
            var output = new StringWriter();

            var exitCode = await new ValidateCommand(new BriefValidator())
                .ExecuteAsync(briefPath, output);

            Assert.Equal(3, exitCode);
            Assert.Contains(
                "  targetWords: TargetWords must be 201600 or less",
                output.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Reports_an_over_limit_prompt_as_a_field_error()
    {
        var constraints = string.Join(
            ", ",
            Enumerable.Range(0, EpisodeBrief.MaxConstraints)
                .Select(_ => $"\"{new string('c', EpisodeBrief.ConstraintMaxLength)}\""));
        var briefPath = await WriteBriefAsync(
            "{"
            + $"\"title\":\"{new string('t', EpisodeBrief.TitleMaxLength)}\","
            + $"\"premise\":\"{new string('p', EpisodeBrief.PremiseMaxLength)}\","
            + $"\"tone\":\"{new string('o', EpisodeBrief.ToneMaxLength)}\","
            + $"\"constraints\":[{constraints}]"
            + "}");
        try
        {
            var output = new StringWriter();

            var exitCode = await new ValidateCommand(new BriefValidator())
                .ExecuteAsync(briefPath, output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains("  prompt: The assembled prompt is ", report, StringComparison.Ordinal);
            Assert.Contains(
                $"the limit is {EpisodePromptBuilder.MaxPromptCharacters}",
                report,
                StringComparison.Ordinal);
            Assert.Contains("validate: failed (1 error)", report, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task Reports_malformed_json_with_a_location()
    {
        var briefPath = await WriteBriefAsync("{ not json");
        try
        {
            var output = new StringWriter();

            var exitCode = await new ValidateCommand(new BriefValidator())
                .ExecuteAsync(briefPath, output);

            Assert.Equal(3, exitCode);
            var report = output.ToString();
            Assert.Contains("  json: The brief is not valid JSON", report, StringComparison.Ordinal);
            Assert.Contains("line 1, position", report, StringComparison.Ordinal);
            Assert.Contains("validate: failed (1 error)", report, StringComparison.Ordinal);
        }
        finally
        {
            File.Delete(briefPath);
        }
    }

    [Fact]
    public async Task A_sample_brief_reports_its_planning_prompt_size()
    {
        var briefPath = Path.Combine(AppContext.BaseDirectory, "briefs", "example.json");
        var brief = await BriefFile.ReadAsync(briefPath);
        var planningPrompt = new EpisodePromptBuilder().BuildPlan(brief);
        var planningCharacters = planningPrompt.Sum(message => message.Content?.Length ?? 0);
        var draftCharacters = new EpisodePromptBuilder()
            .Build(brief)
            .Sum(message => message.Content?.Length ?? 0);
        var output = new StringWriter();

        var exitCode = await new ValidateCommand(new BriefValidator())
            .ExecuteAsync(briefPath, output);

        Assert.Equal(0, exitCode);
        var report = output.ToString();
        Assert.Contains("title: The Quiet Part", report, StringComparison.Ordinal);
        Assert.True(
            planningCharacters > draftCharacters,
            "The planning prompt should be larger than the bare drafting prompt.");
        Assert.Contains(
            $"prompt: {planningCharacters} characters "
            + $"(limit {EpisodePromptBuilder.MaxPromptCharacters})",
            report,
            StringComparison.Ordinal);
        Assert.Contains("validate: ok", report, StringComparison.Ordinal);
    }

    private static async Task<string> WriteBriefAsync(string json)
    {
        var path = Path.Combine(
            Path.GetTempPath(), $"storyforge-validate-{Guid.NewGuid():N}.json");
        await File.WriteAllTextAsync(path, json);
        return path;
    }
}
