using System.Text.Json;
using StoryForge.App.Storage;
using StoryForge.Core.Drafts;
using StoryForge.Core.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class DraftStoreStageTests
{
    [Fact]
    public async Task Completes_a_plan_stage_in_the_same_directory_and_records_both_stages()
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

            var planStage = await store.SavePlanStageAsync(plan.Output, plan.Provenance);
            var stages = new[]
            {
                plan.Provenance,
                GenerationStageProvenance.ForDraft(draft, EpisodePromptBuilder.Version),
            };
            var stored = await store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                DraftRecordScope.Flat,
                planStage,
                stages);

            Assert.Equal(planStage.Directory, stored.Directory);
            Assert.Single(Directory.GetDirectories(root));
            Assert.True(File.Exists(planStage.StagePath));
            Assert.True(File.Exists(Path.Combine(stored.Directory, "outline.md")));
            Assert.True(File.Exists(Path.Combine(stored.Directory, "draft.md")));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.RecordPath));
            var recorded = document.RootElement.GetProperty("stages").EnumerateArray().ToArray();
            Assert.Equal(2, recorded.Length);
            Assert.Equal("Plan", recorded[0].GetProperty("stage").GetString());
            Assert.Equal(
                EpisodePromptBuilder.PlanVersion,
                recorded[0].GetProperty("promptVersion").GetString());
            Assert.Equal("Draft", recorded[1].GetProperty("stage").GetString());
            Assert.Equal(
                EpisodePromptBuilder.Version,
                recorded[1].GetProperty("promptVersion").GetString());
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
                store.SavePlanStageAsync(plan.Output, plan.Provenance, cancellation.Token));

            Assert.Empty(Directory.GetFileSystemEntries(root));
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
