using Microsoft.Data.Sqlite;
using StoryForge.Calendar;

namespace StoryForge.Tests;

/// <summary>Calendar sync bindings, mapping tombstones, conflicts and outbox leases.</summary>
public sealed class CalendarStoreSyncTests
{
    private static readonly DateTimeOffset BaseTime = CalendarTestSupport.BaseTime;

    [Fact]
    public void Mapping_tombstones_stay_until_both_sides_agree_or_binding_is_removed_and_30_days_pass()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "calendar.db");
        var store = new CalendarStore(path);
        var fixture = CreateFixture(store, "org_sync", "s");
        var organizationId = fixture.Calendar.OrganizationId;
        var externalCalendarId = fixture.ExternalCalendarId;

        var mapping = store.CreateMapping(Mapping(
            organizationId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            "map_1",
            externalCalendarId));
        Assert.Equal(mapping, store.GetMapping(organizationId, "map_1"));
        Assert.Throws<CalendarConflictException>(() => store.CreateMapping(Mapping(
            organizationId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            "map_duplicate",
            externalCalendarId)));

        var localTombstone = BaseTime.AddDays(1);
        var oneSided = store.SetMappingTombstone(organizationId, "map_1", local: true, localTombstone);
        Assert.Equal(localTombstone, oneSided.LocalTombstoneAt);
        Assert.Null(oneSided.ExternalTombstoneAt);

        // One-sided tombstone on a live binding is kept, even long after 30 days.
        Assert.Equal(0, store.PurgeRetention(localTombstone.AddDays(31)).SyncMappings);
        Assert.NotNull(store.GetMapping(organizationId, "map_1"));

        var externalTombstone = BaseTime.AddDays(2);
        _ = store.SetMappingTombstone(organizationId, "map_1", local: false, externalTombstone);
        Assert.Equal(0, store.PurgeRetention(externalTombstone.AddDays(29)).SyncMappings);
        Assert.NotNull(store.GetMapping(organizationId, "map_1"));

        var purged = store.PurgeRetention(externalTombstone.AddDays(30).AddSeconds(1));
        Assert.Equal(1, purged.SyncMappings);
        Assert.Null(store.GetMapping(organizationId, "map_1"));

        // A one-sided tombstone is purged once the binding is gone and 30 days pass.
        var removedBindingMapping = store.CreateMapping(Mapping(
            organizationId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            "map_removed_binding",
            externalCalendarId,
            externalEventId: "ext_evt_2@google.com"));
        var removedTombstone = BaseTime.AddDays(3);
        _ = store.SetMappingTombstone(
            organizationId,
            removedBindingMapping.MappingId,
            local: true,
            removedTombstone);
        var secondEvent = store.CreateEvent(
            CalendarTestSupport.EventRecord(fixture.Calendar, eventId: "cevt_s_2"),
            BaseTime);
        var plainMapping = store.CreateMapping(Mapping(
            organizationId,
            fixture.Binding.BindingId,
            secondEvent.EventId,
            "map_plain_binding",
            externalCalendarId,
            externalEventId: "ext_evt_3@google.com"));
        _ = store.CreateConflict(Conflict(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            secondEvent.EventId,
            "conf_removed_binding"));
        _ = store.EnqueueOutbox(Outbox(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            secondEvent.EventId,
            "cout_removed_binding",
            "idem_removed_binding"));

        Assert.True(store.DeleteBinding(organizationId, fixture.Binding.BindingId));
        Assert.Null(store.GetMapping(organizationId, plainMapping.MappingId));
        Assert.Null(store.GetConflict(organizationId, "conf_removed_binding"));
        Assert.Null(store.GetOutbox(organizationId, "cout_removed_binding"));
        Assert.Empty(store.ListOutbox(organizationId));
        Assert.Empty(store.ListConflicts(organizationId));
        Assert.Equal(
            0,
            store.PurgeRetention(removedTombstone.AddDays(29)).SyncMappings);
        Assert.NotNull(store.GetMapping(organizationId, removedBindingMapping.MappingId));
        Assert.Equal(
            1,
            store.PurgeRetention(removedTombstone.AddDays(30).AddSeconds(1)).SyncMappings);
        Assert.Null(store.GetMapping(organizationId, removedBindingMapping.MappingId));
    }

    [Fact]
    public void Sync_writes_require_event_in_bound_calendar()
    {
        using var temp = new TempDirectory();
        var store = new CalendarStore(Path.Combine(temp.Path, "calendar.db"));
        var fixture = CreateFixture(store, "org_relation", "r");
        var organizationId = fixture.Calendar.OrganizationId;
        var otherCalendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: "cal_r_other"));
        var otherEvent = store.CreateEvent(
            CalendarTestSupport.EventRecord(otherCalendar, eventId: "cevt_r_other"),
            BaseTime);

        Assert.Throws<CalendarValidationException>(() => store.CreateMapping(Mapping(
            organizationId,
            fixture.Binding.BindingId,
            otherEvent.EventId,
            "map_wrong_calendar",
            fixture.ExternalCalendarId)));
        Assert.Throws<CalendarNotFoundException>(() => store.CreateMapping(Mapping(
            organizationId,
            fixture.Binding.BindingId,
            "cevt_missing",
            "map_missing_event",
            fixture.ExternalCalendarId)));
        Assert.Throws<CalendarValidationException>(() => store.CreateConflict(Conflict(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            otherEvent.EventId,
            "conf_wrong_calendar")));
        Assert.Throws<CalendarNotFoundException>(() => store.CreateConflict(Conflict(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            "cevt_missing",
            "conf_missing_event")));
        Assert.Throws<CalendarValidationException>(() => store.EnqueueOutbox(Outbox(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            otherEvent.EventId,
            "cout_wrong_calendar",
            "idem_wrong_calendar")));
        Assert.Throws<CalendarNotFoundException>(() => store.EnqueueOutbox(Outbox(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            "cevt_missing",
            "cout_missing_event",
            "idem_missing_event")));
        Assert.Empty(store.ListMappings(organizationId));
        Assert.Empty(store.ListConflicts(organizationId));
        Assert.Empty(store.ListOutbox(organizationId));
    }

    [Fact]
    public void Resolved_conflicts_are_retained_for_30_days_then_purged()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "calendar.db");
        var store = new CalendarStore(path);
        var fixture = CreateFixture(store, "org_conflict", "c");
        var organizationId = fixture.Calendar.OrganizationId;
        var open = store.CreateConflict(Conflict(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            "conf_1"));
        Assert.Single(store.ListConflicts(organizationId, CalendarSyncConflictState.Open));
        var resolvedAt = BaseTime.AddDays(1);
        var resolved = store.ResolveConflict(
            organizationId,
            open.ConflictId,
            CalendarSyncConflictState.ResolvedLocal,
            1,
            resolvedAt);
        Assert.Equal(CalendarSyncConflictState.ResolvedLocal, resolved.State);
        Assert.Equal(resolvedAt, resolved.ResolvedAt);
        Assert.Equal(2, resolved.Version);
        Assert.Empty(store.ListConflicts(organizationId, CalendarSyncConflictState.Open));
        Assert.Single(store.ListConflicts(organizationId, CalendarSyncConflictState.ResolvedLocal));
        Assert.Throws<CalendarConflictException>(() => store.ResolveConflict(
            organizationId,
            open.ConflictId,
            CalendarSyncConflictState.ResolvedExternal,
            2,
            resolvedAt.AddMinutes(1)));
        Assert.Throws<CalendarConflictException>(() => store.ResolveConflict(
            organizationId,
            open.ConflictId,
            CalendarSyncConflictState.ResolvedLocal,
            1,
            resolvedAt.AddMinutes(1)));

        Assert.Equal(0, store.PurgeRetention(resolvedAt.AddDays(29)).ResolvedConflicts);
        Assert.NotNull(store.GetConflict(organizationId, open.ConflictId));
        Assert.Equal(
            1,
            store.PurgeRetention(resolvedAt.AddDays(30).AddSeconds(1)).ResolvedConflicts);
        Assert.Null(store.GetConflict(organizationId, open.ConflictId));
    }

    [Fact]
    public async Task Outbox_leases_allow_one_claim_per_item_recover_expired_and_never_auto_claim_unknown()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "calendar.db");
        var storeA = new CalendarStore(path);
        var storeB = new CalendarStore(path);
        var fixture = CreateFixture(storeA, "org_outbox", "o");
        var organizationId = fixture.Calendar.OrganizationId;

        var outbox = storeA.EnqueueOutbox(Outbox(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            "cout_1",
            "idem-1"));
        Assert.Equal(CalendarSyncOutboxStatus.Pending, outbox.Status);
        Assert.Equal(
            outbox,
            storeA.EnqueueOutbox(Outbox(
                organizationId,
                fixture.Connection.ConnectionId,
                fixture.Binding.BindingId,
                fixture.Event.EventId,
                "cout_other_id",
                "idem-1")));
        Assert.Throws<CalendarConflictException>(() => storeA.EnqueueOutbox(Outbox(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            "cout_2",
            "idem-1") with
        {
            EventVersion = 2,
        }));

        var leaseTime = BaseTime.AddMinutes(1);
        var lease = TimeSpan.FromMinutes(2);
        var claims = await Task.WhenAll(
            Task.Run(() => storeA.ClaimDueOutbox("worker-a", leaseTime, lease)),
            Task.Run(() => storeB.ClaimDueOutbox("worker-b", leaseTime, lease)));
        var combined = claims.SelectMany(items => items).ToArray();
        var claimed = Assert.Single(combined);
        Assert.Equal("cout_1", claimed.OutboxId);
        Assert.Equal(CalendarSyncOutboxStatus.Dispatching, claimed.Status);
        Assert.Equal(1, claimed.Attempts);
        Assert.True(claimed.LeaseOwner is "worker-a" or "worker-b");
        var firstOwner = claimed.LeaseOwner!;
        var secondOwner = firstOwner == "worker-a" ? "worker-b" : "worker-a";
        var otherStore = firstOwner == "worker-a" ? storeB : storeA;

        Assert.Equal(claimed, storeA.GetOutbox(organizationId, "cout_1"));
        Assert.Empty(storeA.ClaimDueOutbox("worker-a", leaseTime.AddSeconds(30), lease));
        Assert.Null(otherStore.CompleteOutbox(
            organizationId,
            "cout_1",
            secondOwner,
            "ext_evt_1",
            leaseTime.AddSeconds(30)));
        Assert.Null(otherStore.FailOutbox(
            organizationId,
            "cout_1",
            secondOwner,
            "transient",
            leaseTime.AddMinutes(5),
            leaseTime.AddSeconds(30)));
        Assert.Null(otherStore.MarkOutboxUnknown(
            organizationId,
            "cout_1",
            secondOwner,
            "unknown",
            leaseTime.AddSeconds(30)));
        Assert.Equal(CalendarSyncOutboxStatus.Dispatching, storeA.GetOutbox(organizationId, "cout_1")!.Status);

        // The lease expires and another worker can reclaim the same item.
        var expiredAt = leaseTime.Add(lease);
        var reclaimed = Assert.Single(
            otherStore.ClaimDueOutbox(secondOwner, expiredAt, lease));
        Assert.Equal("cout_1", reclaimed.OutboxId);
        Assert.Equal(2, reclaimed.Attempts);
        Assert.Equal(secondOwner, reclaimed.LeaseOwner);
        Assert.Null(storeA.CompleteOutbox(
            organizationId,
            "cout_1",
            firstOwner,
            "ext_evt_1",
            expiredAt));

        var unknown = otherStore.MarkOutboxUnknown(
            organizationId,
            "cout_1",
            secondOwner,
            "network-timeout",
            expiredAt.AddSeconds(10));
        Assert.NotNull(unknown);
        Assert.Equal(CalendarSyncOutboxStatus.Unknown, unknown.Status);
        Assert.Null(unknown.LeaseOwner);
        Assert.Null(unknown.CompletedAt);
        Assert.Equal("network-timeout", unknown.LastErrorCode);
        Assert.Empty(storeA.ClaimDueOutbox("worker-c", expiredAt.AddDays(30), lease));
        Assert.Single(storeA.ListOutbox(organizationId, CalendarSyncOutboxStatus.Unknown));

        // Unknown does not block retention of terminal history, and unknown itself is kept.
        var retained = storeA.PurgeRetention(expiredAt.AddDays(31));
        Assert.Equal(0, retained.OutboxEntries);
        Assert.NotNull(storeA.GetOutbox(organizationId, "cout_1"));

        // A retryable failure returns the item to pending at nextAttemptAt.
        var retryItem = storeA.EnqueueOutbox(Outbox(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            "cout_2",
            "idem-2",
            nextAttemptAt: leaseTime));
        var retryLease = Assert.Single(
            storeA.ClaimDueOutbox("worker-c", leaseTime, lease));
        Assert.Equal(retryItem.OutboxId, retryLease.OutboxId);
        var retryAt = leaseTime.AddMinutes(5);
        var retried = storeA.FailOutbox(
            organizationId,
            retryItem.OutboxId,
            "worker-c",
            "rate-limit",
            retryAt,
            leaseTime.AddSeconds(5));
        Assert.NotNull(retried);
        Assert.Equal(CalendarSyncOutboxStatus.Pending, retried.Status);
        Assert.Equal(retryAt, retried.NextAttemptAt);
        Assert.Null(retried.CompletedAt);
        Assert.Equal("rate-limit", retried.LastErrorCode);
        Assert.Empty(storeA.ClaimDueOutbox("worker-c", retryAt.AddMinutes(-1), lease));
        var retriedLease = Assert.Single(
            storeA.ClaimDueOutbox("worker-c", retryAt, lease));
        Assert.Equal(2, retriedLease.Attempts);
        var completed = storeA.CompleteOutbox(
            organizationId,
            retryItem.OutboxId,
            "worker-c",
            "ext_evt_2@google.com",
            retryAt.AddSeconds(10));
        Assert.NotNull(completed);
        Assert.Equal(CalendarSyncOutboxStatus.Succeeded, completed.Status);
        Assert.Equal("ext_evt_2@google.com", completed.ExternalEventId);
        Assert.Equal(retryAt.AddSeconds(10), completed.CompletedAt);
        Assert.Null(storeA.CompleteOutbox(
            organizationId,
            retryItem.OutboxId,
            "worker-c",
            "ext_evt_2@google.com",
            retryAt.AddSeconds(11)));

        // A terminal failure is also history and is purged only after 30 days.
        var failedItem = storeA.EnqueueOutbox(Outbox(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            "cout_3",
            "idem-3",
            nextAttemptAt: leaseTime));
        var failedLease = Assert.Single(
            storeA.ClaimDueOutbox("worker-d", leaseTime, lease));
        Assert.Equal(failedItem.OutboxId, failedLease.OutboxId);
        var failedAt = leaseTime.AddSeconds(20);
        var failed = storeA.FailOutbox(
            organizationId,
            failedItem.OutboxId,
            "worker-d",
            "permanent",
            nextAttemptAt: null,
            failedAt);
        Assert.NotNull(failed);
        Assert.Equal(CalendarSyncOutboxStatus.Failed, failed.Status);
        Assert.Equal(failedAt, failed.CompletedAt);
        Assert.Null(storeA.ClaimDueOutbox("worker-d", failedAt.AddDays(30), lease)!.FirstOrDefault(
            item => item.OutboxId == failedItem.OutboxId));

        Assert.Equal(0, storeA.PurgeRetention(failedAt.AddDays(29)).OutboxEntries);
        Assert.NotNull(storeA.GetOutbox(organizationId, failedItem.OutboxId));
        Assert.NotNull(storeA.GetOutbox(organizationId, retryItem.OutboxId));

        var purged = storeA.PurgeRetention(retryAt.AddSeconds(10).AddDays(30).AddSeconds(1));
        Assert.Equal(2, purged.OutboxEntries);
        Assert.Null(storeA.GetOutbox(organizationId, failedItem.OutboxId));
        Assert.Null(storeA.GetOutbox(organizationId, retryItem.OutboxId));
        Assert.NotNull(storeA.GetOutbox(organizationId, "cout_1"));
    }

    [Fact]
    public void Sync_reads_and_writes_are_isolated_by_organization()
    {
        using var temp = new TempDirectory();
        var store = new CalendarStore(Path.Combine(temp.Path, "calendar.db"));
        var fixtureA = CreateFixture(store, "org_a", "a");
        var fixtureB = CreateFixture(store, "org_b", "b");
        var mappingA = store.CreateMapping(Mapping(
            "org_a",
            fixtureA.Binding.BindingId,
            fixtureA.Event.EventId,
            "map_iso_a",
            fixtureA.ExternalCalendarId));
        store.CreateMapping(Mapping(
            "org_b",
            fixtureB.Binding.BindingId,
            fixtureB.Event.EventId,
            "map_iso_b",
            fixtureB.ExternalCalendarId));
        var conflictA = store.CreateConflict(Conflict(
            "org_a",
            fixtureA.Connection.ConnectionId,
            fixtureA.Binding.BindingId,
            fixtureA.Event.EventId,
            "conf_iso_a"));
        store.CreateConflict(Conflict(
            "org_b",
            fixtureB.Connection.ConnectionId,
            fixtureB.Binding.BindingId,
            fixtureB.Event.EventId,
            "conf_iso_b"));
        _ = store.EnqueueOutbox(Outbox(
            "org_a",
            fixtureA.Connection.ConnectionId,
            fixtureA.Binding.BindingId,
            fixtureA.Event.EventId,
            "cout_iso_a",
            "idem_iso_a"));
        _ = store.EnqueueOutbox(Outbox(
            "org_b",
            fixtureB.Connection.ConnectionId,
            fixtureB.Binding.BindingId,
            fixtureB.Event.EventId,
            "cout_iso_b",
            "idem_iso_b"));

        Assert.Null(store.GetBinding("org_b", fixtureA.Binding.BindingId));
        Assert.Null(store.GetMapping("org_b", mappingA.MappingId));
        Assert.Null(store.GetConflict("org_b", conflictA.ConflictId));
        Assert.Null(store.GetOutbox("org_b", "cout_iso_a"));
        Assert.Null(store.GetConnection("org_b", fixtureA.Connection.ConnectionId));
        Assert.Empty(store.ListMappings("org_a", bindingId: fixtureB.Binding.BindingId));
        Assert.Empty(store.ListBindings("org_a", calendarId: fixtureB.Calendar.CalendarId));
        Assert.Single(store.ListMappings("org_a"));
        Assert.Single(store.ListMappings("org_b"));
        Assert.Single(store.ListConflicts("org_a"));
        Assert.Single(store.ListOutbox("org_a"));
        Assert.Throws<CalendarNotFoundException>(() => store.SetMappingTombstone(
            "org_b",
            mappingA.MappingId,
            local: true,
            BaseTime.AddDays(1)));
        Assert.False(store.DeleteBinding("org_b", fixtureA.Binding.BindingId));
    }

    private static CalendarSyncMappingRecord Mapping(
        string organizationId,
        string bindingId,
        string eventId,
        string mappingId,
        string externalCalendarId,
        string externalEventId = "ext_evt@google.com") =>
        new(
            mappingId,
            organizationId,
            bindingId,
            eventId,
            externalCalendarId,
            externalEventId,
            "ical-uid-1",
            "etag-1",
            BaseTime,
            1,
            new string('b', 64),
            null,
            null,
            BaseTime,
            BaseTime);

    private static CalendarSyncConflictRecord Conflict(
        string organizationId,
        string connectionId,
        string bindingId,
        string eventId,
        string conflictId) =>
        new(
            conflictId,
            organizationId,
            connectionId,
            bindingId,
            eventId,
            """["title","start"]""",
            1,
            new string('b', 64),
            "etag-1",
            new string('c', 64),
            CalendarSyncConflictState.Open,
            1,
            BaseTime,
            BaseTime,
            null);

    private static CalendarSyncOutboxRecord Outbox(
        string organizationId,
        string connectionId,
        string bindingId,
        string eventId,
        string outboxId,
        string idempotencyKey,
        DateTimeOffset? nextAttemptAt = null) =>
        new(
            outboxId,
            organizationId,
            connectionId,
            bindingId,
            eventId,
            1,
            CalendarSyncOutboxOperation.Upsert,
            idempotencyKey,
            CalendarSyncOutboxStatus.Pending,
            0,
            null,
            null,
            nextAttemptAt ?? BaseTime,
            null,
            null,
            BaseTime,
            BaseTime,
            null);

    private static Fixture CreateFixture(CalendarStore store, string organizationId, string suffix)
    {
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: $"cal_{suffix}"));
        var eventRecord = store.CreateEvent(
            CalendarTestSupport.EventRecord(calendar, eventId: $"cevt_{suffix}"),
            BaseTime);
        var connection = store.CreateConnection(new CalendarConnectionRecord(
            $"cconn_{suffix}",
            organizationId,
            $"user_owner_{suffix}",
            CalendarConnectionOwnerType.User,
            "google",
            CalendarConnectionStatus.Connected,
            $"vault://calendar/cconn_{suffix}",
            """["calendar.events"]""",
            "owner@example.com",
            1,
            BaseTime,
            BaseTime,
            null));
        var externalCalendarId = $"ext_cal_{suffix}@group.calendar.google.com";
        var binding = store.CreateBinding(new CalendarSyncBindingRecord(
            $"bind_{suffix}",
            organizationId,
            connection.ConnectionId,
            calendar.CalendarId,
            CalendarSyncBindingDirection.TwoWay,
            CalendarSyncBindingStatus.Active,
            externalCalendarId,
            "sync-token-1",
            """{"channelId":"ch1"}""",
            null,
            null,
            1,
            BaseTime,
            BaseTime));
        return new Fixture(calendar, eventRecord, connection, binding, externalCalendarId);
    }

    private sealed record Fixture(
        CalendarRecord Calendar,
        CalendarEventRecord Event,
        CalendarConnectionRecord Connection,
        CalendarSyncBindingRecord Binding,
        string ExternalCalendarId);

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-calendar-sync-" + Guid.NewGuid().ToString("N"));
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
