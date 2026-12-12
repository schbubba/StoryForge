using System.Text.Json;
using StoryForge.App;
using StoryForge.App.Exports;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Exports;
using StoryForge.ShortDrama.Projects;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ExportCommandTests
{
    [Fact]
    public async Task Approved_episode_exports_markdown_with_credits_and_provenance()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            const string body = "INT. RADIO ROOM - NIGHT\n\nMara answers the call.\n";
            var node = await AddApprovedDraftAsync(
                project.Directory, "episode-1", version: 1, body);
            var command = new ExportCommand(store, clock);
            await command.SaveCreditsAsync(
                "demo",
                ProjectCredits.Create(
                    new[] { ExportCredit.Create("Written by", "J. Hollon") },
                    rollingCredits: true));

            var result = await command.ExportEpisodeAsync(
                "demo", "episode-1", profileName: null, Path.Combine(root, "episode.md"));

            var text = Normalize(await File.ReadAllTextAsync(result.Path));
            Assert.Equal(ExportFormat.Markdown, result.Document.Format);
            Assert.Equal(1, result.Document.EpisodeCount);
            Assert.Equal(
                Normalize($"""
                ---
                project: "demo"
                projectTitle: "Demo"
                episode: "episode-1"
                episodeTitle: "The Quiet Part"
                season: "season-1"
                seasonTitle: "Season One"
                episodePosition: "1"
                artifact: "{node.Ref}"
                contentHash: "{node.ContentHash}"
                approved: "true"
                profile: "markdown"
                format: "markdown"
                exportedAt: "2026-12-06T09:30:00Z"
                ---

                # The Quiet Part

                ## Credits

                - **Written by**: J. Hollon

                INT. RADIO ROOM - NIGHT

                Mara answers the call.

                ---

                ## Rolling credits

                - Written by: J. Hollon

                """),
                text);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Unapproved_episode_is_refused()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            await AddDraftAsync(
                project.Directory,
                "episode-1",
                version: 1,
                "Draft text.",
                ArtifactStatus.Draft);
            var command = new ExportCommand(store, clock);

            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                command.ExportEpisodeAsync(
                    "demo", "episode-1", profileName: null, Path.Combine(root, "x.md")));

            Assert.Contains("no approved episode draft", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Fountain_export_uses_only_the_approved_version()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            await AddDraftAsync(
                project.Directory, "episode-1", version: 1, "Old draft.\n", ArtifactStatus.Superseded);
            await AddDraftAsync(
                project.Directory, "episode-1", version: 2, "Approved draft.\n", ArtifactStatus.Approved);
            var command = new ExportCommand(store, clock);

            var result = await command.ExportEpisodeAsync(
                "demo", "episode-1", "fountain", Path.Combine(root, "episode.fountain"));

            var text = await File.ReadAllTextAsync(result.Path);
            Assert.StartsWith("Title: The Quiet Part\n", text, StringComparison.Ordinal);
            Assert.Contains("Source: episode-1:episodeDraft@2", text, StringComparison.Ordinal);
            Assert.Contains("Approved draft.\n\n", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Old draft.", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Season_export_preserves_episode_order_and_metadata()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(
                root,
                clock,
                ("episode-1", "First", 1),
                ("episode-2", "Second", 2));
            var project = await store.OpenAsync("demo");
            var first = await AddApprovedDraftAsync(
                project.Directory, "episode-1", version: 1, "First body.\n");
            var second = await AddApprovedDraftAsync(
                project.Directory, "episode-2", version: 1, "Second body.\n");
            var command = new ExportCommand(store, clock);

            var result = await command.ExportSeasonAsync(
                "demo", "season-1", profileName: null, Path.Combine(root, "season.md"));

            var text = await File.ReadAllTextAsync(result.Path);
            Assert.Equal(2, result.Document.EpisodeCount);
            var firstIndex = text.IndexOf("1. First", StringComparison.Ordinal);
            var secondIndex = text.IndexOf("2. Second", StringComparison.Ordinal);
            Assert.True(firstIndex >= 0 && secondIndex > firstIndex, text);
            Assert.Contains($"artifact: {first.Ref}", text, StringComparison.Ordinal);
            Assert.Contains($"artifact: {second.Ref}", text, StringComparison.Ordinal);
            Assert.Contains("seasonTitle: \"Season One\"", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Season_export_names_every_episode_without_an_approved_draft()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(
                root,
                clock,
                ("episode-1", "First", 1),
                ("episode-2", "Second", 2));
            var project = await store.OpenAsync("demo");
            await AddApprovedDraftAsync(project.Directory, "episode-1", version: 1, "First body.\n");
            await AddDraftAsync(
                project.Directory, "episode-2", version: 1, "Draft body.\n", ArtifactStatus.Draft);
            var command = new ExportCommand(store, clock);

            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                command.ExportSeasonAsync(
                    "demo", "season-1", profileName: null, Path.Combine(root, "season.md")));

            Assert.Contains("episode-2", error.Message, StringComparison.Ordinal);
            Assert.DoesNotContain("episode-1", error.Message, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Custom_profile_validates_and_inserts_its_marker_without_credits()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            await AddApprovedDraftAsync(project.Directory, "episode-1", version: 1, "Body.\n");
            var command = new ExportCommand(store, clock);
            await command.SaveCreditsAsync(
                "demo",
                ProjectCredits.Create(new[] { ExportCredit.Create("Editor", "Sam") }));
            var profile = ExportProfile.Create(
                "podcast",
                ExportFormat.Markdown,
                platform: "podcast",
                includeCredits: false,
                insertionMarker: "MIDROLL");
            await command.SaveProfileAsync("demo", profile);

            var result = await command.ExportEpisodeAsync(
                "demo", "episode-1", "podcast", Path.Combine(root, "podcast.md"));

            var text = await File.ReadAllTextAsync(result.Path);
            Assert.Contains("<!-- insertion: MIDROLL -->", text, StringComparison.Ordinal);
            Assert.Contains("profile: \"podcast\"", text, StringComparison.Ordinal);
            Assert.DoesNotContain("## Credits", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Editor", text, StringComparison.Ordinal);
            var settings = await command.ReadSettingsAsync("demo");
            Assert.Contains(
                settings.Profiles,
                item => string.Equals(item.Name, "podcast", StringComparison.Ordinal));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public void Profile_names_and_markers_are_validated_before_an_export_runs()
    {
        Assert.Throws<ArgumentException>(() => ExportProfile.Create("Markdown").Validate());
        Assert.Throws<ArgumentException>(() =>
            ExportProfile.Create("custom", insertionMarker: "one\ntwo").Validate());
        Assert.Throws<ArgumentException>(() =>
            ExportProfile.Create("custom", insertionMarker: " ").Validate());
        Assert.Throws<InvalidDataException>(() =>
            ExportProfileCatalog.Merge(
                new[] { ExportProfile.Create(ExportProfileCatalog.MarkdownName) }));
    }

    [Fact]
    public async Task Missing_export_settings_and_credits_do_not_block_an_export()
    {
        var root = NewRoot();
        try
        {
            var clock = new FixedTimeProvider(SampleData.Now);
            var store = await CreateProjectAsync(root, clock);
            var project = await store.OpenAsync("demo");
            await AddApprovedDraftAsync(project.Directory, "episode-1", version: 1, "Body.\n");
            var command = new ExportCommand(store, clock);
            var settings = await command.ReadSettingsAsync("demo");
            Assert.Empty(settings.Credits.Entries);
            Assert.Empty(settings.Profiles);

            var result = await command.ExportEpisodeAsync(
                "demo", "episode-1", profileName: null, Path.Combine(root, "plain.md"));

            var text = await File.ReadAllTextAsync(result.Path);
            Assert.Contains("# The Quiet Part", text, StringComparison.Ordinal);
            Assert.DoesNotContain("## Credits", text, StringComparison.Ordinal);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static async Task<SqliteProjectStore> CreateProjectAsync(
        string root,
        TimeProvider clock,
        params (string Id, string Title, int Position)[] episodes)
    {
        var store = new SqliteProjectStore(
            new ProjectStoreOptions { Directory = root },
            clock);
        var stored = await store.CreateAsync("demo", "Demo");
        var series = Series.Create("series-1", "Series One", SampleData.Now);
        var season = Season.Create("season-1", "series-1", "Season One", SampleData.Now);
        if (episodes.Length == 0)
        {
            episodes = new[] { ("episode-1", "The Quiet Part", 1) };
        }

        var items = episodes.Select(item => Episode.Create(
                item.Id,
                item.Title,
                "series-1",
                "season-1",
                SampleData.Now,
                item.Position))
            .ToArray();
        await store.SaveHierarchyAsync(
            "demo",
            new ProjectHierarchy(stored.Project, new[] { series }, new[] { season }, items));
        return store;
    }

    private static async Task<ArtifactNode> AddApprovedDraftAsync(
        string projectDirectory,
        string episodeId,
        int version,
        string text) =>
        await AddDraftAsync(
            projectDirectory, episodeId, version, text, ArtifactStatus.Approved);

    private static async Task<ArtifactNode> AddDraftAsync(
        string projectDirectory,
        string episodeId,
        int version,
        string text,
        string status)
    {
        var recordId = $"{episodeId}-draft-{version}";
        var directory = Path.Combine(projectDirectory, "drafts", recordId);
        Directory.CreateDirectory(directory);
        await File.WriteAllTextAsync(Path.Combine(directory, "draft.md"), text);
        var record = new
        {
            schemaVersion = 9,
            id = recordId,
            projectId = "demo",
            episodeId,
            artifactType = ArtifactTypes.EpisodeDraft,
            files = new[]
            {
                new { artifactType = ArtifactTypes.EpisodeDraft, fileName = "draft.md" },
            },
        };
        await File.WriteAllTextAsync(
            Path.Combine(directory, "record.json"),
            JsonSerializer.Serialize(record));

        var contentHash = ArtifactContentHash.OfText(text);
        var node = ArtifactNode.Create(
            "demo",
            new ArtifactRef($"{episodeId}:episodeDraft", version),
            ArtifactTypes.EpisodeDraft,
            status,
            SampleData.Now,
            episodeId: episodeId,
            recordId: recordId,
            contentHash: contentHash);

        var repository = new ArtifactGraphRepository(new ProjectDatabase(projectDirectory));
        var graph = await repository.LoadAsync();
        graph.AddNode(node);
        await repository.SaveAsync(graph);
        return node;
    }

    private static string Normalize(string value) =>
        value.Replace("\r\n", "\n", StringComparison.Ordinal);

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-export-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
