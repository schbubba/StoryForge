using System.Security.Cryptography;
using System.Text.Json.Nodes;
using Microsoft.Data.Sqlite;
using StoryForge.Conductor.Projects;
using StoryForge.Conductor.Workflows;
using StoryForge.Conductor.Workflows.Runs;
using StoryForge.Core.Artifacts;
using StoryForge.Core.Workflows;

namespace StoryForge.Tests;

/// <summary>Slot parsing and binary ingestion fallbacks without a host.</summary>
public sealed class BinaryArtifactIngestorTests
{
    private static readonly byte[] Video =
    [
        0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70,
        0x6D, 0x70, 0x34, 0x32, 0x00, 0x00, 0x00, 0x00,
        0x6D, 0x70, 0x34, 0x32, 0x69, 0x73, 0x6F, 0x6D,
        0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
    ];

    [Fact]
    public void Slots_are_stable_for_root_nested_and_array_outputs()
    {
        var outputs = new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
        {
            ["video"] = Reference(Video, "video/mp4"),
            ["assets"] = new JsonObject
            {
                ["assets"] = new JsonArray(
                    Asset("voice-01", Reference(Video, "video/mp4")),
                    Asset("voice-01", Reference(Video, "video/mp4")),
                    Asset("quote\"id", Reference(Video, "video/mp4")),
                    Reference(Video, "video/mp4")),
            },
            ["document"] = Reference(Video, "application/json"),
            ["text"] = Reference(Video, "text/plain"),
            ["invalid"] = new JsonObject
            {
                ["artifactId"] = "not-a-hash",
                ["sha256"] = Sha256(Video),
                ["mediaType"] = "video/mp4",
                ["byteLength"] = Video.Length,
            },
        };

        var found = ArtifactSlot.FindBinaryArtifacts(outputs);

        Assert.Equal(
            [
                "assets:voice-01",
                "assets:voice-01-2",
                "assets:quote_id",
                "assets:3",
                "video",
            ],
            found.Select(item => item.Slot).ToArray());
        Assert.Equal(
            [
                "assets.assets[0]",
                "assets.assets[1]",
                "assets.assets[2]",
                "assets.assets[3]",
                "video",
            ],
            found.Select(item => item.DisplayPath).ToArray());
    }

    [Fact]
    public void Family_ids_include_slots_and_hash_long_slots()
    {
        Assert.Equal(
            "workflow:render:video",
            WorkflowRunStore.FamilyId("workflow", "render", "video"));
        Assert.Equal(
            "workflow:render",
            WorkflowRunStore.FamilyId("workflow", "render"));

        var longSlot = new string('a', ArtifactIds.MaxLength);
        var first = WorkflowRunStore.FamilyId("workflow", "render", longSlot);
        var second = WorkflowRunStore.FamilyId("workflow", "render", longSlot);
        Assert.Equal(first, second);
        Assert.StartsWith("workflow:render:", first, StringComparison.Ordinal);
        Assert.True(first.Length <= ArtifactIds.MaxLength);
        Assert.Equal(first, ArtifactIds.Validate(first, nameof(longSlot)));
    }

