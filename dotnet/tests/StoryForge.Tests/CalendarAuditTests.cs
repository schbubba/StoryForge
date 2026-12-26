using System.Text.Json;
using Microsoft.AspNetCore.Http;
using Microsoft.Data.Sqlite;
using Microsoft.Extensions.DependencyInjection;
using StoryForge.App.Audit;
using StoryForge.App.Security;
using StoryForge.App.Web.Calendar;
using StoryForge.Calendar.Audit;
using StoryForge.Core.Users;

namespace StoryForge.Tests;

/// <summary>
/// Calendar audit contract, closed-category compatibility, safe metadata
/// validation and mandatory fail-closed recorder behavior.
/// </summary>
public sealed class CalendarAuditTests
{
    private const string SentinelSecret = "sk_live_super_secret_value";
    private const string SentinelPrompt = "summarize the confidential customer record";
    private const string SentinelPath = @"C:\Users\owner\Documents\calendar.ics";
    private const string SentinelOAuth = "ya29.a0AfH6SMB_oauth_access_value";
    private const string SentinelFeedUrl = "https://calendar.example.test/feeds/secret-token.ics";

    [Fact]
    public void Audit_contract_adds_calendar_category_and_keeps_existing_categories()
    {
        Assert.Contains("calendar", AuditContract.Categories);
        Assert.Contains(CalendarAuditContract.Category, AuditContract.Categories);
        Assert.Contains("operations", AuditContract.Categories);
        Assert.Contains("reporting", AuditContract.Categories);
        foreach (var existing in new[]
                 {
                     "authentication",
                     "authorization",
                     "data_access",
                     "projects",
                     "workflows",
                     "agents",
                     "credentials",
                     "deployment",
                     "administration",
                     "system",
                 })
        {
            Assert.Contains(existing, AuditContract.Categories);
        }

        Assert.Equal(
            [
                "calendar.event.created",
                "calendar.event.updated",
                "calendar.event.cancelled",
                "calendar.feed.created",
                "calendar.feed.changed",
                "calendar.feed.rotated",
                "calendar.feed.revoked",
                "calendar.connection.connected",
                "calendar.connection.changed",
                "calendar.connection.disconnected",
                "calendar.sync.conflict_detected",
                "calendar.sync.conflict_resolved",
                "calendar.sync.disabled",
            ],
            CalendarAuditEvents.All);
        Assert.Equal("calendar", CalendarAuditEvents.Category);
        Assert.Equal(
            CalendarAuditEvents.All,
            CalendarAuditEvents.OrderedDefinitions.Select(
                definition => definition.EventType));
        Assert.Equal(
            CalendarAuditEvents.All.OrderBy(name => name, StringComparer.Ordinal),
            CalendarAuditEvents.Definitions.Keys.OrderBy(name => name, StringComparer.Ordinal));
    }

