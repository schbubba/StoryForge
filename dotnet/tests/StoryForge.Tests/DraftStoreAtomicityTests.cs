using System.Collections;
using System.Text.Json;
using StoryForge.App.Storage;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

/// <summary>
/// A draft directory is only visible once every artifact and its record are
/// durable. These tests inject a failure mid-write and plant a link, because
/// success-path tests cannot see a half-written directory.
/// </summary>
public sealed class DraftStoreAtomicityTests
{
    [Fact]
    public async Task A_failed_artifact_write_leaves_no_visible_draft()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var artifacts = new EpisodeArtifacts
            {
                Outline = "outline",
                Scenes = new FailsOnSecondScene(new IOException("the disk filled up")),
            };

            await Assert.ThrowsAsync<IOException>(() => store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                DraftRecordScope.Flat,
                artifacts));

            // The staging directory must be gone, not left behind as a draft a
            // list, resume or diff would pick up.
            Assert.Empty(Directory.Exists(root)
                ? Directory.GetDirectories(root)
                : Array.Empty<string>());
            Assert.Empty(Directory.Exists(root)
                ? Directory.GetFiles(root, "record.json", SearchOption.AllDirectories)
                : Array.Empty<string>());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Saving_twice_against_one_plan_stage_replaces_the_record()
    {
        // A job that crashed after its record was written resumes from the same
        // plan stage; re-completing it must replace the record, not throw.
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var plan = SampleData.PlanStage();
            var planStage = await store.SavePlanStageAsync(plan.Artifacts, plan.Provenance);

            var first = await store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                DraftRecordScope.Flat,
                planStage);
            var retried = draft with { Text = "the retried body" };
            var second = await store.SaveAsync(
                brief,
                retried,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                DraftRecordScope.Flat,
                planStage);

            Assert.Equal(first.Directory, second.Directory);
            Assert.Equal("the retried body", await File.ReadAllTextAsync(second.TextPath));
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(second.RecordPath));
            Assert.Equal(
                Path.GetFileName(second.Directory),
                document.RootElement.GetProperty("id").GetString());
            Assert.Single(Directory.GetDirectories(root));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_completed_draft_has_no_pending_record()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);

            var stored = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            Assert.True(File.Exists(stored.RecordPath));
            Assert.Empty(Directory.GetFiles(stored.Directory, "*.pending"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_directory_with_only_a_pending_record_is_not_listed()
    {
        // The record is the commit marker: every scanner matches the exact name,
        // so a crash after the rename but before the pending file is renamed
        // leaves nothing a list, resume or diff would pick up.
        var root = NewRoot();
        try
        {
            var directory = Path.Combine(root, "20261206T093000Z-abc12345");
            Directory.CreateDirectory(directory);
            await File.WriteAllTextAsync(Path.Combine(directory, "draft.md"), "body");
            await File.WriteAllTextAsync(
                Path.Combine(directory, "record.json.pending"), "{}");

            var store = NewStore(root);

            Assert.Empty(await store.ReadSummariesAsync());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_save_through_a_linked_draft_directory_is_refused()
    {
        var root = NewRoot();
        var outside = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(outside);
            var linked = Path.Combine(root, "linked");
            if (!TryCreateDirectoryLink(linked, outside))
            {
                // Windows without Developer Mode cannot create a link; the Linux
                // legs of the suite run this test.
                return;
            }

            var plan = SampleData.PlanStage();
            await File.WriteAllTextAsync(
                Path.Combine(outside, "plan-stage.json"), "{\"stage\":\"Plan\"}");
            var stage = new StoredPlanStage(
                linked,
                Path.Combine(linked, "plan-stage.json"),
                plan.Artifacts);

            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var store = NewStore(root);

            await Assert.ThrowsAsync<InvalidDataException>(() => store.SaveAsync(
                brief,
                draft,
                lint,
                EpisodePromptBuilder.Version,
                attempts: null,
                DraftRecordScope.Flat,
                stage));

            Assert.False(File.Exists(Path.Combine(outside, "draft.md")));
            Assert.False(File.Exists(Path.Combine(outside, "record.json")));
        }
        finally
        {
            DeleteRoot(root);
            DeleteRoot(outside);
        }
    }

    [Fact]
    public async Task A_linked_drafts_root_is_still_writable()
    {
        // A temp directory on macOS is reached through a link, so the root is
        // trusted and resolved; only links below it are refused.
        var real = NewRoot();
        var linkedRoot = NewRoot();
        try
        {
            Directory.CreateDirectory(real);
            if (!TryCreateDirectoryLink(linkedRoot, real))
            {
                return;
            }

            var store = NewStore(linkedRoot);
            var brief = SampleData.Brief(length: new EpisodeLength());
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);

            var stored = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            Assert.True(File.Exists(stored.RecordPath));
            // The write resolved through the trusted root link into its target.
            Assert.NotEmpty(Directory.GetFiles(real, "record.json", SearchOption.AllDirectories));
        }
        finally
        {
            DeleteRoot(linkedRoot);
            DeleteRoot(real);
        }
    }

    private static DraftStore NewStore(string root) =>
        new(new DraftStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-atomic-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

        // A recursive delete follows a link and would remove the target's
        // contents; remove the link itself and leave its target alone.
        if ((File.GetAttributes(root) & FileAttributes.ReparsePoint) != 0)
        {
            Directory.Delete(root, recursive: false);
            return;
        }

        foreach (var child in Directory.EnumerateDirectories(root))
        {
            if ((File.GetAttributes(child) & FileAttributes.ReparsePoint) != 0)
            {
                Directory.Delete(child, recursive: false);
            }
        }

        Directory.Delete(root, recursive: true);
    }

    private static bool TryCreateDirectoryLink(string link, string target)
    {
        try
        {
            Directory.CreateSymbolicLink(link, target);
            return true;
        }
        catch (Exception exception) when (
            exception is UnauthorizedAccessException or IOException)
        {
            // Windows without Developer Mode cannot create a symlink, but a
            // junction needs no privilege and is the same reparse-point shape.
        }

        if (!OperatingSystem.IsWindows())
        {
            return false;
        }

        using var process = System.Diagnostics.Process.Start(
            new System.Diagnostics.ProcessStartInfo
            {
                FileName = "cmd.exe",
                ArgumentList = { "/c", "mklink", "/J", link, target },
                CreateNoWindow = true,
                UseShellExecute = false,
            });
        process?.WaitForExit();
        return Directory.Exists(link);
    }

    /// <summary>Writes one scene, then fails, as a full disk would.</summary>
    private sealed class FailsOnSecondScene : IReadOnlyList<string>
    {
        private readonly Exception _failure;

        public FailsOnSecondScene(Exception failure) => _failure = failure;

        public string this[int index] =>
            index == 0 ? "scene one" : throw _failure;

        public int Count => 2;

        public IEnumerator<string> GetEnumerator()
        {
            yield return this[0];
            yield return this[1];
        }

        IEnumerator IEnumerable.GetEnumerator() => GetEnumerator();
    }
}
