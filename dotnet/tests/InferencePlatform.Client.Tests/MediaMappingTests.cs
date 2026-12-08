using System.Net;
using InferencePlatform.Client;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;
using Microsoft.Extensions.Logging.Abstractions;

namespace InferencePlatform.Client.Tests;

public sealed class MediaMappingTests
{
    private static MediaGenerationRequest Request() => new()
    {
        Modality = MediaModality.Image,
        Prompt = "Mara waits at the switchboard.",
        Inputs = new[]
        {
            new MediaGenerationInput
            {
                ArtifactId = "episode-1:scene-1",
                Version = 2,
                ArtifactType = "scene",
                ContentHash = new string('a', 64),
            },
        },
        Engine = "fake-image",
        Seed = 12,
        Width = 640,
        Height = 360,
        Parameters = new Dictionary<string, string>(StringComparer.Ordinal)
        {
            ["camera"] = "static",
        },
    };

    [Fact]
    public async Task Generate_serializes_the_media_request_shape()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(HttpStatusCode.OK, MediaResponse());

        await client.GenerateMediaAsync(Request());

        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("/v1/media/generate", handler.Requests[0].RequestUri!.AbsolutePath);

        using var body = System.Text.Json.JsonDocument.Parse(handler.Bodies[0]);
        var root = body.RootElement;
        Assert.Equal("image", root.GetProperty("modality").GetString());
        Assert.Equal("fake-image", root.GetProperty("engine").GetString());
        Assert.Equal(12, root.GetProperty("seed").GetInt32());
        Assert.Equal(640, root.GetProperty("width").GetInt32());
        Assert.Equal("static", root.GetProperty("parameters").GetProperty("camera").GetString());
        var input = root.GetProperty("inputs")[0];
        Assert.Equal("episode-1:scene-1", input.GetProperty("artifact_id").GetString());
        Assert.Equal(2, input.GetProperty("version").GetInt32());
        Assert.Equal(new string('a', 64), input.GetProperty("content_hash").GetString());
    }

    [Fact]
    public async Task Generate_maps_bytes_and_provenance()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(HttpStatusCode.OK, MediaResponse());

        var result = await client.GenerateMediaAsync(Request());

        Assert.Equal(MediaGenerationStatus.Succeeded, result.Status);
        Assert.Equal(MediaModality.Image, result.Modality);
        Assert.Equal("fake-image", result.Provenance.EngineId);
        Assert.Equal("1.0.0", result.Provenance.EngineVersion);
        Assert.Equal("storyforge-fake-image-v1", result.Provenance.ModelId);
        Assert.Equal("CC0-1.0", result.Provenance.Licence);
        Assert.Equal(MediaExecution.Local, result.Provenance.Execution);
        Assert.Equal(12, result.Provenance.Seed);
        Assert.Equal("640", result.Provenance.Parameters["width"]);
        Assert.Single(result.Provenance.Inputs);

        var artifact = Assert.Single(result.Artifacts);
        Assert.Equal("image", artifact.ArtifactType);
        Assert.Equal("image/svg+xml", artifact.MediaType);
        Assert.Equal("<svg/>", System.Text.Encoding.UTF8.GetString(artifact.Content));
        Assert.Equal(640, artifact.Width);
    }

    [Fact]
    public async Task Generate_rejects_a_response_without_a_status()
    {
        var (client, handler) = TestClient.Create();
        var node = System.Text.Json.Nodes.JsonNode.Parse(MediaResponse())!;
        node.AsObject().Remove("status");
        handler.Json(HttpStatusCode.OK, node.ToJsonString());

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.GenerateMediaAsync(Request()));

        Assert.Contains("status", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_rejects_an_unknown_execution()
    {
        var (client, handler) = TestClient.Create();
        var node = System.Text.Json.Nodes.JsonNode.Parse(MediaResponse())!;
        node["provenance"]!.AsObject()["execution"] = "quantum";
        handler.Json(HttpStatusCode.OK, node.ToJsonString());

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.GenerateMediaAsync(Request()));

        Assert.Contains("execution", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_maps_a_failed_status()
    {
        var (client, handler) = TestClient.Create();
        var node = System.Text.Json.Nodes.JsonNode.Parse(MediaResponse())!;
        node["status"] = "failed";
        handler.Json(HttpStatusCode.OK, node.ToJsonString());

        var result = await client.GenerateMediaAsync(Request());

        Assert.Equal(MediaGenerationStatus.Failed, result.Status);
    }

    [Fact]
    public async Task Generate_rejects_an_unknown_status()
    {
        var (client, handler) = TestClient.Create();
        var node = System.Text.Json.Nodes.JsonNode.Parse(MediaResponse())!;
        node["status"] = "partial";
        handler.Json(HttpStatusCode.OK, node.ToJsonString());

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.GenerateMediaAsync(Request()));

        Assert.Contains("status", exception.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Generate_surfaces_the_normalised_error_envelope()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.BadGateway,
            """
            {
              "error": {
                "code": "media_generation_failed",
                "message": "The media engine failed to generate the requested asset"
              }
            }
            """);

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.GenerateMediaAsync(Request()));

        Assert.Equal("media_generation_failed", exception.Error?.Code);
        Assert.Equal(502, exception.StatusCode);
    }

    private static string MediaResponse() =>
        """
        {
          "request_id": "req_media",
          "status": "succeeded",
          "modality": "image",
          "artifacts": [
            {
              "artifact_type": "image",
              "media_type": "image/svg+xml",
              "file_name": "still.svg",
              "content_base64": "PHN2Zy8+",
              "byte_length": 6,
              "width": 640,
              "height": 360
            }
          ],
          "provenance": {
            "engine_id": "fake-image",
            "engine_version": "1.0.0",
            "model_id": "storyforge-fake-image-v1",
            "licence": "CC0-1.0",
            "execution": "local",
            "seed": 12,
            "parameters": { "width": "640", "height": "360" },
            "inputs": [
              {
                "artifact_id": "episode-1:scene-1",
                "version": 2,
                "artifact_type": "scene",
                "content_hash": "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"
              }
            ],
            "started_at": "2026-01-01T00:00:00+00:00",
            "completed_at": "2026-01-01T00:00:01+00:00"
          },
          "created_at": "2026-01-01T00:00:01+00:00",
          "contract_version": "1.0.0"
        }
        """;
}
