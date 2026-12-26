using System.Globalization;
using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web;
using StoryForge.App.Web.Calendar;
using StoryForge.Core.Organizations;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// Network-mode host tests for GET /api/calendar/entries: unified envelope,
/// role action vocabulary, private busy projection, validation, pagination,
/// timezone resolution, cross-organization 404s, read-only behavior and
/// owning API permission/version enforcement.
/// </summary>
public sealed class CalendarEntriesApiTests
{
    private const string From = "2027-03-08T00:00:00Z";
    private const string To = "2027-03-15T00:00:00Z";
    private const string AsOf = "2027-03-10T09:00:00Z";

    [Fact]
    public void OpenApi_documents_unified_calendar_entries_route_and_closed_action_schema()
    {
        using var document = JsonDocument.Parse(
            File.ReadAllText(RepositoryPath("openapi.app.json")));
        var path = document.RootElement.GetProperty("paths")
            .GetProperty("/api/calendar/entries")
            .GetProperty("get");
        Assert.Equal("listPlatformCalendarEntries", path.GetProperty("operationId").GetString());
        Assert.Equal(
            "#/components/schemas/PlatformCalendarEntriesResponse",
            path.GetProperty("responses").GetProperty("200").GetProperty("content")
                .GetProperty("application/json").GetProperty("schema")
                .GetProperty("$ref").GetString());
        var schemas = document.RootElement.GetProperty("components").GetProperty("schemas");
        var actions = schemas.GetProperty("PlatformCalendarEntryAction").GetProperty("enum")
            .EnumerateArray().Select(item => item.GetString()!).ToArray();
        Assert.Equal(CalendarEntryActions.Vocabulary, actions);
        var entry = schemas.GetProperty("PlatformCalendarEntry");
        Assert.Equal(
            "#/components/schemas/PlatformCalendarEntryAction",
            entry.GetProperty("properties").GetProperty("allowedActions")
                .GetProperty("items").GetProperty("$ref").GetString());
        Assert.Equal(
            6,
            schemas.GetProperty("PlatformCalendarSourceStatus").GetProperty("properties")
                .GetProperty("source").GetProperty("enum").GetArrayLength());
    }

