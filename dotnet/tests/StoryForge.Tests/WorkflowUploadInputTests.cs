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
using StoryForge.App.Workflows;

namespace StoryForge.Tests;

/// <summary>Project uploads can be staged as binary workflow run inputs.</summary>
public sealed class WorkflowUploadInputTests
{
    private static readonly byte[] Png =
        [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, 0x01, 0x02, 0x03];

    [Fact]
    public async Task Host_stages_an_upload_for_a_binary_run_input()
    {
        await using var host = await UploadHost.StartAsync();
        var projectId = await CreateProjectAsync(host.Client);
        var uploadId = await UploadPngAsync(host.Client, projectId);

        using var response = await host.Client.PostAsJsonAsync(
            "/api/runs",
            RunRequest(projectId, uploadId));
        var startBody = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.DoesNotContain(host.Root, startBody, StringComparison.Ordinal);
        using var started = JsonDocument.Parse(startBody);
        var runId = started.RootElement.GetProperty("runId").GetString()!;

        using var detail = await WaitForRunAsync(host.Client, runId);
        Assert.Equal(
            "succeeded",
            detail.RootElement.GetProperty("status").GetString());

        Assert.Equal(1, host.Runtime.StageCalls);
        Assert.Equal("image/png", host.Runtime.StagedMediaType);
        Assert.Equal("application/octet-stream", host.Runtime.StagedContentType);
        Assert.Equal(Png, host.Runtime.StagedBytes);

        Assert.NotNull(host.Runtime.StepRequestJson);
        Assert.DoesNotContain(host.Root, host.Runtime.StepRequestJson!, StringComparison.Ordinal);
        using var stepRequest = JsonDocument.Parse(host.Runtime.StepRequestJson!);
        var reference = stepRequest.RootElement
            .GetProperty("inputs")
            .GetProperty("video");
        var digest = Convert.ToHexString(SHA256.HashData(Png)).ToLowerInvariant();
        Assert.Equal(digest, reference.GetProperty("artifactId").GetString());
        Assert.Equal(digest, reference.GetProperty("sha256").GetString());
        Assert.Equal("image/png", reference.GetProperty("mediaType").GetString());
        Assert.Equal($"{digest}.bin", reference.GetProperty("path").GetString());
        Assert.Equal(Png.Length, reference.GetProperty("byteLength").GetInt64());
        Assert.False(Path.IsPathRooted(reference.GetProperty("path").GetString()));

        using var download = await host.Client.GetAsync(
            $"/api/projects/{projectId}/uploads/{uploadId}");
        download.EnsureSuccessStatusCode();
        Assert.Equal(Png, await download.Content.ReadAsByteArrayAsync());
    }

    [Fact]
    public async Task Host_stages_an_upload_for_a_batch_input()
    {
        await using var host = await UploadHost.StartAsync();
        var projectId = await CreateProjectAsync(host.Client);
        var uploadId = await UploadPngAsync(host.Client, projectId);

        using var response = await host.Client.PostAsJsonAsync(
            "/api/batches",
            new
            {
                projectId,
                workflowId = "upload-input",
                version = "1.0.0",
                items = new[]
                {
                    new
                    {
                        inputs = new
                        {
                            reference = new { uploadArtifactId = uploadId },
                        },
                    },
                },
            });
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        Assert.DoesNotContain(host.Root, body, StringComparison.Ordinal);
        using var created = JsonDocument.Parse(body);
        var runId = created.RootElement
            .GetProperty("runs")[0]
            .GetProperty("runId")
            .GetString()!;

        using var detail = await WaitForRunAsync(host.Client, runId);
        Assert.Equal(
            "succeeded",
            detail.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, host.Runtime.StageCalls);
        Assert.NotNull(host.Runtime.StepRequestJson);
        using var stepRequest = JsonDocument.Parse(host.Runtime.StepRequestJson!);
        var digest = Convert.ToHexString(SHA256.HashData(Png)).ToLowerInvariant();
        Assert.Equal(
            digest,
            stepRequest.RootElement
                .GetProperty("inputs")
                .GetProperty("video")
                .GetProperty("artifactId")
                .GetString());
    }

