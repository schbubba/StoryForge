using StoryForge.App;
using StoryForge.App.Storage.Projects;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class ProjectCanonCommandTests
{
    [Fact]
    public async Task Proposes_lists_shows_approves_and_rejects_facts()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);

            var proposed = new StringWriter();
            Assert.Equal(
                0,
                await command.ProposeAsync(
                    "demo",
                    "mara-night-desk",
                    new CanonFactEdit(
                        "Mara worked eleven years on the night desk.",
                        "Mara Vance",
                        "episode-1:draft@2"),
                    proposed));
            var proposedText = proposed.ToString();
            Assert.Contains("canon: mara-night-desk", proposedText, StringComparison.Ordinal);
            Assert.Contains("status: proposed", proposedText, StringComparison.Ordinal);
            Assert.Contains("supersedes: (none)", proposedText, StringComparison.Ordinal);

            var list = new StringWriter();
            Assert.Equal(0, await command.ListAsync("demo", list));
            var listText = list.ToString();
            Assert.Contains("count: 1", listText, StringComparison.Ordinal);
            Assert.Contains("id\tstatus\tsubject\tsupersedes", listText, StringComparison.Ordinal);
            Assert.Contains(
                "mara-night-desk\tproposed\tMara Vance\t(none)\t(none)",
                listText,
                StringComparison.Ordinal);

            var show = new StringWriter();
            Assert.Equal(0, await command.ShowAsync("demo", "mara-night-desk", show));
            var showText = show.ToString();
            Assert.Contains(
                "statement: Mara worked eleven years on the night desk.",
                showText,
                StringComparison.Ordinal);
            Assert.Contains("source: episode-1:draft@2", showText, StringComparison.Ordinal);
            Assert.Contains("decided: (none)", showText, StringComparison.Ordinal);
            Assert.Contains(
                $"created: {SampleData.Now.ToString("O", System.Globalization.CultureInfo.InvariantCulture)}",
                showText,
                StringComparison.Ordinal);

            var approved = new StringWriter();
            Assert.Equal(
                0,
                await command.ApproveAsync(
                    "demo", "mara-night-desk", "Matches the outline.", approved));
            Assert.Contains("status: approved", approved.ToString(), StringComparison.Ordinal);
            Assert.Contains("note: Matches the outline.", approved.ToString(), StringComparison.Ordinal);

            var afterApproval = new StringWriter();
            await command.ShowAsync("demo", "mara-night-desk", afterApproval);
            Assert.Contains("status: approved", afterApproval.ToString(), StringComparison.Ordinal);
            Assert.Contains("note: Matches the outline.", afterApproval.ToString(), StringComparison.Ordinal);

            var duplicate = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.RejectAsync("demo", "mara-night-desk", null, TextWriter.Null));
            Assert.Contains("already approved", duplicate.Message, StringComparison.Ordinal);

            await command.ProposeAsync(
                "demo",
                "mara-desk",
                new CanonFactEdit("Mara worked the night desk.", "Mara", "outline"),
                TextWriter.Null);
            var rejected = new StringWriter();
            Assert.Equal(0, await command.RejectAsync("demo", "mara-desk", "Too vague.", rejected));
            Assert.Contains("status: rejected", rejected.ToString(), StringComparison.Ordinal);

            var listAfter = new StringWriter();
            await command.ListAsync("demo", listAfter);
            Assert.Contains(
                "mara-desk\trejected\tMara\t(none)\t(none)",
                listAfter.ToString(),
                StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Records_a_supersede_link_and_survives_a_reload()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.ProposeAsync(
                "demo",
                "mara-desk",
                new CanonFactEdit("Mara worked the night desk.", "Mara", "outline"),
                TextWriter.Null);
            await command.ApproveAsync("demo", "mara-desk", null, TextWriter.Null);
            await command.ProposeAsync(
                "demo",
                "mara-desk-v2",
                new CanonFactEdit(
                    "Mara worked eleven years on the night desk.",
                    "Mara",
                    "episode-1:draft@2",
                    SupersedesId: "mara-desk"),
                TextWriter.Null);

            var show = new StringWriter();
            await command.ShowAsync("demo", "mara-desk-v2", show);
            Assert.Contains("supersedes: mara-desk", show.ToString(), StringComparison.Ordinal);
            Assert.Contains("superseded by: (none)", show.ToString(), StringComparison.Ordinal);
            Assert.Contains("status: proposed", show.ToString(), StringComparison.Ordinal);

            await command.ApproveAsync("demo", "mara-desk-v2", null, TextWriter.Null);
            var list = new StringWriter();
            await command.ListAsync("demo", list);
            Assert.Contains(
                "mara-desk\tapproved\tMara\t(none)\tmara-desk-v2",
                list.ToString(),
                StringComparison.Ordinal);

            var bible = await NewStore(root).LoadStoryBibleAsync("demo");
            Assert.Equal(
                "Mara worked eleven years on the night desk.",
                bible.GetCanonFact("mara-desk-v2").Statement);
            Assert.Equal("mara-desk", bible.GetCanonFact("mara-desk-v2").SupersedesId);
            Assert.True(bible.GetCanonFact("mara-desk").IsApproved);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_supersede_link_to_a_missing_fact()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ProposeAsync(
                    "demo",
                    "mara-desk",
                    new CanonFactEdit(
                        "Mara worked the night desk.",
                        "Mara",
                        "outline",
                        SupersedesId: "missing"),
                    TextWriter.Null));

            Assert.Contains("missing", exception.Message, StringComparison.Ordinal);
            Assert.Null((await NewStore(root).LoadStoryBibleAsync("demo")).FindCanonFact("mara-desk"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_approving_a_second_fact_that_supersedes_the_same_fact()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.ProposeAsync(
                "demo",
                "base",
                new CanonFactEdit("Mara worked nights.", "Mara", "outline"),
                TextWriter.Null);
            await command.ApproveAsync("demo", "base", null, TextWriter.Null);
            await command.ProposeAsync(
                "demo",
                "first",
                new CanonFactEdit(
                    "Mara worked nights for a year.",
                    "Mara",
                    "outline",
                    SupersedesId: "base"),
                TextWriter.Null);
            await command.ApproveAsync("demo", "first", null, TextWriter.Null);
            await command.ProposeAsync(
                "demo",
                "second",
                new CanonFactEdit(
                    "Mara worked nights for two years.",
                    "Mara",
                    "outline",
                    SupersedesId: "base"),
                TextWriter.Null);

            var exception = await Assert.ThrowsAsync<ArgumentException>(
                () => command.ApproveAsync("demo", "second", null, TextWriter.Null));

            Assert.Contains("'first'", exception.Message, StringComparison.Ordinal);
            Assert.Contains("'second'", exception.Message, StringComparison.Ordinal);
            Assert.Contains("'base'", exception.Message, StringComparison.Ordinal);
            Assert.False(
                (await NewStore(root).LoadStoryBibleAsync("demo"))
                    .GetCanonFact("second")
                    .IsApproved);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_duplicate_fact_id()
    {
        var root = NewRoot();
        try
        {
            var command = NewCommand(root);
            await NewProjectAsync(root);
            await command.ProposeAsync(
                "demo",
                "mara-desk",
                new CanonFactEdit("Mara worked the night desk.", "Mara", "outline"),
                TextWriter.Null);

            var exception = await Assert.ThrowsAsync<InvalidDataException>(
                () => command.ProposeAsync(
                    "demo",
                    "mara-desk",
                    new CanonFactEdit("Mara worked elsewhere.", "Mara", "outline"),
                    TextWriter.Null));

            Assert.Contains("already exists", exception.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Application_reports_propose_without_a_source_as_a_usage_error()
    {
        var output = new StringWriter();
        var error = new StringWriter();

        var code = await Application.RunAsync(
            new[]
            {
                "project", "canon", "propose", "--project", "demo", "--id", "fact",
                "--statement", "Mara worked.", "--subject", "Mara",
            },
            output,
            error);

        Assert.Equal(2, code);
        Assert.Contains("'--source' is required", error.ToString(), StringComparison.Ordinal);
    }

    private static ProjectCanonCommand NewCommand(string root) =>
        new(NewStore(root), new FixedTimeProvider(SampleData.Now));

    private static SqliteProjectStore NewStore(string root) =>
        new(new ProjectStoreOptions { Directory = root }, new FixedTimeProvider(SampleData.Now));

    private static Task NewProjectAsync(string root) =>
        NewStore(root).CreateAsync("demo", "Demo");

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-canon-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
