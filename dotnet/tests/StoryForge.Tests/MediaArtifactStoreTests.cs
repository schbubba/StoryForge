using System.Text;
using System.Text.Json;
using InferencePlatform.Contracts.Models;
using StoryForge.App.Storage.Projects;
using StoryForge.Tests.TestDoubles;

namespace StoryForge.Tests;

public sealed class MediaArtifactStoreTests
{
    [Fact]
    public async Task Writes_an_asset_directory_with_a_manifest()
    {
        var root = NewRoot();
        try
        {
            var store = new MediaArtifactStore(new FixedTimeProvider(SampleData.Now));
            var bytes = Encoding.UTF8.GetBytes("<svg/>");
            var stored = await store.WriteAssetAsync(root, new GeneratedMediaAsset
            {
                ArtifactType = "image",
                MediaType = "image/svg+xml",
                FileName = "caller-chosen.svg",
                Content = bytes,
                Width = 640,
                Height = 360,
            });

            Assert.True(File.Exists(stored.Path));
            Assert.EndsWith(".svg", stored.Path);
            Assert.Equal("asset.svg", stored.Asset.FileName);
            Assert.Equal(MediaArtifactStore.Sha256(bytes), stored.Asset.ContentHash);
            Assert.Equal(
                Path.Combine(root, MediaArtifactStore.DirectoryName, stored.Asset.MediaId),
                stored.Directory);

            var manifest = await store.ReadManifestAsync(root, stored.Asset.MediaId);
            Assert.NotNull(manifest);
            Assert.Equal(stored.Asset, manifest!.Asset);
            Assert.Equal(640, manifest.Asset.Width);
            Assert.Equal(360, manifest.Asset.Height);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_an_unsupported_media_type_with_an_actionable_message()
    {
        var root = NewRoot();
        try
        {
            var store = new MediaArtifactStore(new FixedTimeProvider(SampleData.Now));
            var error = await Assert.ThrowsAsync<InvalidDataException>(() =>
                store.WriteAssetAsync(root, new GeneratedMediaAsset
                {
                    ArtifactType = "audio",
                    MediaType = "audio/aac",
                    FileName = "line.aac",
                    Content = new byte[] { 1 },
                }));

            Assert.Contains("audio/aac", error.Message);
            Assert.Contains("audio/wav", error.Message);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Rejects_a_media_id_that_escapes_the_project()
    {
        var root = NewRoot();
        try
        {
            var store = new MediaArtifactStore(new FixedTimeProvider(SampleData.Now));
            await Assert.ThrowsAsync<ArgumentException>(
                () => store.ReadManifestAsync(root, "../outside"));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Stores_a_failed_result_without_assets()
    {
        var root = NewRoot();
        try
        {
            var store = new MediaArtifactStore(new FixedTimeProvider(SampleData.Now));
            var record = new MediaResultRecord
            {
                Status = MediaResultStatus.Failed,
                Modality = "image",
                RequestId = "req_1",
                Assets = Array.Empty<MediaAssetRecord>(),
                Provenance = Provenance(),
                Error = new MediaFailureRecord("media_engine_failed", "boom"),
                CreatedAt = SampleData.Now,
                ContractVersion = "1.0.0",
            };

            var stored = await store.WriteResultAsync(root, record);

            Assert.True(File.Exists(stored.Path));
            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(stored.Path));
            Assert.Equal("failed", document.RootElement.GetProperty("status").GetString());
            Assert.Equal(
                "boom",
                document.RootElement.GetProperty("error").GetProperty("message").GetString());
            Assert.Equal(0, document.RootElement.GetProperty("assets").GetArrayLength());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_succeeded_result_needs_at_least_one_asset()
    {
        var root = NewRoot();
        try
        {
            var store = new MediaArtifactStore(new FixedTimeProvider(SampleData.Now));
            var record = new MediaResultRecord
            {
                Status = MediaResultStatus.Succeeded,
                Modality = "image",
                RequestId = "req_1",
                Assets = Array.Empty<MediaAssetRecord>(),
                Provenance = Provenance(),
                CreatedAt = SampleData.Now,
                ContractVersion = "1.0.0",
            };

            await Assert.ThrowsAsync<InvalidDataException>(
                () => store.WriteResultAsync(root, record));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static MediaProvenanceRecord Provenance() => new()
    {
        EngineId = "fake-image",
        EngineVersion = "1.0.0",
        ModelId = "storyforge-fake-image-v1",
        Licence = "CC0-1.0",
        Execution = "local",
        Seed = 0,
        Parameters = new Dictionary<string, string>(StringComparer.Ordinal),
        Inputs = new[]
        {
            new MediaInputRecord(
                "episode-1:scene-1", 1, "scene", new string('a', 64)),
        },
        StartedAt = SampleData.Now,
        CompletedAt = SampleData.Now,
    };

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-media-store-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
