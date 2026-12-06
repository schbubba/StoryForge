using System.Net;
using System.Text.Json;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;

namespace InferencePlatform.Client.Tests;

public sealed class InferenceMappingTests
{
    private static InferenceRequest RequestWithEverything()
    {
        return new InferenceRequest
        {
            Model = "mock-7b",
            Provider = "mock",
            Parameters = new GenerationParameters
            {
                Temperature = 0.2,
                TopP = 0.9,
                TopK = 10,
                MaxTokens = 32,
                Stop = new[] { "END" },
                Seed = 7,
                ResponseFormat = new ResponseFormat
                {
                    Type = ResponseFormatType.JsonSchema,
                    JsonSchema = JsonDocument.Parse(
                        """{"type":"object","required":["title"],"properties":{"title":{"type":"string"}}}""")
                        .RootElement,
                },
                Tools = new[]
                {
                    new ToolDefinition
                    {
                        Name = "lookup",
                        Description = "Looks something up.",
                        Parameters = JsonDocument.Parse(
                            """{"type":"object","properties":{"city":{"type":"string"}}}""")
                            .RootElement,
                    },
                },
            },
            Messages = new[]
            {
                new ChatMessage { Role = MessageRole.System, Content = "You are terse." },
                new ChatMessage { Role = MessageRole.User, Content = "hello" },
            },
        };
    }

    [Fact]
    public async Task Infer_serializes_the_published_request_shape_including_nested_json()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(HttpStatusCode.OK, TestClient.MinimalInferenceResponse);

        await client.InferAsync(RequestWithEverything());

        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("/v1/inference", handler.Requests[0].RequestUri!.AbsolutePath);

        using var body = JsonDocument.Parse(handler.Bodies[0]);
        var root = body.RootElement;

        Assert.Equal("mock-7b", root.GetProperty("model").GetString());
        Assert.Equal("mock", root.GetProperty("provider").GetString());
        Assert.Equal("user", root.GetProperty("messages")[1].GetProperty("role").GetString());
        // The service generates an id when none is supplied, so an absent field is correct.
        Assert.False(root.TryGetProperty("request_id", out _));

        var parameters = root.GetProperty("parameters");
        Assert.Equal(0.2, parameters.GetProperty("temperature").GetDouble());
        Assert.Equal("auto", parameters.GetProperty("tool_choice").GetString());

        var schema = parameters.GetProperty("response_format").GetProperty("json_schema");
        Assert.Equal("string", schema.GetProperty("properties").GetProperty("title").GetProperty("type").GetString());
        Assert.Equal("title", schema.GetProperty("required")[0].GetString());

        var tool = parameters.GetProperty("tools")[0];
        Assert.Equal("lookup", tool.GetProperty("name").GetString());
        Assert.Equal("string", tool.GetProperty("parameters").GetProperty("properties").GetProperty("city").GetProperty("type").GetString());
    }

    [Fact]
    public async Task Infer_maps_outputs_usage_and_open_json_fields()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.OK,
            """
            {
              "request_id": "req_42",
              "provider_id": "mock",
              "model_id": "mock-7b",
              "output": {
                "text": "{\"title\":\"x\"}",
                "structured": { "title": "x", "tags": ["a", "b"] },
                "tool_calls": [
                  { "id": "call_1", "name": "lookup", "arguments": { "city": "Paris" } }
                ]
              },
              "finish_reason": "tool_calls",
              "usage": { "prompt_tokens": 10, "completion_tokens": 5, "total_tokens": 15 },
              "latency_ms": 12.5,
              "created_at": "2026-01-01T00:00:00+00:00",
              "metadata": { "engine": { "name": "colibri", "version": 2 } },
              "contract_version": "1.0.0",
              "an_additive_field": { "ignored": true }
            }
            """);

        var result = await client.InferAsync(RequestWithEverything());

        Assert.Equal("req_42", result.RequestId);
        Assert.Equal(FinishReason.ToolCalls, result.FinishReason);
        Assert.Equal(15, result.Usage.TotalTokens);
        Assert.Equal(12.5, result.LatencyMs);

        Assert.NotNull(result.Output.Structured);
        Assert.Equal("x", result.Output.Structured!.Value.GetProperty("title").GetString());
        Assert.Equal("b", result.Output.Structured.Value.GetProperty("tags")[1].GetString());

        var call = Assert.Single(result.Output.ToolCalls);
        Assert.Equal("call_1", call.Id);
        Assert.NotNull(call.Arguments);
        Assert.Equal("Paris", call.Arguments!.Value.GetProperty("city").GetString());

        Assert.Equal("colibri", result.Metadata["engine"].GetProperty("name").GetString());
    }

    [Fact]
    public async Task Infer_reports_a_response_that_violates_the_contract()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.OK,
            """{ "request_id": "req_1", "provider_id": "mock", "model_id": "mock-7b" }""");

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.InferAsync(RequestWithEverything()));

        Assert.Contains("output", exception.Message);
    }

    [Fact]
    public async Task Infer_rejects_a_tool_arguments_value_that_is_not_an_object()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(HttpStatusCode.OK, TestClient.MinimalInferenceResponse);
        var request = new InferenceRequest
        {
            Messages = new[]
            {
                new ChatMessage
                {
                    Role = MessageRole.Assistant,
                    ToolCalls = new[]
                    {
                        new ToolCall
                        {
                            Id = "call_1",
                            Name = "lookup",
                            Arguments = JsonDocument.Parse("[1,2]").RootElement,
                        },
                    },
                },
            },
        };

        await Assert.ThrowsAsync<ArgumentException>(() => client.InferAsync(request));
    }
}
