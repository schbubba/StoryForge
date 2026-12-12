using System.Text.Json;
using StoryForge.App.Storage;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftStoreStageTests
{
    [Fact]
    public async Task Completes_a_plan_stage_in_the_same_directory()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-stages-{Guid.NewGuid():N}");
        try
        {
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var plan = SampleData.PlanStage();

            var planStage = await store.SavePlanStageAsync(plan.Artifacts, plan.Provenance);
            var stored = await store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                DraftRecordScope.Flat,
                planStage);

            Assert.Equal(planStage.Directory, stored.Directory);
            Assert.Single(Directory.GetDirectories(root));
            Assert.True(File.Exists(planStage.StagePath));
            Assert.True(File.Exists(Path.Combine(stored.Directory, "outline.md")));
            Assert.True(File.Exists(Path.Combine(stored.Directory, "draft.md")));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            Assert.False(document.RootElement.TryGetProperty("stages", out _));
            using var planDocument = JsonDocument.Parse(
                await File.ReadAllTextAsync(planStage.StagePath));
            Assert.Equal("Plan", planDocument.RootElement.GetProperty("stage").GetString());
            Assert.Equal(
                EpisodePromptBuilder.PlanVersion,
                planDocument.RootElement.GetProperty("promptVersion").GetString());
        }
        finally
        {
            if (Directory.Exists(root))
            {
                Directory.Delete(root, recursive: true);
            }
        }
    }

    [Fact]
    public async Task A_cancelled_plan_stage_leaves_no_partial_directory()
    {
        var root = Path.Combine(
            Path.GetTempPath(), $"storyforge-stages-{Guid.NewGuid():N}");
        try
        {
            var store = new DraftStore(
                new DraftStoreOptions { Directory = root },
                new FixedTimeProvider(SampleData.Now));
            var plan = SampleData.PlanStage();
            using var cancellation = new CancellationTokenSource();
            cancellation.Cancel();

            await Assert.ThrowsAnyAsync<OperationCanceledException>(() =>
                store.SavePlanStageAsync(plan.Artifacts, plan.Provenance, cancellation.Token));

            Assert.False(Directory.Exists(root));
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
