using System.Net;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.Calendar;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

/// <summary>
/// Focused contract edge tests for all-day events, occurrence validation,
/// payload limits, unknown project ids and store rollback on audit failure.
/// </summary>
public sealed class CalendarApiEdgeTests
{
    [Fact]
    public async Task Host_calendar_api_handles_all_day_events_and_patch_validation()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();
        var calendarId = await CreatePersonalCalendarAsync(client);

        string eventId;
        using (var create = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   new
                   {
                       calendarId,
                       title = "All day planning",
                       allDay = true,
                       startDate = "2027-03-08",
                       endDateExclusive = "2027-03-09",
                       timeZone = "UTC",
                       recurrence = new { frequency = "DAILY", count = 3 },
                   },
                   "all-day-create"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            eventId = body.RootElement.GetProperty("eventId").GetString()!;
            Assert.True(body.RootElement.GetProperty("allDay").GetBoolean());
            Assert.Equal("2027-03-08", body.RootElement.GetProperty("startDate").GetString());
            Assert.Equal("2027-03-09", body.RootElement.GetProperty("endDateExclusive").GetString());
            var recurrence = body.RootElement.GetProperty("recurrence");
            Assert.Equal("DAILY", recurrence.GetProperty("frequency").GetString());
            Assert.Equal(1, recurrence.GetProperty("interval").GetInt32());
            Assert.Equal(0, recurrence.GetProperty("byDay").GetArrayLength());
        }

