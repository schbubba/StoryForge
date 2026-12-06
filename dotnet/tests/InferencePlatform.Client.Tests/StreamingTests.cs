using System.Net;
using System.Net.Http.Headers;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;

namespace InferencePlatform.Client.Tests;

public sealed class StreamingTests
{
    private static InferenceRequest SimpleRequest() => new()
    {
        Messages = new[] { new ChatMessage { Role = MessageRole.User, Content = "hi" } },
    };

    private const string MetadataFrame =
        """{"type":"metadata","request_id":"req_s","provider_id":"mock","model_id":"mock-7b","index":0,"contract_version":"1.0.0","created_at":"2026-01-01T00:00:00+00:00"}""";

    [Fact]
    public async Task Stream_yields_metadata_deltas_and_done_in_order()
    {
        var (client, handler) = TestClient.Create();
        handler.EventStream(
            HttpStatusCode.OK,
            TestClient.Sse(
                ("metadata", MetadataFrame),
                ("delta", """{"type":"delta","request_id":"req_s","index":1,"delta":"Hel"}"""),
                ("delta", """{"type":"delta","request_id":"req_s","index":2,"delta":"lo"}"""),
                ("done", """{"type":"done","request_id":"req_s","index":3,"finish_reason":"stop","usage":{"prompt_tokens":2,"completion_tokens":2,"total_tokens":4}}""")));

        var events = await TestClient.CollectAsync(client.StreamAsync(SimpleRequest()));

        Assert.Equal(
            new[] { StreamEventKind.Metadata, StreamEventKind.Delta, StreamEventKind.Delta, StreamEventKind.Done },
            events.Select(item => item.Kind));
        Assert.Equal("Hello", string.Concat(events.Where(item => item.Kind == StreamEventKind.Delta).Select(item => item.Delta)));
        Assert.Equal(FinishReason.Stop, events[^1].FinishReason);
        Assert.Equal(4, events[^1].Usage!.TotalTokens);
        Assert.Equal("mock-7b", events[0].ModelId);

        Assert.Equal(HttpMethod.Post, handler.Requests[0].Method);
        Assert.Equal("/v1/inference/stream", handler.Requests[0].RequestUri!.AbsolutePath);
        var accept = handler.Requests[0].Headers.Accept.ToString();
        Assert.Contains("text/event-stream", accept);
    }

    [Fact]
    public async Task Stream_handles_crlf_comments_and_multi_line_data()
    {
        var (client, handler) = TestClient.Create();
        var body =
            ": keep-alive\r\n\r\n"
            + "event: metadata\r\ndata: " + MetadataFrame + "\r\n\r\n"
            + "event: delta\r\ndata: {\"type\":\"delta\",\r\ndata: \"request_id\":\"req_s\",\"index\":1,\"delta\":\"hi\"}\r\n\r\n"
            + "event: done\r\ndata: {\"type\":\"done\",\"request_id\":\"req_s\",\"finish_reason\":\"length\"}\r\n\r\n";
        handler.EventStream(HttpStatusCode.OK, body);

        var events = await TestClient.CollectAsync(client.StreamAsync(SimpleRequest()));

        Assert.Equal(3, events.Count);
        Assert.Equal("hi", events[1].Delta);
        Assert.Equal(FinishReason.Length, events[2].FinishReason);
    }

    [Fact]
    public async Task Terminal_error_event_is_yielded_and_then_thrown()
    {
        var (client, handler) = TestClient.Create();
        handler.EventStream(
            HttpStatusCode.OK,
            TestClient.Sse(
                ("metadata", MetadataFrame),
                ("error", """{"type":"error","request_id":"req_s","error":{"code":"provider_unavailable","message":"The inference provider is unavailable","provider_id":"mock","retryable":true,"details":{"reason":"down"}}}""")));

        var events = new List<InferenceStreamEvent>();
        var exception = await Assert.ThrowsAsync<InferenceStreamException>(async () =>
        {
            await foreach (var item in client.StreamAsync(SimpleRequest()))
            {
                events.Add(item);
            }
        });

        Assert.Equal(2, events.Count);
        Assert.Equal(StreamEventKind.Error, events[^1].Kind);
        Assert.Equal("provider_unavailable", exception.ErrorCode);
        Assert.Equal("req_s", exception.RequestId);
        Assert.True(exception.Retryable);
        Assert.Equal("down", exception.Details["reason"].GetString());
    }

    [Fact]
    public async Task A_stream_that_closes_without_a_terminal_event_is_an_error()
    {
        var (client, handler) = TestClient.Create();
        handler.EventStream(
            HttpStatusCode.OK,
            TestClient.Sse(
                ("metadata", MetadataFrame),
                ("delta", """{"type":"delta","request_id":"req_s","index":1,"delta":"partial"}""")));

        var exception = await Assert.ThrowsAsync<InferenceStreamException>(
            () => TestClient.CollectAsync(client.StreamAsync(SimpleRequest())));

        Assert.Contains("not reported as complete", exception.Message);
        Assert.Equal("req_s", exception.RequestId);
    }

    [Fact]
    public async Task Request_failures_before_the_stream_keep_the_service_envelope()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.NotFound,
            """{ "error": { "code": "model_not_found", "message": "Model not found" } }""");

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => TestClient.CollectAsync(client.StreamAsync(SimpleRequest())));

        Assert.Equal(404, exception.StatusCode);
        Assert.Equal("model_not_found", exception.ErrorCode);
    }

    [Fact]
    public async Task A_success_response_with_the_wrong_media_type_is_rejected()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(HttpStatusCode.OK, TestClient.MinimalInferenceResponse);

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => TestClient.CollectAsync(client.StreamAsync(SimpleRequest())));

        Assert.Contains("text/event-stream", exception.Message);
    }

    [Fact]
    public async Task A_silent_stream_times_out_instead_of_hanging()
    {
        var (client, handler) = TestClient.Create(options =>
            options.StreamIdleTimeout = TimeSpan.FromMilliseconds(150));
        var content = new StreamContent(new NeverEndingStream());
        content.Headers.ContentType = new MediaTypeHeaderValue("text/event-stream");
        handler.Content(HttpStatusCode.OK, content);

        var exception = await Assert.ThrowsAsync<InferenceStreamException>(
            () => TestClient.CollectAsync(client.StreamAsync(SimpleRequest())));

        Assert.Contains("idle", exception.Message);
    }

    [Fact]
    public async Task An_event_name_that_disagrees_with_its_payload_is_rejected()
    {
        var (client, handler) = TestClient.Create();
        handler.EventStream(
            HttpStatusCode.OK,
            TestClient.Sse(
                ("metadata", MetadataFrame),
                ("done", """{"type":"delta","request_id":"req_s","delta":"x"}""")));

        var exception = await Assert.ThrowsAsync<InferenceStreamException>(
            () => TestClient.CollectAsync(client.StreamAsync(SimpleRequest())));

        Assert.Contains("announced", exception.Message);
        Assert.Equal("req_s", exception.RequestId);
    }

    [Fact]
    public async Task Cancellation_propagates_as_operation_cancelled()
    {
        var (client, handler) = TestClient.Create();
        handler.EventStream(HttpStatusCode.OK, TestClient.Sse(("done", """{"type":"done","request_id":"req_s"}""")));
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => TestClient.CollectAsync(client.StreamAsync(SimpleRequest(), cancelled.Token)));
    }
}
