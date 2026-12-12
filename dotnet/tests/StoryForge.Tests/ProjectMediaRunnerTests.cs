using System.Text;
using System.Text.Json;
using InferencePlatform.Contracts.Models;
using StoryForge.App.Storage;
using StoryForge.App.Storage.Projects;
using StoryForge.Core.Artifacts;
using StoryForge.ShortDrama.Projects;
using StoryForge.ShortDrama.Story;
using StoryForge.Tests.TestDoubles;
using StoryForge.ShortDrama.Artifacts;

namespace StoryForge.Tests;

public sealed class ProjectMediaRunnerTests
{
    [Fact]
    public async Task Stores_generated_media_and_links_it_to_the_scene()
    {
        var root = NewRoot();
        try
        {
            var (_, workspace) = await CreateProjectAsync(root);
            var input = await CreateSceneAsync(workspace);
            var request = Request(input);
            var client = new FakeInferenceClient
            {
                MediaResult = ImageResult(request),
            };

            var outcome = await Runner(client, workspace).RunAsync(request, "episode-1");

            Assert.Equal(MediaResultStatus.Succeeded, outcome.Status);
            Assert.Null(outcome.Error);
            Assert.Single(outcome.AssetRefs!);
            Assert.Equal("episode-1:image@1", outcome.AssetRefs![0].ToString());
            Assert.NotNull(outcome.ResultPath);
            Assert.True(File.Exists(outcome.ResultPath));
            Assert.Same(request, client.LastMediaRequest);

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(outcome.ResultPath!));
            var provenance = document.RootElement.GetProperty("provenance");
            Assert.Equal("fake-image", provenance.GetProperty("engineId").GetString());
            Assert.Equal("1.0.0", provenance.GetProperty("engineVersion").GetString());
            Assert.Equal("storyforge-fake-image-v1", provenance.GetProperty("modelId").GetString());
            Assert.Equal("CC0-1.0", provenance.GetProperty("licence").GetString());
            Assert.Equal("local", provenance.GetProperty("execution").GetString());
            Assert.Equal(7, provenance.GetProperty("seed").GetInt32());
            Assert.Equal(
                ArtifactContentHash.OfText("Mara waits."),
                provenance.GetProperty("inputs")[0].GetProperty("contentHash").GetString());
            Assert.Equal(
                "640",
                provenance.GetProperty("parameters").GetProperty("width").GetString());

            var recorded = await new ArtifactGraphRepository(
                    new ProjectDatabase(workspace.Project.Directory))
                .LoadAsync();
            var node = recorded.GetNode(outcome.AssetRefs[0]);
            Assert.Equal(ArtifactTypes.Image, node.ArtifactType);
            Assert.Contains(
                input.ToString(),
                recorded.Inputs(node.Ref).Select(edge => edge.Parent.ToString()));

            var artifact = await new ProjectArtifactContentReader(
                    new RevisionStore(), new FixedTimeProvider(SampleData.Now))
                .ReadAsync(workspace.Project.Directory, node);
            Assert.Equal(string.Empty, artifact.Text);
            Assert.NotNull(artifact.Media);
            Assert.Equal("image/svg+xml", artifact.Media!.MediaType);
            Assert.Equal(640, artifact.Media.Width);
            Assert.Equal(360, artifact.Media.Height);
            Assert.Null(artifact.Media.DurationSeconds);
            Assert.True(File.Exists(artifact.Media.Path));
            Assert.Equal(artifact.Media.ByteLength, new FileInfo(artifact.Media.Path).Length);
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Resolves_audio_and_video_assets_to_metadata_and_paths()
    {
        var root = NewRoot();
        try
        {
            var (_, workspace) = await CreateProjectAsync(root);
            var input = await CreateSceneAsync(workspace);
            var request = Request(input);
            var client = new FakeInferenceClient
            {
                MediaResult = Result(
                    request,
                    MediaModality.Speech,
                    Audio(),
                    Video()),
            };

            var outcome = await Runner(client, workspace).RunAsync(request, "episode-1");

            Assert.Equal(MediaResultStatus.Succeeded, outcome.Status);
            Assert.Equal(2, outcome.AssetRefs!.Count);
            var reader = new ProjectArtifactContentReader(
                new RevisionStore(), new FixedTimeProvider(SampleData.Now));
            var graph = await new ArtifactGraphRepository(
                    new ProjectDatabase(workspace.Project.Directory))
                .LoadAsync();

            var audioNode = graph.GetNode(outcome.AssetRefs[0]);
            var audio = await reader.ReadAsync(workspace.Project.Directory, audioNode);
            Assert.Equal(ArtifactTypes.Audio, audioNode.ArtifactType);
            Assert.NotNull(audio.Media);
            Assert.Equal("audio/wav", audio.Media!.MediaType);
            Assert.Equal(1.5, audio.Media.DurationSeconds);
            Assert.True(File.Exists(audio.Media.Path));

            var videoNode = graph.GetNode(outcome.AssetRefs[1]);
            var video = await reader.ReadAsync(workspace.Project.Directory, videoNode);
            Assert.Equal(ArtifactTypes.Video, videoNode.ArtifactType);
            Assert.NotNull(video.Media);
            Assert.Equal("video/mp4", video.Media!.MediaType);
            Assert.Equal(1280, video.Media.Width);
            Assert.Equal(5.0, video.Media.DurationSeconds);
            Assert.True(File.Exists(video.Media.Path));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task Stores_a_failed_result_and_leaves_the_graph_unchanged()
    {
        var root = NewRoot();
        try
        {
            var (_, workspace) = await CreateProjectAsync(root);
            var input = await CreateSceneAsync(workspace);
            var client = new FakeInferenceClient
            {
                MediaHandler = (_, _) =>
                    throw new InvalidOperationException("service is down"),
            };

            var outcome = await Runner(client, workspace)
                .RunAsync(Request(input), "episode-1");

            Assert.Equal(MediaResultStatus.Failed, outcome.Status);
            Assert.NotNull(outcome.ResultPath);
            Assert.True(File.Exists(outcome.ResultPath));
            Assert.Equal("media_service_failed", outcome.Result.Error!.Code);
            Assert.Empty(outcome.Result.Assets);

            var graph = await new ArtifactGraphRepository(
                    new ProjectDatabase(workspace.Project.Directory))
                .LoadAsync();
            Assert.Empty(graph.Versions(DraftArtifactFamily.For("episode-1", ArtifactTypes.Image)));
            Assert.Empty(graph.Versions(DraftArtifactFamily.For("episode-1", ArtifactTypes.Audio)));
            Assert.True(graph.TryGetNode(input, out _));

            using var document = JsonDocument.Parse(
                await File.ReadAllTextAsync(outcome.ResultPath!));
            Assert.Equal("failed", document.RootElement.GetProperty("status").GetString());
            Assert.Equal(
                "media_service_failed",
                document.RootElement.GetProperty("error").GetProperty("code").GetString());
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    [Fact]
    public async Task A_failed_second_asset_removes_the_first_one()
    {
        var root = NewRoot();
        try
        {
            var (_, workspace) = await CreateProjectAsync(root);
            var input = await CreateSceneAsync(workspace);
            var request = Request(input);
            var client = new FakeInferenceClient
            {
                MediaResult = Result(
                    request,
                    MediaModality.Image,
                    Image(),
                    new GeneratedMediaAsset
                    {
                        ArtifactType = ArtifactTypes.Audio,
                        MediaType = "audio/unsupported",
                        FileName = "broken.bin",
                        Content = new byte[] { 0x00 },
                    }),
            };

            var outcome = await Runner(client, workspace).RunAsync(request, "episode-1");

            Assert.Equal(MediaResultStatus.Failed, outcome.Status);
            Assert.Equal("media_storage_failed", outcome.Result.Error!.Code);
            var media = Path.Combine(
                workspace.Project.Directory, MediaArtifactStore.DirectoryName);
            Assert.Empty(Directory
                .GetDirectories(media)
                .Where(directory => Path.GetFileName(directory)
                    != MediaArtifactStore.ResultsDirectoryName));
        }
        finally
        {
            DeleteRoot(root);
        }
    }

    private static ProjectMediaRunner Runner(
        FakeInferenceClient client,
        ProjectWorkspace workspace) =>
        new(client, workspace.Project.Directory, new FixedTimeProvider(SampleData.Now));

    private static MediaGenerationRequest Request(ArtifactRef input) => new()
    {
        Modality = MediaModality.Image,
        Prompt = "Mara waits at the switchboard.",
        Inputs = new[]
        {
            new MediaGenerationInput
            {
                ArtifactId = input.ArtifactId,
                Version = input.Version,
                ArtifactType = ArtifactTypes.Scene,
                ContentHash = ArtifactContentHash.OfText("Mara waits."),
            },
        },
        Engine = "fake-image",
        Seed = 7,
        Width = 640,
        Height = 360,
        Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["camera"] = "static",
        },
    };

    private static MediaGenerationResult ImageResult(MediaGenerationRequest request) =>
        Result(request, MediaModality.Image, Image());

    private static MediaGenerationResult Result(
        MediaGenerationRequest request,
        MediaModality modality,
        params GeneratedMediaAsset[] artifacts) => new()
    {
        RequestId = "req_1",
        Status = MediaGenerationStatus.Succeeded,
        Modality = modality,
        Artifacts = artifacts,
        Provenance = new MediaGenerationProvenance
        {
            EngineId = "fake-image",
            EngineVersion = "1.0.0",
            ModelId = "storyforge-fake-image-v1",
            Licence = "CC0-1.0",
            Execution = MediaExecution.Local,
            Seed = 7,
            Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
            {
                ["width"] = "640",
                ["height"] = "360",
            },
            Inputs = request.Inputs,
            StartedAt = SampleData.Now,
            CompletedAt = SampleData.Now.AddSeconds(1),
        },
        CreatedAt = SampleData.Now.AddSeconds(1),
        ContractVersion = "1.0.0",
    };

    private static GeneratedMediaAsset Image() => new()
    {
        ArtifactType = ArtifactTypes.Image,
        MediaType = "image/svg+xml",
        FileName = "still.svg",
        Content = Encoding.UTF8.GetBytes("<svg/>"),
        Width = 640,
        Height = 360,
    };

    private static GeneratedMediaAsset Audio() => new()
    {
        ArtifactType = ArtifactTypes.Audio,
        MediaType = "audio/wav",
        FileName = "speech.wav",
        Content = new byte[] { 0x52, 0x49, 0x46, 0x46, 0x00, 0x00 },
        DurationSeconds = 1.5,
    };

    private static GeneratedMediaAsset Video() => new()
    {
        ArtifactType = ArtifactTypes.Video,
        MediaType = "video/mp4",
        FileName = "shot.mp4",
        Content = new byte[] { 0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70 },
        DurationSeconds = 5.0,
        Width = 1280,
        Height = 720,
    };

    private static async Task<ArtifactRef> CreateSceneAsync(ProjectWorkspace workspace)
    {
        var repository = new ArtifactGraphRepository(
            new ProjectDatabase(workspace.Project.Directory));
        var input = new ArtifactRef("episode-1:scene-1", 1);
        var graph = new ArtifactGraph("demo");
        graph.AddNode(ArtifactNode.Create(
            "demo",
            input,
            ArtifactTypes.Scene,
            ArtifactStatus.Draft,
            SampleData.Now,
            episodeId: "episode-1",
            recordId: "record-1",
            contentHash: ArtifactContentHash.OfText("Mara waits.")));
        await repository.SaveAsync(graph);
        return input;
    }

    private static async Task<(SqliteProjectStore Store, ProjectWorkspace Workspace)>
        CreateProjectAsync(string root)
    {
        var clock = new FixedTimeProvider(SampleData.Now);
        var store = new SqliteProjectStore(new ProjectStoreOptions { Directory = root }, clock);
        var stored = await store.CreateAsync("demo", "Demo");
        var episode = Episode.Create(
            "episode-1", "Episode One", seriesId: null, seasonId: null, SampleData.Now);
        await store.SaveHierarchyAsync("demo", new ProjectHierarchy(
            stored.Project,
            Array.Empty<Series>(),
            Array.Empty<Season>(),
            new[] { episode }));
        var workspace = await new ProjectWorkspaceResolver(store).ResolveAsync(
            "demo", "episode-1", forWriting: true);
        return (store, workspace);
    }

    private static string NewRoot() =>
        Path.Combine(Path.GetTempPath(), $"storyforge-media-{Guid.NewGuid():N}");

    private static void DeleteRoot(string root)
    {
        if (Directory.Exists(root))
        {
            Directory.Delete(root, recursive: true);
        }
    }
}