    [Fact]
    public async Task Host_resolves_text_and_object_upload_references()
    {
        await using var host = await UploadHost.StartAsync();
        var projectId = await CreateProjectAsync(host.Client);
        var binaryId = await UploadPngAsync(host.Client, projectId);
        var briefId = await UploadAsync(
            host.Client,
            projectId,
            "brief.md",
            "text/markdown",
            Encoding.UTF8.GetBytes("# Brief\nA short brief."));
        var outlineId = await UploadAsync(
            host.Client,
            projectId,
            "outline.txt",
            "text/plain",
            Encoding.UTF8.GetBytes("""{"title":"Uploaded outline"}"""));

        using var invalid = await host.Client.PostAsJsonAsync(
            "/api/runs",
            new
            {
                workflowId = "upload-input",
                version = "1.0.0",
                projectId,
                inputs = new { outline = new { uploadArtifactId = briefId } },
            });
        var invalidBody = await invalid.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains(
            "is not a JSON object for workflow input 'outline'",
            invalidBody,
            StringComparison.Ordinal);
        Assert.DoesNotContain(host.Root, invalidBody, StringComparison.Ordinal);
        Assert.Equal(0, host.Runtime.StageCalls);

        using var response = await host.Client.PostAsJsonAsync(
            "/api/runs",
            new
            {
                workflowId = "upload-input",
                version = "1.0.0",
                projectId,
                inputs = new
                {
                    reference = new { uploadArtifactId = binaryId },
                    brief = new { uploadArtifactId = briefId },
                    outline = new { uploadArtifactId = outlineId },
                },
            });
        var body = await response.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.Accepted, response.StatusCode);
        Assert.DoesNotContain(host.Root, body, StringComparison.Ordinal);
        using var started = JsonDocument.Parse(body);
        var runId = started.RootElement.GetProperty("runId").GetString()!;

