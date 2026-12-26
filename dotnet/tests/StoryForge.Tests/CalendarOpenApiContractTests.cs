using System.Text.Json;

namespace StoryForge.Tests;

/// <summary>
/// Checks that the checked-in application OpenAPI contract covers every
/// host-mapped calendar feed, connection and sync route, and that sensitive
/// fields stay out of examples and defaults.
/// </summary>
public sealed class CalendarOpenApiContractTests
{
    private static readonly Dictionary<string, string[]> ExpectedRoutes = new()
    {
        ["/api/calendar/feeds"] = ["get", "post"],
        ["/api/calendar/feeds/preview"] = ["post"],
        ["/api/calendar/feeds/{feedId}"] = ["patch", "delete"],
        ["/api/calendar/feeds/{feedId}/rotate"] = ["post"],
        ["/calendar/feeds/{token}.ics"] = ["get"],
        ["/api/calendar/connections/google/start"] = ["post"],
        ["/api/calendar/connections/google/callback"] = ["get"],
        ["/api/calendar/connections"] = ["get"],
        ["/api/calendar/connections/{connectionId}"] = ["patch", "delete"],
        ["/api/calendar/connections/{connectionId}/bindings"] = ["get", "post"],
        ["/api/calendar/sync/bindings/{bindingId}"] = ["patch"],
        ["/api/calendar/connections/{connectionId}/sync"] = ["post"],
        ["/api/calendar/sync/status"] = ["get"],
        ["/api/calendar/sync/conflicts"] = ["get"],
        ["/api/calendar/sync/conflicts/{conflictId}/resolve"] = ["post"],
    };

    [Fact]
    public void Application_openapi_covers_calendar_feed_connection_and_sync_routes()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(RepositoryPath("openapi.app.json")));
        var paths = document.RootElement.GetProperty("paths");
        var operationIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var (path, methods) in ExpectedRoutes)
        {
            Assert.True(paths.TryGetProperty(path, out var item), path);
            foreach (var method in methods)
            {
                Assert.True(item.TryGetProperty(method, out var operation), $"{method} {path}");
                var operationId = operation.GetProperty("operationId").GetString();
                Assert.False(string.IsNullOrWhiteSpace(operationId), $"{method} {path}");
                Assert.True(operationIds.Add(operationId!), $"duplicate operationId {operationId}");
                var tags = operation.GetProperty("tags").EnumerateArray()
                    .Select(tag => tag.GetString() ?? string.Empty).ToArray();
                Assert.Equal(new[] { "calendar" }, tags);
            }
        }

        // The public feed route is anonymous and capability-authorized, while
        // management routes document the human-only permission requirement.
        var publicFeed = paths.GetProperty("/calendar/feeds/{token}.ics").GetProperty("get");
        Assert.Contains(
            "Anonymous capability-URL route",
            publicFeed.GetProperty("description").GetString(),
            StringComparison.Ordinal);
        Assert.Equal(
            "listCalendarFeeds",
            paths.GetProperty("/api/calendar/feeds").GetProperty("get")
                .GetProperty("operationId").GetString());
        Assert.Equal(
            "resolveCalendarSyncConflict",
            paths.GetProperty("/api/calendar/sync/conflicts/{conflictId}/resolve")
                .GetProperty("post").GetProperty("operationId").GetString());
    }

    [Theory]
    [InlineData("/api/calendar/connections/google/callback", "get", "502")]
    [InlineData("/api/calendar/connections/{connectionId}/bindings", "post", "502")]
    [InlineData("/api/calendar/sync/conflicts/{conflictId}/resolve", "post", "502")]
    [InlineData("/api/calendar/connections/{connectionId}/sync", "post", "409")]
    public void Calendar_contract_documents_provider_failure_and_conflict_responses(
        string path,
        string method,
        string status)
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(RepositoryPath("openapi.app.json")));
        var responses = document.RootElement.GetProperty("paths")
            .GetProperty(path).GetProperty(method).GetProperty("responses");
        Assert.True(responses.TryGetProperty(status, out _), $"{method} {path} {status}");
    }

    [Fact]
    public void Calendar_contract_keeps_tokens_secrets_and_capability_examples_out()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(RepositoryPath("openapi.app.json")));
        var paths = document.RootElement.GetProperty("paths");
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        var calendarNames = new[] { "PlatformCalendarFeed", "PlatformCalendarFeedCreateRequest", "PlatformCalendarFeedUpdateRequest", "PlatformCalendarFeedPreviewRequest", "PlatformCalendarFeedPreview", "PlatformCalendarFeedPreviewEntry", "PlatformCalendarFeedList", "PlatformCalendarFeedRevoked", "PlatformCalendarConnection", "PlatformCalendarConnectionList", "PlatformCalendarConnectionStatusRequest", "PlatformCalendarBinding", "PlatformCalendarBindingList", "PlatformCalendarBindingCreateRequest", "PlatformCalendarBindingStatusRequest", "PlatformCalendarGoogleStart", "PlatformCalendarGoogleStartRequest", "PlatformCalendarGoogleCallback", "PlatformCalendarSyncStatus", "PlatformCalendarSyncConnectionStatus", "PlatformCalendarSyncBindingStatus", "PlatformCalendarSyncConflict", "PlatformCalendarSyncConflictList", "PlatformCalendarSyncConflictResolveRequest", "PlatformCalendarSyncConflictResolved", "PlatformCalendarSyncSkipped", "PlatformCalendarSyncRunResult", "PlatformCalendarManualSync" };
        var forbiddenNames = new[] { "accessToken", "refreshToken", "token", "tokenSecret", "clientSecret", "codeVerifier", "authorizationCode", "secret" };
        foreach (var name in calendarNames)
        {
            Assert.True(schemas.TryGetProperty(name, out var schema), name);
            var properties = schema.GetProperty("properties");
            foreach (var forbidden in forbiddenNames)
            {
                Assert.False(properties.TryGetProperty(forbidden, out _), $"{name}.{forbidden}");
            }
            Assert.DoesNotContain("example", schema.GetRawText(), StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("\"default\"", schema.GetRawText(), StringComparison.OrdinalIgnoreCase);
        }

        foreach (var path in ExpectedRoutes.Keys)
        {
            foreach (var method in ExpectedRoutes[path])
            {
                var raw = paths.GetProperty(path).GetProperty(method).GetRawText();
                Assert.DoesNotContain("\"example\"", raw, StringComparison.OrdinalIgnoreCase);
                Assert.DoesNotContain("\"default\"", raw, StringComparison.OrdinalIgnoreCase);
            }
        }

        // The capability URL property is documented, but never with a value.
        var feedUrl = schemas.GetProperty("PlatformCalendarFeed").GetProperty("properties")
            .GetProperty("feedUrl");
        Assert.Equal(JsonValueKind.String, feedUrl.GetProperty("type").ValueKind);
        Assert.False(feedUrl.TryGetProperty("example", out _));
        Assert.False(feedUrl.TryGetProperty("default", out _));

        // The public feed response is text/calendar with generic failure status.
        var feedResponse = paths.GetProperty("/calendar/feeds/{token}.ics")
            .GetProperty("get").GetProperty("responses");
        Assert.True(feedResponse.TryGetProperty("200", out var ok));
        Assert.True(ok.GetProperty("content").TryGetProperty("text/calendar", out _));
        Assert.True(feedResponse.TryGetProperty("304", out _));
        Assert.True(feedResponse.TryGetProperty("404", out _));
        Assert.True(feedResponse.TryGetProperty("429", out _));
    }

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }
        Assert.NotNull(directory);
        return Path.Combine(directory!.FullName, relative);
    }
}
