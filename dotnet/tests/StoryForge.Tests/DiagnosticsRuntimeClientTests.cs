using System.Net;
using System.Text;
using StoryForge.App.Web.Settings;
using StoryForge.Core.Diagnostics;

namespace StoryForge.Tests;

/// <summary>Runtime diagnostics client: query formatting, paging, parsing and failures.</summary>
public sealed class DiagnosticsRuntimeClientTests
{
    [Fact]
    public async Task Unconfigured_client_returns_empty_results_without_requests()
    {
        using var client = new DiagnosticsRuntimeClient(null);

        var occurrences = await client.QueryOccurrencesAsync(
            new DiagnosticOccurrenceQuery { Limit = 10 },
            CancellationToken.None);
        Assert.Empty(occurrences.Items);
        Assert.Equal(0, occurrences.Total);
        Assert.False(occurrences.Unavailable);

        var ids = await client.QueryIdsAsync(
            new DiagnosticOccurrenceQuery(),
            CancellationToken.None);
        Assert.Null(ids.Ids);
        Assert.False(ids.Unavailable);

        var fingerprints = await client.QueryFingerprintsAsync(
            new DiagnosticOccurrenceQuery(),
            [],
            CancellationToken.None);
        Assert.Empty(fingerprints.Items);
        Assert.False(fingerprints.Unavailable);

        Assert.Null(await client.GetOccurrenceAsync("occ_missing", CancellationToken.None));
    }

    [Fact]
    public async Task Client_skips_occurrence_request_when_limit_is_zero()
    {
        var calls = 0;
        var handler = new StaticHandler(_ =>
        {
            calls++;
            return Json(HttpStatusCode.OK, "{}");
        });
        using var http = new HttpClient(handler);
        using var client = new DiagnosticsRuntimeClient(
            new Uri("http://runtime.test"),
            httpClient: http);

        var result = await client.QueryOccurrencesAsync(
            new DiagnosticOccurrenceQuery { Limit = 0 },
            CancellationToken.None);

        Assert.Empty(result.Items);
        Assert.Equal(0, result.Total);
        Assert.False(result.Unavailable);
        Assert.Equal(0, calls);
    }

    [Fact]
    public async Task Client_sends_filters_bearer_and_pages_and_skips_debug_rows()
    {
        var requests = new List<Uri>();
        string? authorization = null;
        var handler = new StaticHandler(request =>
        {
            requests.Add(request.RequestUri!);
            authorization = request.Headers.Authorization?.ToString();
            if (request.RequestUri!.Query.Contains("offset=1", StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.OK, """
                    {"items":[{"occurrence_id":"occ_rt_2","timestamp":"2026-12-18T11:00:00Z","severity":"warning","code":"provider.timeout","category":"provider","source_boundary":"provider.adapter","operation":"provider.call","message":"second","fingerprint":"v1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","fingerprint_version":"v1"}],"total":2}
                    """);
            }

            return Json(HttpStatusCode.OK, $$"""
                {
                  "items": [
                    {{OccurrenceJson("occ_rt_1", "warning", "2026-12-18T12:00:00Z", "first")}},
                    {{OccurrenceJson("occ_rt_debug", "debug", "2026-12-18T12:01:00Z", "debug row")}}
                  ],
                  "total": 2
                }
                """);
        });
        using var http = new HttpClient(handler);
        using var client = new DiagnosticsRuntimeClient(
            new Uri("http://runtime.test"),
            "secret-token",
            http);
        var query = new DiagnosticOccurrenceQuery
        {
            Since = new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero),
            Until = new DateTimeOffset(2026, 12, 19, 0, 0, 0, TimeSpan.Zero),
            Severity = "warning",
            Category = "provider",
            Boundary = "provider.adapter",
            Code = "provider.timeout",
            Operation = "provider.call",
            WorkflowId = "pkg",
            WorkflowVersion = "1.0.0",
            RunId = "run-1",
            StepId = "draft",
            Attempt = 2,
            ProjectId = "p1",
            ProviderId = "prov",
            IntegrationId = "lmstudio",
            ConnectionId = "c1",
            Fingerprint = "v1:bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb",
            TraceId = "trace-1",
            Limit = 2,
        };

        var result = await client.QueryOccurrencesAsync(query, CancellationToken.None);

