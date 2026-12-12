using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ApplicationEpisodeTests
{
    [Fact]
    public async Task Episode_plan_refuses_an_unapproved_outline_with_exit_three()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-episode-app-{Guid.NewGuid():N}");
        try
        {
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var stored = await store.SaveOutlineStageAsync(
                SampleData.Brief(),
                SampleData.Outline(),
                OutlineReview.Draft,
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.Outline,
                    EpisodePromptBuilder.OutlineVersion,
                    new string('a', 64),
                    SampleData.Now,
                    new[] { ArtifactTypes.Outline }),
                DraftRecordScope.Flat,
                new[] { "mara" },
                Array.Empty<string>(),
                Array.Empty<string>());
            var output = new StringWriter();
            var error = new StringWriter();

            var code = await Application.RunAsync(
                new[]
                {
                    "episode", "plan", "--id", Path.GetFileName(stored.Directory), "--drafts", root,
                },
                output,
                error);

            Assert.Equal(3, code);
            Assert.Contains("approve it", error.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }
}
