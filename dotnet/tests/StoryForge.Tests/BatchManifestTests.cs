using StoryForge.App;

namespace StoryForge.Tests;

public sealed class BatchManifestTests
{
    [Fact]
    public async Task Resolves_relative_brief_paths_beside_the_manifest()
    {
        var root = NewRoot();
        Directory.CreateDirectory(root);
        try
        {
            var manifestPath = Path.Combine(root, "batch.json");
            await File.WriteAllTextAsync(
                manifestPath,
                """
                {
                  "season": "season-1",
                  "briefs": [
                    { "episode": "episode-1", "brief": "briefs/one.json" },
                    { "episode": "episode-2", "brief": "briefs/two.json" }
                  ]
                }
                """);

            var manifest = await BatchManifest.LoadAsync(manifestPath);

            Assert.Equal("season-1", manifest.SeasonId);
            Assert.Equal(2, manifest.Briefs.Count);
            Assert.Equal(
                Path.Combine(root, "briefs", "one.json"),
                manifest.Briefs[0].BriefPath);
            Assert.Equal("episode-2", manifest.Briefs[1].EpisodeId);
        }
        finally
        {
            Delete(root);
        }
    }

    [Fact]
    public async Task Rejects_duplicate_episodes_and_empty_manifests()
    {
        var root = NewRoot();
        Directory.CreateDirectory(root);
        try
        {
            var duplicate = Path.Combine(root, "duplicate.json");
            await File.WriteAllTextAsync(
                duplicate,
                """
                {
                  "briefs": [
                    { "episode": "episode-1", "brief": "one.json" },
                    { "episode": "episode-1", "brief": "two.json" }
                  ]
                }
                """);
            var duplicateError = await Assert.ThrowsAsync<InvalidDataException>(
                () => BatchManifest.LoadAsync(duplicate));
            Assert.Contains("twice", duplicateError.Message, StringComparison.Ordinal);

            var empty = Path.Combine(root, "empty.json");
            await File.WriteAllTextAsync(empty, """{ "briefs": [] }""");
            await Assert.ThrowsAsync<InvalidDataException>(
                () => BatchManifest.LoadAsync(empty));
        }
        finally
        {
            Delete(root);
        }
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-batch-{Guid.NewGuid():N}");

    private static void Delete(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
