using System.Collections.Concurrent;
using System.Globalization;
using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Web;
using StoryForge.App.Web.Calendar;
using StoryForge.App.Web.Settings;

namespace StoryForge.Tests;

/// <summary>
/// C7-C10 interoperability tests: feed lifecycle/privacy, connected fake Google
/// OAuth/vault/binding, outbound outbox/unknown reconciliation and gated
/// two-way sync/conflict resolution.
/// </summary>
public sealed class CalendarInteropTests
{
    private const string GoogleScope = CalendarGoogleOptions.NarrowScope;

    [Fact]
    public async Task Subscription_feed_is_private_safe_rotates_and_returns_304()
    {
        using var data = new TempDirectory();
        await using var server = await StartAsync(data.Path);
        using var client = server.CreateClient();

        var calendarId = await CreateCalendarAsync(client, "Feed calendar", "cal-1");
        var start = DateTimeOffset.UtcNow.Date.AddDays(1).AddHours(10);
        var eventId = await CreateEventAsync(
            client,
            new
            {
                calendarId,
                title = "Design review",
                description = "Optional description",
                location = "Studio A",
                meetingUrl = "https://meet.example.test/secret-room",
                startAt = FormatUtc(start),
                endAt = FormatUtc(start.AddHours(1)),
                timeZone = "UTC",
                visibility = "default",
                reminders = new[] { new { minutesBefore = 15, method = "display" } },
            },
            "evt-1");
        await CreateEventAsync(
            client,
            new
            {
                calendarId,
                title = "Private dental appointment",
                startAt = FormatUtc(start.AddHours(2)),
                endAt = FormatUtc(start.AddHours(3)),
                timeZone = "UTC",
                visibility = "private",
            },
            "evt-private");

        using (var preview = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/feeds/preview",
                   new
                   {
                       calendarId,
                       fields = new[] { "title", "description", "location", "reminders" },
                   },
                   idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, preview.StatusCode);
            var text = await preview.Content.ReadAsStringAsync();
            Assert.Contains("Design review", text, StringComparison.Ordinal);
            Assert.DoesNotContain("Private dental appointment", text, StringComparison.Ordinal);
            Assert.DoesNotContain("meet.example.test", text, StringComparison.Ordinal);
            using var body = JsonDocument.Parse(text);
            Assert.Equal(1, body.RootElement.GetProperty("excludedPrivateCount").GetInt32());
            Assert.Equal(1, body.RootElement.GetProperty("entries").GetArrayLength());
        }

