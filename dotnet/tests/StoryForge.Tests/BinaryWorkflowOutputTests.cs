using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Nodes;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.Logging;
using StoryForge.App.Web;
using StoryForge.Conductor.Workflows.Runs;

namespace StoryForge.Tests;

/// <summary>
/// Successful step audio/video outputs become project artifact families that
/// can be listed, previewed and served over byte ranges without leaking paths.
/// </summary>
public sealed class BinaryWorkflowOutputTests
{
    private static readonly byte[] Mp4 =
    [
        0x00, 0x00, 0x00, 0x18, 0x66, 0x74, 0x79, 0x70,
        0x6D, 0x70, 0x34, 0x32, 0x00, 0x00, 0x00, 0x00,
        0x6D, 0x70, 0x34, 0x32, 0x69, 0x73, 0x6F, 0x6D,
        0x01, 0x02, 0x03, 0x04, 0x05, 0x06, 0x07, 0x08,
    ];

    private static readonly byte[] Wav =
    [
        0x52, 0x49, 0x46, 0x46, 0x24, 0x00, 0x00, 0x00,
        0x57, 0x41, 0x56, 0x45, 0x66, 0x6D, 0x74, 0x20,
        0x10, 0x00, 0x00, 0x00, 0x01, 0x00, 0x01, 0x00,
        0x40, 0x1F, 0x00, 0x00, 0x80, 0x3E, 0x00, 0x00,
    ];

    private static readonly byte[] Zip =
    [
        0x50, 0x4B, 0x03, 0x04, 0x14, 0x00, 0x00, 0x00,
        0x08, 0x00, 0x00, 0x00, 0x21, 0x00, 0x00, 0x00,
    ];