    [Fact]
    public void Approved_events_validate_and_only_carry_safe_metadata()
    {
        foreach (var eventType in CalendarAuditEvents.All)
        {
            var auditEvent = SampleEvent(eventType);
            var metadata = CalendarAuditContract.Validate(auditEvent);
            Assert.Equal(
                "org_a",
                metadata.GetProperty("organizationId").GetString());
            var expectedKeys = auditEvent.Metadata.Keys
                .Append("organizationId")
                .OrderBy(key => key, StringComparer.Ordinal);
            var actualKeys = metadata.EnumerateObject()
                .Select(property => property.Name)
                .OrderBy(key => key, StringComparer.Ordinal);
            Assert.Equal(expectedKeys, actualKeys);
            var json = metadata.GetRawText();
            Assert.DoesNotContain(SentinelSecret, json, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelPrompt, json, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelPath, json, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelFeedUrl, json, StringComparison.Ordinal);
            Assert.DoesNotContain(SentinelOAuth, json, StringComparison.Ordinal);
            Assert.DoesNotContain("description", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("location", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("meetingUrl", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("attendees", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("feedUrl", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("prompt", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("secret", json, StringComparison.OrdinalIgnoreCase);
            Assert.DoesNotContain("oauth", json, StringComparison.OrdinalIgnoreCase);
        }
    }

    [Fact]
    public void Contract_rejects_unknown_events_missing_keys_and_unsafe_metadata()
    {
        var created = SampleEvent(CalendarAuditEvents.EventCreated);
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(created with
            {
                EventType = "calendar.event.deleted",
            }));
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(created with
            {
                TargetId = string.Empty,
            }));
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(created with
            {
                Metadata = null!,
            }));

        var missing = new Dictionary<string, object?>(created.Metadata);
        missing.Remove("calendarId");
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(created with { Metadata = missing }));

        foreach (var sentinelKey in new[] { SentinelSecret, SentinelPrompt, SentinelOAuth })
        {
            var unknownKey = Assert.Throws<CalendarAuditValidationException>(
                () => CalendarAuditContract.Validate(
                    WithMetadata(created, sentinelKey, "1")));
            Assert.DoesNotContain(sentinelKey, unknownKey.Message, StringComparison.Ordinal);
            foreach (var sentinel in new[]
                     {
                         SentinelSecret,
                         SentinelPrompt,
                         SentinelPath,
                         SentinelOAuth,
                         SentinelFeedUrl,
                     })
            {
                Assert.DoesNotContain(sentinel, unknownKey.Message, StringComparison.Ordinal);
            }
        }

        foreach (var (key, value) in new (string, object?)[]
                 {
                     ("title", SentinelPrompt),
                     ("description", SentinelPrompt),
                     ("location", SentinelPrompt),
                     ("meetingUrl", SentinelFeedUrl),
                     ("attendees", new[] { SentinelSecret }),
                     ("attendeeEmails", new[] { "person@example.test" }),
                     ("prompt", SentinelPrompt),
                     ("accountLabel", "person@example.test"),
                     ("feedUrl", SentinelFeedUrl),
                     ("feedToken", SentinelSecret),
                     ("token", SentinelSecret),
                     ("oauthToken", SentinelOAuth),
                     ("authorizationCode", SentinelSecret),
                     ("ics", "BEGIN:VCALENDAR"),
                     ("filePath", SentinelPath),
                     ("secret", SentinelSecret),
                     ("freeText", SentinelPrompt),
                     ("notes", SentinelPrompt),
                     ("organizationId", "org_a"),
                 })
        {
            var exception = Assert.Throws<CalendarAuditValidationException>(
                () => CalendarAuditContract.Validate(WithMetadata(created, key, value)));
            foreach (var sentinel in new[]
                     {
                         SentinelSecret,
                         SentinelPrompt,
                         SentinelPath,
                         SentinelOAuth,
                         SentinelFeedUrl,
                     })
            {
                Assert.DoesNotContain(sentinel, exception.Message, StringComparison.Ordinal);
            }
        }
    }

    [Fact]
    public void Contract_rejects_unsafe_values_and_invalid_event_shapes()
    {
        var created = SampleEvent(CalendarAuditEvents.EventCreated);
        foreach (var (key, value) in new (string, object?)[]
                 {
                     ("eventId", SentinelPrompt),
                     ("eventId", SentinelSecret),
                     ("eventId", SentinelOAuth),
                     ("eventId", SentinelPath),
                     ("eventId", "line\nbreak"),
                     ("calendarId", SentinelFeedUrl),
                     ("scope", "shared"),
                     ("visibility", "hidden"),
                     ("version", 0),
                     ("version", "2"),
                     ("hasRecurrence", "true"),
                     ("hasParticipants", 1),
                     ("changeType", SentinelPrompt),
                     ("changeType", "series_and_more"),
                     ("reasonCode", SentinelPrompt),
                     ("reasonCode", "somethingelse"),
                 })
        {
            var exception = Assert.Throws<CalendarAuditValidationException>(
                () => CalendarAuditContract.Validate(WithMetadata(created, key, value)));
            foreach (var sentinel in new[]
                     {
                         SentinelSecret,
                         SentinelPrompt,
                         SentinelPath,
                         SentinelOAuth,
                         SentinelFeedUrl,
                     })
            {
                Assert.DoesNotContain(sentinel, exception.Message, StringComparison.Ordinal);
            }
        }

        var updated = SampleEvent(CalendarAuditEvents.EventUpdated);
        foreach (var value in new object?[]
                 {
                     Array.Empty<string>(),
                     "title",
                     new[] { "arbitrary" },
                     new[] { SentinelPrompt },
                     new[] { SentinelSecret },
                     new object[] { 1 },
                 })
        {
            Assert.Throws<CalendarAuditValidationException>(
                () => CalendarAuditContract.Validate(
                    WithMetadata(updated, "changedFields", value)));
        }

        var connected = SampleEvent(CalendarAuditEvents.ConnectionConnected);
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(WithMetadata(connected, "provider", "apple")));
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(WithMetadata(connected, "ownerType", "team")));
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(WithMetadata(connected, "scopeCount", -1)));