        using (var rejectDefault = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/feeds/preview",
                   new { calendarId, fields = new[] { "description" } },
                   idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.BadRequest, rejectDefault.StatusCode);
        }

        string feedUrl;
        string feedId;
        string firstSecret;
        string firstEtag;
        using (var create = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/feeds",
                   new { calendarId },
                   idempotencyKey: "feed-create-1"))
        {
            Assert.Equal(HttpStatusCode.Created, create.StatusCode);
            feedUrl = await ReadStringAsync(create, "feedUrl");
            feedId = await ReadStringAsync(create, "feedId");
            Assert.StartsWith("/calendar/feeds/", feedUrl, StringComparison.Ordinal);
            firstSecret = SecretFromFeedUrl(feedUrl);
            using var body = JsonDocument.Parse(await create.Content.ReadAsStringAsync());
            Assert.Equal("title", body.RootElement.GetProperty("fields").EnumerateArray().Single().GetString());
        }

        using (var list = await client.GetAsync("/api/calendar/feeds"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var listText = await list.Content.ReadAsStringAsync();
            Assert.DoesNotContain(firstSecret, listText, StringComparison.Ordinal);
            Assert.DoesNotContain("feedUrl", listText, StringComparison.Ordinal);
            Assert.Contains(feedId, listText, StringComparison.Ordinal);
        }

        using (var db = new SqliteConnection($"Data Source={Path.Combine(data.Path, "calendar.db")}"))
        {
            db.Open();
            using (var command = db.CreateCommand())
            {
                command.CommandText = "SELECT token_selector, token_hash, field_selection_json FROM platform_feeds";
                using var reader = command.ExecuteReader();
                Assert.True(reader.Read());
                var selector = reader.GetString(0);
                var hash = reader.GetString(1);
                Assert.False(string.IsNullOrWhiteSpace(selector));
                Assert.Equal(64, hash.Length);
                Assert.DoesNotContain(firstSecret, hash, StringComparison.Ordinal);
            }
        }

        using (var fetch = await client.GetAsync(feedUrl))
        {
            Assert.Equal(HttpStatusCode.OK, fetch.StatusCode);
            Assert.Equal("text/calendar", fetch.Content.Headers.ContentType?.MediaType);
            Assert.Equal("nosniff", fetch.Headers.GetValues("X-Content-Type-Options").Single());
            Assert.Equal("no-referrer", fetch.Headers.GetValues("Referrer-Policy").Single());
            Assert.Equal("noindex", fetch.Headers.GetValues("X-Robots-Tag").Single());
            Assert.Contains("private", fetch.Headers.CacheControl?.ToString(), StringComparison.Ordinal);
            Assert.Contains("inline", fetch.Content.Headers.ContentDisposition?.ToString(), StringComparison.Ordinal);
            firstEtag = fetch.Headers.ETag?.Tag ?? string.Empty;
            Assert.False(string.IsNullOrWhiteSpace(firstEtag));
            Assert.True(fetch.Content.Headers.LastModified is not null);
            var ics = await fetch.Content.ReadAsStringAsync();
            Assert.Contains("SUMMARY:Design review", ics, StringComparison.Ordinal);
            Assert.Contains("UID:cevt_", ics, StringComparison.Ordinal);
            // Stored-private events and non-selected fields are never in feeds.
            Assert.DoesNotContain("Private dental appointment", ics, StringComparison.Ordinal);
            Assert.DoesNotContain("Optional description", ics, StringComparison.Ordinal);
            Assert.DoesNotContain("Studio A", ics, StringComparison.Ordinal);
            Assert.DoesNotContain("meet.example.test", ics, StringComparison.Ordinal);
        }

        using (var fetch = await client.GetAsync(feedUrl))
        {
            Assert.Equal(HttpStatusCode.OK, fetch.StatusCode);
            var ics = await fetch.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Private dental appointment", ics, StringComparison.Ordinal);
            Assert.DoesNotContain("Optional description", ics, StringComparison.Ordinal);
            Assert.DoesNotContain("meet.example.test", ics, StringComparison.Ordinal);
        }

        using (var notModified = new HttpRequestMessage(HttpMethod.Get, feedUrl))
        {
            notModified.Headers.TryAddWithoutValidation("If-None-Match", firstEtag);
            using var response = await client.SendAsync(notModified);
            Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        }

        using (var notModified = new HttpRequestMessage(HttpMethod.Get, feedUrl))
        {
            notModified.Headers.TryAddWithoutValidation("If-Modified-Since", DateTimeOffset.UtcNow.AddHours(1).ToString("R"));
            using var response = await client.SendAsync(notModified);
            Assert.Equal(HttpStatusCode.NotModified, response.StatusCode);
        }

        // Expanding selection rotates the token immediately.
        using (var expand = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/feeds/{feedId}",
                   new { fields = new[] { "title", "description", "location", "reminders" } },
                   idempotencyKey: "feed-expand-1"))
        {
            var expandText = await expand.Content.ReadAsStringAsync();
            Assert.True(expand.StatusCode == HttpStatusCode.OK, expandText);
            var expandedUrl = await ReadStringAsync(expand, "feedUrl");
            Assert.NotEqual(feedUrl, expandedUrl);
            Assert.NotEqual(firstSecret, SecretFromFeedUrl(expandedUrl));
            feedUrl = expandedUrl;
        }

        using (var old = await client.GetAsync("/calendar/feeds/" + feedId + "." + firstSecret + ".ics"))
        {
            Assert.Equal(HttpStatusCode.NotFound, old.StatusCode);
        }

        using (var fetch = await client.GetAsync(feedUrl))
        {
            Assert.Equal(HttpStatusCode.OK, fetch.StatusCode);
            var ics = await fetch.Content.ReadAsStringAsync();
            Assert.Contains("DESCRIPTION:Optional description", ics, StringComparison.Ordinal);
            Assert.Contains("LOCATION:Studio A", ics, StringComparison.Ordinal);
            Assert.DoesNotContain("meet.example.test", ics, StringComparison.Ordinal);
            Assert.DoesNotContain("Private dental appointment", ics, StringComparison.Ordinal);
        }

        // Unknown and malformed tokens share the generic 404.
        using (var unknown = await client.GetAsync("/calendar/feeds/aaaaaaaaaaaa.bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb.ics"))
        using (var malformed = await client.GetAsync("/calendar/feeds/not-a-token.ics"))
        {
            Assert.Equal(HttpStatusCode.NotFound, unknown.StatusCode);
            Assert.Equal(HttpStatusCode.NotFound, malformed.StatusCode);
            using var unknownBody = JsonDocument.Parse(await unknown.Content.ReadAsStringAsync());
            using var malformedBody = JsonDocument.Parse(await malformed.Content.ReadAsStringAsync());
            Assert.Equal(
                unknownBody.RootElement.GetProperty("code").GetString(),
                malformedBody.RootElement.GetProperty("code").GetString());
            Assert.Equal(
                unknownBody.RootElement.GetProperty("detail").GetString(),
                malformedBody.RootElement.GetProperty("detail").GetString());
        }

        using (var revoke = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/feeds/{feedId}",
                   null,
                   idempotencyKey: "feed-revoke-1"))
        {
            Assert.Equal(HttpStatusCode.OK, revoke.StatusCode);
            using var body = JsonDocument.Parse(await revoke.Content.ReadAsStringAsync());
            Assert.Equal("revoked", body.RootElement.GetProperty("status").GetString());
        }

        using (var gone = await client.GetAsync(feedUrl))
        {
            Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
        }

        using (var liveEvent = await client.GetAsync($"/api/calendar/events/{eventId}"))
        {
            Assert.Equal(HttpStatusCode.OK, liveEvent.StatusCode);
        }
    }

    [Fact]
    public async Task Google_oauth_uses_pkce_state_vault_and_binding_without_event_sync()
    {
        using var data = new TempDirectory();
        var provider = new FakeGoogleCalendarProvider();
        var vault = new FakeCalendarSecretVault();
        await using var server = await StartAsync(
            data.Path,
            Options(provider, vault, twoWay: false));
        using var client = server.CreateClient();
        var calendarId = await CreateCalendarAsync(client, "Connected calendar", "cal-google-1");

        string state;
        using (var start = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/connections/google/start",
                   new { returnRoute = "/calendar?tab=connections" },
                   idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, start.StatusCode);
            var text = await start.Content.ReadAsStringAsync();
            Assert.Contains("code_challenge_method=S256", text, StringComparison.Ordinal);
            Assert.Contains(Uri.EscapeDataString(GoogleScope), text, StringComparison.Ordinal);
            Assert.Contains("consentText", text, StringComparison.Ordinal);
            using var body = JsonDocument.Parse(text);
            state = body.RootElement.GetProperty("state").GetString()!;
            Assert.False(string.IsNullOrWhiteSpace(state));
        }

        string connectionId;
        using (var callback = await client.GetAsync(
                   $"/api/calendar/connections/google/callback?code=fake-code&state={Uri.EscapeDataString(state)}"))
        {
            Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
            var text = await callback.Content.ReadAsStringAsync();
            Assert.DoesNotContain("fake-access-token", text, StringComparison.Ordinal);
            Assert.DoesNotContain("fake-refresh-token", text, StringComparison.Ordinal);
            Assert.DoesNotContain("vault://", text, StringComparison.Ordinal);
            using var body = JsonDocument.Parse(text);
            var connection = body.RootElement.GetProperty("connection");
            connectionId = connection.GetProperty("connectionId").GetString()!;
            Assert.Equal("connected", connection.GetProperty("status").GetString());
            Assert.Equal("user", connection.GetProperty("ownerType").GetString());
            Assert.Equal(GoogleScope, connection.GetProperty("grantedScopes").EnumerateArray().Single().GetString());
            Assert.Equal("/calendar?tab=connections", body.RootElement.GetProperty("returnRoute").GetString());
        }

        using (var replay = await client.GetAsync(
                   $"/api/calendar/connections/google/callback?code=fake-code&state={Uri.EscapeDataString(state)}"))
        {
            Assert.Equal(HttpStatusCode.BadRequest, replay.StatusCode);
            using var body = JsonDocument.Parse(await replay.Content.ReadAsStringAsync());
            Assert.Equal("calendar.oauth.invalid-state", body.RootElement.GetProperty("code").GetString());
        }

        using (var list = await client.GetAsync("/api/calendar/connections"))
        {
            Assert.Equal(HttpStatusCode.OK, list.StatusCode);
            var text = await list.Content.ReadAsStringAsync();
            Assert.DoesNotContain("fake-access-token", text, StringComparison.Ordinal);
            Assert.DoesNotContain("fake-refresh-token", text, StringComparison.Ordinal);
            Assert.DoesNotContain("vault://", text, StringComparison.Ordinal);
            Assert.Contains(connectionId, text, StringComparison.Ordinal);
        }

        using (var db = new SqliteConnection($"Data Source={Path.Combine(data.Path, "calendar.db")}"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT secret_reference, granted_scopes_json, account_label FROM platform_connections WHERE connection_id = $id";
            command.Parameters.AddWithValue("$id", connectionId);
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.StartsWith("vault://calendar/", reader.GetString(0), StringComparison.Ordinal);
            Assert.Contains(GoogleScope, reader.GetString(1), StringComparison.Ordinal);
            Assert.True(reader.IsDBNull(2));
            var raw = reader.GetString(0) + reader.GetString(1);
            Assert.DoesNotContain("fake-access-token", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("fake-refresh-token", raw, StringComparison.Ordinal);
        }

        using (var bind = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/calendar/connections/{connectionId}/bindings",
                   new { calendarId },
                   idempotencyKey: "bind-1"))
        {
            Assert.Equal(HttpStatusCode.Created, bind.StatusCode);
            using var body = JsonDocument.Parse(await bind.Content.ReadAsStringAsync());
            Assert.Equal("outbound", body.RootElement.GetProperty("direction").GetString());
            Assert.Equal("google-cal-1", body.RootElement.GetProperty("externalCalendarId").GetString());
            Assert.Equal("active", body.RootElement.GetProperty("status").GetString());
        }

        Assert.Empty(provider.ReadEvents("google-cal-1"));
        using (var sync = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/calendar/connections/{connectionId}/sync",
                   null,
                   idempotencyKey: null))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        Assert.Empty(provider.ReadEvents("google-cal-1"));
        Assert.Single(vault.References);

        using (var disconnect = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/connections/{connectionId}",
                   null,
                   idempotencyKey: "disconnect-1"))
        {
            Assert.Equal(HttpStatusCode.OK, disconnect.StatusCode);
            using var body = JsonDocument.Parse(await disconnect.Content.ReadAsStringAsync());
            Assert.Equal("revoked", body.RootElement.GetProperty("status").GetString());
        }

        Assert.Empty(vault.References);
        Assert.Equal(1, provider.RevokeCalls);
        using (var db = new SqliteConnection($"Data Source={Path.Combine(data.Path, "calendar.db")}"))
        {
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT secret_reference, status FROM platform_connections WHERE connection_id = $id";
            command.Parameters.AddWithValue("$id", connectionId);
            using var reader = command.ExecuteReader();
            Assert.True(reader.Read());
            Assert.True(reader.IsDBNull(0));
            Assert.Equal("revoked", reader.GetString(1));
        }
    }

    [Fact]
    public async Task Google_oauth_rejects_unapproved_scope_and_vault_failure_leaves_no_connection()
    {
        using (var data = new TempDirectory())
        {
            var provider = new FakeGoogleCalendarProvider
            {
                NextScopes = ["https://www.googleapis.com/auth/calendar"],
            };
            var vault = new FakeCalendarSecretVault();
            await using var server = await StartAsync(
                data.Path,
                Options(provider, vault, twoWay: false));
            using var client = server.CreateClient();
            var state = await StartGoogleAsync(client);
            using var callback = await client.GetAsync(
                $"/api/calendar/connections/google/callback?code=fake-code&state={Uri.EscapeDataString(state)}");
            Assert.Equal(HttpStatusCode.BadRequest, callback.StatusCode);
            using var body = JsonDocument.Parse(await callback.Content.ReadAsStringAsync());
            Assert.Equal("calendar.oauth.scope-not-approved", body.RootElement.GetProperty("code").GetString());
            Assert.Empty(vault.References);
            using var list = await client.GetAsync("/api/calendar/connections");
            using var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Equal(0, listBody.RootElement.GetProperty("connections").GetArrayLength());
        }

        using (var data = new TempDirectory())
        {
            var provider = new FakeGoogleCalendarProvider();
            var vault = new FakeCalendarSecretVault { FailStore = true };
            await using var server = await StartAsync(
                data.Path,
                Options(provider, vault, twoWay: false));
            using var client = server.CreateClient();
            var state = await StartGoogleAsync(client);
            using var callback = await client.GetAsync(
                $"/api/calendar/connections/google/callback?code=fake-code&state={Uri.EscapeDataString(state)}");
            Assert.Equal(HttpStatusCode.BadGateway, callback.StatusCode);
            using var body = JsonDocument.Parse(await callback.Content.ReadAsStringAsync());
            Assert.Equal("calendar.vault.unavailable", body.RootElement.GetProperty("code").GetString());
            Assert.Empty(vault.References);
            using var list = await client.GetAsync("/api/calendar/connections");
            using var listBody = JsonDocument.Parse(await list.Content.ReadAsStringAsync());
            Assert.Equal(0, listBody.RootElement.GetProperty("connections").GetArrayLength());
        }
    }

    [Fact]
    public async Task One_way_sync_enqueues_dispatches_cancels_reconciles_unknown_and_skips_recurring()
    {
        using var data = new TempDirectory();
        var provider = new FakeGoogleCalendarProvider();
        var vault = new FakeCalendarSecretVault();
        await using var server = await StartAsync(
            data.Path,
            Options(provider, vault, twoWay: false));
        using var client = server.CreateClient();
        var calendarId = await CreateCalendarAsync(client, "Sync calendar", "cal-sync-1");
        var (connectionId, bindingId) = await ConnectAndBindAsync(client, calendarId, "sync");

        var start = DateTimeOffset.UtcNow.Date.AddDays(2).AddHours(9);
        var eventA = await CreateEventWithEtagAsync(
            client,
            new
            {
                calendarId,
                title = "Outbound meeting",
                location = "Room 1",
                startAt = FormatUtc(start),
                endAt = FormatUtc(start.AddHours(1)),
                timeZone = "UTC",
            },
            "out-a");
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        var externalEvents = provider.ReadEvents("google-cal-1");
        Assert.Single(externalEvents);
        Assert.Equal("Outbound meeting", externalEvents[0].Draft.Title);
        Assert.Equal("Room 1", externalEvents[0].Draft.Location);

        // Loop-safe second manual sync does not duplicate or update.
        var insertCalls = provider.InsertCalls;
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        Assert.Equal(insertCalls, provider.InsertCalls);
        Assert.Single(provider.ReadEvents("google-cal-1"));

        // Cancellation dispatches a delete.
        using (var cancel = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/calendar/events/{eventA.Id}/cancel",
                   null,
                   idempotencyKey: "cancel-a",
                   ifMatch: eventA.Etag))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        Assert.True(
            provider.ReadEvents("google-cal-1")
                .Single(item => item.ExternalEventId == externalEvents[0].ExternalEventId)
                .Deleted);

        // Unknown outcome reconciles by iCalUID without a duplicate insert.
        var eventB = await CreateEventWithEtagAsync(
            client,
            new
            {
                calendarId,
                title = "Unknown outcome",
                startAt = FormatUtc(start.AddDays(1)),
                endAt = FormatUtc(start.AddDays(1).AddHours(1)),
                timeZone = "UTC",
            },
            "out-b");
        provider.InsertUnknownAfterWrite = 1;
        var callsBeforeUnknown = provider.InsertCalls;
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        var activeAfterUnknown = provider.ReadEvents("google-cal-1")
            .Where(item => !item.Deleted && item.Draft.Title == "Unknown outcome")
            .ToArray();
        Assert.Single(activeAfterUnknown);
        Assert.Equal(callsBeforeUnknown + 1, provider.InsertCalls);

        using (var status = await client.GetAsync("/api/calendar/sync/status"))
        {
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            var text = await status.Content.ReadAsStringAsync();
            Assert.Contains(bindingId, text, StringComparison.Ordinal);
            Assert.Contains("\"pendingCount\":0", text, StringComparison.Ordinal);
            Assert.Contains("\"unknownCount\":0", text, StringComparison.Ordinal);
            Assert.Contains("\"failedCount\":0", text, StringComparison.Ordinal);
        }

        // Recurring events are visibly skipped and never reach the provider.
        var recurring = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/calendar/events",
            new
            {
                calendarId,
                title = "Recurring series",
                startAt = FormatUtc(start.AddDays(2)),
                endAt = FormatUtc(start.AddDays(2).AddHours(1)),
                timeZone = "UTC",
                recurrence = new { frequency = "WEEKLY", interval = 1, count = 2 },
            },
            idempotencyKey: "out-recurring");
        Assert.Equal(HttpStatusCode.Created, recurring.StatusCode);
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            var text = await sync.Content.ReadAsStringAsync();
            Assert.Contains("recurring_not_supported", text, StringComparison.Ordinal);
        }

        Assert.DoesNotContain(provider.ReadEvents("google-cal-1"), item => item.Draft.Title == "Recurring series");
        using (var status = await client.GetAsync("/api/calendar/sync/status"))
        {
            var text = await status.Content.ReadAsStringAsync();
            Assert.Contains("skippedUnsupportedCount", text, StringComparison.Ordinal);
        }

        // Disconnect stops sync and does not delete external copies.
        using (var disconnect = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/connections/{connectionId}",
                   null,
                   idempotencyKey: "sync-disconnect"))
        {
            Assert.Equal(HttpStatusCode.OK, disconnect.StatusCode);
        }

        Assert.Contains(
            provider.ReadEvents("google-cal-1"),
            item => item.ExternalEventId == activeAfterUnknown[0].ExternalEventId && !item.Deleted);
        Assert.Equal(1, provider.RevokeCalls);
        Assert.Empty(vault.References);
        _ = eventB;
    }

    [Fact]
    public async Task Two_way_sync_handles_inbound_loop_suppression_conflicts_delete_and_full_resync()
    {
        using var data = new TempDirectory();
        var provider = new FakeGoogleCalendarProvider();
        var vault = new FakeCalendarSecretVault();
        await using var server = await StartAsync(
            data.Path,
            Options(provider, vault, twoWay: true));
        using var client = server.CreateClient();
        var calendarId = await CreateCalendarAsync(client, "Two-way calendar", "cal-two-way-1");
        var (connectionId, bindingId) = await ConnectAndBindAsync(client, calendarId, "two-way");

        _ = bindingId;

        var start = DateTimeOffset.UtcNow.Date.AddDays(3).AddHours(10);
        var eventA = await CreateEventWithEtagAsync(
            client,
            new
            {
                calendarId,
                title = "Local title",
                description = "Plain description",
                startAt = FormatUtc(start),
                endAt = FormatUtc(start.AddHours(1)),
                timeZone = "America/New_York",
            },
            "two-a");
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        var remote = provider.ReadEvents("google-cal-1").Single(item => !item.Deleted);
        Assert.Equal("Local title", remote.Draft.Title);
        var updateCalls = provider.UpdateCalls;
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        Assert.Equal(updateCalls, provider.UpdateCalls);

        // Inbound-only external edit applies locally and does not echo back.
        provider.SeedExternalEvent(
            "google-cal-1",
            remote with
            {
                ETag = "\"etag-external-1\"",
                UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(1),
                Draft = remote.Draft with { Title = "Google title" },
            });
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        using (var get = await client.GetAsync($"/api/calendar/events/{eventA.Id}"))
        {
            using var body = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
            Assert.Equal("Google title", body.RootElement.GetProperty("title").GetString());
        }

        updateCalls = provider.UpdateCalls;
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        Assert.Equal(updateCalls, provider.UpdateCalls);

        // Simultaneous local and external edits open a field-scoped conflict.
        var eventB = await CreateEventWithEtagAsync(
            client,
            new
            {
                calendarId,
                title = "Conflict original",
                startAt = FormatUtc(start.AddDays(1)),
                endAt = FormatUtc(start.AddDays(1).AddHours(1)),
                timeZone = "UTC",
            },
            "two-b");
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        var remoteB = provider.ReadEvents("google-cal-1").Single(item => item.Draft.Title == "Conflict original");
        using (var patch = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{eventB.Id}",
                   new
                   {
                       title = "Local conflict edit",
                       startAt = FormatUtc(start.AddDays(1)),
                       endAt = FormatUtc(start.AddDays(1).AddHours(1)),
                       timeZone = "UTC",
                   },
                   idempotencyKey: "patch-conflict",
                   ifMatch: eventB.Etag))
        {
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        }

        provider.SeedExternalEvent(
            "google-cal-1",
            remoteB with
            {
                ETag = "\"etag-external-conflict\"",
                UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(2),
                Draft = remoteB.Draft with { Title = "Google conflict edit" },
            });
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        string conflictId;
        using (var conflicts = await client.GetAsync("/api/calendar/sync/conflicts"))
        {
            Assert.Equal(HttpStatusCode.OK, conflicts.StatusCode);
            using var body = JsonDocument.Parse(await conflicts.Content.ReadAsStringAsync());
            var conflict = Assert.Single(body.RootElement.GetProperty("conflicts").EnumerateArray());
            conflictId = conflict.GetProperty("conflictId").GetString()!;
            Assert.Equal(eventB.Id, conflict.GetProperty("eventId").GetString());
            Assert.Contains("title", conflict.GetProperty("fields").EnumerateArray().Select(item => item.GetString()));
        }

        using (var resolve = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/calendar/sync/conflicts/{conflictId}/resolve",
                   new { resolution = "local" },
                   idempotencyKey: "resolve-local",
                   ifMatch: await ConflictEtagAsync(client, conflictId)))
        {
            var resolveBody = await resolve.Content.ReadAsStringAsync();
            Assert.True(resolve.StatusCode == HttpStatusCode.OK, resolveBody);
        }

        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        Assert.Equal(
            "Local conflict edit",
            provider.ReadEvents("google-cal-1").Single(item => item.ExternalEventId == remoteB.ExternalEventId).Draft.Title);
        using (var conflicts = await client.GetAsync("/api/calendar/sync/conflicts"))
        {
            using var body = JsonDocument.Parse(await conflicts.Content.ReadAsStringAsync());
            Assert.Equal(0, body.RootElement.GetProperty("conflicts").GetArrayLength());
        }

        // Keep Google resolution applies the external edit locally.
        var eventC = await CreateEventWithEtagAsync(
            client,
            new
            {
                calendarId,
                title = "Keep Google original",
                startAt = FormatUtc(start.AddDays(2)),
                endAt = FormatUtc(start.AddDays(2).AddHours(1)),
                timeZone = "UTC",
            },
            "two-c");
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        var remoteC = provider.ReadEvents("google-cal-1").Single(item => item.Draft.Title == "Keep Google original");
        using (var patch = await SendAsync(
                   client,
                   HttpMethod.Patch,
                   $"/api/calendar/events/{eventC.Id}",
                   new
                   {
                       title = "Local C edit",
                       startAt = FormatUtc(start.AddDays(2)),
                       endAt = FormatUtc(start.AddDays(2).AddHours(1)),
                       timeZone = "UTC",
                   },
                   idempotencyKey: "patch-c",
                   ifMatch: eventC.Etag))
        {
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        }

        provider.SeedExternalEvent(
            "google-cal-1",
            remoteC with
            {
                ETag = "\"etag-external-c\"",
                UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(3),
                Draft = remoteC.Draft with { Title = "Google C edit" },
            });
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        string conflictC;
        using (var conflicts = await client.GetAsync("/api/calendar/sync/conflicts"))
        {
            using var body = JsonDocument.Parse(await conflicts.Content.ReadAsStringAsync());
            conflictC = body.RootElement.GetProperty("conflicts").EnumerateArray()
                .Single(item => item.GetProperty("eventId").GetString() == eventC.Id)
                .GetProperty("conflictId").GetString()!;
        }

        using (var resolve = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/calendar/sync/conflicts/{conflictC}/resolve",
                   new { resolution = "external" },
                   idempotencyKey: "resolve-external",
                   ifMatch: await ConflictEtagAsync(client, conflictC)))
        {
            Assert.Equal(HttpStatusCode.OK, resolve.StatusCode);
        }

        using (var get = await client.GetAsync($"/api/calendar/events/{eventC.Id}"))
        {
            using var body = JsonDocument.Parse(await get.Content.ReadAsStringAsync());
            Assert.Equal("Google C edit", body.RootElement.GetProperty("title").GetString());
        }

        // External deletion cancels the local event.
        var refreshedC = provider.ReadEvents("google-cal-1").Single(item => item.ExternalEventId == remoteC.ExternalEventId);
        provider.SeedExternalEvent(
            "google-cal-1",
            refreshedC with
            {
                Deleted = true,
                ETag = "\"etag-external-c-deleted\"",
                UpdatedAt = DateTimeOffset.UtcNow.AddMinutes(4),
                Draft = refreshedC.Draft with { Status = "cancelled" },
            });
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        using (var get = await client.GetAsync($"/api/calendar/events/{eventC.Id}"))
        {
            Assert.Equal(HttpStatusCode.NotFound, get.StatusCode);
        }

        Assert.Equal("cancelled", await ReadEventStatusAsync(data.Path, eventC.Id));

        // 410 fullSyncRequired falls back to a fresh full listing.
        provider.ForceFullSyncRequired = true;
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        provider.ForceFullSyncRequired = false;
        using (var status = await client.GetAsync("/api/calendar/sync/status"))
        {
            Assert.Equal(HttpStatusCode.OK, status.StatusCode);
            var text = await status.Content.ReadAsStringAsync();
            Assert.Contains("\"status\":\"active\"", text, StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Subscription_feed_emits_cancelled_tombstone_and_rate_limits()
    {
        using var data = new TempDirectory();
        await using var server = await StartAsync(data.Path);
        using var client = server.CreateClient();
        var calendarId = await CreateCalendarAsync(client, "Tombstone feed", "cal-tombstone-1");
        var start = DateTimeOffset.UtcNow.Date.AddDays(2).AddHours(9);
        var created = await CreateEventWithEtagAsync(
            client,
            new
            {
                calendarId,
                title = "Cancelled planning",
                startAt = FormatUtc(start),
                endAt = FormatUtc(start.AddHours(1)),
                timeZone = "UTC",
            },
            "tombstone-evt");
        using (var cancel = await SendAsync(
                   client,
                   HttpMethod.Post,
                   $"/api/calendar/events/{created.Id}/cancel",
                   null,
                   idempotencyKey: "tombstone-cancel",
                   ifMatch: created.Etag))
        {
            Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
        }

        string feedUrl;
        using (var create = await SendAsync(
                   client,
                   HttpMethod.Post,
                   "/api/calendar/feeds",
                   new { calendarId },
                   idempotencyKey: "tombstone-feed"))
        {
            var createText = await create.Content.ReadAsStringAsync();
            Assert.True(create.StatusCode == HttpStatusCode.Created, createText);
            using var createBody = JsonDocument.Parse(createText);
            feedUrl = createBody.RootElement.GetProperty("feedUrl").GetString()!;
        }

        using (var fetch = await client.GetAsync(feedUrl))
        {
            Assert.Equal(HttpStatusCode.OK, fetch.StatusCode);
            var ics = await fetch.Content.ReadAsStringAsync();
            Assert.Contains("UID:cevt_", ics, StringComparison.Ordinal);
            Assert.Contains("STATUS:CANCELLED", ics, StringComparison.Ordinal);
            Assert.Contains("SEQUENCE:1", ics, StringComparison.Ordinal);
        }

        HttpResponseMessage? limited = null;
        for (var attempt = 0; attempt < 70 && limited is null; attempt++)
        {
            using var response = await client.GetAsync(feedUrl);
            if (response.StatusCode == HttpStatusCode.TooManyRequests)
            {
                Assert.NotNull(response.Headers.RetryAfter);
                limited = response;
            }
            else
            {
                Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            }
        }

        Assert.NotNull(limited);
        limited.Dispose();
    }

    [Fact]
    public async Task Provider_auth_loss_and_disconnect_vault_failure_keep_state_safe()
    {
        using var data = new TempDirectory();
        var provider = new FakeGoogleCalendarProvider();
        var vault = new FakeCalendarSecretVault();
        await using var server = await StartAsync(
            data.Path,
            Options(provider, vault, twoWay: false));
        using var client = server.CreateClient();
        var calendarId = await CreateCalendarAsync(client, "Auth loss calendar", "cal-auth-loss-1");
        var (connectionId, bindingId) = await ConnectAndBindAsync(client, calendarId, "auth-loss");
        var start = DateTimeOffset.UtcNow.Date.AddDays(1).AddHours(10);
        await CreateEventWithEtagAsync(
            client,
            new
            {
                calendarId,
                title = "Already synced",
                startAt = FormatUtc(start),
                endAt = FormatUtc(start.AddHours(1)),
                timeZone = "UTC",
            },
            "auth-loss-evt-1");
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        Assert.Single(provider.ReadEvents("google-cal-1"));
        provider.RaiseAuthFailure = true;
        await CreateEventWithEtagAsync(
            client,
            new
            {
                calendarId,
                title = "After auth loss",
                startAt = FormatUtc(start.AddDays(1)),
                endAt = FormatUtc(start.AddDays(1).AddHours(1)),
                timeZone = "UTC",
            },
            "auth-loss-evt-2");
        using (var sync = await ManualSyncAsync(client, connectionId))
        {
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
        }

        using (var connections = await client.GetAsync("/api/calendar/connections"))
        {
            using var body = JsonDocument.Parse(await connections.Content.ReadAsStringAsync());
            var connection = body.RootElement.GetProperty("connections").EnumerateArray()
                .Single(item => item.GetProperty("connectionId").GetString() == connectionId);
            Assert.Equal("needs_reauth", connection.GetProperty("status").GetString());
        }

        using (var status = await client.GetAsync("/api/calendar/sync/status"))
        {
            using var body = JsonDocument.Parse(await status.Content.ReadAsStringAsync());
            var binding = body.RootElement.GetProperty("connections").EnumerateArray()
                .Single(item => item.GetProperty("connectionId").GetString() == connectionId)
                .GetProperty("bindings").EnumerateArray()
                .Single(item => item.GetProperty("bindingId").GetString() == bindingId);
            Assert.Equal("disabled", binding.GetProperty("status").GetString());
        }

        Assert.Single(provider.ReadEvents("google-cal-1"), item => !item.Deleted);

        vault.FailRemove = true;
        using (var failed = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/connections/{connectionId}",
                   null,
                   idempotencyKey: "auth-loss-disconnect-fail"))
        {
            Assert.Equal(HttpStatusCode.BadGateway, failed.StatusCode);
            using var body = JsonDocument.Parse(await failed.Content.ReadAsStringAsync());
            Assert.Equal("calendar.vault.unavailable", body.RootElement.GetProperty("code").GetString());
        }

        Assert.Single(vault.References);
        vault.FailRemove = false;
        using (var disconnect = await SendAsync(
                   client,
                   HttpMethod.Delete,
                   $"/api/calendar/connections/{connectionId}",
                   null,
                   idempotencyKey: "auth-loss-disconnect"))
        {
            Assert.Equal(HttpStatusCode.OK, disconnect.StatusCode);
        }

        Assert.Empty(vault.References);
    }

    [Fact]
    public async Task Google_connections_use_runtime_managed_vault_without_process_memory_fallback()
    {
        using var data = new TempDirectory();
        var provider = new FakeGoogleCalendarProvider();
        var runtimeVault = new FakeCalendarVaultStore();
        string connectionId;
        string calendarId;
        using (var runtimeClient = new HttpClient(
                   new FakeCalendarVaultHandler(runtimeVault, "runtime-admin-token"),
                   disposeHandler: false))
        {
            await using var server = await StartAsync(
                data.Path,
                OptionsWithoutVault(provider, runtimeClient));
            using var client = server.CreateClient();
            calendarId = await CreateCalendarAsync(client, "Managed vault calendar", "cal-managed");
            var connected = await ConnectAndBindAsync(client, calendarId, "managed");
            connectionId = connected.ConnectionId;

            Assert.Single(runtimeVault.Entries);
            Assert.Contains(runtimeVault.Entries.Values, value => value.Contains("fake-access-token", StringComparison.Ordinal));
            Assert.Contains(runtimeVault.Requests, request => request.StartsWith("PUT ", StringComparison.Ordinal));
            using var db = new SqliteConnection($"Data Source={Path.Combine(data.Path, "calendar.db")}");
            db.Open();
            using var command = db.CreateCommand();
            command.CommandText = "SELECT secret_reference FROM platform_connections WHERE connection_id = $id";
            command.Parameters.AddWithValue("$id", connectionId);
            var reference = (string)(command.ExecuteScalar() ?? string.Empty);
            Assert.StartsWith("vault://calendar/", reference, StringComparison.Ordinal);
            Assert.DoesNotContain("fake-access-token", reference, StringComparison.Ordinal);
            Assert.DoesNotContain("fake-refresh-token", reference, StringComparison.Ordinal);
            db.Close();
            SqliteConnection.ClearAllPools();
            var databaseText = Encoding.UTF8.GetString(
                await File.ReadAllBytesAsync(Path.Combine(data.Path, "calendar.db")));
            Assert.DoesNotContain("fake-access-token", databaseText, StringComparison.Ordinal);
            Assert.DoesNotContain("fake-refresh-token", databaseText, StringComparison.Ordinal);
        }

        using (var runtimeClient = new HttpClient(
                   new FakeCalendarVaultHandler(runtimeVault, "runtime-admin-token"),
                   disposeHandler: false))
        {
            await using var server = await StartAsync(
                data.Path,
                OptionsWithoutVault(provider, runtimeClient));
            using var client = server.CreateClient();
            await CreateEventAsync(
                client,
                new
                {
                    calendarId,
                    title = "After restart",
                    startAt = FormatUtc(DateTimeOffset.UtcNow.Date.AddDays(3).AddHours(9)),
                    endAt = FormatUtc(DateTimeOffset.UtcNow.Date.AddDays(3).AddHours(10)),
                    timeZone = "UTC",
                },
                "restart-event");
            using var sync = await ManualSyncAsync(client, connectionId);
            Assert.Equal(HttpStatusCode.OK, sync.StatusCode);
            Assert.Contains(provider.ReadEvents("google-cal-1"), item => item.Draft.Title == "After restart");
            Assert.Contains(runtimeVault.Requests, request => request.StartsWith("POST ", StringComparison.Ordinal) && request.EndsWith("/secret/resolve", StringComparison.Ordinal));

            using var disconnect = await SendAsync(
                client,
                HttpMethod.Delete,
                $"/api/calendar/connections/{connectionId}",
                null,
                idempotencyKey: "managed-disconnect");
            Assert.Equal(HttpStatusCode.OK, disconnect.StatusCode);
            Assert.Empty(runtimeVault.Entries);
        }
    }

    [Fact]
    public async Task Runtime_calendar_secret_vault_round_trips_and_fails_closed()
    {
        var store = new FakeCalendarVaultStore();
        using var client = new HttpClient(
            new FakeCalendarVaultHandler(store, "runtime-admin-token"),
            disposeHandler: false);
        using var transport = new ProviderSettingsTransport(
            new Uri("http://127.0.0.1:1"),
            "runtime-admin-token",
            httpClient: client);
        var vault = new RuntimeCalendarSecretVault(transport);
        var secret = "{\"accessToken\":\"managed-host-token\",\"refreshToken\":\"managed-refresh\"}";

        var reference = await vault.StoreAsync("org-one", "conn-one", secret, CancellationToken.None);
        Assert.StartsWith("vault://calendar/org-one/conn-one", reference, StringComparison.Ordinal);
        Assert.Equal(secret, await vault.ResolveAsync(reference, CancellationToken.None));
        Assert.True(await vault.RemoveAsync(reference, CancellationToken.None));
        Assert.False(await vault.RemoveAsync(reference, CancellationToken.None));
        var missing = await Assert.ThrowsAsync<CalendarVaultException>(
            () => vault.ResolveAsync(reference, CancellationToken.None));
        Assert.DoesNotContain("managed-host-token", missing.Message, StringComparison.Ordinal);
        await Assert.ThrowsAsync<CalendarVaultException>(
            () => vault.ResolveAsync("not-a-vault-reference", CancellationToken.None));
        store.Unavailable = true;
        var unavailable = await Assert.ThrowsAsync<CalendarVaultException>(
            () => vault.StoreAsync("org-one", "conn-one", secret, CancellationToken.None));
        Assert.DoesNotContain("managed-host-token", unavailable.Message, StringComparison.Ordinal);
    }

    private static WebCommandOptions OptionsWithoutVault(
        FakeGoogleCalendarProvider provider,
        HttpClient runtimeClient) =>
        Options(provider, vault: null, twoWay: false) with
        {
            AdminBearerToken = "runtime-admin-token",
            RuntimeHttpClient = runtimeClient,
        };

    private static WebCommandOptions Options(
        FakeGoogleCalendarProvider provider,
        FakeCalendarSecretVault? vault,
        bool twoWay) =>
        new()
        {
            Host = "127.0.0.1",
            Port = 0,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = "no-ui",
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            GoogleCalendar = new CalendarGoogleOptions
            {
                Enabled = true,
                UseFakeProvider = true,
                ClientId = "test-client-id",
                ClientSecret = "test-client-secret",
                RedirectUri = "http://127.0.0.1:5180/api/calendar/connections/google/callback",
                OAuthVerificationOwner = "test-owner",
                LegalOwner = "test-legal",
                PublicHostingOwner = "test-hosting",
                TwoWayEnabled = twoWay,
                Provider = provider,
                Vault = vault,
            },
        };

    private static Task<WebServerHandle> StartAsync(
        string data,
        WebCommandOptions? configured = null)
    {
        var options = configured ?? new WebCommandOptions();
        return new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
            AdminBearerToken = options.AdminBearerToken,
            RuntimeHttpClient = options.RuntimeHttpClient,
            GoogleCalendar = options.GoogleCalendar,
        });
    }

    private static Task<string> ReadEventStatusAsync(string dataPath, string eventId)
    {
        using var db = new SqliteConnection($"Data Source={Path.Combine(dataPath, "calendar.db")}");
        db.Open();
        using var command = db.CreateCommand();
        command.CommandText = "SELECT status FROM platform_events WHERE event_id = $id";
        command.Parameters.AddWithValue("$id", eventId);
        return Task.FromResult((string)(command.ExecuteScalar() ?? string.Empty));
    }

    private static async Task<string> StartGoogleAsync(HttpClient client)
    {
        using var start = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/calendar/connections/google/start",
            new { },
            idempotencyKey: null);
        Assert.Equal(HttpStatusCode.OK, start.StatusCode);
        return await ReadStringAsync(start, "state");
    }

    private static async Task<(string ConnectionId, string BindingId)> ConnectAndBindAsync(
        HttpClient client,
        string calendarId,
        string keyPrefix)
    {
        var state = await StartGoogleAsync(client);
        string connectionId;
        using (var callback = await client.GetAsync(
                   $"/api/calendar/connections/google/callback?code=fake-code&state={Uri.EscapeDataString(state)}"))
        {
            Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
            using var body = JsonDocument.Parse(await callback.Content.ReadAsStringAsync());
            connectionId = body.RootElement.GetProperty("connection").GetProperty("connectionId").GetString()!;
        }

        using var bind = await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/calendar/connections/{connectionId}/bindings",
            new { calendarId },
            idempotencyKey: $"{keyPrefix}-bind");
        Assert.Equal(HttpStatusCode.Created, bind.StatusCode);
        var bindingId = await ReadStringAsync(bind, "bindingId");
        return (connectionId, bindingId);
    }

    private static async Task<HttpResponseMessage> ManualSyncAsync(
        HttpClient client,
        string connectionId) =>
        await SendAsync(
            client,
            HttpMethod.Post,
            $"/api/calendar/connections/{connectionId}/sync",
            null,
            idempotencyKey: null);

    private static async Task<string> CreateCalendarAsync(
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
        return await ReadStringAsync(response, "calendarId");
    }

    private static async Task<string> CreateEventAsync(
        HttpClient client,
        object body,
        string key)
    {
        var created = await CreateEventWithEtagAsync(client, body, key);
        return created.Id;
    }

    private static async Task<(string Id, string Etag)> CreateEventWithEtagAsync(
        HttpClient client,
        object body,
        string key)
    {
        using var response = await SendAsync(
            client,
            HttpMethod.Post,
            "/api/calendar/events",
            body,
            idempotencyKey: key);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        return (
            await ReadStringAsync(response, "eventId"),
            response.Headers.ETag?.Tag ?? string.Empty);
    }

    private static async Task<string> FeedEtagAsync(
        HttpClient client,
        string feedUrl,
        string fallback)
    {
        using var feed = await client.GetAsync(feedUrl);
        return feed.Headers.ETag?.Tag ?? fallback;
    }

    private static async Task<string> ConflictEtagAsync(
        HttpClient client,
        string conflictId)
    {
        using var conflicts = await client.GetAsync("/api/calendar/sync/conflicts");
        using var body = JsonDocument.Parse(await conflicts.Content.ReadAsStringAsync());
        var version = body.RootElement.GetProperty("conflicts").EnumerateArray()
            .Single(item => item.GetProperty("conflictId").GetString() == conflictId)
            .GetProperty("version").GetInt32();
        return $"\"{conflictId}-v{version}\"";
    }

    private static async Task<string> GetEtagAsync(HttpClient client, string path)
    {
        using var response = await client.GetAsync(path);
        return response.Headers.ETag?.Tag ?? string.Empty;
    }

    private static string SecretFromFeedUrl(string feedUrl)
    {
        var file = feedUrl[(feedUrl.LastIndexOf('/') + 1)..];
        var token = file[..^".ics".Length];
        return token[(token.IndexOf('.') + 1)..];
    }

    private static string FormatUtc(DateTimeOffset value) =>
        value.ToUniversalTime().ToString("yyyy-MM-ddTHH:mm:ssZ", CultureInfo.InvariantCulture);

    private static async Task<string> ReadStringAsync(
        HttpResponseMessage response,
        string property)
    {
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        return body.RootElement.GetProperty(property).GetString()!;
    }

    private static async Task<HttpResponseMessage> SendAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string? idempotencyKey,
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

    private sealed class FakeCalendarVaultStore
    {
        public ConcurrentDictionary<string, string> Entries { get; } =
            new(StringComparer.Ordinal);

        public ConcurrentQueue<string> Requests { get; } = new();

        public volatile bool Unavailable;
    }

    private sealed class FakeCalendarVaultHandler : HttpMessageHandler
    {
        private const string Prefix = "/v1/admin/calendar/connections/";
        private readonly FakeCalendarVaultStore _store;
        private readonly string _bearerToken;

        public FakeCalendarVaultHandler(FakeCalendarVaultStore store, string bearerToken)
        {
            _store = store;
            _bearerToken = bearerToken;
        }

        protected override async Task<HttpResponseMessage> SendAsync(
            HttpRequestMessage request,
            CancellationToken cancellationToken)
        {
            if (request.Headers.Authorization?.Scheme != "Bearer"
                || request.Headers.Authorization?.Parameter != _bearerToken)
            {
                return Json(HttpStatusCode.Forbidden, new
                {
                    error = new { code = "forbidden", message = "Admin scope required" },
                });
            }

            if (_store.Unavailable)
            {
                return Json(HttpStatusCode.ServiceUnavailable, new
                {
                    error = new
                    {
                        code = "calendar_secret_unavailable",
                        message = "The credential vault is not available",
                    },
                });
            }

            var path = request.RequestUri?.AbsolutePath ?? string.Empty;
            if (!path.StartsWith(Prefix, StringComparison.Ordinal))
            {
                return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
            }

            var parts = path[Prefix.Length..].Split('/', StringSplitOptions.RemoveEmptyEntries);
            if (parts.Length is not (3 or 4)
                || parts[2] != "secret"
                || (parts.Length == 4 && parts[3] != "resolve"))
            {
                return Json(HttpStatusCode.NotFound, new { error = new { message = "not found" } });
            }

            var key = $"{parts[0]}/{parts[1]}";
            var resolve = parts.Length == 4;
            _store.Requests.Enqueue(
                $"{request.Method.Method} {key}/secret{(resolve ? "/resolve" : string.Empty)}");
            if (resolve)
            {
                if (request.Method != HttpMethod.Post)
                {
                    return Json(HttpStatusCode.MethodNotAllowed, new { error = new { message = "method" } });
                }

                if (!_store.Entries.TryGetValue(key, out var value))
                {
                    return Json(HttpStatusCode.NotFound, new
                    {
                        error = new
                        {
                            code = "connection_secret_missing",
                            message = "missing",
                        },
                    });
                }

                return Json(HttpStatusCode.OK, new { secret = value });
            }

            if (request.Method != HttpMethod.Put || request.Content is null)
            {
                return Json(HttpStatusCode.MethodNotAllowed, new { error = new { message = "method" } });
            }

            using var document = JsonDocument.Parse(
                await request.Content.ReadAsStringAsync(cancellationToken));
            if (!document.RootElement.TryGetProperty("secret", out var secretElement))
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { error = new { message = "body" } });
            }

            var removed = false;
            if (secretElement.ValueKind == JsonValueKind.Null)
            {
                removed = _store.Entries.TryRemove(key, out _);
            }
            else if (secretElement.ValueKind == JsonValueKind.String)
            {
                _store.Entries[key] = secretElement.GetString()!;
            }
            else
            {
                return Json(HttpStatusCode.UnprocessableEntity, new { error = new { message = "body" } });
            }

            return Json(HttpStatusCode.OK, new
            {
                secret_set = _store.Entries.ContainsKey(key),
                removed,
                restart_required = false,
                warning = (string?)null,
            });
        }

        private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
            new(status)
            {
                Content = new StringContent(
                    JsonSerializer.Serialize(body),
                    Encoding.UTF8,
                    "application/json"),
            };
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-calendar-interop-" + Guid.NewGuid().ToString("N"));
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