    [Fact]
    public async Task Host_ingests_binary_step_outputs_and_serves_them_over_ranges()
    {
        await using var host = await BinaryHost.StartAsync();
        var projectId = await CreateProjectAsync(host.Client);
        var firstRun = await RunAsync(host.Client, projectId);
        var page = await GetJsonAsync(
            host.Client,
            $"/api/projects/{projectId}/artifacts?limit=200");
        var families = Families(page);
        var videoFamily = WorkflowRunStore.FamilyId(
            "binary-output",
            "render",
            "video");
        var wavFamily = WorkflowRunStore.FamilyId(
            "binary-output",
            "voice",
            "assets:voice-01");
        var zipFamily = WorkflowRunStore.FamilyId(
            "binary-output",
            "voice",
            "assets:bundle-01");
        var jsonFamily = WorkflowRunStore.FamilyId("binary-output", "render");

        var video = VersionSummary(families, videoFamily, 1);
        var videoHash = Sha256(Mp4);
        Assert.Equal("video/mp4", video.GetProperty("mediaType").GetString());
        Assert.Equal(Mp4.Length, video.GetProperty("byteLength").GetInt64());
        Assert.Equal(videoHash, video.GetProperty("contentHash").GetString());
        Assert.Equal(firstRun, video.GetProperty("runId").GetString());
        Assert.Equal("render", video.GetProperty("stepId").GetString());
        Assert.Equal(1, video.GetProperty("attempt").GetInt32());

        var wav = VersionSummary(families, wavFamily, 1);
        Assert.Equal("audio/wav", wav.GetProperty("mediaType").GetString());
        Assert.Equal(Wav.Length, wav.GetProperty("byteLength").GetInt64());
        Assert.Equal(Sha256(Wav), wav.GetProperty("contentHash").GetString());
        Assert.Equal("voice", wav.GetProperty("stepId").GetString());

        var archive = VersionSummary(families, zipFamily, 1);
        Assert.Equal("application/zip", archive.GetProperty("mediaType").GetString());
        Assert.Equal(Zip.Length, archive.GetProperty("byteLength").GetInt64());

        var json = VersionSummary(families, jsonFamily, 1);
        Assert.Equal("application/json", json.GetProperty("mediaType").GetString());
        Assert.Equal("render", json.GetProperty("stepId").GetString());

        var pageBody = page.RootElement.GetRawText();
        Assert.DoesNotContain(host.Root, pageBody, StringComparison.Ordinal);
        Assert.DoesNotContain("projects/", pageBody, StringComparison.Ordinal);
        Assert.DoesNotContain("relativePath", pageBody, StringComparison.Ordinal);

        using var runArtifacts = await GetJsonAsync(
            host.Client,
            $"/api/runs/{firstRun}/artifacts");
        var runArtifactsBody = runArtifacts.RootElement.GetRawText();
        Assert.DoesNotContain("\"path\"", runArtifactsBody, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Root, runArtifactsBody, StringComparison.Ordinal);
        Assert.DoesNotContain("projects/", runArtifactsBody, StringComparison.Ordinal);
        Assert.Contains(
            videoHash,
            runArtifactsBody,
            StringComparison.Ordinal);
        Assert.Contains(
            Sha256(Wav),
            runArtifactsBody,
            StringComparison.Ordinal);
        var runArtifactEntries = runArtifacts.RootElement.EnumerateArray().ToArray();
        var videoArtifact = runArtifactEntries.Single(item =>
            item.GetProperty("artifactId").GetString() == videoHash);
        Assert.Equal(
            new[] { "rendered-video" },
            videoArtifact.GetProperty("outputs")
                .EnumerateArray()
                .Select(item => item.GetString()!)
                .ToArray());
        var renderJsonArtifact = runArtifactEntries.Single(item =>
            item.GetProperty("stepId").GetString() == "render"
            && item.GetProperty("mediaType").GetString() == "application/json");
        Assert.Equal(0, renderJsonArtifact.GetProperty("outputs").GetArrayLength());
        var voiceJsonArtifact = runArtifactEntries.Single(item =>
            item.GetProperty("stepId").GetString() == "voice"
            && item.GetProperty("mediaType").GetString() == "application/json");
        Assert.Equal(0, voiceJsonArtifact.GetProperty("outputs").GetArrayLength());

        var detail = await GetJsonAsync(
            host.Client,
            $"/api/artifacts/{Uri.EscapeDataString(videoFamily)}/versions/1"
            + $"?projectId={projectId}");
        var detailBody = detail.RootElement.GetRawText();
        Assert.Equal(
            videoHash,
            detail.RootElement.GetProperty("contentHash").GetString());
        Assert.Equal(
            videoHash + ".mp4",
            detail.RootElement.GetProperty("fileName").GetString());
        Assert.Equal(
            $"/api/artifacts/{Uri.EscapeDataString(videoFamily)}"
            + $"/versions/1/content?projectId={projectId}",
            detail.RootElement.GetProperty("contentLink").GetString());
        Assert.Equal(
            0,
            detail.RootElement.GetProperty("parents").GetArrayLength());
        Assert.DoesNotContain(host.Root, detailBody, StringComparison.Ordinal);
        Assert.DoesNotContain("projects/", detailBody, StringComparison.Ordinal);
        Assert.DoesNotContain("relativePath", detailBody, StringComparison.Ordinal);

        var contentLink = detail.RootElement
            .GetProperty("contentLink")
            .GetString()!;
        using var full = await host.Client.GetAsync(contentLink);
        Assert.Equal(HttpStatusCode.OK, full.StatusCode);
        Assert.Equal("video/mp4", full.Content.Headers.ContentType?.MediaType);
        Assert.Contains(
            "bytes",
            full.Headers.AcceptRanges,
            StringComparer.Ordinal);
        Assert.Equal(Mp4, await full.Content.ReadAsByteArrayAsync());

        using var rangedRequest = new HttpRequestMessage(HttpMethod.Get, contentLink);
        rangedRequest.Headers.Range = new RangeHeaderValue(0, 3);
        using var ranged = await host.Client.SendAsync(rangedRequest);
        Assert.Equal(HttpStatusCode.PartialContent, ranged.StatusCode);
        Assert.StartsWith(
            "bytes 0-3/",
            ranged.Content.Headers.ContentRange?.ToString(),
            StringComparison.Ordinal);
        Assert.Equal(Mp4[..4], await ranged.Content.ReadAsByteArrayAsync());

        using var seekRequest = new HttpRequestMessage(HttpMethod.Get, contentLink);
        seekRequest.Headers.Range = new RangeHeaderValue(8, 15);
        using var seek = await host.Client.SendAsync(seekRequest);
        Assert.Equal(HttpStatusCode.PartialContent, seek.StatusCode);
        Assert.Equal(Mp4[8..16], await seek.Content.ReadAsByteArrayAsync());

        using var wavDetail = await GetJsonAsync(
            host.Client,
            $"/api/artifacts/{Uri.EscapeDataString(wavFamily)}/versions/1"
            + $"?projectId={projectId}");
        Assert.Equal(
            Sha256(Wav) + ".wav",
            wavDetail.RootElement.GetProperty("fileName").GetString());

        using var wavContent = await host.Client.GetAsync(
            $"/api/artifacts/{Uri.EscapeDataString(wavFamily)}/versions/1/content"
            + $"?projectId={projectId}");
        Assert.Equal(HttpStatusCode.OK, wavContent.StatusCode);
        Assert.Equal("audio/wav", wavContent.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Wav, await wavContent.Content.ReadAsByteArrayAsync());

        using var archiveDetail = await GetJsonAsync(
            host.Client,
            $"/api/artifacts/{Uri.EscapeDataString(zipFamily)}/versions/1"
            + $"?projectId={projectId}");
        Assert.Equal(
            Sha256(Zip) + ".zip",
            archiveDetail.RootElement.GetProperty("fileName").GetString());

        using var archiveContent = await host.Client.GetAsync(
            $"/api/artifacts/{Uri.EscapeDataString(zipFamily)}/versions/1/content"
            + $"?projectId={projectId}");
        Assert.Equal(HttpStatusCode.OK, archiveContent.StatusCode);
        Assert.Equal(
            "application/zip",
            archiveContent.Content.Headers.ContentType?.MediaType);
        Assert.Equal(Zip, await archiveContent.Content.ReadAsByteArrayAsync());

        using var jsonDetail = await GetJsonAsync(
            host.Client,
            $"/api/artifacts/{Uri.EscapeDataString(jsonFamily)}/versions/1"
            + $"?projectId={projectId}");
        Assert.True(
            !jsonDetail.RootElement.TryGetProperty("fileName", out var jsonFileName)
            || jsonFileName.ValueKind == JsonValueKind.Null);

        using var jsonContent = await host.Client.GetAsync(
            $"/api/artifacts/{Uri.EscapeDataString(jsonFamily)}/versions/1/content"
            + $"?projectId={projectId}");
        Assert.Equal("application/json", jsonContent.Content.Headers.ContentType?.MediaType);
        using var jsonBody = JsonDocument.Parse(
            await jsonContent.Content.ReadAsStringAsync());
        Assert.Equal(
            videoHash,
            jsonBody.RootElement.GetProperty("video").GetProperty("artifactId").GetString());

        var manifestPath = Path.Combine(
            host.DataDirectory,
            "projects",
            projectId,
            "artifacts",
            "manifest.json");
        var manifestDeadline = DateTime.UtcNow.AddSeconds(5);
        while (!File.Exists(manifestPath) && DateTime.UtcNow < manifestDeadline)
        {
            await Task.Delay(50);
        }

        Assert.True(File.Exists(manifestPath));
        var manifest = JsonNode.Parse(await File.ReadAllTextAsync(manifestPath))!;
        var files = manifest["artifacts"]!
            .AsArray()
            .Select(entry => entry!["file"]!.GetValue<string>())
            .ToHashSet(StringComparer.Ordinal);
        Assert.Contains(videoHash + ".mp4", files);
        Assert.Contains(Sha256(Wav) + ".wav", files);
        Assert.Contains(Sha256(Zip) + ".zip", files);
        Assert.All(
            files,
            file => Assert.True(File.Exists(Path.Combine(
                Path.GetDirectoryName(manifestPath)!,
                file))));

        var secondRun = await RunAsync(host.Client, projectId);
        using var secondPage = await GetJsonAsync(
            host.Client,
            $"/api/projects/{projectId}/artifacts?limit=200");
        var secondFamilies = Families(secondPage);
        var versions = Family(secondFamilies, videoFamily)
            .GetProperty("versions")
            .EnumerateArray()
            .ToArray();
        Assert.Equal(2, versions.Length);
        Assert.Equal(secondRun, versions[1].GetProperty("runId").GetString());
        var secondDetail = await GetJsonAsync(
            host.Client,
            $"/api/artifacts/{Uri.EscapeDataString(videoFamily)}/versions/2"
            + $"?projectId={projectId}");
        var parent = Assert.Single(
            secondDetail.RootElement.GetProperty("parents").EnumerateArray());
        Assert.Equal(videoFamily, parent.GetProperty("artifactId").GetString());
        Assert.Equal(1, parent.GetProperty("version").GetInt32());

        using var binaryDiff = await host.Client.GetAsync(
            $"/api/artifacts/{Uri.EscapeDataString(videoFamily)}/versions/2/diff"
            + $"?projectId={projectId}");
        Assert.Equal(HttpStatusCode.Conflict, binaryDiff.StatusCode);
        var diffBody = await binaryDiff.Content.ReadAsStringAsync();
        Assert.Contains("Only JSON", diffBody, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Root, diffBody, StringComparison.Ordinal);
        Assert.DoesNotContain("projects/", diffBody, StringComparison.Ordinal);
        Assert.True(host.Runtime.ReadCalls > 0);
    }

