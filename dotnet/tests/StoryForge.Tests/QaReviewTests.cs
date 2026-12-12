using StoryForge.App;
using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Qa;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class QaReviewTests
{
    [Fact]
    public async Task Approves_the_current_hash_and_unlocks_the_gate()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var saved = await SaveDraftAsync(store);
            var command = NewCommand();

            var reviewCode = await command.ReviewAsync(
                store,
                saved.Record.Id,
                sceneId: null,
                QaReviewDecision.Approved,
                "editor",
                "Ready.",
                TextWriter.Null);
            var status = new StringWriter();
            var gate = new StringWriter();

            Assert.Equal(0, reviewCode);
            Assert.Equal(0, await command.StatusAsync(
                store, saved.Record.Id, sceneId: null, status));
            Assert.Contains("status=approved current=true", status.ToString(), StringComparison.Ordinal);
            Assert.Equal(0, await command.GateAsync(
                store, saved.Record.Id, sceneId: null, gate));
            Assert.Contains("gate=approved", gate.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_later_decision_wins_and_rejection_keeps_its_reason()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var saved = await SaveDraftAsync(store);
            var command = NewCommand();

            await command.ReviewAsync(
                store, saved.Record.Id, null, QaReviewDecision.Approved,
                "editor", null, TextWriter.Null);
            await command.ReviewAsync(
                store, saved.Record.Id, null, QaReviewDecision.Rejected,
                "editor", "The ending is unresolved.", TextWriter.Null);
            var status = new StringWriter();
            var gate = new StringWriter();

            Assert.Equal(0, await command.StatusAsync(store, saved.Record.Id, null, status));
            Assert.Contains("status=rejected current=true", status.ToString(), StringComparison.Ordinal);
            Assert.Contains("revision-requested=true", status.ToString(), StringComparison.Ordinal);
            Assert.Contains("The ending is unresolved.", status.ToString(), StringComparison.Ordinal);
            Assert.Equal(3, await command.GateAsync(store, saved.Record.Id, null, gate));
            Assert.Contains("gate=blocked", gate.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Regeneration_makes_the_old_approval_stale_and_blocks_the_gate()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var saved = await SaveDraftAsync(store);
            var command = NewCommand();
            await command.ReviewAsync(
                store, saved.Record.Id, null, QaReviewDecision.Approved,
                "editor", null, TextWriter.Null);

            await File.WriteAllTextAsync(
                saved.TextPath, "A different ending changes the artifact.");

            var status = new StringWriter();
            var gate = new StringWriter();
            Assert.Equal(0, await command.StatusAsync(store, saved.Record.Id, null, status));
            Assert.Contains("status=stale previous=approved", status.ToString(), StringComparison.Ordinal);
            Assert.Contains("current=false", status.ToString(), StringComparison.Ordinal);
            Assert.Equal(3, await command.GateAsync(store, saved.Record.Id, null, gate));
            Assert.Contains("different content", gate.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Pending_artifact_has_no_approval()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var saved = await SaveDraftAsync(store);
            var command = NewCommand();
            var status = new StringWriter();
            var gate = new StringWriter();

            Assert.Equal(0, await command.StatusAsync(store, saved.Record.Id, null, status));
            Assert.Contains("status=pending current=false", status.ToString(), StringComparison.Ordinal);
            Assert.Equal(3, await command.GateAsync(store, saved.Record.Id, null, gate));
            Assert.Contains("no review", gate.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void Rejection_and_revision_require_notes()
    {
        var hash = new string('a', 64);

        var rejected = Assert.Throws<ArgumentException>(() => QaReview.Create(
            "artifact", hash, QaReviewDecision.Rejected, "editor", SampleData.Now));
        var revision = Assert.Throws<ArgumentException>(() => QaReview.Create(
            "artifact", hash, QaReviewDecision.RevisionRequested, "editor", SampleData.Now));

        Assert.Contains("requires notes", rejected.Message, StringComparison.Ordinal);
        Assert.Contains("requires notes", revision.Message, StringComparison.Ordinal);

        var decision = QaReview.Create(
            "artifact", hash, QaReviewDecision.Rejected, "editor", SampleData.Now,
            "Needs work.");
        Assert.True(decision.RevisionRequested);
    }

    [Fact]
    public async Task Review_command_rejects_a_rejection_without_notes()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var saved = await SaveDraftAsync(store);
            var command = NewCommand();

            await Assert.ThrowsAsync<ArgumentException>(
                () => command.ReviewAsync(
                    store, saved.Record.Id, null, QaReviewDecision.Rejected,
                    "editor", null, TextWriter.Null));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Reviews_one_generated_scene_by_its_scene_id()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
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
            var approved = await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var plan = EpisodeScenePlanBuilder.Create(
                approved.Outline,
                approved.Brief,
                approved.AllowedCharacterIds.ToHashSet(StringComparer.Ordinal),
                approved.AllowedLocationIds.ToHashSet(StringComparer.Ordinal));
            await store.SaveScenePlanAsync(
                approved,
                plan,
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.ScenePlan,
                    EpisodePromptBuilder.ScenePlanVersion,
                    new string('b', 64),
                    SampleData.Now,
                    new[] { ArtifactTypes.ScenePlan }));
            var scene = plan.Scenes[0];
            await store.SaveSceneAsync(
                approved,
                scene,
                SampleData.Draft(approved.Brief) with
                {
                    Text = "The switchboard hums.",
                    PromptHash = new string('c', 64),
                },
                GenerationStageProvenance.ForDeterministic(
                    GenerationStageKind.SceneGeneration,
                    EpisodePromptBuilder.SceneVersion,
                    new string('c', 64),
                    SampleData.Now,
                    new[] { ArtifactTypes.Scene }));
            var command = NewCommand();

            Assert.Equal(0, await command.ReviewAsync(
                store, Path.GetFileName(approved.Directory), scene.Id, QaReviewDecision.Approved,
                "editor", null, TextWriter.Null));
            var status = new StringWriter();
            Assert.Equal(0, await command.StatusAsync(
                store, Path.GetFileName(approved.Directory), scene.Id, status));
            Assert.Contains("status=approved current=true", status.ToString(), StringComparison.Ordinal);
            Assert.Contains(scene.Id, status.ToString(), StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static QaReviewCommand NewCommand() =>
        new(new QaTargetReader(new QaDeterministicChecker()), new QaReviewStore(
            new FixedTimeProvider(SampleData.Now)));

    private static DraftStore NewStore(string root) =>
        new(new DraftStoreOptions { Directory = root },
            new FixedTimeProvider(SampleData.Now));

    private static async Task<StoredDraft> SaveDraftAsync(DraftStore store)
    {
        var brief = SampleData.BriefWithoutLength();
        var draft = SampleData.Draft(brief);
        var lint = new DraftLinter().Lint(brief, draft);
        return await store.SaveAsync(brief, draft, lint, EpisodePromptBuilder.Version);
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-review-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