    [Fact]
    public async Task Owner_query_returns_all_sources_with_safe_envelope_deep_links_and_closed_actions()
    {
        await using var fixture = await ApiFixture.StartAsync();
        var seed = fixture.Seed;
        using var response = await fixture.Owner.GetAsync(EntriesUrl(""));
        var raw = await response.Content.ReadAsStringAsync();
        Assert.True(response.StatusCode == HttpStatusCode.OK, raw);
        using var document = JsonDocument.Parse(raw);
        var root = document.RootElement;
        Assert.Equal("UTC", root.GetProperty("displayTimeZone").GetString());
        Assert.Equal(
            DateTimeOffset.Parse(From, CultureInfo.InvariantCulture),
            root.GetProperty("range").GetProperty("from").GetDateTimeOffset());
        Assert.Equal(
            DateTimeOffset.Parse(To, CultureInfo.InvariantCulture),
            root.GetProperty("range").GetProperty("to").GetDateTimeOffset());
        Assert.True(root.TryGetProperty("generatedAt", out _));
        Assert.False(root.TryGetProperty("nextCursor", out var nextCursor)
            && nextCursor.ValueKind == JsonValueKind.String);
        Assert.False(root.GetProperty("truncated").GetBoolean());

        var statuses = root.GetProperty("sourceStatus").EnumerateArray().ToArray();
        Assert.Equal(
            [
                "native_event",
                "commitment",
                "work_item",
                "decision",
                "reservation",
                "automation_trigger",
            ],
            statuses.Select(item => item.GetProperty("source").GetString()!).ToArray());
        Assert.All(statuses, item => Assert.Equal("ok", item.GetProperty("status").GetString()));
        Assert.Equal(
            [2, 1, 3, 1, 2, 1],
            statuses.Select(item => item.GetProperty("count").GetInt32()).ToArray());

        var entries = root.GetProperty("entries").EnumerateArray().ToArray();
        Assert.Equal(10, entries.Length);
        var vocabulary = CalendarEntryActions.Vocabulary.ToHashSet(StringComparer.Ordinal);
        DateTimeOffset? previousStart = null;
        foreach (var entry in entries)
        {
            Assert.StartsWith("cal_", entry.GetProperty("entryId").GetString());
            var type = entry.GetProperty("entryType").GetString()!;
            Assert.Equal(type, entry.GetProperty("source").GetProperty("sourceType").GetString());
            Assert.False(string.IsNullOrWhiteSpace(entry.GetProperty("title").GetString()));
            var actions = Actions(entry);
            Assert.NotEmpty(actions);
            Assert.All(actions, action => Assert.Contains(action, vocabulary));
            if (entry.GetProperty("visibility").GetString() != "busy")
            {
                var deepLink = entry.GetProperty("deepLink").GetString()!;
                Assert.StartsWith("/", deepLink);
                Assert.DoesNotContain("://", deepLink);
            }

            AssertNoSensitiveProperties(entry);
            if (entry.TryGetProperty("startAt", out var start))
            {
                var instant = start.GetDateTimeOffset();
                if (previousStart is not null)
                {
                    Assert.True(instant >= previousStart.Value, "Entries must sort by start instant.");
                }

                previousStart = instant;
            }
        }

        var teamEvent = SingleEntry(root, CalendarEntryTypes.NativeEvent, title: "Team planning");
        Assert.True(teamEvent.GetProperty("editableInCalendar").GetBoolean());
        Assert.Equal(
            [CalendarEntryActions.Open, CalendarEntryActions.EditInCalendar],
            Actions(teamEvent));
        Assert.Equal(
            fixture.TeamEventId,
            teamEvent.GetProperty("source").GetProperty("sourceId").GetString());
        Assert.Equal(
            $"/calendar?event={fixture.TeamEventId}",
            teamEvent.GetProperty("deepLink").GetString());
        var busy = SingleEntry(root, CalendarEntryTypes.NativeEvent, title: "Busy");
        Assert.Equal("busy", busy.GetProperty("visibility").GetString());
        Assert.False(busy.GetProperty("editableInCalendar").GetBoolean());
        Assert.False(busy.TryGetProperty("deepLink", out _));
        Assert.Equal([CalendarEntryActions.Open], Actions(busy));

        var workOpen = SingleEntry(root, CalendarEntryTypes.WorkItem, title: "Review intake");
        Assert.Equal(
            [
                CalendarEntryActions.Open,
                CalendarEntryActions.EditInOwner,
                CalendarEntryActions.CancelWorkItem,
            ],
            Actions(workOpen));
        Assert.Equal(
            $"/operations/work-items/{seed.WorkItemOpenId}",
            workOpen.GetProperty("deepLink").GetString());
        var workAssignable = SingleEntry(
            root,
            CalendarEntryTypes.WorkItem,
            title: "Assignable intake");
        Assert.Equal(
            [
                CalendarEntryActions.Open,
                CalendarEntryActions.EditInOwner,
                CalendarEntryActions.CancelWorkItem,
                CalendarEntryActions.AssignWorkItem,
            ],
            Actions(workAssignable));
        var workProgress = SingleEntry(root, CalendarEntryTypes.WorkItem, title: "Deliver draft");
        Assert.Equal(
            [
                CalendarEntryActions.Open,
                CalendarEntryActions.EditInOwner,
                CalendarEntryActions.CompleteWorkItem,
                CalendarEntryActions.CancelWorkItem,
            ],
            Actions(workProgress));

        var commitment = SingleEntry(
            root,
            CalendarEntryTypes.Commitment,
            title: "Fixture commitment");
        Assert.Equal(
            [
                CalendarEntryActions.Open,
                CalendarEntryActions.EditInOwner,
                CalendarEntryActions.FulfillCommitment,
                CalendarEntryActions.CancelCommitment,
            ],
            Actions(commitment));
        Assert.Equal(
            $"/operations/{seed.OperationId}?commitment={seed.CommitmentId}",
            commitment.GetProperty("deepLink").GetString());
        Assert.Equal(
            seed.OperationId,
            commitment.GetProperty("source").GetProperty("operationId").GetString());

        var decision = SingleEntry(
            root,
            CalendarEntryTypes.Decision,
            title: "Review intake");
        Assert.Equal(
            [CalendarEntryActions.Open, CalendarEntryActions.Decide],
            Actions(decision));
        Assert.Equal(
            $"/operations/decisions?decision={seed.DecisionId}",
            decision.GetProperty("deepLink").GetString());
        Assert.Equal(
            seed.DecisionId,
            decision.GetProperty("source").GetProperty("sourceId").GetString());
        Assert.Equal(
            seed.OperationId,
            decision.GetProperty("source").GetProperty("operationId").GetString());

        var held = SingleEntry(
            root,
            CalendarEntryTypes.Reservation,
            reservationSetId: seed.HeldReservationSetId);
        Assert.Equal(
            [
                CalendarEntryActions.Open,
                CalendarEntryActions.ConfirmReservation,
                CalendarEntryActions.MoveReservation,
                CalendarEntryActions.CancelReservation,
            ],
            Actions(held));
        Assert.Equal(
            $"/operations/resources?reservationSetId={seed.HeldReservationSetId}",
            held.GetProperty("deepLink").GetString());
        Assert.Equal(
            seed.ResourceId,
            held.GetProperty("source").GetProperty("resourceId").GetString());
        var confirmed = SingleEntry(
            root,
            CalendarEntryTypes.Reservation,
            reservationSetId: seed.ConfirmedReservationSetId);
        Assert.Equal(
            [
                CalendarEntryActions.Open,
                CalendarEntryActions.MoveReservation,
                CalendarEntryActions.CancelReservation,
                CalendarEntryActions.FulfillReservation,
                CalendarEntryActions.MarkNoShow,
            ],
            Actions(confirmed));

        var trigger = SingleEntry(root, CalendarEntryTypes.AutomationTrigger);
        Assert.Equal("Fixture timed rule", trigger.GetProperty("title").GetString());
        Assert.Equal(
            [CalendarEntryActions.Open, CalendarEntryActions.ToggleTrigger],
            Actions(trigger));
        Assert.Equal(
            $"/operations/rules?trigger={seed.TriggerId}",
            trigger.GetProperty("deepLink").GetString());

        Assert.DoesNotContain("Cancelled sync", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Cancelled secret", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Private board planning", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_EVENT_DESCRIPTION", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("Secret room", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_WORK_ITEM_DESCRIPTION", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_DECISION_PROMPT", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_DECISION_NOTE", raw, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_RULE_DESCRIPTION", raw, StringComparison.Ordinal);
        Assert.DoesNotContain(fixture.ParticipantUserId, raw, StringComparison.Ordinal);

        using (var contributorEntries = await fixture.ContributorClient.GetAsync(EntriesUrl("")))
        {
            Assert.Equal(HttpStatusCode.OK, contributorEntries.StatusCode);
            var contributorRaw = await contributorEntries.Content.ReadAsStringAsync();
            Assert.DoesNotContain("SECRET_EVENT_DESCRIPTION", contributorRaw, StringComparison.Ordinal);
            Assert.DoesNotContain("Secret room", contributorRaw, StringComparison.Ordinal);
            using var contributorDocument = JsonDocument.Parse(contributorRaw);
            var privateEntry = SingleEntry(
                contributorDocument.RootElement,
                CalendarEntryTypes.NativeEvent,
                title: "Private board planning");
            Assert.True(privateEntry.GetProperty("editableInCalendar").GetBoolean());
            Assert.Equal(
                [CalendarEntryActions.Open, CalendarEntryActions.EditInCalendar],
                Actions(privateEntry));
        }

        using (var participantEntries = await fixture.ParticipantClient.GetAsync(EntriesUrl("")))
        {
            Assert.Equal(HttpStatusCode.OK, participantEntries.StatusCode);
            using var participantDocument = JsonDocument.Parse(
                await participantEntries.Content.ReadAsStringAsync());
            var privateEntry = SingleEntry(
                participantDocument.RootElement,
                CalendarEntryTypes.NativeEvent,
                title: "Private board planning");
            Assert.Equal("details", privateEntry.GetProperty("visibility").GetString());
            Assert.False(privateEntry.GetProperty("editableInCalendar").GetBoolean());
            Assert.Equal([CalendarEntryActions.Open], Actions(privateEntry));
        }

        using (var viewerEntries = await fixture.ViewerClient.GetAsync(EntriesUrl("")))
        {
            var viewerRaw = await viewerEntries.Content.ReadAsStringAsync();
            Assert.DoesNotContain("Private board planning", viewerRaw, StringComparison.Ordinal);
            Assert.DoesNotContain("Fixture timed rule", viewerRaw, StringComparison.Ordinal);
            using var viewerDocument = JsonDocument.Parse(viewerRaw);
            var viewerBusy = SingleEntry(
                viewerDocument.RootElement,
                CalendarEntryTypes.NativeEvent,
                title: "Busy");
            Assert.Equal("busy", viewerBusy.GetProperty("visibility").GetString());
            Assert.Equal([CalendarEntryActions.Open], Actions(viewerBusy));
        }

        using (var includeCancelled = await fixture.Owner.GetAsync(
                   EntriesUrl("&includeCancelled=true")))
        {
            Assert.Equal(HttpStatusCode.OK, includeCancelled.StatusCode);
            using var cancelledDocument = JsonDocument.Parse(
                await includeCancelled.Content.ReadAsStringAsync());
            var cancelled = SingleEntry(
                cancelledDocument.RootElement,
                CalendarEntryTypes.NativeEvent,
                title: "Cancelled sync");
            Assert.Equal("cancelled", cancelled.GetProperty("status").GetString());
            Assert.False(cancelled.GetProperty("editableInCalendar").GetBoolean());
            Assert.Equal([CalendarEntryActions.Open], Actions(cancelled));
            Assert.DoesNotContain(
                "Cancelled secret",
                await includeCancelled.Content.ReadAsStringAsync(),
                StringComparison.Ordinal);
        }
    }

    [Fact]
    public async Task Viewer_contributor_manager_reservations_and_private_event_actions_follow_role_matrix()
    {
        await using var fixture = await ApiFixture.StartAsync();
        var seed = fixture.Seed;

        using (var response = await fixture.ViewerClient.GetAsync(EntriesUrl("")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            var triggerStatus = root.GetProperty("sourceStatus").EnumerateArray()
                .Single(item => item.GetProperty("source").GetString() == "automation_trigger");
            Assert.Equal("forbidden", triggerStatus.GetProperty("status").GetString());
            Assert.Equal(0, triggerStatus.GetProperty("count").GetInt32());
            Assert.Equal("missing_permission", triggerStatus.GetProperty("reasonCode").GetString());
            Assert.DoesNotContain("Fixture timed rule", raw, StringComparison.Ordinal);
            Assert.All(
                root.GetProperty("entries").EnumerateArray(),
                entry => Assert.Equal([CalendarEntryActions.Open], Actions(entry)));
            var team = SingleEntry(root, CalendarEntryTypes.NativeEvent, title: "Team planning");
            Assert.False(team.GetProperty("editableInCalendar").GetBoolean());
            Assert.Equal([CalendarEntryActions.Open], Actions(team));
            Assert.DoesNotContain(
                root.GetProperty("entries").EnumerateArray(),
                entry => entry.GetProperty("entryType").GetString() == "automation_trigger");
        }

        using (var response = await fixture.ContributorClient.GetAsync(EntriesUrl("")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = document.RootElement;
            var triggerStatus = root.GetProperty("sourceStatus").EnumerateArray()
                .Single(item => item.GetProperty("source").GetString() == "automation_trigger");
            Assert.Equal("forbidden", triggerStatus.GetProperty("status").GetString());
            Assert.Equal(0, triggerStatus.GetProperty("count").GetInt32());
            var team = SingleEntry(root, CalendarEntryTypes.NativeEvent, title: "Team planning");
            Assert.True(team.GetProperty("editableInCalendar").GetBoolean());
            Assert.Equal(
                [CalendarEntryActions.Open, CalendarEntryActions.EditInCalendar],
                Actions(team));
            var workOpen = SingleEntry(
                root,
                CalendarEntryTypes.WorkItem,
                title: "Review intake");
            Assert.Equal(
                [
                    CalendarEntryActions.Open,
                    CalendarEntryActions.EditInOwner,
                    CalendarEntryActions.CancelWorkItem,
                ],
                Actions(workOpen));
            var workProgress = SingleEntry(
                root,
                CalendarEntryTypes.WorkItem,
                title: "Deliver draft");
            Assert.Equal(
                [
                    CalendarEntryActions.Open,
                    CalendarEntryActions.EditInOwner,
                    CalendarEntryActions.CompleteWorkItem,
                    CalendarEntryActions.CancelWorkItem,
                ],
                Actions(workProgress));
            var commitment = SingleEntry(
                root,
                CalendarEntryTypes.Commitment,
                title: "Fixture commitment");
            Assert.Equal([CalendarEntryActions.Open], Actions(commitment));
            var decision = SingleEntry(
                root,
                CalendarEntryTypes.Decision,
                title: "Review intake");
            Assert.Equal([CalendarEntryActions.Open], Actions(decision));
            var held = SingleEntry(
                root,
                CalendarEntryTypes.Reservation,
                status: "held",
                reservationSetId: seed.HeldReservationSetId);
            Assert.Equal([CalendarEntryActions.Open], Actions(held));
        }

        using (var response = await fixture.ManagerClient.GetAsync(EntriesUrl("")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            var raw = await response.Content.ReadAsStringAsync();
            using var document = JsonDocument.Parse(raw);
            var root = document.RootElement;
            var triggerStatus = root.GetProperty("sourceStatus").EnumerateArray()
                .Single(item => item.GetProperty("source").GetString() == "automation_trigger");
            Assert.Equal("ok", triggerStatus.GetProperty("status").GetString());
            Assert.Equal(1, triggerStatus.GetProperty("count").GetInt32());
            var trigger = SingleEntry(root, CalendarEntryTypes.AutomationTrigger);
            Assert.Equal([CalendarEntryActions.Open], Actions(trigger));
            Assert.Contains("Fixture timed rule", raw, StringComparison.Ordinal);
            Assert.DoesNotContain("Private board planning", raw, StringComparison.Ordinal);
            var busy = SingleEntry(root, CalendarEntryTypes.NativeEvent, title: "Busy");
            Assert.Equal("busy", busy.GetProperty("visibility").GetString());
            Assert.Equal([CalendarEntryActions.Open], Actions(busy));
            var workAssignable = SingleEntry(
                root,
                CalendarEntryTypes.WorkItem,
                title: "Assignable intake");
            Assert.Contains(CalendarEntryActions.AssignWorkItem, Actions(workAssignable));
            var decision = SingleEntry(
                root,
                CalendarEntryTypes.Decision,
                title: "Review intake");
            Assert.Equal(
                [CalendarEntryActions.Open, CalendarEntryActions.Decide],
                Actions(decision));
            var held = SingleEntry(
                root,
                CalendarEntryTypes.Reservation,
                status: "held",
                reservationSetId: seed.HeldReservationSetId);
            Assert.Equal(
                [
                    CalendarEntryActions.Open,
                    CalendarEntryActions.ConfirmReservation,
                    CalendarEntryActions.MoveReservation,
                    CalendarEntryActions.CancelReservation,
                ],
                Actions(held));
            var confirmed = SingleEntry(
                root,
                CalendarEntryTypes.Reservation,
                status: "confirmed",
                reservationSetId: seed.ConfirmedReservationSetId);
            Assert.Equal(
                [
                    CalendarEntryActions.Open,
                    CalendarEntryActions.MoveReservation,
                    CalendarEntryActions.CancelReservation,
                    CalendarEntryActions.FulfillReservation,
                    CalendarEntryActions.MarkNoShow,
                ],
                Actions(confirmed));
        }

        using (var response = await fixture.ParticipantClient.GetAsync(EntriesUrl("")))
        {
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var privateEntry = SingleEntry(
                document.RootElement,
                CalendarEntryTypes.NativeEvent,
                title: "Private board planning");
            Assert.Equal([CalendarEntryActions.Open], Actions(privateEntry));
        }

        // Pagination is deterministic, disjoint and bound to the query fingerprint.
        var collected = new List<string>();
        string? cursor = null;
        for (var page = 0; page < 6; page++)
        {
            var url = EntriesUrl("&sources=work_item,reservation&limit=1")
                + (cursor is null ? string.Empty : $"&cursor={Uri.EscapeDataString(cursor)}");
            using var response = await fixture.Owner.GetAsync(url);
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var document = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            var root = document.RootElement;
            var pageEntries = root.GetProperty("entries").EnumerateArray().ToArray();
            Assert.Single(pageEntries);
            collected.Add(pageEntries[0].GetProperty("entryId").GetString()!);
            cursor = root.TryGetProperty("nextCursor", out var next)
                && next.ValueKind == JsonValueKind.String
                ? next.GetString()
                : null;
            if (cursor is null)
            {
                break;
            }
        }

        Assert.Equal(5, collected.Count);
        Assert.Equal(5, collected.Distinct(StringComparer.Ordinal).Count());
        Assert.Null(cursor);

        using (var first = await fixture.Owner.GetAsync(
                   EntriesUrl("&sources=work_item,reservation&limit=1")))
        {
            using var firstDocument = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
            var pageCursor = firstDocument.RootElement.GetProperty("nextCursor").GetString()!;
            using var changed = await fixture.Owner.GetAsync(
                EntriesUrl("&sources=work_item&limit=1")
                + $"&cursor={Uri.EscapeDataString(pageCursor)}");
            Assert.Equal(HttpStatusCode.BadRequest, changed.StatusCode);
            await AssertValidationFieldAsync(changed, "cursor");
        }

        using (var large = await fixture.Owner.GetAsync(
                   EntriesUrl("&sources=work_item&limit=500")))
        {
            Assert.Equal(HttpStatusCode.OK, large.StatusCode);
        }

        // Display timezone: user preference, then organization default, then UTC;
        // an explicit query time zone wins; the host zone is never used.
        using (var patch = await SendNetworkAsync(
                   fixture.Owner,
                   HttpMethod.Patch,
                   "/api/user/preferences",
                   new { timezone = "America/New_York" },
                   fixture.OwnerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, patch.StatusCode);
        }

        using (var orgZone = await SendNetworkAsync(
                   fixture.Owner,
                   HttpMethod.Put,
                   "/api/operations/organization-time-zone",
                   new { timeZone = "Europe/Berlin" },
                   fixture.OwnerCsrf,
                   "calendar-org-zone"))
        {
            Assert.Equal(HttpStatusCode.OK, orgZone.StatusCode);
        }

        using (var preference = await fixture.Owner.GetAsync(EntriesNoZoneUrl()))
        {
            using var body = JsonDocument.Parse(await preference.Content.ReadAsStringAsync());
            Assert.Equal(
                "America/New_York",
                body.RootElement.GetProperty("displayTimeZone").GetString());
        }

        using (var explicitZone = await fixture.Owner.GetAsync(
                   EntriesNoZoneUrl("&timeZone=Asia/Tokyo")))
        {
            using var body = JsonDocument.Parse(await explicitZone.Content.ReadAsStringAsync());
            Assert.Equal(
                "Asia/Tokyo",
                body.RootElement.GetProperty("displayTimeZone").GetString());
        }

        using (var clear = await SendNetworkAsync(
                   fixture.Owner,
                   HttpMethod.Patch,
                   "/api/user/preferences",
                   new { timezone = (string?)null },
                   fixture.OwnerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, clear.StatusCode);
        }

        foreach (var client in new[] { fixture.Owner, fixture.ViewerClient })
        {
            using var organizationDefault = await client.GetAsync(EntriesNoZoneUrl());
            using var body = JsonDocument.Parse(
                await organizationDefault.Content.ReadAsStringAsync());
            Assert.Equal(
                "Europe/Berlin",
                body.RootElement.GetProperty("displayTimeZone").GetString());
        }
    }

    [Fact]
    public async Task Validation_cross_org_404s_expired_holds_and_owning_api_guards_are_enforced()
    {
        await using var fixture = await ApiFixture.StartAsync();
        var seed = fixture.Seed;

        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?to={To}",
            "from");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={From}",
            "to");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={To}&to={From}",
            "to");
        await AssertValidationAsync(
            fixture.Owner,
            "/api/calendar/entries?from=2027-01-01T00:00:00Z&to=2027-04-06T00:00:00Z",
            "to");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={From}&to={To}&bogus=1",
            "query");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={From}&from={From}&to={To}",
            "from");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={From}&to={To}&sources=nope",
            "sources");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={From}&to={To}&timeZone=Mars/Olympus",
            "timeZone");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={From}&to={To}&limit=0",
            "limit");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={From}&to={To}&limit=501",
            "limit");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={From}&to={To}&limit=abc",
            "limit");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={From}&to={To}&cursor=not-a-cursor",
            "cursor");
        await AssertValidationAsync(
            fixture.Owner,
            $"/api/calendar/entries?from={From}&to={To}&includeCancelled=maybe",
            "includeCancelled");

        foreach (var query in new[]
                 {
                     "&projectId=proj_missing",
                     "&operationId=op_missing",
                     "&resourceId=res_missing",
                     "&calendarIds=cal_missing",
                 })
        {
            using var missing = await fixture.Owner.GetAsync(EntriesUrl(query));
            Assert.Equal(HttpStatusCode.NotFound, missing.StatusCode);
            using var body = JsonDocument.Parse(await missing.Content.ReadAsStringAsync());
            Assert.Equal("calendar.not-found", body.RootElement.GetProperty("code").GetString());
        }

        using (var filtered = await fixture.Owner.GetAsync(EntriesUrl(
                   $"&sources=work_item,commitment,decision,reservation,automation_trigger"
                   + $"&operationId={seed.OperationId}")))
        {
            Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
            using var body = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
            var entries = body.RootElement.GetProperty("entries").EnumerateArray().ToArray();
            Assert.NotEmpty(entries);
            Assert.All(
                entries,
                entry => Assert.Equal(
                    seed.OperationId,
                    entry.GetProperty("source").GetProperty("operationId").GetString()));
            Assert.DoesNotContain(
                entries,
                entry => entry.GetProperty("entryType").GetString()
                    is CalendarEntryTypes.Reservation or CalendarEntryTypes.AutomationTrigger);
        }

        using (var filtered = await fixture.Owner.GetAsync(EntriesUrl(
                   $"&sources=reservation,automation_trigger&resourceId={seed.ResourceId}")))
        {
            Assert.Equal(HttpStatusCode.OK, filtered.StatusCode);
            using var body = JsonDocument.Parse(await filtered.Content.ReadAsStringAsync());
            var entries = body.RootElement.GetProperty("entries").EnumerateArray().ToArray();
            Assert.Equal(2, entries.Length);
            Assert.All(
                entries,
                entry => Assert.Equal(
                    seed.ResourceId,
                    entry.GetProperty("source").GetProperty("resourceId").GetString()));
            Assert.DoesNotContain(
                entries,
                entry => entry.GetProperty("entryType").GetString()
                    == CalendarEntryTypes.AutomationTrigger);
        }

        using (var expiredHold = await fixture.Owner.GetAsync(
                   $"/api/calendar/entries?from={From}&to={To}"
                   + "&asOf=2027-03-11T09:00:00Z&timeZone=UTC&sources=reservation"))
        {
            Assert.Equal(HttpStatusCode.OK, expiredHold.StatusCode);
            using var body = JsonDocument.Parse(await expiredHold.Content.ReadAsStringAsync());
            var entries = body.RootElement.GetProperty("entries").EnumerateArray().ToArray();
            var entry = Assert.Single(entries);
            Assert.Equal(
                seed.ConfirmedReservationSetId,
                entry.GetProperty("source").GetProperty("reservationSetId").GetString());
            Assert.Equal("confirmed", entry.GetProperty("status").GetString());
        }

        string projectId;
        using (var project = await SendNetworkAsync(
                   fixture.Owner,
                   HttpMethod.Post,
                   "/api/projects",
                   new { name = "Calendar query project" },
                   fixture.OwnerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, project.StatusCode);
            projectId = ReadId(project, "projectId");
        }

        using (var projectEntries = await fixture.Owner.GetAsync(
                   EntriesUrl($"&projectId={projectId}")))
        {
            Assert.Equal(HttpStatusCode.OK, projectEntries.StatusCode);
            using var body = JsonDocument.Parse(await projectEntries.Content.ReadAsStringAsync());
            Assert.Empty(body.RootElement.GetProperty("entries").EnumerateArray());
        }

        using (var secondOrg = await SendNetworkAsync(
                   fixture.Owner,
                   HttpMethod.Post,
                   "/api/organizations",
                   new { name = "Second calendar query org" },
                   fixture.OwnerCsrf))
        {
            Assert.Equal(HttpStatusCode.Created, secondOrg.StatusCode);
            var secondOrganizationId = ReadId(secondOrg, "organizationId");
            using var switchOrg = await SendNetworkAsync(
                fixture.Owner,
                HttpMethod.Put,
                "/api/organizations/active",
                new { organizationId = secondOrganizationId },
                fixture.OwnerCsrf);
            Assert.Equal(HttpStatusCode.OK, switchOrg.StatusCode);
        }

        foreach (var query in new[]
                 {
                     $"&projectId={projectId}",
                     $"&operationId={seed.OperationId}",
                     $"&resourceId={seed.ResourceId}",
                     $"&calendarIds={fixture.SharedCalendarId}",
                 })
        {
            using var foreign = await fixture.Owner.GetAsync(EntriesUrl(query));
            Assert.Equal(HttpStatusCode.NotFound, foreign.StatusCode);
            using var body = JsonDocument.Parse(await foreign.Content.ReadAsStringAsync());
            Assert.Equal("calendar.not-found", body.RootElement.GetProperty("code").GetString());
        }

        using (var switchBack = await SendNetworkAsync(
                   fixture.Owner,
                   HttpMethod.Put,
                   "/api/organizations/active",
                   new { organizationId = OrganizationIds.LocalOrganization },
                   fixture.OwnerCsrf))
        {
            Assert.Equal(HttpStatusCode.OK, switchBack.StatusCode);
        }

        var before = OperationsSnapshot(fixture.Data.Path);
        using (var nativeCreate = await SendNetworkAsync(
                   fixture.Owner,
                   HttpMethod.Post,
                   "/api/calendar/events",
                   new
                   {
                       calendarId = fixture.SharedCalendarId,
                       title = "No overlay side effect",
                       startAt = "2027-03-09T10:00:00Z",
                       endAt = "2027-03-09T11:00:00Z",
                       timeZone = "UTC",
                   },
                   fixture.OwnerCsrf,
                   "cq-no-side-effect"))
        {
            Assert.Equal(HttpStatusCode.Created, nativeCreate.StatusCode);
        }

        Assert.Equal(before, OperationsSnapshot(fixture.Data.Path));
        foreach (var method in new[] { HttpMethod.Post, HttpMethod.Patch, HttpMethod.Delete })
        {
            using var write = await SendNetworkAsync(
                fixture.Owner,
                method,
                "/api/calendar/entries",
                method == HttpMethod.Patch ? new { title = "No write" } : null,
                fixture.OwnerCsrf);
            Assert.Equal(HttpStatusCode.MethodNotAllowed, write.StatusCode);
        }

        using (var read = await fixture.Owner.GetAsync(EntriesUrl("")))
        {
            Assert.Equal(HttpStatusCode.OK, read.StatusCode);
        }

        using (var readAgain = await fixture.Owner.GetAsync(EntriesUrl("&limit=50")))
        {
            Assert.Equal(HttpStatusCode.OK, readAgain.StatusCode);
        }

        Assert.Equal(before, OperationsSnapshot(fixture.Data.Path));

        using (var viewerConfirm = await SendNetworkAsync(
                   fixture.ViewerClient,
                   HttpMethod.Post,
                   $"/api/operations/reservations/{seed.HeldReservationSetId}/confirm",
                   new { },
                   fixture.ViewerCsrf,
                   "viewer-reservation-confirm"))
        {
            Assert.Equal(HttpStatusCode.Forbidden, viewerConfirm.StatusCode);
        }

        using (var staleConfirm = await SendNetworkAsync(
                   fixture.ManagerClient,
                   HttpMethod.Post,
                   $"/api/operations/reservations/{seed.HeldReservationSetId}/confirm",
                   new { },
                   fixture.ManagerCsrf,
                   "stale-reservation-confirm",
                   $"\"{seed.HeldReservationSetId}-v99\""))
        {
            Assert.Equal(HttpStatusCode.PreconditionFailed, staleConfirm.StatusCode);
        }

        using (var confirm = await SendNetworkAsync(
                   fixture.ManagerClient,
                   HttpMethod.Post,
                   $"/api/operations/reservations/{seed.HeldReservationSetId}/confirm",
                   new { },
                   fixture.ManagerCsrf,
                   "reservation-confirm",
                   $"\"{seed.HeldReservationSetId}-v1\""))
        {
            Assert.Equal(HttpStatusCode.OK, confirm.StatusCode);
        }

        using (var afterConfirm = await fixture.Owner.GetAsync(
                   EntriesUrl("&sources=reservation")))
        {
            Assert.Equal(HttpStatusCode.OK, afterConfirm.StatusCode);
            using var body = JsonDocument.Parse(
                await afterConfirm.Content.ReadAsStringAsync());
            var held = SingleEntry(
                body.RootElement,
                CalendarEntryTypes.Reservation,
                status: "confirmed",
                reservationSetId: seed.HeldReservationSetId);
            Assert.Equal(
                [
                    CalendarEntryActions.Open,
                    CalendarEntryActions.MoveReservation,
                    CalendarEntryActions.CancelReservation,
                    CalendarEntryActions.FulfillReservation,
                    CalendarEntryActions.MarkNoShow,
                ],
                Actions(held));
        }
    }

    private static string EntriesUrl(string extra) =>
        $"/api/calendar/entries?from={From}&to={To}&asOf={AsOf}&timeZone=UTC{extra}";

    private static string EntriesNoZoneUrl(string extra = "") =>
        $"/api/calendar/entries?from={From}&to={To}&asOf={AsOf}{extra}";

    private static string[] Actions(JsonElement entry) =>
        entry.GetProperty("allowedActions").EnumerateArray()
            .Select(item => item.GetString()!)
            .ToArray();

    private static JsonElement SingleEntry(
        JsonElement root,
        string entryType,
        string? status = null,
        string? title = null,
        string? reservationSetId = null) =>
        root.GetProperty("entries").EnumerateArray().Single(entry =>
            entry.GetProperty("entryType").GetString() == entryType
            && (status is null || entry.GetProperty("status").GetString() == status)
            && (title is null || entry.GetProperty("title").GetString() == title)
            && (reservationSetId is null
                || entry.GetProperty("source").GetProperty("reservationSetId").GetString()
                    == reservationSetId));

    private static void AssertNoSensitiveProperties(JsonElement entry)
    {
        foreach (var forbidden in new[]
                 {
                     "description",
                     "prompt",
                     "note",
                     "assigneeId",
                     "assigneeType",
                     "responsiblePartyId",
                     "organizerUserId",
                     "participants",
                     "location",
                     "meetingUrl",
                 })
        {
            Assert.False(entry.TryGetProperty(forbidden, out _), forbidden);
        }
    }

    private static async Task AssertValidationAsync(
        HttpClient client,
        string url,
        string field)
    {
        using var response = await client.GetAsync(url);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        await AssertValidationFieldAsync(response, field);
    }

    private static async Task AssertValidationFieldAsync(
        HttpResponseMessage response,
        string field)
    {
        Assert.Equal("application/problem+json", response.Content.Headers.ContentType?.MediaType);
        using var body = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("calendar.validation-failed", body.RootElement.GetProperty("code").GetString());
        var errors = body.RootElement.GetProperty("errors").EnumerateArray().ToArray();
        Assert.Contains(errors, error => error.GetProperty("field").GetString() == field);
    }

    private static string OperationsSnapshot(string data)
    {
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(data, "operations.db")}");
        connection.Open();
        var values = new List<string>();
        foreach (var sql in new[]
                 {
                     "SELECT work_item_id || ':' || status || ':' || version FROM work_items ORDER BY work_item_id;",
                     "SELECT commitment_id || ':' || state FROM commitments ORDER BY commitment_id;",
                     "SELECT reservation_set_id || ':' || status || ':' || version FROM reservation_sets ORDER BY reservation_set_id;",
                     "SELECT rule_id || ':' || status || ':' || current_version FROM rules ORDER BY rule_id;",
                     "SELECT trigger_id || ':' || status || ':' || enabled FROM triggers ORDER BY trigger_id;",
                     "SELECT COUNT(*) FROM business_events;",
                 })
        {
            using var command = connection.CreateCommand();
            command.CommandText = sql;
            using var reader = command.ExecuteReader();
            while (reader.Read())
            {
                values.Add(reader.GetValue(0)?.ToString() ?? string.Empty);
            }
        }

        return string.Join('|', values);
    }

    private sealed record SeedData(
        string OperationId,
        string WorkItemOpenId,
        string WorkItemProgressId,
        string CommitmentId,
        string DecisionId,
        string ResourceId,
        string HeldReservationSetId,
        string ConfirmedReservationSetId,
        string TriggerId);

    private static SeedData SeedOperations(string data)
    {
        var org = OrganizationIds.LocalOrganization;
        var seedNow = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var baseTime = new DateTimeOffset(2027, 3, 10, 8, 0, 0, TimeSpan.Zero);
        var owner = new OperationsActor("human", "user_owner");
        var security = new SecurityStore(Path.Combine(data, "app.db"));
        var identity = security.CreateServiceIdentity(
            org,
            "automation",
            null,
            [RbacRoles.Manager],
            "user_owner",
            "tok_" + Guid.NewGuid().ToString("N"),
            "sf_test",
            "hash_" + Guid.NewGuid().ToString("N"),
            ["read"],
            null);
        var ops = new OperationsStore(Path.Combine(data, "operations.db"));
        var definition = new OperationTypeDefinitionDraft(
            "engagement",
            "Engagement",
            null,
            new OperationTypeDefinitionSchema(
                "intake",
                ["intake", "active", "closed", "cancelled"],
                new Dictionary<string, IReadOnlyList<string>>
                {
                    ["intake"] = ["active", "closed", "cancelled"],
                    ["active"] = ["closed", "cancelled"],
                    ["closed"] = [],
                    ["cancelled"] = [],
                },
                [],
                [],
                null,
                null,
                null));
        var type = ops.CreateOperationTypeDraft(org, definition, seedNow);
        ops.PublishOperationType(org, definition.TypeKey, type.Version, seedNow);
        var operation = ops.CreateOperation(
            org,
            "engagement",
            1,
            "Calendar query operation",
            null,
            "normal",
            null,
            null,
            null,
            owner,
            seedNow);

        ops.CreateWorkItem(
            org,
            new WorkItemCreateInput(
                "task",
                "Assignable intake",
                null,
                "normal",
                operation.OperationId,
                null,
                new DateTimeOffset(2027, 3, 10, 10, 15, 0, TimeSpan.Zero),
                null,
                null),
            owner,
            seedNow);
        var workOpen = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput(
                "task",
                "Review intake",
                "SECRET_WORK_ITEM_DESCRIPTION",
                "normal",
                operation.OperationId,
                null,
                new DateTimeOffset(2027, 3, 10, 10, 0, 0, TimeSpan.Zero),
                null,
                null),
            owner,
            seedNow).Current;
        var workProgress = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput(
                "task",
                "Deliver draft",
                null,
                "normal",
                operation.OperationId,
                null,
                new DateTimeOffset(2027, 3, 10, 12, 0, 0, TimeSpan.Zero),
                null,
                null),
            owner,
            seedNow).Current;
        ops.AssignWorkItem(
            org,
            workProgress.WorkItemId,
            "person",
            "user_owner",
            null,
            null,
            owner,
            seedNow.AddMinutes(1));
        ops.TransitionWorkItem(
            org,
            workProgress.WorkItemId,
            WorkItemStates.InProgress,
            null,
            null,
            null,
            owner,
            seedNow.AddMinutes(2));
        var cancelledWork = ops.CreateWorkItem(
            org,
            new WorkItemCreateInput(
                "task",
                "Cancelled secret",
                null,
                "normal",
                operation.OperationId,
                null,
                new DateTimeOffset(2027, 3, 10, 10, 30, 0, TimeSpan.Zero),
                null,
                null),
            owner,
            seedNow).Current;
        ops.CancelWorkItem(
            org,
            cancelledWork.WorkItemId,
            "fixture",
            null,
            null,
            owner,
            seedNow.AddMinutes(3));

        var decision = ops.CreateWorkItemDecision(
            org,
            workOpen.WorkItemId,
            "SECRET_DECISION_PROMPT",
            new DateTimeOffset(2027, 3, 10, 14, 0, 0, TimeSpan.Zero),
            null,
            "SECRET_DECISION_NOTE",
            null,
            null,
            owner,
            seedNow)!.Decision;

        var commitment = ops.CreateCommitment(
            org,
            operation.OperationId,
            "delivery",
            "Fixture commitment",
            new DateTimeOffset(2027, 3, 10, 11, 0, 0, TimeSpan.Zero),
            null,
            null,
            "UTC",
            null,
            owner,
            seedNow)!.Current;

        var weekly = new[]
        {
            "mon", "tue", "wed", "thu", "fri", "sat", "sun",
        }.Select(day => new OperationsCalendarWeeklyWindow(
            day,
            "00:00",
            "23:59")).ToArray();
        var resourceCalendar = ops.CreateCalendar(
            org,
            new OperationsCalendarWriteInput(
                "Resource hours",
                null,
                false,
                "UTC",
                weekly,
                [],
                [],
                []),
            owner,
            seedNow).Current!;
        var resourceType = ops.CreateResourceType(
            org,
            new ResourceTypeWriteInput(
                "room_qty",
                "Room quantity",
                null,
                OperationsResourceCapacityShapes.Quantity,
                3,
                2,
                false,
                300,
                300,
                300),
            owner,
            seedNow).Current!;
        var resource = ops.CreateResource(
            org,
            new ResourceWriteInput(
                resourceType.ResourceTypeId,
                "Room A",
                null,
                false,
                OperationsResourceStatuses.Active,
                "UTC",
                resourceCalendar.CalendarId,
                true,
                null,
                null,
                false,
                2,
                null,
                false,
                weekly,
                [],
                300,
                300,
                300),
            owner,
            seedNow).Current!;
        var held = ops.HoldReservationSet(
            org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(
                    resource.ResourceId,
                    baseTime.AddHours(5),
                    baseTime.AddHours(6),
                    1)],
                HoldMinutes: 1440),
            owner,
            baseTime);
        var confirmedHold = ops.HoldReservationSet(
            org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(
                    resource.ResourceId,
                    baseTime.AddHours(6),
                    baseTime.AddHours(7),
                    1)],
                HoldMinutes: 1440),
            owner,
            baseTime.AddMinutes(1));
        ops.ConfirmReservationSet(
            org,
            confirmedHold.ReservationSetId,
            confirmedHold.Version,
            owner,
            baseTime.AddMinutes(2));
        var cancelledHold = ops.HoldReservationSet(
            org,
            new ReservationSetCreateInput(
                [new ReservationItemInput(
                    resource.ResourceId,
                    baseTime.AddHours(7),
                    baseTime.AddHours(8),
                    1)],
                HoldMinutes: 1440),
            owner,
            baseTime.AddMinutes(3));
        ops.CancelReservationSet(
            org,
            cancelledHold.ReservationSetId,
            "fixture",
            cancelledHold.Version,
            owner,
            baseTime.AddMinutes(4));

        ops.SetAutomationIdentityDesignation(
            org,
            identity.ServiceIdentityId,
            "user_owner",
            seedNow);
        var draft = new RuleDraft(
            "Fixture timed rule",
            "SECRET_RULE_DESCRIPTION",
            new RuleTriggerDefinition(
                "time",
                FixedAt: new DateTimeOffset(2027, 3, 11, 15, 0, 0, TimeSpan.Zero)),
            [],
            [
                new RuleActionDefinition(
                    "work_item.set_priority",
                    new Dictionary<string, JsonElement>
                    {
                        ["workItemId"] = JsonSerializer.SerializeToElement(
                            workOpen.WorkItemId),
                    },
                    new Dictionary<string, JsonElement>
                    {
                        ["priority"] = JsonSerializer.SerializeToElement("urgent"),
                    }),
            ],
            identity.ServiceIdentityId);
        var rule = ops.CreateRule(org, draft, "user_owner", seedNow);
        ops.SetRuleStatus(org, rule.RuleId, true, rule.UpdatedAt, seedNow);
        var trigger = ops.ListTriggers(org, ruleId: rule.RuleId).Single();

        return new SeedData(
            operation.OperationId,
            workOpen.WorkItemId,
            workProgress.WorkItemId,
            commitment.CommitmentId,
            decision.DecisionId,
            resource.ResourceId,
            held.ReservationSetId,
            confirmedHold.ReservationSetId,
            trigger.TriggerId);
    }

    private sealed class ApiFixture : IAsyncDisposable
    {
        private readonly List<HttpClient> _clients = [];

        private ApiFixture(
            TempDirectory data,
            WebServerHandle server,
            SeedData seed,
            HttpClient owner,
            string ownerCsrf,
            HttpClient managerClient,
            string managerCsrf,
            HttpClient contributorClient,
            string contributorCsrf,
            HttpClient viewerClient,
            string viewerCsrf,
            HttpClient participantClient,
            string participantUserId,
            string sharedCalendarId,
            string teamEventId)
        {
            Data = data;
            Server = server;
            Seed = seed;
            Owner = owner;
            OwnerCsrf = ownerCsrf;
            ManagerClient = managerClient;
            ManagerCsrf = managerCsrf;
            ContributorClient = contributorClient;
            ContributorCsrf = contributorCsrf;
            ViewerClient = viewerClient;
            ViewerCsrf = viewerCsrf;
            ParticipantClient = participantClient;
            ParticipantUserId = participantUserId;
            SharedCalendarId = sharedCalendarId;
            TeamEventId = teamEventId;
        }

        public TempDirectory Data { get; }

        public WebServerHandle Server { get; }

        public SeedData Seed { get; }

        public HttpClient Owner { get; }

        public string OwnerCsrf { get; }

        public HttpClient ManagerClient { get; }

        public string ManagerCsrf { get; }

        public HttpClient ContributorClient { get; }

        public string ContributorCsrf { get; }

        public HttpClient ViewerClient { get; }

        public string ViewerCsrf { get; }

        public HttpClient ParticipantClient { get; }

        public string ParticipantUserId { get; }

        public string SharedCalendarId { get; }

        public string TeamEventId { get; }

        public static async Task<ApiFixture> StartAsync()
        {
            var data = new TempDirectory();
            await SetupOwnerAsync(data.Path);
            var seed = SeedOperations(data.Path);
            var server = await StartNetworkAsync(data.Path);
            var clients = new List<HttpClient>();
            try
            {
                var owner = Client(server);
                clients.Add(owner);
                var (_, ownerCsrf) = await LoginAsync(owner, "owner", "correct horse battery");

                var (managerClient, managerCsrf, _) = await CreateUserAsync(
                    server,
                    owner,
                    ownerCsrf,
                    "Calendar manager",
                    "cqmanager1",
                    "cqmanager-pass-12345",
                    [RbacRoles.Manager]);
                clients.Add(managerClient);
                var (contributorClient, contributorCsrf, _) = await CreateUserAsync(
                    server,
                    owner,
                    ownerCsrf,
                    "Calendar contributor",
                    "cqcontrib1",
                    "cqcontrib-pass-12345",
                    [RbacRoles.Contributor]);
                clients.Add(contributorClient);
                var (viewerClient, viewerCsrf, _) = await CreateUserAsync(
                    server,
                    owner,
                    ownerCsrf,
                    "Calendar viewer",
                    "cqviewer1",
                    "cqviewer-pass-12345",
                    [RbacRoles.Viewer]);
                clients.Add(viewerClient);
                var (participantClient, _, participantUserId) = await CreateUserAsync(
                    server,
                    owner,
                    ownerCsrf,
                    "Calendar participant",
                    "cqparticipant1",
                    "cqparticipant-pass-12345",
                    [RbacRoles.Viewer]);
                clients.Add(participantClient);

                string sharedCalendarId;
                using (var create = await SendNetworkAsync(
                           owner,
                           HttpMethod.Post,
                           "/api/calendar/calendars",
                           new { name = "Team calendar", timeZone = "UTC", scope = "organization" },
                           ownerCsrf,
                           "cq-shared-calendar"))
                {
                    Assert.Equal(HttpStatusCode.Created, create.StatusCode);
                    sharedCalendarId = ReadId(create, "calendarId");
                }

                string teamEventId;
                using (var create = await SendNetworkAsync(
                           contributorClient,
                           HttpMethod.Post,
                           "/api/calendar/events",
                           new
                           {
                               calendarId = sharedCalendarId,
                               title = "Team planning",
                               startAt = "2027-03-10T13:30:00Z",
                               endAt = "2027-03-10T14:30:00Z",
                               timeZone = "UTC",
                           },
                           contributorCsrf,
                           "cq-team-event"))
                {
                    Assert.Equal(HttpStatusCode.Created, create.StatusCode);
                    teamEventId = ReadId(create, "eventId");
                }

                using (var create = await SendNetworkAsync(
                           contributorClient,
                           HttpMethod.Post,
                           "/api/calendar/events",
                           new
                           {
                               calendarId = sharedCalendarId,
                               title = "Private board planning",
                               description = "SECRET_EVENT_DESCRIPTION",
                               location = "Secret room",
                               startAt = "2027-03-10T16:00:00Z",
                               endAt = "2027-03-10T17:00:00Z",
                               timeZone = "UTC",
                               visibility = "private",
                               participants = new[]
                               {
                                   new
                                   {
                                       userId = participantUserId,
                                       role = "attendee",
                                       response = "accepted",
                                   },
                               },
                           },
                           contributorCsrf,
                           "cq-private-event"))
                {
                    Assert.Equal(HttpStatusCode.Created, create.StatusCode);
                }

                string cancelledEtag;
                using (var create = await SendNetworkAsync(
                           contributorClient,
                           HttpMethod.Post,
                           "/api/calendar/events",
                           new
                           {
                               calendarId = sharedCalendarId,
                               title = "Cancelled sync",
                               startAt = "2027-03-10T18:00:00Z",
                               endAt = "2027-03-10T18:30:00Z",
                               timeZone = "UTC",
                           },
                           contributorCsrf,
                           "cq-cancelled-event"))
                {
                    Assert.Equal(HttpStatusCode.Created, create.StatusCode);
                    cancelledEtag = create.Headers.ETag?.Tag ?? string.Empty;
                    Assert.False(string.IsNullOrWhiteSpace(cancelledEtag));
                    var cancelledEventId = ReadId(create, "eventId");
                    using var cancel = await SendNetworkAsync(
                        contributorClient,
                        HttpMethod.Post,
                        $"/api/calendar/events/{cancelledEventId}/cancel",
                        null,
                        contributorCsrf,
                        "cq-cancel-event",
                        cancelledEtag);
                    Assert.Equal(HttpStatusCode.OK, cancel.StatusCode);
                }

                var fixture = new ApiFixture(
                    data,
                    server,
                    seed,
                    owner,
                    ownerCsrf,
                    managerClient,
                    managerCsrf,
                    contributorClient,
                    contributorCsrf,
                    viewerClient,
                    viewerCsrf,
                    participantClient,
                    participantUserId,
                    sharedCalendarId,
                    teamEventId);
                fixture._clients.AddRange(clients);
                return fixture;
            }
            catch
            {
                foreach (var client in clients)
                {
                    client.Dispose();
                }

                await server.DisposeAsync();
                data.Dispose();
                throw;
            }
        }

        public async ValueTask DisposeAsync()
        {
            foreach (var client in _clients)
            {
                client.Dispose();
            }

            await Server.DisposeAsync();
            Data.Dispose();
        }
    }

    private static async Task<(HttpClient Client, string Csrf, string UserId)> CreateUserAsync(
        WebServerHandle server,
        HttpClient owner,
        string ownerCsrf,
        string displayName,
        string loginName,
        string password,
        string[] roles)
    {
        using var request = new HttpRequestMessage(
            HttpMethod.Post,
            $"/api/organizations/{OrganizationIds.LocalOrganization}/users")
        {
            Content = JsonContent.Create(new { displayName, loginName, password, roles }),
        };
        request.Headers.Add("X-CSRF-Token", ownerCsrf);
        using var response = await owner.SendAsync(request);
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var userId = ReadId(response, "userId");
        var client = Client(server);
        var (_, csrf) = await LoginAsync(client, loginName, password);
        return (client, csrf, userId);
    }

    private static string ReadId(HttpResponseMessage response, string property)
    {
        using var body = JsonDocument.Parse(
            response.Content.ReadAsStringAsync().GetAwaiter().GetResult());
        return body.RootElement.GetProperty(property).GetString()!;
    }

    private static async Task SetupOwnerAsync(string data)
    {
        await using var local = await new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
        });
        using var client = local.CreateClient();
        using var response = await client.PostAsJsonAsync(
            "/api/auth/setup",
            new
            {
                token = local.SetupToken,
                name = "owner",
                password = "correct horse battery",
            });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    private static Task<WebServerHandle> StartNetworkAsync(string data) =>
        new WebCommand().StartAsync(new WebCommandOptions
        {
            Host = "127.0.0.1",
            Port = 0,
            Mode = SecurityMode.Network,
            CreateCertificate = true,
            DataDirectory = data,
            WorkflowsDirectory = RepositoryPath("workflows"),
            UiDirectory = Path.Combine(data, "no-ui"),
            InferenceBaseAddress = new Uri("http://127.0.0.1:1"),
        });

    private static HttpClient Client(WebServerHandle server)
    {
        var handler = new HttpClientHandler
        {
            CookieContainer = new System.Net.CookieContainer(),
            AllowAutoRedirect = true,
            ServerCertificateCustomValidationCallback = (_, certificate, _, _) =>
                certificate is not null
                && string.Equals(
                    TlsCertificate.Fingerprint(
                        new System.Security.Cryptography.X509Certificates.X509Certificate2(
                            certificate)),
                    server.Fingerprint,
                    StringComparison.Ordinal),
        };
        return new HttpClient(handler) { BaseAddress = server.BaseAddress };
    }

    private static async Task<(HttpResponseMessage Response, string Csrf)> LoginAsync(
        HttpClient client,
        string name,
        string password)
    {
        var response = await client.PostAsJsonAsync(
            "/api/auth/login",
            new { name, password });
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var cookie = response.Headers
            .GetValues("Set-Cookie")
            .SelectMany(value => value.Split(','))
            .First(value => value.TrimStart().StartsWith(
                $"{SecurityService.CsrfCookie}=",
                StringComparison.Ordinal));
        var pair = cookie.TrimStart().Split(';')[0];
        return (response, pair[(pair.IndexOf('=') + 1)..]);
    }

    private static async Task<HttpResponseMessage> SendNetworkAsync(
        HttpClient client,
        HttpMethod method,
        string path,
        object? body,
        string csrf,
        string? idempotencyKey = null,
        string? ifMatch = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (body is not null)
        {
            request.Content = JsonContent.Create(body);
        }

        request.Headers.Add("X-CSRF-Token", csrf);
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

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-calendar-entries-api-" + Guid.NewGuid().ToString("N"));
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