    [Fact]
    public async Task Host_keeps_the_json_result_when_one_binary_read_fails()
    {
        await using var host = await BinaryHost.StartAsync();
        host.Runtime.RemoveArtifact(Wav);
        var projectId = await CreateProjectAsync(host.Client);
        var runId = await RunAsync(host.Client, projectId);
        var wavFamily = WorkflowRunStore.FamilyId(
            "binary-output",
            "voice",
            "assets:voice-01");
        var zipFamily = WorkflowRunStore.FamilyId(
            "binary-output",
            "voice",
            "assets:bundle-01");
        var jsonFamily = WorkflowRunStore.FamilyId("binary-output", "voice");

        using var steps = await GetJsonAsync(
            host.Client,
            $"/api/runs/{runId}/steps");
        var voice = steps.RootElement.GetProperty("steps")
            .EnumerateArray()
            .Single(step => step.GetProperty("stepId").GetString() == "voice");
        Assert.Equal("succeeded", voice.GetProperty("status").GetString());
        Assert.Contains(
            voice.GetProperty("diagnostics")
                .EnumerateArray()
                .Select(item => item.GetString()),
            diagnostic => diagnostic is not null
                && diagnostic.Contains(
                    "could not be stored as a project artifact",
                    StringComparison.Ordinal));

        using var page = await GetJsonAsync(
            host.Client,
            $"/api/projects/{projectId}/artifacts?limit=200");
        var families = Families(page);
        Assert.False(families.ContainsKey(wavFamily));
        Assert.True(families.ContainsKey(zipFamily));
        Assert.True(families.ContainsKey(jsonFamily));
        var pageBody = page.RootElement.GetRawText();
        Assert.DoesNotContain(host.Root, pageBody, StringComparison.Ordinal);
        Assert.DoesNotContain("projects/", pageBody, StringComparison.Ordinal);

        var detail = await GetJsonAsync(
            host.Client,
            $"/api/artifacts/{Uri.EscapeDataString(jsonFamily)}/versions/1"
            + $"?projectId={projectId}");
        var contentLink = detail.RootElement
            .GetProperty("contentLink")
            .GetString()!;
        using var content = await host.Client.GetAsync(contentLink);
        content.EnsureSuccessStatusCode();
        var outputs = JsonNode.Parse(
            await content.Content.ReadAsStringAsync())!.AsObject();
        var assets = outputs["assets"]!["assets"]!.AsArray();
        Assert.Contains(
            assets,
            entry => entry is JsonObject item
                && item["artifactId"]?.GetValue<string>() == Sha256(Wav));
        Assert.Contains(
            assets,
            entry => entry is JsonObject item
                && item["artifactId"]?.GetValue<string>() == Sha256(Zip));
    }