        var changed = SampleEvent(CalendarAuditEvents.ConnectionChanged);
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(WithMetadata(changed, "status", "broken")));

        var resolved = SampleEvent(CalendarAuditEvents.SyncConflictResolved);
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(WithMetadata(resolved, "resolution", "merge")));
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(
                WithMetadata(resolved, "fieldsResolved", Array.Empty<string>())));
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(
                WithMetadata(resolved, "fieldsResolved", new[] { "arbitrary" })));
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(
                WithMetadata(resolved, "fieldsResolved", new[] { SentinelPrompt })));
    }

    [Fact]
    public void Event_created_contract_rejects_participants_on_personal_calendars()
    {
        var created = SampleEvent(CalendarAuditEvents.EventCreated);
        var personal = new Dictionary<string, object?>(created.Metadata)
        {
            ["scope"] = "personal",
            ["hasParticipants"] = true,
        };
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.Validate(created with { Metadata = personal }));
        personal["hasParticipants"] = false;
        var metadata = CalendarAuditContract.Validate(created with { Metadata = personal });
        Assert.Equal("personal", metadata.GetProperty("scope").GetString());
        Assert.False(metadata.GetProperty("hasParticipants").GetBoolean());
    }

    [Fact]
    public void Conflict_resolution_audit_requires_a_human_actor()
    {
        var resolved = SampleEvent(CalendarAuditEvents.SyncConflictResolved);
        var metadata = CalendarAuditContract.Validate(resolved);

        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.ValidateActor(resolved, "service", null, metadata));
        Assert.Throws<CalendarAuditValidationException>(
            () => CalendarAuditContract.ValidateActor(resolved, "human", null, metadata));
        CalendarAuditContract.ValidateActor(resolved, "human", "user_1", metadata);

        var created = SampleEvent(CalendarAuditEvents.EventCreated);
        var createdMetadata = CalendarAuditContract.Validate(created);
        CalendarAuditContract.ValidateActor(created, "service", null, createdMetadata);
    }

    [Fact]
    public void Validated_calendar_event_records_with_calendar_category_and_safe_output()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var auditEvent = SampleEvent(CalendarAuditEvents.EventCreated);
        var metadata = CalendarAuditContract.Validate(auditEvent);
        var record = store.Append(
            new AuditEventSubmission(
                AuditContract.SchemaVersion,
                null,
                auditEvent.EventType,
                CalendarAuditContract.Category,
                DateTimeOffset.UtcNow,
                "success",
                "info",
                new AuditActorRef("human", null, "owner"),
                null,
                new AuditTargetRef(auditEvent.TargetType, auditEvent.TargetId),
                auditEvent.Action,
                null,
                metadata,
                new AuditSourceRef(AuditService.HostProducer)),
            AuditService.HostProducer,
            out var duplicate);

        Assert.False(duplicate);
        Assert.Equal("calendar", record.Category);
        var query = store.Query(new AuditQuery(Category: "calendar", Limit: 10));
        var item = Assert.Single(query.Items);
        Assert.Equal(CalendarAuditEvents.EventCreated, item.EventType);
        Assert.Equal("org_a", item.Metadata.GetProperty("organizationId").GetString());
        Assert.Equal("cevt_1", item.Metadata.GetProperty("eventId").GetString());
        Assert.Equal("private", item.Metadata.GetProperty("visibility").GetString());
        var raw = item.Metadata.GetRawText();
        foreach (var sentinel in new[]
                 {
                     SentinelSecret,
                     SentinelPrompt,
                     SentinelPath,
                     SentinelOAuth,
                     SentinelFeedUrl,
                 })
        {
            Assert.DoesNotContain(sentinel, raw, StringComparison.OrdinalIgnoreCase);
        }

        Assert.True(store.VerifyIntegrity().Valid);
    }

    [Fact]
    public void Mandatory_calendar_event_records_category_safe_metadata_and_preserves_chain()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var trail = new AuditTrail(new AuditService(store), data.Path);
        trail.Record(new AuditEventSubmission(
            AuditContract.SchemaVersion,
            null,
            "project.created",
            "projects",
            DateTimeOffset.UtcNow,
            "success",
            "info",
            new AuditActorRef("human", null, "owner"),
            null,
            new AuditTargetRef("project", "proj_1"),
            "create",
            null,
            null,
            new AuditSourceRef(AuditService.HostProducer)));

        var recorder = new CalendarAuditRecorder(trail);
        Assert.Null(recorder.Preflight());
        var context = HumanContext("Owner", UserIds.LocalOwner, "req-calendar-1");
        context.Request.Headers["X-Correlation-Id"] = "corr-calendar-1";
        recorder.RecordMandatory(
            context,
            SampleEvent(CalendarAuditEvents.EventCreated));

        var query = store.Query(new AuditQuery(Category: "calendar", Limit: 10));
        var item = Assert.Single(query.Items);
        Assert.Equal("calendar", item.Category);
        Assert.Equal(CalendarAuditEvents.EventCreated, item.EventType);
        Assert.Equal("human", item.Actor.Type);
        Assert.Equal("req-calendar-1", item.Source.RequestId);
        Assert.Equal("corr-calendar-1", item.Source.CorrelationId);
        Assert.Equal("cevt_1", item.Target?.Id);
        Assert.Equal("org_a", item.Metadata.GetProperty("organizationId").GetString());
        Assert.Equal("cevt_1", item.Metadata.GetProperty("eventId").GetString());
        Assert.Equal("organization", item.Metadata.GetProperty("scope").GetString());
        Assert.Equal(2L, item.Metadata.GetProperty("version").GetInt64());

        var resolvedContext = HumanContext("User One", "user_1", "req-calendar-2");
        recorder.RecordMandatory(
            resolvedContext,
            SampleEvent(CalendarAuditEvents.SyncConflictResolved));
        var resolved = store.Query(new AuditQuery(
            EventType: CalendarAuditEvents.SyncConflictResolved,
            Limit: 10));
        var resolvedItem = Assert.Single(resolved.Items);
        Assert.Equal("local", resolvedItem.Metadata.GetProperty("resolution").GetString());
        Assert.Equal(
            ["title"],
            resolvedItem.Metadata.GetProperty("fieldsResolved")
                .EnumerateArray()
                .Select(value => value.GetString()));

        Assert.Equal(3, store.Query(new AuditQuery(Limit: 10)).Count);
        var integrity = store.VerifyIntegrity();
        Assert.True(integrity.Valid, integrity.Failure);
        Assert.False(File.Exists(Path.Combine(data.Path, "audit-outbox.ndjson")));
    }

    [Fact]
    public void Background_worker_records_sync_events_and_conflict_resolution_stays_human_only()
    {
        using var data = new TempDirectory();
        var store = new AuditStore(Path.Combine(data.Path, "audit.db"));
        var trail = new AuditTrail(new AuditService(store), data.Path);
        var recorder = new CalendarAuditRecorder(trail);

        recorder.RecordMandatoryBackground(
            SampleEvent(CalendarAuditEvents.SyncConflictDetected),
            "svc_calendar_worker",
            "sync-run-1");
        recorder.RecordMandatoryBackground(
            SampleEvent(CalendarAuditEvents.SyncDisabled),
            "svc_calendar_worker",
            "sync-run-2");

        var detected = store.Query(new AuditQuery(
            EventType: CalendarAuditEvents.SyncConflictDetected,
            Limit: 10));
        var detectedItem = Assert.Single(detected.Items);
        Assert.Equal("service", detectedItem.Actor.Type);
        Assert.Equal("svc_calendar_worker", detectedItem.Actor.Id);
        Assert.Equal("calendar", detectedItem.Category);
        Assert.Equal("cconf_1", detectedItem.Metadata.GetProperty("conflictId").GetString());
        Assert.Equal("sync-run-1", detectedItem.Source.RequestId);
        Assert.False(detectedItem.Metadata.TryGetProperty("fieldSnapshot", out _));

        Assert.Throws<CalendarAuditValidationException>(() =>
            recorder.RecordMandatoryBackground(
                SampleEvent(CalendarAuditEvents.SyncConflictResolved),
                "svc_calendar_worker",
                "sync-run-3"));
        Assert.Empty(store.Query(new AuditQuery(
            EventType: CalendarAuditEvents.SyncConflictResolved,
            Limit: 10)).Items);

        Assert.Equal(2, store.Query(new AuditQuery(Limit: 10)).Count);
        var integrity = store.VerifyIntegrity();
        Assert.True(integrity.Valid, integrity.Failure);
    }

    [Fact]
    public void Mandatory_calendar_audit_fails_closed_when_no_audit_is_configured()
    {
        var recorder = new CalendarAuditRecorder(null);
        var preflight = recorder.Preflight();
        Assert.NotNull(preflight);
        var response = ExecuteAsync(preflight!);
        Assert.Equal(StatusCodes.Status503ServiceUnavailable, response.Status);

        var rolledBack = false;
        Assert.Throws<AuditUnavailableException>(() => recorder.RecordMandatory(
            HumanContext("Owner", UserIds.LocalOwner, "req-unavailable"),
            SampleEvent(CalendarAuditEvents.EventCreated),
            () => rolledBack = true));
        Assert.True(rolledBack);
    }

    [Fact]
    public void Mandatory_calendar_audit_rolls_back_when_store_and_outbox_both_fail()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "audit.db");
        var trail = new AuditTrail(new AuditService(new AuditStore(database)), data.Path);
        var recorder = new CalendarAuditRecorder(trail);
        Directory.CreateDirectory(Path.Combine(data.Path, "audit-outbox.ndjson"));
        File.Move(database, database + ".bak");
        Directory.CreateDirectory(database);

        var rolledBack = false;
        Assert.Throws<AuditUnavailableException>(() => recorder.RecordMandatory(
            HumanContext("Owner", UserIds.LocalOwner, "req-fail-closed"),
            SampleEvent(CalendarAuditEvents.EventCreated),
            () => rolledBack = true));
        Assert.True(rolledBack);
    }

    [Fact]
    public void Mandatory_calendar_audit_spools_durably_when_the_store_fails_after_preflight()
    {
        using var data = new TempDirectory();
        var database = Path.Combine(data.Path, "audit.db");
        var trail = new AuditTrail(new AuditService(new AuditStore(database)), data.Path);
        var recorder = new CalendarAuditRecorder(trail);
        Assert.Null(recorder.Preflight());
        File.Move(database, database + ".bak");
        Directory.CreateDirectory(database);

        var rolledBack = false;
        recorder.RecordMandatory(
            HumanContext("Owner", UserIds.LocalOwner, "req-spool"),
            SampleEvent(CalendarAuditEvents.EventCreated),
            () => rolledBack = true);

        Assert.False(rolledBack);
        var outbox = Path.Combine(data.Path, "audit-outbox.ndjson");
        Assert.True(File.Exists(outbox));
        var line = Assert.Single(File.ReadAllLines(outbox));
        using var document = JsonDocument.Parse(line);
        Assert.Equal(
            CalendarAuditEvents.EventCreated,
            document.RootElement.GetProperty("eventType").GetString());
        Assert.Equal("calendar", document.RootElement.GetProperty("category").GetString());
    }

    private static CalendarAuditEvent WithMetadata(
        CalendarAuditEvent auditEvent,
        string key,
        object? value)
    {
        var metadata = new Dictionary<string, object?>(auditEvent.Metadata)
        {
            [key] = value,
        };
        return auditEvent with { Metadata = metadata };
    }

    private static CalendarAuditEvent SampleEvent(string eventType) =>
        eventType switch
        {
            CalendarAuditEvents.EventCreated => new(
                eventType,
                "org_a",
                "create",
                "calendar_event",
                "cevt_1",
                new Dictionary<string, object?>
                {
                    ["eventId"] = "cevt_1",
                    ["calendarId"] = "cal_1",
                    ["scope"] = "organization",
                    ["version"] = 2,
                    ["hasRecurrence"] = true,
                    ["visibility"] = "private",
                    ["hasParticipants"] = true,
                    ["hasReminders"] = false,
                }),
            CalendarAuditEvents.EventUpdated => new(
                eventType,
                "org_a",
                "update",
                "calendar_event",
                "cevt_1",
                new Dictionary<string, object?>
                {
                    ["eventId"] = "cevt_1",
                    ["calendarId"] = "cal_1",
                    ["changeType"] = "series",
                    ["changedFields"] = new[] { "title", "startAt" },
                    ["version"] = 2,
                    ["occurrenceId"] = "2026-02-10T15:00:00Z",
                }),
            CalendarAuditEvents.EventCancelled => new(
                eventType,
                "org_a",
                "cancel",
                "calendar_event",
                "cevt_1",
                new Dictionary<string, object?>
                {
                    ["eventId"] = "cevt_1",
                    ["calendarId"] = "cal_1",
                    ["version"] = 3,
                    ["occurrenceId"] = "2026-02-10T15:00:00Z",
                    ["reasonCode"] = "user_requested",
                }),
            CalendarAuditEvents.FeedCreated => new(
                eventType,
                "org_a",
                "create",
                "calendar_feed",
                "cfd_1",
                new Dictionary<string, object?>
                {
                    ["feedId"] = "cfd_1",
                    ["calendarId"] = "cal_1",
                    ["scope"] = "organization",
                    ["publisherUserId"] = "user_1",
                    ["fieldSelectionCount"] = 2,
                }),
            CalendarAuditEvents.FeedChanged => new(
                eventType,
                "org_a",
                "update",
                "calendar_feed",
                "cfd_1",
                new Dictionary<string, object?>
                {
                    ["feedId"] = "cfd_1",
                    ["changedFields"] = new[] { "fields" },
                    ["version"] = 2,
                    ["rotated"] = true,
                }),
            CalendarAuditEvents.FeedRotated => new(
                eventType,
                "org_a",
                "rotate",
                "calendar_feed",
                "cfd_1",
                new Dictionary<string, object?>
                {
                    ["feedId"] = "cfd_1",
                    ["calendarId"] = "cal_1",
                    ["tokenVersion"] = 2,
                }),
            CalendarAuditEvents.FeedRevoked => new(
                eventType,
                "org_a",
                "revoke",
                "calendar_feed",
                "cfd_1",
                new Dictionary<string, object?>
                {
                    ["feedId"] = "cfd_1",
                    ["reasonCode"] = "permission_lost",
                }),
            CalendarAuditEvents.ConnectionConnected => new(
                eventType,
                "org_a",
                "connect",
                "calendar_connection",
                "cconn_1",
                new Dictionary<string, object?>
                {
                    ["connectionId"] = "cconn_1",
                    ["provider"] = "google",
                    ["ownerType"] = "user",
                    ["scopeCount"] = 1,
                }),
            CalendarAuditEvents.ConnectionChanged => new(
                eventType,
                "org_a",
                "update",
                "calendar_connection",
                "cconn_1",
                new Dictionary<string, object?>
                {
                    ["connectionId"] = "cconn_1",
                    ["changedFields"] = new[] { "grant" },
                    ["status"] = "disabled",
                    ["version"] = 2,
                    ["bindingId"] = "cbind_1",
                    ["calendarId"] = "cal_1",
                }),
            CalendarAuditEvents.ConnectionDisconnected => new(
                eventType,
                "org_a",
                "disconnect",
                "calendar_connection",
                "cconn_1",
                new Dictionary<string, object?>
                {
                    ["connectionId"] = "cconn_1",
                    ["provider"] = "google",
                    ["remoteRevokeAttempted"] = false,
                    ["reasonCode"] = "user_requested",
                }),
            CalendarAuditEvents.SyncConflictDetected => new(
                eventType,
                "org_a",
                "detect",
                "calendar_sync_conflict",
                "cconf_1",
                new Dictionary<string, object?>
                {
                    ["conflictId"] = "cconf_1",
                    ["connectionId"] = "cconn_1",
                    ["bindingId"] = "cbind_1",
                    ["eventId"] = "cevt_1",
                    ["fieldCount"] = 2,
                    ["localVersion"] = 3,
                }),
            CalendarAuditEvents.SyncConflictResolved => new(
                eventType,
                "org_a",
                "resolve",
                "calendar_sync_conflict",
                "cconf_1",
                new Dictionary<string, object?>
                {
                    ["conflictId"] = "cconf_1",
                    ["eventId"] = "cevt_1",
                    ["resolution"] = "local",
                    ["fieldsResolved"] = new[] { "title" },
                }),
            CalendarAuditEvents.SyncDisabled => new(
                eventType,
                "org_a",
                "disable",
                "calendar_sync_binding",
                "cbind_1",
                new Dictionary<string, object?>
                {
                    ["connectionId"] = "cconn_1",
                    ["bindingId"] = "cbind_1",
                    ["reasonCode"] = "permission_lost",
                    ["eventId"] = "cevt_1",
                }),
            _ => throw new InvalidOperationException(
                $"No sample event for '{eventType}'."),
        };

    private static DefaultHttpContext HumanContext(
        string displayName,
        string userId,
        string requestId)
    {
        var context = new DefaultHttpContext();
        context.Request.Method = "POST";
        context.Request.Path = "/api/calendar/events";
        context.Request.Headers["X-Request-Id"] = requestId;
        context.Items["storivara.identity"] = new AuthIdentity(
            displayName,
            SecurityService.AllScopes,
            "user",
            null,
            null,
            userId,
            displayName);
        return context;
    }

    private static (int Status, string ContentType, string Body) ExecuteAsync(IResult result)
    {
        using var services = new ServiceCollection()
            .AddLogging()
            .AddOptions()
            .BuildServiceProvider();
        var context = new DefaultHttpContext
        {
            RequestServices = services,
        };
        context.Request.Headers["X-Request-Id"] = "trace-unavailable";
        context.Response.Body = new MemoryStream();
        result.ExecuteAsync(context).GetAwaiter().GetResult();
        context.Response.Body.Position = 0;
        using var reader = new StreamReader(context.Response.Body);
        return (
            context.Response.StatusCode,
            context.Response.ContentType ?? string.Empty,
            reader.ReadToEnd());
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-calendar-audit-" + Guid.NewGuid().ToString("N"));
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
