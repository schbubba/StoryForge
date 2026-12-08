using System.Net;
using System.Text;
using InferencePlatform.Client;
using InferencePlatform.Contracts;
using Microsoft.Extensions.Logging.Abstractions;

namespace InferencePlatform.Client.Tests;

internal sealed class StubHttpMessageHandler : HttpMessageHandler
{
    private readonly Queue<Func<HttpRequestMessage, HttpResponseMessage>> _responses = new();

    public List<HttpRequestMessage> Requests { get; } = new();

    public List<string> Bodies { get; } = new();

    public StubHttpMessageHandler Json(HttpStatusCode status, string body) =>
        Respond(status, body, "application/json");

    public StubHttpMessageHandler Text(HttpStatusCode status, string body) =>
        Respond(status, body, "text/plain");

    public StubHttpMessageHandler EventStream(HttpStatusCode status, string body) =>
        Respond(status, body, "text/event-stream");

    public StubHttpMessageHandler Respond(
        HttpStatusCode status,
        string body,
        string mediaType,
        Action<HttpResponseMessage>? configure = null)
    {
        _responses.Enqueue(_ =>
        {
            var response = new HttpResponseMessage(status)
            {
                Content = new StringContent(body, Encoding.UTF8, mediaType),
            };
            configure?.Invoke(response);
            return response;
        });
        return this;
    }

    public StubHttpMessageHandler Content(HttpStatusCode status, HttpContent content) 
    {
        _responses.Enqueue(_ => new HttpResponseMessage(status) { Content = content });
        return this;
    }

    protected override async Task<HttpResponseMessage> SendAsync(
        HttpRequestMessage request,
        CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        Requests.Add(request);
        Bodies.Add(request.Content is null
            ? string.Empty
            : await request.Content.ReadAsStringAsync(cancellationToken));

        if (_responses.Count == 0)
        {
            throw new InvalidOperationException("No stubbed response is queued for this request.");
        }

        return _responses.Dequeue()(request);
    }
}

/// <summary>A response body that declares no length, so the read is capped by size only.</summary>
internal sealed class UnknownLengthContent : HttpContent
{
    private readonly byte[] _bytes;

    public UnknownLengthContent(byte[] bytes, string mediaType)
    {
        _bytes = bytes;
        Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(mediaType);
    }

    protected override Task SerializeToStreamAsync(Stream stream, TransportContext? context) =>
        stream.WriteAsync(_bytes, 0, _bytes.Length);

    protected override bool TryComputeLength(out long length)
    {
        length = 0;
        return false;
    }
}

/// <summary>A stream that stays open and silent, to exercise the idle timeout.</summary>
internal sealed class NeverEndingStream : Stream
{
    public override bool CanRead => true;
    public override bool CanSeek => false;
    public override bool CanWrite => false;
    public override long Length => throw new NotSupportedException();
    public override long Position
    {
        get => throw new NotSupportedException();
        set => throw new NotSupportedException();
    }

    public override int Read(byte[] buffer, int offset, int count) =>
        throw new NotSupportedException();

    public override async ValueTask<int> ReadAsync(
        Memory<byte> buffer,
        CancellationToken cancellationToken = default)
    {
        await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken).ConfigureAwait(false);
        return 0;
    }

    public override void Flush()
    {
    }

    public override long Seek(long offset, SeekOrigin origin) => throw new NotSupportedException();

    public override void SetLength(long value) => throw new NotSupportedException();

    public override void Write(byte[] buffer, int offset, int count) => throw new NotSupportedException();
}

internal static class TestClient
{
    public static (InferenceServiceClient Client, StubHttpMessageHandler Handler) Create(
        Action<InferenceServiceOptions>? configure = null)
    {
        var handler = new StubHttpMessageHandler();
        var http = new HttpClient(handler) { Timeout = Timeout.InfiniteTimeSpan };
        var options = new InferenceServiceOptions
        {
            BaseAddress = new Uri("http://localhost:8080"),
        };
        configure?.Invoke(options);
        var client = new InferenceServiceClient(
            http, options, NullLogger<InferenceServiceClient>.Instance);
        return (client, handler);
    }

    public const string MinimalInferenceResponse =
        """
        {
          "request_id": "req_1",
          "provider_id": "mock",
          "model_id": "mock-7b",
          "output": { "text": "hello" },
          "finish_reason": "stop",
          "usage": { "prompt_tokens": 3, "completion_tokens": 1, "total_tokens": 4 }
        }
        """;

    public static string Sse(params (string Event, string Json)[] frames)
    {
        var builder = new StringBuilder();
        foreach (var (name, json) in frames)
        {
            builder.Append("event: ").Append(name).Append('\n');
            builder.Append("data: ").Append(json).Append('\n');
            builder.Append('\n');
        }

        return builder.ToString();
    }

    public static async Task<List<T>> CollectAsync<T>(IAsyncEnumerable<T> source)
    {
        var items = new List<T>();
        await foreach (var item in source)
        {
            items.Add(item);
        }

        return items;
    }
}