        using (var modify = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{eventId}/occurrences/20270310",
                   new
                   {
                       title = "Moved all day",
                       allDay = true,
                       startDate = "2027-03-11",
                       endDateExclusive = "2027-03-12",
                       reminders = new[] { new { minutesBefore = 15 } },
                   },
                   "all-day-occurrence"))
        {
            Assert.Equal(HttpStatusCode.OK, modify.StatusCode);
            using var body = JsonDocument.Parse(await modify.Content.ReadAsStringAsync());
            var exception = Assert.Single(body.RootElement.GetProperty("exceptions").EnumerateArray());
            Assert.Equal("20270310", exception.GetProperty("occurrenceKey").GetString());
            Assert.Equal("modified", exception.GetProperty("action").GetString());
            Assert.Equal("Moved all day", exception.GetProperty("title").GetString());
            Assert.True(exception.GetProperty("allDay").GetBoolean());
            Assert.Equal("2027-03-11", exception.GetProperty("startDate").GetString());
            Assert.Equal("2027-03-12", exception.GetProperty("endDateExclusive").GetString());
            var reminder = Assert.Single(exception.GetProperty("reminders").EnumerateArray());
            Assert.Equal(15, reminder.GetProperty("minutesBefore").GetInt32());
            Assert.Equal("display", reminder.GetProperty("method").GetString());
        }

        using (var export = await client.GetAsync($"/api/calendar/events/{eventId}/export.ics"))
        {
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
            var ics = await export.Content.ReadAsStringAsync();
            Assert.Contains("BEGIN:VEVENT", ics, StringComparison.Ordinal);
            Assert.Contains("RECURRENCE-ID;VALUE=DATE:20270310", ics, StringComparison.Ordinal);
        }

        using (var wrongKind = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{eventId}/occurrences/20270309",
                   new
                   {
                       allDay = false,
                       startAt = "2027-03-09T14:00:00Z",
                       endAt = "2027-03-09T15:00:00Z",
                   },
                   "all-day-wrong-kind"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, wrongKind.StatusCode);
            await AssertFieldErrorAsync(wrongKind, "allDay");
        }

        using (var unknownField = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{eventId}",
                   new { title = "Rename", externalGuests = new[] { "guest@example.test" } },
                   "all-day-unknown-field"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknownField.StatusCode);
            await AssertFieldErrorAsync(unknownField, "body");
            Assert.DoesNotContain(
                "externalGuests",
                await unknownField.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }

        using (var personalParticipant = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{eventId}",
                   new { participants = new[] { new { userId = UserIds.LocalOwner } } },
                   "all-day-personal-participant"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, personalParticipant.StatusCode);
            Assert.Equal(
                "application/problem+json",
                personalParticipant.Content.Headers.ContentType?.MediaType);
            using var body = JsonDocument.Parse(await personalParticipant.Content.ReadAsStringAsync());
            Assert.Equal(
                "calendar.validation-failed",
                body.RootElement.GetProperty("code").GetString());
        }

        using (var cancel = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/events/{eventId}/occurrences/20270309",
                   null,
                   "all-day-cancel-occurrence"))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            using var body = JsonDocument.Parse(await cancel.Content.ReadAsStringAsync());
            var cancelled = Assert.Single(
                body.RootElement.GetProperty("exceptions").EnumerateArray(),
                item => item.GetProperty("occurrenceKey").GetString() == "20270309");
            Assert.Equal("cancelled", cancelled.GetProperty("action").GetString());
        }
    }

    [Fact]
    public async Task Host_calendar_api_returns_problem_for_unknown_project_and_oversized_body()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        using (var unknownProject = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new
                   {
                       name = "Missing project calendar",
                       timeZone = "UTC",
                       scope = "project",
                       projectId = "proj_missing",
                   },
                   "missing-project-calendar"))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknownProject.StatusCode);
            await AssertProblemAsync(unknownProject, "calendar.not_found");
        }

        using (var oversized = await SendRawAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   "{\"title\":\"" + new string('x', 140000) + "\"}",
                   "oversized-event"))
        {
            Assert.Equal(HttpStatusCode.RequestEntityTooLarge, oversized.StatusCode);
            await AssertProblemAsync(oversized, "calendar.payload-too-large");
        }
    }

    [Fact]
    public void Calendar_store_rolls_back_archive_and_delete_when_before_commit_fails()
    {
        using var data = new TempDirectory();
        var store = new CalendarStore(Path.Combine(data.Path, "calendar.db"));
        var now = new DateTimeOffset(2026, 12, 26, 10, 0, 0, TimeSpan.Zero);
        var calendar = store.CreateCalendar(new CalendarRecord(
            "cal_rollback_1",
            OrganizationIds.LocalOrganization,
            CalendarScope.Personal,
            UserIds.LocalOwner,
            null,
            "Rollback calendar",
            null,
            "UTC",
            CalendarStatus.Active,
            1,
            now,
            now));
        var feed = store.CreateFeed(new CalendarFeedRecord(
            "feed_rollback_1",
            OrganizationIds.LocalOrganization,
            calendar.CalendarId,
            CalendarScope.Personal,
            UserIds.LocalOwner,
            """["title","start","location"]""",
            "selector_rollback_1",
            new string('c', 64),
            1,
            CalendarFeedStatus.Active,
            now,
            null,
            null,
            now,
            1));

        Assert.Throws<InvalidOperationException>(() => store.ArchiveCalendar(
            OrganizationIds.LocalOrganization,
            calendar.CalendarId,
            1,
            now.AddMinutes(1),
            () => throw new InvalidOperationException("audit failed")));
        var afterArchive = store.GetCalendar(OrganizationIds.LocalOrganization, calendar.CalendarId);
        Assert.NotNull(afterArchive);
        Assert.Equal(CalendarStatus.Active, afterArchive.Status);
        Assert.Equal(1, afterArchive.Version);
        var feedAfterArchive = store.GetFeed(OrganizationIds.LocalOrganization, feed.FeedId);
        Assert.NotNull(feedAfterArchive);
        Assert.Equal(CalendarFeedStatus.Active, feedAfterArchive.Status);
        Assert.Equal(1, feedAfterArchive.Version);

        Assert.Throws<InvalidOperationException>(() => store.DeleteCalendar(
            OrganizationIds.LocalOrganization,
            calendar.CalendarId,
            now.AddMinutes(2),
            () => throw new InvalidOperationException("audit failed")));
        var afterDelete = store.GetCalendar(OrganizationIds.LocalOrganization, calendar.CalendarId);
        Assert.NotNull(afterDelete);
        Assert.Equal(CalendarStatus.Active, afterDelete.Status);
        var feedAfterDelete = store.GetFeed(OrganizationIds.LocalOrganization, feed.FeedId);
        Assert.NotNull(feedAfterDelete);
        Assert.Equal(CalendarFeedStatus.Active, feedAfterDelete.Status);
    }

    private static async Task<string> CreatePersonalCalendarAsync(HttpClient client)
    {
        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/calendar/calendars",
            new { name = "Edge calendar", timeZone = "UTC", scope = "personal" },
            "edge-calendar");
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty("calendarId").GetString()!;
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, string expectedCode)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedCode, body.RootElement.GetProperty("code").GetString());
        Assert.Equal((int)response.StatusCode, body.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("traceId").GetString()));
    }

    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("calendar.validation-failed", body.RootElement.GetProperty("code").GetString());
        Assert.Contains(
            body.RootElement.GetProperty("errors").EnumerateArray(),
            error => error.GetProperty("field").GetString() == field);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string idempotencyKey)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private static async Task<HttpResponseMessage> SendRawAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        string body,
        string idempotencyKey)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        return await client.SendAsync(request);
    }

    private static Task<WebServerHandle> StartLocalAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });

    private static string RepositoryPath(string relative)
    {
        var directory = new DirectoryInfo(AppContext.BaseDirectory);
        while (directory is not null
            && !File.Exists(Path.Combine(directory.FullName, "AGENTS.md")))
        {
            directory = directory.Parent;
        }

        return Path.Combine(
            directory?.FullName
                ?? throw new InvalidOperationException("Repository root was not found."),
            relative);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-calendar-edge-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(Path);
        }

        public string Path { get; }

        public void Dispose()
        {
            SqliteConnection.ClearAllPools();
            try
            {
                Directory.Delete(Path, recursive: true);
            }
            catch (IOException)
            {
            }
            catch (UnauthorizedAccessException)
            {
            }
        }
    }
}