    private static Dictionary<string, JsonElement> Families(JsonDocument page) =>
        page.RootElement.GetProperty("families")
            .EnumerateArray()
            .ToDictionary(
                family => family.GetProperty("artifactId").GetString()!,
                family => family,
                StringComparer.Ordinal);

    private static JsonElement Family(
        Dictionary<string, JsonElement> families,
        string familyId) =>
        families.TryGetValue(familyId, out var family)
            ? family
            : throw new InvalidOperationException(
                $"Family '{familyId}' was not listed.");

    private static JsonElement VersionSummary(
        Dictionary<string, JsonElement> families,
        string familyId,
        int version)
    {
        var family = Family(families, familyId);
        var versions = family.GetProperty("versions").EnumerateArray();
        var match = versions.FirstOrDefault(item =>
            item.GetProperty("version").GetInt32() == version);
        Assert.Equal(JsonValueKind.Object, match.ValueKind);
        return match;
    }

    private static async Task<string> CreateProjectAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/projects",
            new { name = "Binary media" });
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("projectId").GetString()
            ?? throw new InvalidOperationException("The project id was absent.");
    }

    private static async Task<string> RunAsync(HttpClient client, string projectId)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/runs",
            new
            {
                workflowId = "binary-output",
                version = "1.0.0",
                projectId,
                inputs = new
                {
                    timeline = new { note = "timeline" },
                    items = new { note = "items" },
                },
            });
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        using var started = JsonDocument.Parse(body);
        var runId = started.RootElement.GetProperty("runId").GetString()!;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            using var detail = await GetJsonAsync(client, $"/api/runs/{runId}");
            var status = detail.RootElement.GetProperty("status").GetString();
            if (status is "succeeded" or "failed" or "cancelled")
            {
                Assert.True(
                    status == "succeeded",
                    detail.RootElement.GetProperty("error").GetString());
                return runId;
            }

            await Task.Delay(50);
        }

        throw new InvalidOperationException($"Run '{runId}' did not finish.");
    }

    private static async Task<JsonDocument> GetJsonAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        response.EnsureSuccessStatusCode();
        return JsonDocument.Parse(await response.Content.ReadAsStringAsync());
    }

    private static string Sha256(byte[] bytes) =>
        Convert.ToHexString(SHA256.HashData(bytes)).ToLowerInvariant();

    private sealed class BinaryHost : IAsyncDisposable
    {
        private readonly WebServerHandle _server;

        private BinaryHost(
            string root,
            BinaryRuntime runtime,
            WebServerHandle server,
            HttpClient client)
        {
            Root = root;
            Runtime = runtime;
            _server = server;
            Client = client;
        }

        public string Root { get; }

        public string DataDirectory => Path.Combine(Root, "data");

        public BinaryRuntime Runtime { get; }

        public HttpClient Client { get; }

        public static async Task<BinaryHost> StartAsync()
        {
            var root = Path.Combine(
                Path.GetTempPath(),
                $"storyforge-binary-output-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var workflows = Path.Combine(root, "workflows");
            WritePackage(workflows);
            var runtime = await BinaryRuntime.StartAsync();
            try
            {
                var server = await new WebCommand().StartAsync(new WebCommandOptions
                {
                    Port = 0,
                    WorkflowsDirectory = workflows,
                    DataDirectory = Path.Combine(root, "data"),
                    UiDirectory = Path.Combine(root, "no-ui"),
                    InferenceBaseAddress = runtime.BaseAddress,
                    InferenceTimeout = TimeSpan.FromSeconds(5),
                });
                return new BinaryHost(
                    root,
                    runtime,
                    server,
                    server.CreateClient());
            }
            catch
            {
                await runtime.DisposeAsync();
                Delete(root);
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            Client.Dispose();
            await _server.DisposeAsync();
            await Runtime.DisposeAsync();
            Delete(Root);
        }

        private static void WritePackage(string workflows)
        {
            var package = Path.Combine(workflows, "binary-output");
            var models = Path.Combine(package, "models");
            Directory.CreateDirectory(models);
            File.WriteAllText(
                Path.Combine(package, "workflow.yaml"),
                """
                schema: storyforge.workflow/v2
                id: binary-output
                name: Binary output
                version: 1.0.0
                description: Produces one video and a list of audio and archive assets.
                runtime:
                  contract: storyforge.workflow-runtime/v1
                requirements:
                  capabilities:
                    - media-generation@1.0.0
                    - media-render@1.0.0
                inputs:
                  - name: timeline
                    model: models/timeline.yaml
                    required: true
                    description: The timeline input.
                  - name: items
                    model: models/items.yaml
                    required: true
                    description: The media item list.
                outputs:
                  - name: rendered-video
                    model: models/video.yaml
                    from: render.video
                models:
                  - path: models/timeline.yaml
                  - path: models/items.yaml
                  - path: models/video.yaml
                  - path: models/assets.yaml
                steps:
                  - id: render
                    uses: timeline.render@1.0.0
                    description: Render the timeline to one MP4.
                    config:
                      codec: h264
                      crf: "20"
                      audioBitrate: 192k
                    inputs:
                      - name: timeline
                        model: models/timeline.yaml
                        from: inputs.timeline
                    outputs:
                      - name: video
                        model: models/video.yaml
                  - id: voice
                    uses: media.generate@1.0.0
                    description: Generate speech and a packaged asset.
                    config:
                      modality: speech
                    inputs:
                      - name: items
                        model: models/items.yaml
                        from: inputs.items
                    outputs:
                      - name: assets
                        model: models/assets.yaml
                """);
            WriteObjectModel(models, "timeline", "Timeline");
            WriteObjectModel(models, "items", "Items");
            WriteObjectModel(models, "assets", "Assets");
            File.WriteAllText(
                Path.Combine(models, "video.yaml"),
                """
                schema: storyforge.data-model/v1
                id: video
                name: Video asset
                version: 1.0.0
                kind: binary
                description: One rendered MP4.
                fields: []
                """);
        }

        private static void WriteObjectModel(
            string directory,
            string id,
            string name) =>
            File.WriteAllText(
                Path.Combine(directory, $"{id}.yaml"),
                $"""
                schema: storyforge.data-model/v1
                id: {id}
                name: {name}
                version: 1.0.0
                kind: object
                description: A {name} object.
                fields:
                  - name: note
                    type: string
                    required: false
                    description: An optional note.
                """);

        private static void Delete(string path)
        {
            SqliteConnection.ClearAllPools();
            try
            {
                if (Directory.Exists(path))
                {
                    Directory.Delete(path, true);
                }
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class BinaryRuntime : IAsyncDisposable
    {
        private readonly WebApplication _app;
        private readonly Dictionary<string, (byte[] Bytes, string MediaType)> _artifacts =
            new(StringComparer.Ordinal);

        private BinaryRuntime(WebApplication app)
        {
            _app = app;
            BaseAddress = new Uri("http://127.0.0.1");
            AddArtifact(Mp4, "video/mp4");
            AddArtifact(Wav, "audio/wav");
            AddArtifact(Zip, "application/zip");
        }

        public Uri BaseAddress { get; private set; }

        public int ReadCalls { get; private set; }

        public void RemoveArtifact(byte[] bytes) =>
            _artifacts.Remove(Sha256(bytes));

        public static async Task<BinaryRuntime> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory,
            });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var runtime = new BinaryRuntime(app);
            app.MapGet(
                "/v1/health",
                () => Results.Text(
                    RuntimeStubServer.HealthyHealth,
                    "application/json"));
            app.MapPost(
                "/v1/workflow/steps/execute",
                async (HttpContext context) =>
                {
                    using var document = await JsonDocument.ParseAsync(
                        context.Request.Body);
                    var stepId = document.RootElement
                        .GetProperty("step_id")
                        .GetString();
                    JsonObject outputs = stepId == "render"
                        ? new JsonObject
                        {
                            ["video"] = ArtifactReference(Mp4, "video/mp4"),
                        }
                        : new JsonObject
                        {
                            ["assets"] = new JsonObject
                            {
                                ["assets"] = new JsonArray(
                                    Asset("voice-01", Wav, "audio/wav"),
                                    Asset("bundle-01", Zip, "application/zip")),
                            },
                        };
                    return Results.Json(new { status = "succeeded", outputs });
                });
            app.MapGet(
                "/v1/workflow/artifacts/{artifactId}",
                (string artifactId, HttpContext context) =>
                {
                    runtime.ReadCalls++;
                    if (!runtime._artifacts.TryGetValue(
                            artifactId,
                            out var artifact))
                    {
                        return Results.NotFound();
                    }

                    return Results.Bytes(artifact.Bytes, artifact.MediaType);
                });
            await app.StartAsync();
            runtime.BaseAddress = new Uri(app.Urls.First());
            return runtime;
        }

        public async ValueTask DisposeAsync()
        {
            await _app.StopAsync();
            await _app.DisposeAsync();
        }

        private void AddArtifact(byte[] bytes, string mediaType) =>
            _artifacts[Sha256(bytes)] = (bytes, mediaType);

        private static JsonObject Asset(string id, byte[] bytes, string mediaType)
        {
            var reference = ArtifactReference(bytes, mediaType);
            reference["id"] = id;
            return reference;
        }

        private static JsonObject ArtifactReference(byte[] bytes, string mediaType)
        {
            var digest = Sha256(bytes);
            var extension = mediaType switch
            {
                "video/mp4" => ".mp4",
                "audio/wav" => ".wav",
                "application/zip" => ".zip",
                _ => ".bin",
            };
            return new JsonObject
            {
                ["artifactId"] = digest,
                ["sha256"] = digest,
                ["mediaType"] = mediaType,
                ["path"] = digest + extension,
                ["byteLength"] = bytes.Length,
            };
        }
    }
}
