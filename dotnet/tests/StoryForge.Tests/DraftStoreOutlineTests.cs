using System.Text.Json;
using System.Text.Json.Nodes;
using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class DraftStoreOutlineTests
{
    [Fact]
    public async Task Saves_a_draft_outline_with_its_markdown_and_provenance()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);

            var stored = await SaveOutlineAsync(store);

            Assert.True(File.Exists(stored.OutlinePath));
            Assert.True(File.Exists(stored.MarkdownPath));
            Assert.Equal(OutlineReviewStatus.Draft, stored.Review.Status);
            Assert.True(File.Exists(Path.Combine(stored.Directory, "scene-plan.json")) == false);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.OutlinePath));
            Assert.Equal("draft", document.RootElement
                .GetProperty("review").GetProperty("status").GetString());
            Assert.Equal(
                EpisodePromptBuilder.OutlineVersion,
                document.RootElement.GetProperty("provenance")
                    .GetProperty("promptVersion").GetString());
            Assert.Equal(64, document.RootElement.GetProperty("outlineHash")
                .GetString()!.Length);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Approval_is_durable_and_does_not_change_the_outline()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            var before = await File.ReadAllTextAsync(stored.OutlinePath);

            var approved = await store.ApproveOutlineAsync(
                Path.GetFileName(stored.Directory), "reviewer", "Looks good.");
            var reloaded = await store.LoadOutlineAsync(Path.GetFileName(stored.Directory));

            Assert.Equal(OutlineReviewStatus.Approved, approved.Review.Status);
            Assert.Equal("reviewer", reloaded.Review.Approver);
            Assert.Equal("Looks good.", reloaded.Review.Notes);
            Assert.Equal(
                SampleData.Outline().RenderMarkdown(),
                reloaded.Outline.RenderMarkdown());
            Assert.NotEqual(before, await File.ReadAllTextAsync(stored.OutlinePath));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejection_is_durable_and_blocks_approval()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);

            var rejected = await store.RejectOutlineAsync(
                Path.GetFileName(stored.Directory), "reviewer", "Weak second act.");

            Assert.Equal(OutlineReviewStatus.Rejected, rejected.Review.Status);
            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task An_approved_outline_cannot_be_rejected()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.RejectOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null));

            Assert.Contains("approved", exception.Message, StringComparison.Ordinal);
            Assert.Equal(
                OutlineReviewStatus.Approved,
                (await store.LoadOutlineAsync(Path.GetFileName(stored.Directory))).Review.Status);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_stale_approved_snapshot_cannot_write_a_plan_after_the_outline_changes()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            var approved = await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var plan = EpisodeScenePlanBuilder.Create(
                approved.Outline,
                approved.Brief,
                approved.AllowedCharacterIds.ToHashSet(StringComparer.Ordinal),
                approved.AllowedLocationIds.ToHashSet(StringComparer.Ordinal));

            var node = JsonNode.Parse(await File.ReadAllTextAsync(approved.OutlinePath))!;
            node["review"]!["status"] = "rejected";
            await File.WriteAllTextAsync(approved.OutlinePath, node.ToJsonString());

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.SaveScenePlanAsync(approved, plan, ScenePlanProvenance()));

            Assert.Contains("rejected", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_corrupt_outline_with_a_null_scene_collection_is_refused()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);

            var node = JsonNode.Parse(await File.ReadAllTextAsync(stored.OutlinePath))!;
            node["outline"]!["acts"]![0]!["scenes"]![0]!["beats"] = null;
            await File.WriteAllTextAsync(stored.OutlinePath, node.ToJsonString());

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadOutlineAsync(Path.GetFileName(stored.Directory)));

            Assert.Contains("beats", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_rejected_outline_can_be_regenerated_without_overwriting_it()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            await store.RejectOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);

            var regenerated = await SaveOutlineAsync(store);

            Assert.NotEqual(stored.Directory, regenerated.Directory);
            Assert.True(Directory.Exists(stored.Directory));
            Assert.True(Directory.Exists(regenerated.Directory));
            Assert.Equal(
                OutlineReviewStatus.Rejected,
                (await store.LoadOutlineAsync(Path.GetFileName(stored.Directory))).Review.Status);
            Assert.Equal(
                OutlineReviewStatus.Draft,
                (await store.LoadOutlineAsync(Path.GetFileName(regenerated.Directory))).Review.Status);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_scene_plan_is_refused_for_a_draft_outline()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            var plan = EpisodeScenePlanBuilder.Create(
                stored.Outline,
                stored.Brief,
                stored.AllowedCharacterIds.ToHashSet(StringComparer.Ordinal),
                stored.AllowedLocationIds.ToHashSet(StringComparer.Ordinal));

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.SaveScenePlanAsync(
                    stored,
                    plan,
                    ScenePlanProvenance()));

            Assert.Contains("draft", exception.Message, StringComparison.OrdinalIgnoreCase);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task An_approved_outline_writes_a_scene_plan()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            var approved = await store.ApproveOutlineAsync(Path.GetFileName(stored.Directory), "reviewer", null);
            var plan = EpisodeScenePlanBuilder.Create(
                approved.Outline,
                approved.Brief,
                approved.AllowedCharacterIds.ToHashSet(StringComparer.Ordinal),
                approved.AllowedLocationIds.ToHashSet(StringComparer.Ordinal));

            var saved = await store.SaveScenePlanAsync(
                approved,
                plan,
                ScenePlanProvenance());

            Assert.True(File.Exists(saved.PlanPath));
            Assert.True(File.Exists(saved.MarkdownPath));
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(saved.PlanPath));
            Assert.Equal("ScenePlan", document.RootElement
                .GetProperty("provenance").GetProperty("stage").GetString());
            Assert.Equal(
                EpisodePromptBuilder.ScenePlanVersion,
                document.RootElement.GetProperty("provenance")
                    .GetProperty("promptVersion").GetString());
            Assert.Equal(2, document.RootElement
                .GetProperty("plan").GetProperty("scenes").GetArrayLength());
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

    private static GenerationStageProvenance ScenePlanProvenance() =>
        GenerationStageProvenance.ForDeterministic(
            GenerationStageKind.ScenePlan,
            EpisodePromptBuilder.ScenePlanVersion,
            new string('b', 64),
            SampleData.Now,
            new[] { ArtifactTypes.ScenePlan });

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-outline-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
