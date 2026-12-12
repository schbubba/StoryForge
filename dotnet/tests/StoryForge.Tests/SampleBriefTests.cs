using StoryForge.App;
using StoryForge.ShortDrama.Episodes;

namespace StoryForge.Tests;

public sealed class SampleBriefTests
{
    [Fact]
    public async Task Every_sample_brief_parses_and_fits_the_prompt_limit()
    {
        var directory = Path.Combine(AppContext.BaseDirectory, "briefs");
        var paths = Directory.GetFiles(directory, "*.json");
        Assert.NotEmpty(paths);

        var promptBuilder = new EpisodePromptBuilder();
        var validator = new BriefValidator();

        foreach (var path in paths.Order(StringComparer.Ordinal))
        {
            var brief = await BriefFile.ReadAsync(path);
            var messages = promptBuilder.BuildPlan(brief);
            var characters = messages.Sum(message => message.Content?.Length ?? 0);

            Assert.True(
                characters <= EpisodePromptBuilder.MaxPromptCharacters,
                $"{Path.GetFileName(path)} assembles {characters} prompt characters, "
                + $"over the {EpisodePromptBuilder.MaxPromptCharacters} limit");

            var result = await validator.ValidateFileAsync(path);
            Assert.True(
                result.IsValid,
                $"{Path.GetFileName(path)}: "
                + string.Join(
                    "; ",
                    result.Errors.Select(error => $"{error.Field}: {error.Message}")));
            Assert.Equal(characters, result.PromptCharacters);
        }
    }
}