        using var detail = await WaitForRunAsync(host.Client, runId);
        Assert.Equal(
            "succeeded",
            detail.RootElement.GetProperty("status").GetString());
        Assert.Equal(1, host.Runtime.StageCalls);
    }

    [Fact]
    public async Task Host_refuses_an_upload_whose_bytes_changed()
    {
        await using var host = await UploadHost.StartAsync();
        var projectId = await CreateProjectAsync(host.Client);
        var uploadId = await UploadPngAsync(host.Client, projectId);
        var stored = Directory
            .GetFiles(host.Root, $"{uploadId}.*", SearchOption.AllDirectories)
            .Single();
        File.WriteAllBytes(stored, Encoding.UTF8.GetBytes("changed"));

        using var response = await host.Client.PostAsJsonAsync(
            "/api/runs",
            RunRequest(projectId, uploadId));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains(
            "does not match its stored content",
            body,
            StringComparison.Ordinal);
        Assert.DoesNotContain(host.Root, body, StringComparison.Ordinal);
        Assert.Equal(0, host.Runtime.StageCalls);
        using var runs = JsonDocument.Parse(await host.Client.GetStringAsync("/api/runs"));
        Assert.Equal(0, runs.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task Host_refuses_missing_and_invalid_upload_references()
    {
        await using var host = await UploadHost.StartAsync();
        var projectId = await CreateProjectAsync(host.Client);
        var otherProject = await CreateProjectAsync(host.Client);
        var uploadId = await UploadPngAsync(host.Client, projectId);
        var missingId = new string('a', 64);

        using var missing = await host.Client.PostAsJsonAsync(
            "/api/runs",
            RunRequest(projectId, missingId));
        var missingBody = await missing.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        Assert.Contains(
            $"Upload '{missingId}' was not found in project '{projectId}'.",
            missingBody,
            StringComparison.Ordinal);
        Assert.DoesNotContain(host.Root, missingBody, StringComparison.Ordinal);

        using var other = await host.Client.PostAsJsonAsync(
            "/api/runs",
            RunRequest(otherProject, uploadId));
        Assert.Equal(HttpStatusCode.NotFound, other.StatusCode);

        using var invalid = await host.Client.PostAsJsonAsync(
            "/api/runs",
            RunRequest(projectId, "../escape"));
        var invalidBody = await invalid.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        Assert.Contains("uploadArtifactId", invalidBody, StringComparison.Ordinal);
        Assert.DoesNotContain("../escape", invalidBody, StringComparison.Ordinal);
        Assert.Equal(0, host.Runtime.StageCalls);
    }

    [Fact]
    public async Task Host_refuses_a_binary_input_for_an_archived_project()
    {
        await using var host = await UploadHost.StartAsync();
        var projectId = await CreateProjectAsync(host.Client);
        var uploadId = await UploadPngAsync(host.Client, projectId);
        using var archived = await host.Client.PostAsync(
            $"/api/projects/{projectId}/archive",
            null);
        Assert.Equal(HttpStatusCode.OK, archived.StatusCode);

        using var response = await host.Client.PostAsJsonAsync(
            "/api/runs",
            RunRequest(projectId, uploadId));
        var body = await response.Content.ReadAsStringAsync();

        Assert.Equal(HttpStatusCode.Conflict, response.StatusCode);
        Assert.Contains("archived", body, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(0, host.Runtime.StageCalls);
    }

    [Fact]
    public async Task Host_maps_a_runtime_staging_failure_without_leaking_a_path()
    {
        await using var host = await UploadHost.StartAsync();
        var projectId = await CreateProjectAsync(host.Client);
        var uploadId = await UploadPngAsync(host.Client, projectId);
        host.Runtime.StageStatus = 413;

        using var tooLarge = await host.Client.PostAsJsonAsync(
            "/api/runs",
            RunRequest(projectId, uploadId));
        var tooLargeBody = await tooLarge.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, tooLarge.StatusCode);
        Assert.Contains("larger than", tooLargeBody, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Root, tooLargeBody, StringComparison.Ordinal);

        host.Runtime.StageStatus = 500;
        using var refused = await host.Client.PostAsJsonAsync(
            "/api/runs",
            RunRequest(projectId, uploadId));
        var refusedBody = await refused.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, refused.StatusCode);
        Assert.Contains("refused to store the upload", refusedBody, StringComparison.Ordinal);
        Assert.DoesNotContain(host.Root, refusedBody, StringComparison.Ordinal);

        host.Runtime.StageStatus = 201;
        host.Runtime.StagePathOverride = Path.Combine(host.Root, "secret.png");
        using var malformed = await host.Client.PostAsJsonAsync(
            "/api/runs",
            RunRequest(projectId, uploadId));
        var malformedBody = await malformed.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, malformed.StatusCode);
        Assert.DoesNotContain(host.Root, malformedBody, StringComparison.Ordinal);
        Assert.DoesNotContain("secret.png", malformedBody, StringComparison.Ordinal);

        host.Runtime.StagePathOverride = null;
        host.Runtime.StageMediaTypeOverride = "text/plain";
        using var mismatched = await host.Client.PostAsJsonAsync(
            "/api/runs",
            RunRequest(projectId, uploadId));
        var mismatchedBody = await mismatched.Content.ReadAsStringAsync();
        Assert.Equal(HttpStatusCode.BadGateway, mismatched.StatusCode);
        Assert.DoesNotContain(host.Root, mismatchedBody, StringComparison.Ordinal);

        using var runs = JsonDocument.Parse(await host.Client.GetStringAsync("/api/runs"));
        Assert.Equal(0, runs.RootElement.GetArrayLength());
    }

    [Fact]
    public async Task Runtime_client_maps_an_unreachable_runtime_to_503()
    {
        using var http = new HttpClient(new ThrowingHandler());
        using var client = new WorkflowStepRuntimeClient(
            new Uri("http://127.0.0.1"),
            httpClient: http);

        var error = await Assert.ThrowsAsync<WorkflowArtifactStagingException>(
            () => client.StageAsync(Png, "image/png"));

        Assert.Equal(503, error.StatusCode);
        Assert.DoesNotContain("secret-path", error.Message, StringComparison.Ordinal);
    }

    private static object RunRequest(string projectId, string uploadId) => new
    {
        workflowId = "upload-input",
        version = "1.0.0",
        projectId,
        inputs = new
        {
            reference = new { uploadArtifactId = uploadId },
        },
    };

    private static async Task<string> CreateProjectAsync(HttpClient client)
    {
        using var response = await client.PostAsJsonAsync(
            "/api/projects",
            new { name = "Uploads" });
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("projectId").GetString()
            ?? throw new InvalidOperationException("The project id was absent.");
    }

    private static Task<string> UploadPngAsync(HttpClient client, string projectId) =>
        UploadAsync(client, projectId, "reference.png", "image/png", Png);

    private static async Task<string> UploadAsync(
        HttpClient client,
        string projectId,
        string fileName,
        string contentType,
        byte[] bytes)
    {
        using var content = new MultipartFormDataContent();
        var file = new ByteArrayContent(bytes);
        file.Headers.ContentType = new MediaTypeHeaderValue(contentType);
        content.Add(file, "file", fileName);
        using var response = await client.PostAsync(
            $"/api/projects/{projectId}/uploads",
            content);
        response.EnsureSuccessStatusCode();
        using var document = JsonDocument.Parse(
            await response.Content.ReadAsStringAsync());
        return document.RootElement.GetProperty("artifactId").GetString()
            ?? throw new InvalidOperationException("The upload id was absent.");
    }

    private static async Task<JsonDocument> WaitForRunAsync(
        HttpClient client,
        string runId)
    {
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            using var response = await client.GetAsync($"/api/runs/{runId}");
            response.EnsureSuccessStatusCode();
            var body = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(body);
            var status = document.RootElement.GetProperty("status").GetString();
            if (status is "succeeded" or "failed" or "cancelled")
            {
                return JsonDocument.Parse(body);
            }

            await Task.Delay(50);
        }

        throw new InvalidOperationException($"Run '{runId}' did not finish.");
    }

    private sealed class UploadHost : IAsyncDisposable
    {
        private readonly string _root;
        private readonly WebServerHandle _server;

        private UploadHost(
            string root,
            UploadRuntime runtime,
            WebServerHandle server,
            HttpClient client)
        {
            _root = root;
            Runtime = runtime;
            _server = server;
            Client = client;
        }

        public string Root => _root;

        public UploadRuntime Runtime { get; }

        public HttpClient Client { get; }

        public static async Task<UploadHost> StartAsync()
        {
            var root = Path.Combine(
                Path.GetTempPath(),
                $"storyforge-upload-input-{Guid.NewGuid():N}");
            Directory.CreateDirectory(root);
            var workflows = Path.Combine(root, "workflows");
            WritePackage(workflows);
            var runtime = await UploadRuntime.StartAsync();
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
                return new UploadHost(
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
            Delete(_root);
        }

        private static void WritePackage(string workflows)
        {
            var package = Path.Combine(workflows, "upload-input");
            var models = Path.Combine(package, "models");
            Directory.CreateDirectory(models);
            File.WriteAllText(
                Path.Combine(package, "workflow.yaml"),
                """
                schema: storyforge.workflow/v2
                id: upload-input
                name: Upload input
                version: 1.0.0
                description: Packages an uploaded binary reference.
                runtime:
                  contract: storyforge.workflow-runtime/v1
                requirements:
                  capabilities:
                    - media-render@1.0.0
                inputs:
                  - name: reference
                    model: models/reference.yaml
                    required: true
                    description: The uploaded reference file.
                  - name: brief
                    model: models/brief-text.yaml
                    required: false
                    description: A brief.
                  - name: outline
                    model: models/brief-object.yaml
                    required: false
                    description: An outline.
                models:
                  - path: models/reference.yaml
                  - path: models/brief-text.yaml
                  - path: models/brief-object.yaml
                  - path: models/video.yaml
                  - path: models/manifest.yaml
                steps:
                  - id: export
                    uses: export.package@1.0.0
                    description: Export the reference file.
                    inputs:
                      - name: video
                        model: models/reference.yaml
                        from: inputs.reference
                    outputs:
                      - name: video
                        model: models/video.yaml
                      - name: manifest
                        model: models/manifest.yaml
                """);
            WriteBinaryModel(models, "reference", "Reference");
            WriteBinaryModel(models, "video", "Video asset");
            WriteBinaryModel(models, "manifest", "Export manifest");
            File.WriteAllText(
                Path.Combine(models, "brief-text.yaml"),
                """
                schema: storyforge.data-model/v1
                id: brief-text
                name: Brief text
                version: 1.0.0
                kind: text
                description: A text brief.
                fields: []
                """);
            File.WriteAllText(
                Path.Combine(models, "brief-object.yaml"),
                """
                schema: storyforge.data-model/v1
                id: brief-object
                name: Brief object
                version: 1.0.0
                kind: object
                description: An object brief.
                fields:
                  - name: title
                    type: string
                    required: true
                    description: The title.
                """);
        }

        private static void WriteBinaryModel(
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
                kind: binary
                description: A binary value.
                fields: []
                """);

        private static void Delete(string path)
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(path, true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }

    private sealed class UploadRuntime : IAsyncDisposable
    {
        private readonly WebApplication _app;

        private UploadRuntime(WebApplication app)
        {
            _app = app;
            BaseAddress = new Uri("http://127.0.0.1");
        }

        public Uri BaseAddress { get; private set; }

        public int StageCalls { get; private set; }

        public byte[]? StagedBytes { get; private set; }

        public string? StagedMediaType { get; private set; }

        public string? StagedContentType { get; private set; }

        public string? StepRequestJson { get; private set; }

        public int StageStatus { get; set; } = 201;

        public string? StagePathOverride { get; set; }

        public string? StageMediaTypeOverride { get; set; }

        public static async Task<UploadRuntime> StartAsync()
        {
            var builder = WebApplication.CreateSlimBuilder(new WebApplicationOptions
            {
                ContentRootPath = AppContext.BaseDirectory,
            });
            builder.Logging.ClearProviders();
            builder.WebHost.UseUrls("http://127.0.0.1:0");
            var app = builder.Build();
            var runtime = new UploadRuntime(app);
            app.MapGet(
                "/v1/health",
                () => Results.Text(
                    RuntimeStubServer.HealthyHealth,
                    "application/json"));
            app.MapPost(
                "/v1/workflow/artifacts",
                async (HttpContext context) =>
                {
                    using var buffer = new MemoryStream();
                    await context.Request.Body.CopyToAsync(buffer);
                    var bytes = buffer.ToArray();
                    var mediaType = context.Request.Query["media_type"].ToString();
                    runtime.StageCalls++;
                    runtime.StagedBytes = bytes;
                    runtime.StagedMediaType = mediaType;
                    runtime.StagedContentType =
                        context.Request.ContentType?.Split(';')[0].Trim();
                    if (runtime.StageStatus != 201)
                    {
                        return Results.Content(
                            """{"error":{"code":"refused","message":"Refused"}}""",
                            "application/json",
                            Encoding.UTF8,
                            runtime.StageStatus);
                    }

                    var digest = Convert.ToHexString(SHA256.HashData(bytes))
                        .ToLowerInvariant();
                    var path = runtime.StagePathOverride ?? $"{digest}.bin";
                    var body = new JsonObject
                    {
                        ["artifact_id"] = digest,
                        ["sha256"] = digest,
                        ["media_type"] = runtime.StageMediaTypeOverride ?? mediaType,
                        ["path"] = path,
                        ["byte_length"] = bytes.Length,
                    };
                    return Results.Content(
                        body.ToJsonString(),
                        "application/json",
                        Encoding.UTF8,
                        201);
                });
            app.MapPost(
                "/v1/workflow/steps/execute",
                async (HttpContext context) =>
                {
                    using (var reader = new StreamReader(context.Request.Body))
                    {
                        runtime.StepRequestJson = await reader.ReadToEndAsync();
                    }

                    return Results.Json(new
                    {
                        status = "succeeded",
                        outputs = new JsonObject
                        {
                            ["video"] = ArtifactReference(new string('a', 64)),
                            ["manifest"] = ArtifactReference(new string('b', 64)),
                        },
                    });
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

        private static JsonObject ArtifactReference(string id) => new()
        {
            ["artifactId"] = id,
            ["sha256"] = id,
            ["mediaType"] = "image/png",
            ["path"] = $"{id}.bin",
            ["byteLength"] = 1,
        };
    }

    private sealed class ThrowingHandler : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) =>
            Task.FromException<HttpResponseMessage>(
                new HttpRequestException("secret-path"));
    }
}
