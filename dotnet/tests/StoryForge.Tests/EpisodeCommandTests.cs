using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Context;
using StoryForge.Core.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class EpisodeCommandTests
{
    [Fact]
    public async Task Outline_writes_a_draft_outline_and_prints_its_directory()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var command = new EpisodeCommand(new FakeOutlineService(), TimeProvider.System);
            var output = new StringWriter();

            var code = await command.OutlineAsync(
                SampleData.Brief(),
                new InferenceTarget(),
                store,
                DraftRecordScope.Flat,
                context: null,
                output);

            Assert.Equal(0, code);
            Assert.Contains("status=draft", output.ToString(), StringComparison.Ordinal);
            Assert.Contains("outline=", output.ToString(), StringComparison.Ordinal);
            Assert.Single(Directory.GetDirectories(root));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Plan_refuses_a_draft_outline()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            var command = new EpisodeCommand(new FakeOutlineService(), TimeProvider.System);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.PlanAsync(stored.Directory, store, TextWriter.Null));

            Assert.Contains("approve it", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Approve_then_plan_writes_the_scene_plan()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            var command = new EpisodeCommand(new FakeOutlineService(), TimeProvider.System);
            var approvalOutput = new StringWriter();
            var planOutput = new StringWriter();

            await command.ApproveAsync(
                stored.Directory, "reviewer", "Approved.", store, approvalOutput);
            var code = await command.PlanAsync(stored.Directory, store, planOutput);

            Assert.Equal(0, code);
            Assert.Contains("status=approved", approvalOutput.ToString(), StringComparison.Ordinal);
            Assert.Contains("scenes=2", planOutput.ToString(), StringComparison.Ordinal);
            Assert.True(File.Exists(Path.Combine(stored.Directory, "scene-plan.json")));
            Assert.True(File.Exists(Path.Combine(stored.Directory, "scene-plan.md")));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static DraftStore NewStore(string root) =>
        new(
            new DraftStoreOptions { Directory = root },
            new FixedTimeProvider(SampleData.Now));

    private static async Task<StoredEpisodeOutline> SaveOutlineAsync(DraftStore store) =>
        await store.SaveOutlineStageAsync(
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

    private sealed class FakeOutlineService : IEpisodeOutlineService
    {
        public Task<EpisodeOutlineStageResult> GenerateAsync(
            EpisodeBrief brief,
            InferenceTarget? target = null,
            EpisodeContextBundle? context = null,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(new EpisodeOutlineStageResult(
                SampleData.Outline(),
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.Outline,
                    EpisodePromptBuilder.OutlineVersion,
                    new string('a', 64),
                    SampleData.Now,
                    new[] { ArtifactTypes.Outline }),
                new[] { "mara" },
                Array.Empty<string>(),
                Array.Empty<string>()));
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-episode-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
