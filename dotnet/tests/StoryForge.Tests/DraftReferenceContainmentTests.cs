using StoryForge.App.Storage;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Drafts;
using StoryForge.ShortDrama.Episodes;
using StoryForge.ShortDrama.Qa;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class DraftReferenceContainmentTests
{
    [Theory]
    [InlineData("../outside")]
    [InlineData("..")]
    [InlineData("sub/dir")]
    [InlineData("sub\\dir")]
    [InlineData(".")]
    public async Task Traversal_and_separators_are_refused_as_artifact_ids(string id)
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            await SaveOutlineAsync(store);
            var reader = new QaTargetReader(new QaDeterministicChecker());

            var outline = await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadOutlineAsync(id));
            var qa = await Assert.ThrowsAsync<InvalidDataException>(
                () => reader.LoadAsync(store, id));

            Assert.Contains("single directory name", outline.Message, StringComparison.Ordinal);
            Assert.Contains("single directory name", qa.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task An_absolute_path_is_refused_even_when_it_names_a_real_draft()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var stored = await SaveOutlineAsync(store);
            var reader = new QaTargetReader(new QaDeterministicChecker());

            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadOutlineAsync(stored.Directory));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => reader.LoadAsync(store, stored.Directory));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_linked_directory_cannot_stand_in_for_an_artifact()
    {
        var root = NewRoot();
        var outside = NewRoot();
        try
        {
            Directory.CreateDirectory(root);
            Directory.CreateDirectory(outside);
            await File.WriteAllTextAsync(
                Path.Combine(outside, "outline.json"), "{}");
            var linked = Path.Combine(root, "linked");
            if (!TryCreateDirectoryLink(linked, outside))
            {
                // Windows without Developer Mode cannot create a link; the Linux
                // legs of the suite run this test.
                return;
            }

            var store = NewStore(root);
            var reader = new QaTargetReader(new QaDeterministicChecker());

            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.LoadOutlineAsync("linked"));
            await Assert.ThrowsAsync<InvalidDataException>(
                () => reader.LoadAsync(store, "linked"));

            Assert.Equal("{}", await File.ReadAllTextAsync(
                Path.Combine(outside, "outline.json")));
            Assert.False(File.Exists(Path.Combine(outside, "record.json")));
        }
        finally
        {
            DeleteRoot(root);
            DeleteRoot(outside);
        }
    }

    [Fact]
    public async Task A_valid_id_still_resolves_for_outline_and_qa()
    {
        var root = NewRoot();
        try
        {
            var store = NewStore(root);
            var outline = await SaveOutlineAsync(store);
            var id = Path.GetFileName(outline.Directory);

            var loaded = await store.LoadOutlineAsync(id);
            Assert.Equal(outline.OutlineHash, loaded.OutlineHash);

            var brief = SampleData.BriefWithoutLength();
            var draft = SampleData.Draft(brief);
            var lint = new DraftLinter().Lint(brief, draft);
            var saved = await store.SaveAsync(
                brief, draft, lint, EpisodePromptBuilder.Version);

            var reader = new QaTargetReader(new QaDeterministicChecker());
            var target = await reader.LoadAsync(store, saved.Record.Id);

            Assert.Equal(saved.Record.Id, target.RecordId);
            Assert.Equal(draft.Text, target.Text);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static DraftStore NewStore(string root) =>
        new(new DraftStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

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

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-contain-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (!Directory.Exists(root))
        {
            return;
        }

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
            // Junction fallback: needs no privilege on Windows.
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
}
