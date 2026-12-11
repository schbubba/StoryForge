using System.Net;
using System.Net.Http.Headers;
using InferencePlatform.Contracts;

namespace InferencePlatform.Client.Tests;

/// <summary>
/// A response that never sends headers is the service's own timeout, not an
/// operator cancellation. The linked timeout token is cancelled either way, so
/// the client must look at the caller token to tell them apart.
/// </summary>
public sealed class RequestTimeoutTests
{
    private sealed class StalledHandler : HttpMessageHandler
    {
        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return new HttpResponseMessage(HttpStatusCode.OK);
        }
    }

    private sealed class StallingStream : Stream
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

        public override void Flush() { }
        public override int Read(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();
        public override long Seek(long offset, SeekOrigin origin) =>
            throw new NotSupportedException();
        public override void SetLength(long value) =>
            throw new NotSupportedException();
        public override void Write(byte[] buffer, int offset, int count) =>
            throw new NotSupportedException();

        public override async Task<int> ReadAsync(
            byte[] buffer, int offset, int count, CancellationToken cancellationToken)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }

        public override async ValueTask<int> ReadAsync(
            Memory<byte> buffer, CancellationToken cancellationToken = default)
        {
            await Task.Delay(Timeout.InfiniteTimeSpan, cancellationToken);
            return 0;
        }
    }

    private sealed class StalledBodyHandler : HttpMessageHandler
    {
        private readonly HttpStatusCode _status;

        public StalledBodyHandler(HttpStatusCode status = HttpStatusCode.OK) =>
            _status = status;

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            var content = new StreamContent(new StallingStream());
            content.Headers.ContentType = new MediaTypeHeaderValue("application/json");
            return Task.FromResult(
                new HttpResponseMessage(_status) { Content = content });
        }
    }

    private static InferenceServiceClient CreateClient(
        TimeSpan timeout,
        HttpMessageHandler? handler = null)
    {
        var http = new HttpClient(handler ?? new StalledHandler())
        {
            Timeout = Timeout.InfiniteTimeSpan,
        };
        return new InferenceServiceClient(
            http,
            new InferenceServiceOptions
            {
                BaseAddress = new Uri("http://127.0.0.1:1"),
                RequestTimeout = timeout,
            });
    }

    [Fact]
    public async Task A_stalled_response_is_reported_as_a_timeout()
    {
        var client = CreateClient(TimeSpan.FromMilliseconds(100));

        var exception = await Assert.ThrowsAsync<TimeoutException>(
            () => client.GetHealthAsync());

        Assert.Contains("did not answer", exception.Message);
    }

    [Fact]
    public async Task A_stalled_response_body_is_reported_as_a_timeout()
    {
        var client = CreateClient(
            TimeSpan.FromMilliseconds(100), new StalledBodyHandler());

        var exception = await Assert.ThrowsAsync<TimeoutException>(
            () => client.GetHealthAsync());

        Assert.Contains("did not send the body", exception.Message);
    }

    [Fact]
    public async Task A_stalled_error_body_is_reported_as_a_timeout()
    {
        var client = CreateClient(
            TimeSpan.FromMilliseconds(100),
            new StalledBodyHandler(HttpStatusCode.InternalServerError));

        var exception = await Assert.ThrowsAsync<TimeoutException>(
            () => client.GetHealthAsync());

        Assert.Contains("did not send the error body", exception.Message);
    }

    [Fact]
    public async Task An_operator_cancellation_is_not_reported_as_a_timeout()
    {
        var client = CreateClient(TimeSpan.FromSeconds(30));
        using var cancellation = new CancellationTokenSource(
            TimeSpan.FromMilliseconds(100));

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.GetHealthAsync(cancellation.Token));
    }
}