    [Fact]
    public async Task Ingestor_records_valid_binary_and_reports_bad_references()
    {
        var root = TemporaryDirectory();
        try
        {
            var database = Path.Combine(root, "runs.db");
            var store = new WorkflowRunStore(database);
            var project = new ProjectStore(database).Create("Ingest", null);
            store.CreateRun("run_1", Package(), "{}", null, null, project.ProjectId);
            var valid = Reference(Video, "video/mp4");
            var wrongHash = Reference(Video, "video/mp4");
            wrongHash["sha256"] = new string('0', 64);
            var mediaBytes = new byte[] { 0x11, 0x22, 0x33, 0x44 };
            var wrongMedia = Reference(mediaBytes, "video/mp4");
            var missingBytes = new byte[] { 0x55, 0x66 };
            var missing = Reference(missingBytes, "video/mp4");
            var outputs = new Dictionary<string, JsonNode?>(StringComparer.Ordinal)
            {
                ["video"] = valid,
                ["badHash"] = wrongHash,
                ["badMedia"] = wrongMedia,
                ["missing"] = missing,
                ["document"] = Reference(Video, "application/json"),
                ["invalid"] = new JsonObject
                {
                    ["artifactId"] = "short",
                    ["sha256"] = Sha256(Video),
                    ["mediaType"] = "video/mp4",
                    ["byteLength"] = Video.Length,
                },
            };
            var reader = new FakeReader(artifactId =>
            {
                if (artifactId == missing["artifactId"]!.GetValue<string>())
                {
                    throw new WorkflowArtifactReadException("missing");
                }

                return artifactId == wrongMedia["artifactId"]!.GetValue<string>()
                    ? new WorkflowArtifactContent(mediaBytes, "audio/wav")
                    : new WorkflowArtifactContent(Video, "video/mp4");
            });
            var ingestor = new BinaryArtifactIngestor(store, reader);
            var diagnostics = new List<string>();

            var artifacts = await ingestor.PrepareAsync(
                "run_1",
                "render",
                1,
                outputs,
                diagnostics,
                skipRecorded: false);

            var artifact = Assert.Single(artifacts);
            Assert.Equal("video", artifact.Slot);
            Assert.Equal("video/mp4", artifact.MediaType);
            Assert.Equal(Video.Length, artifact.ByteLength);
            Assert.Equal(Sha256(Video), artifact.ArtifactId);
            Assert.Equal(
                $"projects/{project.ProjectId}/artifacts/{Sha256(Video)}.mp4",
                artifact.RelativePath);
            Assert.Equal(
                Video,
                await File.ReadAllBytesAsync(Path.Combine(
                    root,
                    artifact.RelativePath.Replace('/', Path.DirectorySeparatorChar))));
            Assert.Equal(3, diagnostics.Count);
            Assert.Contains(
                diagnostics,
                item => item.Contains("recorded hash", StringComparison.Ordinal));
            Assert.Contains(
                diagnostics,
                item => item.Contains("unsupported media type", StringComparison.Ordinal));
            Assert.Contains(
                diagnostics,
                item => item.Contains("could not be stored", StringComparison.Ordinal));
        }
        finally
        {
            SqliteConnection.ClearAllPools();
            if (Directory.Exists(root))
            {
                Directory.Delete(root, true);
            }
        }
    }

    private static JsonObject Reference(byte[] bytes, string mediaType)
    {
        var digest = Sha256(bytes);
        return new JsonObject
        {
            ["artifactId"] = digest,
            ["sha256"] = digest,
            ["mediaType"] = mediaType,
            ["byteLength"] = bytes.Length,
        };
    }

    private static JsonObject Asset(string id, JsonObject reference)
    {
        reference["id"] = id;
        return reference;
    }

    private static string Sha256(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private static WorkflowPackage Package() => new(
        "/tmp/package",
        "schema",
        "pkg",
        "Package",
        "1.0.0",
        string.Empty,
        "1.0",
        [],
        [],
        [],
        [],
        [],
        new Dictionary<string, string>());

    private static string TemporaryDirectory()
    {
        var path = Path.Combine(
            Path.GetTempPath(),
            $"storyforge-binary-ingestor-{Guid.NewGuid():N}");
        Directory.CreateDirectory(path);
        return path;
    }

    private sealed class FakeReader : IWorkflowArtifactReader
    {
        private readonly Func<string, WorkflowArtifactContent> _read;

        public FakeReader(Func<string, WorkflowArtifactContent> read)
        {
            _read = read;
        }

        public Task<WorkflowArtifactContent> ReadAsync(
            string artifactId,
            CancellationToken cancellationToken = default) =>
            Task.FromResult(_read(artifactId));
    }
}