        Assert.False(result.Unavailable);
        Assert.Equal(2, result.Total);
        Assert.Equal(
            new[] { "occ_rt_1", "occ_rt_2" },
            result.Items.Select(item => item.OccurrenceId).ToArray());
        Assert.Equal("Bearer secret-token", authorization);
        Assert.Equal(2, requests.Count);
        var firstQuery = requests[0].Query;
        Assert.Contains("severity=warning", firstQuery, StringComparison.Ordinal);
        Assert.Contains("workflow=pkg%401.0.0", firstQuery, StringComparison.Ordinal);
        Assert.Contains("run=run-1", firstQuery, StringComparison.Ordinal);
        Assert.Contains("step=draft", firstQuery, StringComparison.Ordinal);
        Assert.Contains("attempt=2", firstQuery, StringComparison.Ordinal);
        Assert.Contains("project=p1", firstQuery, StringComparison.Ordinal);
        Assert.Contains("provider=prov", firstQuery, StringComparison.Ordinal);
        Assert.Contains("integration=lmstudio", firstQuery, StringComparison.Ordinal);
        Assert.Contains("connection=c1", firstQuery, StringComparison.Ordinal);
        Assert.Contains("trace=trace-1", firstQuery, StringComparison.Ordinal);
        Assert.Contains("limit=2", firstQuery, StringComparison.Ordinal);
        Assert.Contains("offset=0", firstQuery, StringComparison.Ordinal);
        Assert.Contains("limit=1", requests[1].Query, StringComparison.Ordinal);
        Assert.Contains("offset=1", requests[1].Query, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Client_parses_ids_fingerprints_and_fallback_occurrences()
    {
        string? fingerprintBody = null;
        var handler = new StaticHandler(async request =>
        {
            var path = request.RequestUri!.AbsolutePath;
            if (path == "/v1/admin/diagnostics/occurrence-ids")
            {
                return Json(HttpStatusCode.OK, """{"ids":["occ_a","","occ_b"]}""");
            }

            if (path == "/v1/admin/diagnostics/fingerprints/query")
            {
                fingerprintBody = await request.Content!.ReadAsStringAsync();
                return Json(HttpStatusCode.OK, """
                    {"items":[{"fingerprint":"v1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","fingerprint_version":"v1","code":"provider.timeout","severity":"warning","category":"provider","message":"group","count":3,"first_seen_at":"2026-12-18T00:00:00Z","last_seen_at":"2026-12-18T01:00:00Z"}]}
                    """);
            }

            if (path == "/v1/admin/diagnostics/occurrences/occ_rt_fallback")
            {
                return Json(HttpStatusCode.OK, """
                    {"occurrence":{"occurrence_id":"occ_rt_fallback","timestamp":"2026-12-18T12:00:00Z","severity":"warning","code":"provider.timeout","category":"provider","source_boundary":"provider.adapter","operation":"provider.call","message":"Authorization: Bearer runtime-secret","attempt":"bad","fingerprint":"v1:aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa","fingerprint_version":"v1"}}
                    """);
            }

            return Json(HttpStatusCode.NotFound, "{}");
        });
        using var http = new HttpClient(handler);
        using var client = new DiagnosticsRuntimeClient(
            new Uri("http://runtime.test"),
            httpClient: http);
        var query = new DiagnosticOccurrenceQuery
        {
            WorkflowId = "pkg",
            WorkflowVersion = "1.0.0",
            Limit = 10,
        };

        var ids = await client.QueryIdsAsync(query, CancellationToken.None);
        Assert.False(ids.Unavailable);
        var idSet = Assert.IsType<HashSet<string>>(ids.Ids);
        Assert.Equal(2, idSet.Count);
        Assert.Contains("occ_a", idSet);
        Assert.Contains("occ_b", idSet);

        var fingerprints = await client.QueryFingerprintsAsync(
            query,
            ["occ_host"],
            CancellationToken.None);
        Assert.False(fingerprints.Unavailable);
        var summary = Assert.Single(fingerprints.Items);
        Assert.Equal(3, summary.Count);
        Assert.Equal("provider.timeout", summary.Code);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 18, 0, 0, 0, TimeSpan.Zero),
            summary.FirstSeenAt);
        Assert.NotNull(fingerprintBody);
        Assert.Contains(
            "\"exclude_occurrence_ids\":[\"occ_host\"]",
            fingerprintBody!,
            StringComparison.Ordinal);
        Assert.Contains("\"limit\":10", fingerprintBody!, StringComparison.Ordinal);
        Assert.Contains(
            "\"workflow\":\"pkg@1.0.0\"",
            fingerprintBody!,
            StringComparison.Ordinal);

