using System.Net;
using InferencePlatform.Contracts;
using InferencePlatform.Contracts.Models;

namespace InferencePlatform.Client.Tests;

public sealed class ErrorHandlingTests
{
    private static InferenceRequest SimpleRequest() => new()
    {
        Messages = new[] { new ChatMessage { Role = MessageRole.User, Content = "hi" } },
    };

    [Fact]
    public async Task Declared_error_status_preserves_the_normalised_envelope()
    {
        var (client, handler) = TestClient.Create();
        handler.Respond(
            HttpStatusCode.TooManyRequests,
            """
            {
              "error": {
                "code": "admission_rejected",
                "message": "The inference engine is at capacity; retry after the indicated delay",
                "provider_id": "colibri",
                "model_id": "qwen",
                "retryable": true,
                "details": { "retry_after": 5, "queue_depth": 2 }
              },
              "contract_version": "1.0.0"
            }
            """,
            "application/json",
            response =>
            {
                response.Headers.Add("Retry-After", "5");
                response.Headers.Add("x-request-id", "req_header");
            });

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.InferAsync(SimpleRequest()));

        Assert.Equal(429, exception.StatusCode);
        Assert.Equal("admission_rejected", exception.ErrorCode);
        Assert.Equal("colibri", exception.ProviderId);
        Assert.Equal("qwen", exception.ModelId);
        Assert.True(exception.Retryable);
        Assert.Equal(TimeSpan.FromSeconds(5), exception.RetryAfter);
        Assert.Equal("req_header", exception.RequestId);
        Assert.Equal(5, exception.Details["retry_after"].GetInt32());
        // A parsed envelope means there is no unparsed snippet to report.
        Assert.Null(exception.ResponseSnippet);
    }

    [Fact]
    public async Task Non_envelope_failure_keeps_the_status_and_a_bounded_snippet()
    {
        var (client, handler) = TestClient.Create();
        handler.Text(HttpStatusCode.BadGateway, new string('x', 4000));

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.InferAsync(SimpleRequest()));

        Assert.Equal(502, exception.StatusCode);
        Assert.Null(exception.ErrorCode);
        Assert.NotNull(exception.ResponseSnippet);
        Assert.Equal(512, exception.ResponseSnippet!.Length);
    }

    [Fact]
    public async Task A_200_response_that_is_not_the_contract_is_rejected()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(HttpStatusCode.OK, "not json at all");

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.InferAsync(SimpleRequest()));

        Assert.Contains(InferenceContract.Version, exception.Message);
        Assert.NotNull(exception.ResponseSnippet);
    }

    [Fact]
    public async Task Metrics_are_returned_as_text_and_errors_still_use_the_envelope()
    {
        var (client, handler) = TestClient.Create();
        handler.Text(HttpStatusCode.OK, "# HELP inference_requests_total\ninference_requests_total 3\n");
        handler.Json(
            HttpStatusCode.NotFound,
            """{ "error": { "code": "not_found", "message": "Metrics are disabled" } }""");

        var metrics = await client.GetMetricsAsync();
        Assert.Contains("inference_requests_total 3", metrics);

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(() => client.GetMetricsAsync());
        Assert.Equal("not_found", exception.ErrorCode);
        Assert.Equal(404, exception.StatusCode);
    }

    [Fact]
    public async Task Unknown_provider_surfaces_the_service_code()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(
            HttpStatusCode.NotFound,
            """{ "error": { "code": "provider_not_found", "message": "Provider not found", "details": { "known_providers": ["mock"] } } }""");

        var exception = await Assert.ThrowsAsync<InferenceServiceException>(
            () => client.GetProviderAsync("missing"));

        Assert.Equal("provider_not_found", exception.ErrorCode);
        Assert.Equal("mock", exception.Details["known_providers"][0].GetString());
    }

    [Fact]
    public async Task Cancellation_is_not_reported_as_a_service_error()
    {
        var (client, handler) = TestClient.Create();
        handler.Json(HttpStatusCode.OK, TestClient.MinimalInferenceResponse);
        using var cancelled = new CancellationTokenSource();
        cancelled.Cancel();

        await Assert.ThrowsAnyAsync<OperationCanceledException>(
            () => client.InferAsync(SimpleRequest(), cancelled.Token));
    }
}
