using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.Calendar;
using StoryForge.Core.Organizations;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

/// <summary>Host API tests for the C4 native calendar and event routes.</summary>
public sealed class CalendarApiTests
{
    private const string CalendarDatabase = "calendar.db";

    [Fact]
    public async Task Host_calendar_api_supports_calendar_crud_events_recurrence_occurrences_export_and_audit()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();

        // Calendar create, replay, conflict and validation.
        var calendarBody = new
        {
            name = "Personal calendar",
            description = "Private schedule",
            timeZone = "America/New_York",
            scope = "personal",
        };
        string calendarId;
        string calendarEtag;
        string firstCalendarBody;
        using (var missingKey = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   calendarBody,
                   idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, missingKey.StatusCode);
            await AssertProblemAsync(missingKey, "calendar.idempotency-key-required");
        }

        using (var create = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   calendarBody,
                   idempotencyKey: "cal-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            calendarEtag = create.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(calendarEtag));
            Assert.Equal("/api/calendar/calendars/" + ReadId(create, "calendarId"), create.Headers.Location?.ToString());
            firstCalendarBody = await create.Content.ReadAsStringAsync();
            using var body = JsonDocument.Parse(firstCalendarBody);
            calendarId = body.RootElement.GetProperty("calendarId").GetString()!;
            Assert.StartsWith("cal_", calendarId, StringComparison.Ordinal);
            Assert.Equal("personal", body.RootElement.GetProperty("scope").GetString());
            Assert.Equal(OrganizationIds.LocalOrganization, body.RootElement.GetProperty("organizationId").GetString());
            Assert.Equal(UserIds.LocalOwner, body.RootElement.GetProperty("ownerUserId").GetString());
            Assert.Equal("active", body.RootElement.GetProperty("status").GetString());
            Assert.Equal(1, body.RootElement.GetProperty("version").GetInt32());
            Assert.Equal("Personal calendar", body.RootElement.GetProperty("name").GetString());
            Assert.Equal("Private schedule", body.RootElement.GetProperty("description").GetString());
            Assert.Equal("America/New_York", body.RootElement.GetProperty("timeZone").GetString());
        }

        using (var replay = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   calendarBody,
                   idempotencyKey: "cal-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
            Assert.Equal(calendarEtag, replay.Headers.ETag?.Tag);
            Assert.Equal(firstCalendarBody, await replay.Content.ReadAsStringAsync());
        }

        using (var conflict = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new
                   {
                       name = "Different calendar",
                       timeZone = "UTC",
                       scope = "personal",
                   },
                   idempotencyKey: "cal-create-1"))
        {
            Assert.Equal(HttpStatusCode.Conflict, conflict.StatusCode);
            await AssertProblemAsync(conflict, "calendar.idempotency-conflict");
        }

        using (var list = await client.GetAsync("/api/calendar/calendars"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            using var body = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            var calendars = body.RootElement.GetProperty("calendars");
            Assert.Contains(
                calendars.EnumerateArray(),
                item => item.GetProperty("calendarId").GetString() == calendarId);
        }

        using (var get = await client.GetAsync($"/api/calendar/calendars/{calendarId}"))
        {
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            Assert.Equal(calendarEtag, get.Headers.ETag?.Tag);
        }

        using (var update = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{calendarId}",
                   new { name = "Personal calendar updated", description = (string?)null },
                   idempotencyKey: "cal-update-1",
                   ifMatch: calendarEtag))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            var updatedEtag = update.Headers.ETag?.Tag ?? string.Empty;
            Assert.NotEqual(calendarEtag, updatedEtag);
            using var body = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
            Assert.Equal("Personal calendar updated", body.RootElement.GetProperty("name").GetString());
            Assert.Equal(JsonValueKind.Null, body.RootElement.GetProperty("description").ValueKind);
            Assert.Equal(2, body.RootElement.GetProperty("version").GetInt32());
            calendarEtag = updatedEtag;
        }

        using (var stale = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{calendarId}",
                   new { name = "Stale calendar" },
                   idempotencyKey: "cal-update-stale",
                   ifMatch: "\"stale-etag\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
            await AssertProblemAsync(stale, "calendar.precondition-failed");
        }

        // Recurrence series, event update, occurrence override and cancellation.
        var seriesStart = NextMondayAt14Utc();
        var seriesEnd = seriesStart.AddHours(1);
        var secondOccurrenceKey = seriesStart.AddDays(7).ToString(
            "yyyyMMdd'T'HHmmss",
            CultureInfo.InvariantCulture);
        var thirdOccurrenceKey = seriesStart.AddDays(14).ToString(
            "yyyyMMdd'T'HHmmss",
            CultureInfo.InvariantCulture);
        var movedStart = seriesStart.AddDays(8).AddHours(2);
        var movedEnd = movedStart.AddHours(1);
        var eventBody = new
        {
            calendarId,
            title = "Design review series",
            description = "Sensitive planning notes",
            location = "Studio A",
            meetingUrl = "https://meet.example.test/design-review",
            startAt = FormatUtc(seriesStart),
            endAt = FormatUtc(seriesEnd),
            timeZone = "UTC",
            visibility = "default",
            recurrence = new
            {
                frequency = "WEEKLY",
                interval = 1,
                byDay = new[] { "MO" },
                count = 4,
            },
            reminders = new[]
            {
                new { minutesBefore = 10, method = "display" },
                new { minutesBefore = 60, method = "display" },
            },
        };
        string eventId;
        string eventEtag;
        using (var create = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   eventBody,
                   idempotencyKey: "evt-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            eventEtag = create.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(eventEtag));
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            eventId = body.RootElement.GetProperty("eventId").GetString()!;
            Assert.StartsWith("cevt_", eventId, StringComparison.Ordinal);
            Assert.Equal(calendarId, body.RootElement.GetProperty("calendarId").GetString());
            Assert.Equal(UserIds.LocalOwner, body.RootElement.GetProperty("organizerUserId").GetString());
            Assert.Equal("confirmed", body.RootElement.GetProperty("status").GetString());
            Assert.Equal("default", body.RootElement.GetProperty("visibility").GetString());
            Assert.Equal(1, body.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(0, body.RootElement.GetProperty("sequence").GetInt32());
            Assert.False(body.RootElement.GetProperty("allDay").GetBoolean());
            var recurrence = body.RootElement.GetProperty("recurrence");
            Assert.Equal("WEEKLY", recurrence.GetProperty("frequency").GetString());
            Assert.Equal(1, recurrence.GetProperty("interval").GetInt32());
            Assert.Equal(
                "MO",
                Assert.Single(recurrence.GetProperty("byDay").EnumerateArray()).GetString());
            Assert.Equal(4, recurrence.GetProperty("count").GetInt32());
            Assert.Equal(JsonValueKind.Null, recurrence.GetProperty("until").ValueKind);
            Assert.Equal(2, body.RootElement.GetProperty("reminders").GetArrayLength());
            Assert.Equal(0, body.RootElement.GetProperty("exceptions").GetArrayLength());
            Assert.Equal(0, body.RootElement.GetProperty("participants").GetArrayLength());
        }

        using (var replay = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   eventBody,
                   idempotencyKey: "evt-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, replay.StatusCode);
            Assert.True(replay.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
            Assert.Equal(eventEtag, replay.Headers.ETag?.Tag);
            Assert.Equal(eventId, ReadId(replay, "eventId"));
        }

        using (var get = await client.GetAsync($"/api/calendar/events/{eventId}"))
        {
            Assert.Equal(HttpStatusCode.OK, get.StatusCode);
            Assert.Equal(eventEtag, get.Headers.ETag?.Tag);
            using var body = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
            Assert.Equal("Design review series", body.RootElement.GetProperty("title").GetString());
            Assert.Equal("Sensitive planning notes", body.RootElement.GetProperty("description").GetString());
            Assert.Equal("Studio A", body.RootElement.GetProperty("location").GetString());
        }

        using (var staleUpdate = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{eventId}",
                   new { title = "Stale title" },
                   idempotencyKey: "evt-update-stale",
                   ifMatch: "\"stale-etag\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, staleUpdate.StatusCode);
        }

        using (var update = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{eventId}",
                   new
                   {
                       title = "Design review series updated",
                       reminders = new[] { new { minutesBefore = 5 } },
                   },
                   idempotencyKey: "evt-update-1",
                   ifMatch: eventEtag))
        {
            Assert.Equal(HttpStatusCode.OK, update.StatusCode);
            eventEtag = update.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await update.Content.ReadAsStringAsync());
            Assert.Equal("Design review series updated", body.RootElement.GetProperty("title").GetString());
            Assert.Equal(2, body.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(1, body.RootElement.GetProperty("sequence").GetInt32());
            var reminder = Assert.Single(body.RootElement.GetProperty("reminders").EnumerateArray());
            Assert.Equal(5, reminder.GetProperty("minutesBefore").GetInt32());
            Assert.Equal("display", reminder.GetProperty("method").GetString());
            Assert.Equal("WEEKLY", body.RootElement.GetProperty("recurrence").GetProperty("frequency").GetString());
        }

        using (var modifyOccurrence = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{eventId}/occurrences/{secondOccurrenceKey}",
                   new
                   {
                       allDay = false,
                       startAt = FormatUtc(movedStart),
                       endAt = FormatUtc(movedEnd),
                       title = "Moved design review",
                       location = "Room B",
                   },
                   idempotencyKey: "occ-update-1",
                   ifMatch: eventEtag))
        {
            Assert.Equal(HttpStatusCode.OK, modifyOccurrence.StatusCode);
            eventEtag = modifyOccurrence.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await modifyOccurrence.Content.ReadAsStringAsync());
            Assert.Equal(3, body.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(2, body.RootElement.GetProperty("sequence").GetInt32());
            Assert.Equal(
                seriesStart,
                DateTimeOffset.Parse(
                    body.RootElement.GetProperty("startAt").GetString()!,
                    CultureInfo.InvariantCulture));
            var exception = Assert.Single(body.RootElement.GetProperty("exceptions").EnumerateArray());
            Assert.Equal(secondOccurrenceKey, exception.GetProperty("occurrenceKey").GetString());
            Assert.Equal("modified", exception.GetProperty("action").GetString());
            Assert.Equal("Moved design review", exception.GetProperty("title").GetString());
            Assert.Equal("Room B", exception.GetProperty("location").GetString());
            Assert.Equal(
                movedStart,
                DateTimeOffset.Parse(
                    exception.GetProperty("startAt").GetString()!,
                    CultureInfo.InvariantCulture));
        }

        using (var unknownOccurrence = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{eventId}/occurrences/20200101T000000",
                   new
                   {
                       startAt = FormatUtc(movedStart),
                       endAt = FormatUtc(movedEnd),
                   },
                   idempotencyKey: "occ-update-missing",
                   ifMatch: eventEtag))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknownOccurrence.StatusCode);
            await AssertProblemAsync(unknownOccurrence, "calendar.occurrence.not_found");
        }

        using (var cancelOccurrence = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/events/{eventId}/occurrences/{thirdOccurrenceKey}",
                   null,
                   idempotencyKey: "occ-cancel-1",
                   ifMatch: eventEtag))
        {
            Assert.Equal(HttpStatusCode.OK, cancelOccurrence.StatusCode);
            eventEtag = cancelOccurrence.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await cancelOccurrence.Content.ReadAsStringAsync());
            Assert.Equal(4, body.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(3, body.RootElement.GetProperty("sequence").GetInt32());
            var cancelled = Assert.Single(
                body.RootElement.GetProperty("exceptions").EnumerateArray(),
                item => item.GetProperty("occurrenceKey").GetString() == thirdOccurrenceKey);
            Assert.Equal("cancelled", cancelled.GetProperty("action").GetString());
        }

        using (var replayCancel = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/events/{eventId}/occurrences/{thirdOccurrenceKey}",
                   null,
                   idempotencyKey: "occ-cancel-1"))
        {
            Assert.Equal(HttpStatusCode.OK, replayCancel.StatusCode);
            Assert.True(replayCancel.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
        }

        using (var export = await client.GetAsync($"/api/calendar/events/{eventId}/export.ics"))
        {
            Assert.Equal(HttpStatusCode.OK, export.StatusCode);
            Assert.Equal("text/calendar", export.Content.Headers.ContentType?.MediaType);
            Assert.Equal("utf-8", export.Content.Headers.ContentType?.CharSet);
            Assert.Equal(
                $"attachment; filename=\"storyforge-{eventId}.ics\"",
                export.Content.Headers.ContentDisposition?.ToString());
            Assert.Contains("private", export.Headers.CacheControl?.ToString());
            Assert.Contains("no-store", export.Headers.CacheControl?.ToString());
            var ics = await export.Content.ReadAsStringAsync();
            Assert.Contains("BEGIN:VCALENDAR", ics, StringComparison.Ordinal);
            Assert.Contains($"UID:{eventId}@storyforge", ics, StringComparison.Ordinal);
            Assert.Contains("RRULE:FREQ=WEEKLY;BYDAY=MO;COUNT=4", ics, StringComparison.Ordinal);
            Assert.Contains($"EXDATE;TZID=UTC:{thirdOccurrenceKey}", ics, StringComparison.Ordinal);
            Assert.Contains("RECURRENCE-ID;TZID=UTC:", ics, StringComparison.Ordinal);
            Assert.Contains("SUMMARY:Moved design review", ics, StringComparison.Ordinal);
            Assert.Contains("BEGIN:VALARM", ics, StringComparison.Ordinal);
            Assert.DoesNotContain("ATTENDEE", ics, StringComparison.Ordinal);
            Assert.DoesNotContain("ORGANIZER", ics, StringComparison.Ordinal);
            Assert.DoesNotContain("\r\r\n", ics, StringComparison.Ordinal);
        }

        using (var cancel = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/calendar/events/{eventId}/cancel",
                   null,
                   idempotencyKey: "evt-cancel-1",
                   ifMatch: eventEtag))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
            using var body = JsonDocument.Parse(await cancel.Content.ReadAsStringAsync());
            Assert.Equal("cancelled", body.RootElement.GetProperty("status").GetString());
            Assert.Equal(5, body.RootElement.GetProperty("version").GetInt32());
            Assert.Equal(4, body.RootElement.GetProperty("sequence").GetInt32());
            Assert.Equal(JsonValueKind.String, body.RootElement.GetProperty("cancelledAt").ValueKind);
        }

        using (var cancelledGet = await client.GetAsync($"/api/calendar/events/{eventId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, cancelledGet.StatusCode);
        }

        using (var cancelledExport = await client.GetAsync($"/api/calendar/events/{eventId}/export.ics"))
        {
            Assert.Equal(HttpStatusCode.NotFound, cancelledExport.StatusCode);
        }

        using (var audit = await client.GetAsync("/api/audit/events?limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
            var raw = await audit.Content.ReadAsStringAsync();
            using var body = JsonDocument.Parse(raw);
            var calendarEvents = body.RootElement.GetProperty("items").EnumerateArray()
                .Where(item => item.GetProperty("category").GetString() == "calendar")
                .ToArray();
            var types = calendarEvents
                .Select(item => item.GetProperty("eventType").GetString()!)
                .ToArray();
            Assert.Contains("calendar.event.created", types);
            Assert.Contains("calendar.event.updated", types);
            Assert.Contains("calendar.event.cancelled", types);
            var updated = calendarEvents
                .Where(item => item.GetProperty("eventType").GetString() == "calendar.event.updated")
                .ToArray();
            Assert.Contains(
                updated,
                item => item.GetProperty("metadata").GetProperty("changeType").GetString() == "series");
            var occurrenceUpdate = Assert.Single(
                updated,
                item => item.GetProperty("metadata").GetProperty("changeType").GetString() == "occurrence");
            Assert.Equal(
                secondOccurrenceKey,
                occurrenceUpdate.GetProperty("metadata").GetProperty("occurrenceId").GetString());
            Assert.Contains(
                calendarEvents,
                item => item.GetProperty("eventType").GetString() == "calendar.event.cancelled"
                    && item.GetProperty("metadata").TryGetProperty("occurrenceId", out var occurrence)
                    && occurrence.GetString() == thirdOccurrenceKey);
            Assert.DoesNotContain("Design review series", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("Sensitive planning notes", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("Moved design review", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("Studio A", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("meet.example.test", raw, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Host_calendar_api_archives_unarchives_deletes_and_revokes_feeds_with_audit()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();
        var calendarId = await CreatePersonalCalendarAsync(client, "Archive calendar", "archive-cal");
        var etag = (await client.GetAsync($"/api/calendar/calendars/{calendarId}")).Headers.ETag?.Tag!;

        // Seed an active personal feed so archive and delete exercise the
        // revocation path and its approved audit event.
        var feed = new CalendarFeedRecord(
            "feed_archive_1",
            OrganizationIds.LocalOrganization,
            calendarId,
            CalendarScope.Personal,
            UserIds.LocalOwner,
            """["title","start","location"]""",
            "selector_archive_1",
            new string('a', 64),
            1,
            CalendarFeedStatus.Active,
            DateTimeOffset.UtcNow,
            null,
            null,
            DateTimeOffset.UtcNow,
            1);
        var store = new CalendarStore(Path.Combine(data.Path, CalendarDatabase));
        Assert.Equal(feed.FeedId, store.CreateFeed(feed).FeedId);

        using (var archive = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{calendarId}",
                   new { status = "archived" },
                   idempotencyKey: "cal-archive-1",
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, archive.StatusCode);
            etag = archive.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await archive.Content.ReadAsStringAsync());
            Assert.Equal("archived", body.RootElement.GetProperty("status").GetString());
            Assert.Equal(2, body.RootElement.GetProperty("version").GetInt32());
        }

        using (var archivedEvent = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   new
                   {
                       calendarId,
                       title = "Blocked on archive",
                       startAt = FormatUtc(DateTimeOffset.UtcNow.AddDays(3)),
                       endAt = FormatUtc(DateTimeOffset.UtcNow.AddDays(3).AddHours(1)),
                       timeZone = "UTC",
                   },
                   idempotencyKey: "archived-event-1"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, archivedEvent.StatusCode);
            await AssertProblemAsync(archivedEvent, "calendar.archived");
        }

        using (var metadataOnArchived = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{calendarId}",
                   new { name = "Cannot rename archived" },
                   idempotencyKey: "cal-archive-metadata",
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.Forbidden, metadataOnArchived.StatusCode);
            await AssertProblemAsync(metadataOnArchived, "calendar.archived");
        }

        using (var unarchive = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{calendarId}",
                   new { status = "active" },
                   idempotencyKey: "cal-unarchive-1",
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, unarchive.StatusCode);
            etag = unarchive.Headers.ETag?.Tag ?? string.Empty;
            using var body = JsonDocument.Parse(await unarchive.Content.ReadAsStringAsync());
            Assert.Equal("active", body.RootElement.GetProperty("status").GetString());
            Assert.Equal(3, body.RootElement.GetProperty("version").GetInt32());
        }

        var deleteFeed = new CalendarFeedRecord(
            "feed_archive_2",
            OrganizationIds.LocalOrganization,
            calendarId,
            CalendarScope.Personal,
            UserIds.LocalOwner,
            """["title","start","location"]""",
            "selector_archive_2",
            new string('b', 64),
            1,
            CalendarFeedStatus.Active,
            DateTimeOffset.UtcNow,
            null,
            null,
            DateTimeOffset.UtcNow,
            1);
        Assert.Equal(deleteFeed.FeedId, store.CreateFeed(deleteFeed).FeedId);

        using (var staleDelete = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/calendars/{calendarId}",
                   null,
                   idempotencyKey: "cal-delete-stale",
                   ifMatch: "\"stale\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, staleDelete.StatusCode);
        }

        using (var delete = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/calendars/{calendarId}",
                   null,
                   idempotencyKey: "cal-delete-1",
                   ifMatch: etag))
        {
            Assert.Equal(HttpStatusCode.OK, delete.StatusCode);
            using var body = JsonDocument.Parse(await delete.Content.ReadAsStringAsync());
            Assert.True(body.RootElement.GetProperty("deleted").GetBoolean());
            Assert.Equal(calendarId, body.RootElement.GetProperty("calendarId").GetString());
        }

        using (var replayDelete = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/calendars/{calendarId}",
                   null,
                   idempotencyKey: "cal-delete-1"))
        {
            Assert.Equal(HttpStatusCode.OK, replayDelete.StatusCode);
            Assert.True(replayDelete.Headers.TryGetValues("Idempotency-Replayed", out var values));
            Assert.Equal("true", values!.Single());
        }

        using (var missing = await client.GetAsync($"/api/calendar/calendars/{calendarId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
        }

        using (var audit = await client.GetAsync("/api/audit/events?limit=200"))
        {
            Assert.Equal(HttpStatusCode.OK, audit.StatusCode);
            using var body = JsonDocument.Parse(await audit.Content.ReadAsStringAsync());
            var revoked = body.RootElement.GetProperty("items").EnumerateArray()
                .Where(item => item.GetProperty("eventType").GetString() == "calendar.feed.revoked")
                .ToArray();
            Assert.Contains(
                revoked,
                item => item.GetProperty("metadata").GetProperty("reasonCode").GetString() == "calendar_archived");
            Assert.Contains(
                revoked,
                item => item.GetProperty("metadata").GetProperty("reasonCode").GetString() == "calendar_deleted");
        }
    }

    [Fact]
    public async Task Host_calendar_api_validates_bounded_input_and_hides_cross_organization_ids()
    {
        using var data = new TempDirectory();
        await using var server = await StartLocalAsync(data.Path);
        using var client = server.CreateClient();
        var calendarId = await CreatePersonalCalendarAsync(client, "Validation calendar", "validation-cal");
        var start = FormatUtc(DateTimeOffset.UtcNow.AddDays(5));
        var end = FormatUtc(DateTimeOffset.UtcNow.AddDays(5).AddHours(1));

        using (var invalidScope = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new { name = "Bad scope", timeZone = "UTC", scope = "team" },
                   idempotencyKey: "bad-scope"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidScope.StatusCode);
            await AssertFieldErrorAsync(invalidScope, "scope");
        }

        using (var invalidProject = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new { name = "Bad project", timeZone = "UTC", scope = "personal", projectId = "proj_x" },
                   idempotencyKey: "bad-project"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidProject.StatusCode);
            await AssertFieldErrorAsync(invalidProject, "projectId");
        }

        using (var unknownCalendarField = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{calendarId}",
                   new { name = "Renamed", ownerUserId = "user_other" },
                   idempotencyKey: "unknown-calendar-field"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, unknownCalendarField.StatusCode);
            await AssertFieldErrorAsync(unknownCalendarField, "body");
            var raw = await unknownCalendarField.Content.ReadAsStringAsync();
            Assert.DoesNotContain("ownerUserId", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("user_other", raw, StringComparison.Ordinal);
        }

        using (var invalidJson = await SendRawAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   "{ not valid json",
                   "invalid-json"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, invalidJson.StatusCode);
            await AssertFieldErrorAsync(invalidJson, "body");
        }

        using (var emptyBody = await SendRawAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   string.Empty,
                   "empty-body"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, emptyBody.StatusCode);
            await AssertFieldErrorAsync(emptyBody, "body");
        }

        var invalidBodies = new (string Name, object Body, string? Field)[]
        {
            (
                "unknown-event-field",
                new
                {
                    calendarId,
                    title = "Title sentinel",
                    startAt = start,
                    endAt = end,
                    timeZone = "UTC",
                    externalGuests = new[] { new { email = "guest@example.test" } },
                },
                "body"),
            (
                "html-title",
                new { calendarId, title = "<script>alert(1)</script>", startAt = start, endAt = end, timeZone = "UTC" },
                "title"),
            (
                "control-title",
                new { calendarId, title = "Bad\u0007title", startAt = start, endAt = end, timeZone = "UTC" },
                "title"),
            (
                "bad-url",
                new
                {
                    calendarId,
                    title = "Bad URL",
                    startAt = start,
                    endAt = end,
                    timeZone = "UTC",
                    meetingUrl = "javascript:alert(1)",
                },
                "meetingUrl"),
            (
                "offset-timestamp",
                new
                {
                    calendarId,
                    title = "Offset",
                    startAt = "2027-01-05T14:00:00+02:00",
                    endAt = "2027-01-05T15:00:00Z",
                    timeZone = "UTC",
                },
                "startAt"),
            (
                "monthly-rule",
                new
                {
                    calendarId,
                    title = "Monthly",
                    startAt = start,
                    endAt = end,
                    timeZone = "UTC",
                    recurrence = new { frequency = "MONTHLY", interval = 1 },
                },
                "frequency"),
            (
                "count-limit",
                new
                {
                    calendarId,
                    title = "Too many",
                    startAt = start,
                    endAt = end,
                    timeZone = "UTC",
                    recurrence = new { frequency = "DAILY", interval = 1, count = 501 },
                },
                "count"),
            (
                "interval-limit",
                new
                {
                    calendarId,
                    title = "Too sparse",
                    startAt = start,
                    endAt = end,
                    timeZone = "UTC",
                    recurrence = new { frequency = "WEEKLY", interval = 53 },
                },
                "interval"),
            (
                "bad-byday",
                new
                {
                    calendarId,
                    title = "Bad day",
                    startAt = start,
                    endAt = end,
                    timeZone = "UTC",
                    recurrence = new { frequency = "WEEKLY", interval = 1, byDay = new[] { "XX" } },
                },
                "byDay"),
            (
                "personal-participant",
                new
                {
                    calendarId,
                    title = "Personal participant sentinel",
                    startAt = start,
                    endAt = end,
                    timeZone = "UTC",
                    participants = new[] { new { userId = UserIds.LocalOwner } },
                },
                null),
            (
                "bad-reminder-method",
                new
                {
                    calendarId,
                    title = "Reminder",
                    startAt = start,
                    endAt = end,
                    timeZone = "UTC",
                    reminders = new[] { new { minutesBefore = 5, method = "email" } },
                },
                "reminders.method"),
            (
                "too-many-reminders",
                new
                {
                    calendarId,
                    title = "Reminders",
                    startAt = start,
                    endAt = end,
                    timeZone = "UTC",
                    reminders = Enumerable.Range(1, 6)
                        .Select(index => new { minutesBefore = index, method = "display" })
                        .ToArray(),
                },
                "reminders"),
        };
        foreach (var (name, body, field) in invalidBodies)
        {
            using var response = await SendAsync(
                client,
                HttpMethod.Post,
                "/api/calendar/events",
                body,
                idempotencyKey: $"invalid-{name}");
            Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
            if (field is not null)
            {
                await AssertFieldErrorAsync(response, field);
            }
            else
            {
                await AssertProblemAsync(response, "calendar.validation-failed");
            }

            var raw = await response.Content.ReadAsStringAsync();
            if (name == "unknown-event-field")
            {
                Assert.DoesNotContain("externalGuests", raw, StringComparison.Ordinal);
                Assert.DoesNotContain("guest@example.test", raw, StringComparison.Ordinal);
            }

            Assert.DoesNotContain("Title sentinel", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("Personal participant sentinel", raw, StringComparison.Ordinal);
        }

        using (var missingCalendar = await client.GetAsync("/api/calendar/calendars/cal_missing"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingCalendar.StatusCode);
            await AssertProblemAsync(missingCalendar, "calendar.not_found");
        }

        using (var missingEvent = await client.GetAsync("/api/calendar/events/cevt_missing"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingEvent.StatusCode);
            await AssertProblemAsync(missingEvent, "calendar.not_found");
        }

        using (var missingCancel = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/events/cevt_missing/cancel",
                   null,
                   idempotencyKey: "missing-cancel"))
        {
            Assert.Equal(HttpStatusCode.NotFound, missingCancel.StatusCode);
        }

        using (var badKey = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/calendars",
                   new { name = "Bad key", timeZone = "UTC", scope = "personal" },
                   idempotencyKey: "bad key with spaces"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, badKey.StatusCode);
            await AssertProblemAsync(badKey, "calendar.idempotency-key-required");
        }

        // Cross-organization ids are not found, not forbidden.
        var otherStore = new CalendarStore(Path.Combine(data.Path, CalendarDatabase));
        var otherCalendar = otherStore.CreateCalendar(CalendarTestSupport.SharedCalendar(
            organizationId: "org_other",
            calendarId: "cal_other_org",
            ownerUserId: null));
        var otherEvent = otherStore.CreateEvent(
            CalendarTestSupport.EventRecord(
                otherCalendar,
                eventId: "cevt_other_org",
                organizerUserId: "user_other",
                time: new CalendarEventTime.Timed(
                    DateTimeOffset.UtcNow.AddDays(5),
                    DateTimeOffset.UtcNow.AddDays(5).AddHours(1))),
            DateTimeOffset.UtcNow);

        using (var foreignCalendar = await client.GetAsync($"/api/calendar/calendars/{otherCalendar.CalendarId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignCalendar.StatusCode);
        }

        using (var foreignEvent = await client.GetAsync($"/api/calendar/events/{otherEvent.EventId}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignEvent.StatusCode);
        }

        using (var foreignPatch = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/calendars/{otherCalendar.CalendarId}",
                   new { name = "Foreign update" },
                   idempotencyKey: "foreign-patch"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignPatch.StatusCode);
        }

        using (var foreignDelete = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/calendars/{otherCalendar.CalendarId}",
                   null,
                   idempotencyKey: "foreign-delete"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignDelete.StatusCode);
        }

        using (var foreignExport = await client.GetAsync(
                   $"/api/calendar/events/{otherEvent.EventId}/export.ics"))
        {
            Assert.Equal(HttpStatusCode.NotFound, foreignExport.StatusCode);
        }

        using (var audit = await client.GetAsync("/api/audit/events?limit=200"))
        {
            var raw = await audit.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Title sentinel", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("Personal participant sentinel", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("guest@example.test", raw, StringComparison.Ordinal);
        }
    }

    private static async Task AssertProblemAsync(HttpResponseMessage response, string expectedCode)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(expectedCode, body.RootElement.GetProperty("code").GetString());
        Assert.Equal((int)response.StatusCode, body.RootElement.GetProperty("status").GetInt32());
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("type").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("title").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("detail").GetString()));
        Assert.False(string.IsNullOrWhiteSpace(body.RootElement.GetProperty("traceId").GetString()));
    }

    private static async Task AssertFieldErrorAsync(HttpResponseMessage response, string field)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("calendar.validation-failed", body.RootElement.GetProperty("code").GetString());
        var errors = body.RootElement.GetProperty("errors");
        Assert.Contains(
            errors.EnumerateArray(),
            error => error.GetProperty("field").GetString() == field
                && !string.IsNullOrWhiteSpace(error.GetProperty("message").GetString()));
    }

    private static string ReadId(HttpResponseMessage response, string property)
    {
        using var body = JsonDocument.Parse(response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        return body.RootElement.GetProperty(property).GetString()!;
    }

    private async Task<string> CreatePersonalCalendarAsync(
        HttpClient client,
        string name,
        string key)
    {
        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/calendar/calendars",
            new { name, timeZone = "UTC", scope = "personal" },
            idempotencyKey: key);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return ReadId(response, "calendarId");
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static DateTimeOffset NextMondayAt14Utc()
    {
        var today = DateTimeOffset.UtcNow.UtcDateTime.Date;
        var days = ((int)DayOfWeek.Monday - (int)today.DayOfWeek + 7) % 7;
        if (days == 0)
        {
            days = 7;
        }

        return new DateTimeOffset(today.AddDays(days).AddHours(14), TimeSpan.Zero);
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        if (idempotencyKey is not null)
        {
            request.Headers.TryAddWithoutValidation("Idempotency-Key", idempotencyKey);
        }

        if (ifMatch is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
        }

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
                "storyforge-calendar-api-" + Guid.NewGuid().ToString("N"));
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