        var occurrence = await client.GetOccurrenceAsync(
            "occ_rt_fallback",
            CancellationToken.None);
        var parsed = Assert.IsType<ErrorOccurrence>(occurrence);
        Assert.Equal("occ_rt_fallback", parsed.OccurrenceId);
        Assert.Equal(DiagnosticSeverity.Warning, parsed.Severity);
        Assert.Equal(DiagnosticCategory.Provider, parsed.Category);
        Assert.Equal(DiagnosticSourceBoundary.ProviderAdapter, parsed.SourceBoundary);
        Assert.Null(parsed.Attempt);
        Assert.DoesNotContain("runtime-secret", parsed.Message, StringComparison.Ordinal);
        Assert.Contains("Bearer ***", parsed.Message, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Client_treats_transport_and_payload_failures_as_unavailable()
    {
        var handler = new StaticHandler(request =>
        {
            if (request.RequestUri!.AbsolutePath.EndsWith("/occurrences", StringComparison.Ordinal))
            {
                throw new HttpRequestException("refused");
            }

            return Json(HttpStatusCode.ServiceUnavailable, "{}");
        });
        using var http = new HttpClient(handler);
        using var client = new DiagnosticsRuntimeClient(
            new Uri("http://runtime.test"),
            httpClient: http);
        var query = new DiagnosticOccurrenceQuery { Limit = 5 };

        var occurrences = await client.QueryOccurrencesAsync(query, CancellationToken.None);
        Assert.Empty(occurrences.Items);
        Assert.Equal(0, occurrences.Total);
        Assert.True(occurrences.Unavailable);

        var ids = await client.QueryIdsAsync(query, CancellationToken.None);
        Assert.Null(ids.Ids);
        Assert.True(ids.Unavailable);

        var fingerprints = await client.QueryFingerprintsAsync(
            query,
            [],
            CancellationToken.None);
        Assert.Empty(fingerprints.Items);
        Assert.True(fingerprints.Unavailable);
        Assert.Null(await client.GetOccurrenceAsync("occ_x", CancellationToken.None));
    }

    [Fact]
    public async Task Client_treats_missing_ids_route_as_available_fallback()
    {
        var handler = new StaticHandler(_ => Json(HttpStatusCode.NotFound, "{}"));
        using var http = new HttpClient(handler);
        using var client = new DiagnosticsRuntimeClient(
            new Uri("http://runtime.test"),
            httpClient: http);

        var ids = await client.QueryIdsAsync(
            new DiagnosticOccurrenceQuery(),
            CancellationToken.None);

        Assert.Null(ids.Ids);
        Assert.False(ids.Unavailable);
        Assert.Null(await client.GetOccurrenceAsync("occ_missing", CancellationToken.None));
    }

    [Fact]
    public async Task Client_treats_malformed_json_as_unavailable()
    {
        var handler = new StaticHandler(_ =>
            Json(HttpStatusCode.OK, "{not-json"));
        using var http = new HttpClient(handler);
        using var client = new DiagnosticsRuntimeClient(
            new Uri("http://runtime.test"),
            httpClient: http);
        var query = new DiagnosticOccurrenceQuery { Limit = 5 };

        var occurrences = await client.QueryOccurrencesAsync(query, CancellationToken.None);
        Assert.True(occurrences.Unavailable);
        var ids = await client.QueryIdsAsync(query, CancellationToken.None);
        Assert.True(ids.Unavailable);
        var fingerprints = await client.QueryFingerprintsAsync(
            query,
            [],
            CancellationToken.None);
        Assert.True(fingerprints.Unavailable);
        Assert.Null(await client.GetOccurrenceAsync("occ_x", CancellationToken.None));
    }

    private static string OccurrenceJson(
        string occurrenceId,
        string severity,
        string timestamp,
        string message) => $$"""
        {
          "schema": "storyforge.diagnostic/v1",
          "occurrence_id": "{{occurrenceId}}",
          "timestamp": "{{timestamp}}",
          "severity": "{{severity}}",
          "code": "provider.timeout",
          "category": "provider",
          "source_boundary": "provider.adapter",
          "operation": "provider.call",
          "message": "{{message}}",
          "fingerprint": "v1:{{new string('a', 32)}}",
          "fingerprint_version": "v1"
        }
        """;

    private static HttpResponseMessage Json(HttpStatusCode status, string body) => new(status)
    {
        Content = new StringContent(body, Encoding.UTF8, "application/json"),
    };

    private sealed class StaticHandler : HttpMessageHandler
    {
        private readonly Func<HttpRequestMessage, Task<HttpResponseMessage>> _handler;

        public StaticHandler(Func<HttpRequestMessage, HttpResponseMessage> handler)
            : this(request => Task.FromResult(handler(request)))
        {
        }

        public StaticHandler(Func<HttpRequestMessage, Task<HttpResponseMessage>> handler)
        {
            _handler = handler;
        }

        protected override Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken) => _handler(request);
    }
}
