using Microsoft.Data.Sqlite;
using StoryForge.Calendar;

namespace StoryForge.Tests;

/// <summary>Calendar store migrations, scoping, lifecycle, retention and purge.</summary>
public sealed class CalendarStoreTests
{
    private static readonly DateTimeOffset BaseTime = CalendarTestSupport.BaseTime;

    private static readonly string[] ExpectedTables =
    [
        "platform_calendars",
        "platform_events",
        "platform_event_occurrences",
        "platform_event_participants",
        "platform_event_reminders",
        "platform_feeds",
        "platform_connections",
        "platform_sync_bindings",
        "platform_sync_mappings",
        "platform_sync_conflicts",
        "platform_sync_outbox",
    ];

    private static readonly string[] ExpectedIndexes =
    [
        "platform_calendars_org_scope_status",
        "platform_events_org_calendar_start_end",
        "platform_events_org_calendar_all_day",
        "platform_events_cancelled_retention",
        "platform_events_org_calendar_status",
        "platform_event_occurrences_event",
        "platform_event_occurrences_org",
        "platform_event_participants_org",
        "platform_event_reminders_org",
        "platform_feeds_token_selector",
        "platform_feeds_org_calendar_status",
        "platform_feeds_revoked_retention",
        "platform_connections_org_status",
        "platform_sync_bindings_connection_calendar",
        "platform_sync_bindings_org_calendar",
        "platform_sync_bindings_org_connection",
        "platform_sync_mappings_org_event",
        "platform_sync_mappings_tombstones",
        "platform_sync_conflicts_org_state",
        "platform_sync_conflicts_retention",
        "platform_sync_outbox_due",
        "platform_sync_outbox_binding_event",
        "platform_sync_outbox_org_status",
    ];

    [Fact]
    public void Migrations_create_all_tables_and_indexes_and_reapply_idempotently()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "calendar.db");
        var store = new CalendarStore(path);
        Assert.Equal(3, store.SchemaVersion);

        var migrations = store.AppliedMigrations();
        Assert.Equal([1, 2, 3], migrations.Select(item => item.Version));
        Assert.Equal(
            ["calendar_core", "calendar_feeds_and_connections", "calendar_sync_state"],
            migrations.Select(item => item.Name));

        var tables = QueryStrings(
            path,
            "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;");
        Assert.All(ExpectedTables, table => Assert.Contains(table, tables));
        var indexes = QueryStrings(
            path,
            "SELECT name FROM sqlite_master WHERE type = 'index' AND name LIKE 'platform_%';");
        Assert.All(ExpectedIndexes, index => Assert.Contains(index, indexes));
        Assert.Equal("ok", QueryScalar(path, "PRAGMA integrity_check;"));

        var organizationId = "org_schema";
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: "cal_keep"));
        store.CreateEvent(
            CalendarTestSupport.EventRecord(calendar, eventId: "cevt_keep"),
            BaseTime);

        store.Initialize();
        Assert.Equal(3, store.AppliedMigrations().Count);
        Assert.NotNull(store.GetCalendar(organizationId, "cal_keep"));
        Assert.NotNull(store.GetEvent(organizationId, "cevt_keep"));
        Assert.Equal("ok", QueryScalar(path, "PRAGMA integrity_check;"));
    }

    [Fact]
    public void Additive_v2_v3_upgrade_keeps_v1_rows_and_records_new_migrations()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "calendar.db");
        var store = new CalendarStore(path);
        var organizationId = "org_upgrade";
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: "cal_v1"));
        store.CreateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                eventId: "cevt_v1",
                participants:
                [
                    new CalendarParticipant(
                        "user_owner",
                        CalendarParticipantRole.Organizer,
                        CalendarParticipantResponse.Accepted),
                ],
                reminders: [new CalendarReminder(10)]),
            BaseTime);

        using (var connection = new SqliteConnection(
                   new SqliteConnectionStringBuilder
                   {
                       DataSource = path,
                       Pooling = false,
                   }.ToString()))
        {
            connection.Open();
            using var command = connection.CreateCommand();
            command.CommandText = """
                DROP TABLE platform_sync_outbox;
                DROP TABLE platform_sync_conflicts;
                DROP TABLE platform_sync_mappings;
                DROP TABLE platform_sync_bindings;
                DROP TABLE platform_connections;
                DROP TABLE platform_feeds;
                DELETE FROM schema_migrations WHERE version >= 2;
                """;
            command.ExecuteNonQuery();
        }

        var upgraded = new CalendarStore(path);
        Assert.Equal([1, 2, 3], upgraded.AppliedMigrations().Select(item => item.Version));
        var tables = QueryStrings(
            path,
            "SELECT name FROM sqlite_master WHERE type = 'table' ORDER BY name;");
        Assert.All(ExpectedTables, table => Assert.Contains(table, tables));

        var kept = upgraded.GetEvent(organizationId, "cevt_v1");
        Assert.NotNull(kept);
        Assert.Equal("Team sync", kept.Title);
        Assert.Equal([10], kept.Reminders.Select(item => item.MinutesBeforeStart));
        Assert.Equal("user_owner", Assert.Single(kept.Participants).UserId);

        var feed = CreateFeed(organizationId, calendar.CalendarId, "feed_upgrade");
        Assert.Equal("feed_upgrade", upgraded.CreateFeed(feed).FeedId);
    }

    [Fact]
    public void Organization_and_scope_isolation_is_enforced_on_every_read_and_write()
    {
        using var temp = new TempDirectory();
        var store = new CalendarStore(Path.Combine(temp.Path, "calendar.db"));
        var sharedA = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: "org_a",
                calendarId: "cal_a"));
        var personalA = store.CreateCalendar(
            CalendarTestSupport.PersonalCalendar(
                organizationId: "org_a",
                calendarId: "cal_a_personal"));
        var sharedB = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: "org_b",
                calendarId: "cal_b"));
        var eventA = store.CreateEvent(
            CalendarTestSupport.EventRecord(sharedA, eventId: "cevt_a"),
            BaseTime);
        store.CreateEvent(
            CalendarTestSupport.EventRecord(sharedB, eventId: "cevt_b"),
            BaseTime);
        _ = personalA;

        Assert.Equal(["cal_a", "cal_a_personal"], store.ListCalendars("org_a").Select(item => item.CalendarId));
        Assert.Equal(["cal_b"], store.ListCalendars("org_b").Select(item => item.CalendarId));
        Assert.Null(store.GetCalendar("org_b", "cal_a"));
        Assert.Null(store.GetEvent("org_b", "cevt_a", includeCancelled: true));
        Assert.Null(store.GetEvent("org_a", "cevt_b", includeCancelled: true));
        Assert.Equal(["cevt_a"], store.ListEvents("org_a").Select(item => item.EventId));
        Assert.Empty(store.ListEvents("org_a", calendarId: "cal_b"));
        Assert.False(store.DeleteCalendar("org_b", "cal_a", BaseTime));

        var crossOrgUpdate = CalendarTestSupport.EventRecord(
            sharedA,
            eventId: "cevt_a",
            title: "Moved",
            sequence: 1,
            version: 2,
            updatedAt: BaseTime.AddDays(1)) with
        {
            OrganizationId = "org_b",
        };
        Assert.Throws<CalendarNotFoundException>(() => store.UpdateEvent(crossOrgUpdate, BaseTime.AddDays(1)));
        var crossOrgCalendarEvent = CalendarTestSupport.EventRecord(
            sharedA,
            eventId: "cevt_cross") with
        {
            OrganizationId = "org_b",
        };
        Assert.Throws<CalendarNotFoundException>(() => store.CreateEvent(
            crossOrgCalendarEvent,
            BaseTime));
        Assert.Equal(
            "Team sync",
            store.GetEvent("org_a", eventA.EventId)!.Title);
    }

    [Fact]
    public void Directory_port_checks_active_organizations_users_and_project_ownership()
    {
        using var temp = new TempDirectory();
        var directory = new FakeDirectory();
        directory.Organizations.Add("org_active");
        directory.Users.Add(("org_active", "user_owner"));
        directory.Projects.Add(("org_active", "proj_ok"));
        var store = new CalendarStore(Path.Combine(temp.Path, "calendar.db"), directory);

        var personal = store.CreateCalendar(
            CalendarTestSupport.PersonalCalendar(
                organizationId: "org_active",
                calendarId: "cal_personal_ok"));
        Assert.Equal(CalendarScope.Personal, personal.Scope);
        Assert.Throws<CalendarValidationException>(() => store.CreateCalendar(
            CalendarTestSupport.PersonalCalendar(
                organizationId: "org_missing",
                calendarId: "cal_missing")));
        Assert.Throws<CalendarValidationException>(() => store.CreateCalendar(
            CalendarTestSupport.PersonalCalendar(
                organizationId: "org_active",
                ownerUserId: "user_missing",
                calendarId: "cal_missing_user")));
        Assert.Throws<CalendarValidationException>(() => store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                scope: CalendarScope.Project,
                projectId: "proj_other",
                organizationId: "org_active",
                calendarId: "cal_wrong_project")));
        Assert.Throws<CalendarValidationException>(() => store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                scope: CalendarScope.Organization,
                organizationId: "org_missing",
                calendarId: "cal_inactive_org")));
        var project = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                scope: CalendarScope.Project,
                projectId: "proj_ok",
                organizationId: "org_active",
                calendarId: "cal_project_ok"));
        Assert.Equal("proj_ok", project.ProjectId);

        directory.Organizations.Add("org_other");
        directory.Users.Add(("org_other", "user_other"));
        var other = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: "org_other",
                calendarId: "cal_other"));
        Assert.Throws<CalendarValidationException>(() => store.CreateEvent(
            CalendarTestSupport.EventRecord(other, eventId: "cevt_bad_organizer"),
            BaseTime));
        Assert.Throws<CalendarValidationException>(() => store.CreateEvent(
            CalendarTestSupport.EventRecord(
                other,
                eventId: "cevt_bad_participant",
                organizerUserId: "user_other",
                participants:
                [
                    new CalendarParticipant(
                        "user_missing",
                        CalendarParticipantRole.Attendee,
                        CalendarParticipantResponse.Pending),
                ]),
            BaseTime));
        var eventRecord = store.CreateEvent(
            CalendarTestSupport.EventRecord(
                other,
                eventId: "cevt_ok",
                organizerUserId: "user_other"),
            BaseTime);
        Assert.Equal("cevt_ok", eventRecord.EventId);

        directory.Organizations.Remove("org_active");
        Assert.Throws<CalendarValidationException>(() => store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                scope: CalendarScope.Organization,
                organizationId: "org_active",
                calendarId: "cal_removed_org")));
    }

    [Fact]
    public void Events_round_trip_children_overrides_and_version_conflicts()
    {
        using var temp = new TempDirectory();
        var store = new CalendarStore(Path.Combine(temp.Path, "calendar.db"));
        const string organizationId = "org_events";
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: "cal_events"));
        var start = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        var rule = new CalendarRecurrenceRule(
            CalendarRecurrenceFrequency.Daily,
            1,
            [],
            4,
            null);
        var exceptions = new[]
        {
            new CalendarOccurrenceException(
                "cevt_series",
                "20260302T090000",
                CalendarOccurrenceExceptionAction.Cancelled),
            new CalendarOccurrenceException(
                "cevt_series",
                "20260303T090000",
                CalendarOccurrenceExceptionAction.Modified,
                new CalendarEventTime.Timed(
                    new DateTimeOffset(2026, 3, 3, 14, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2026, 3, 3, 15, 0, 0, TimeSpan.Zero)),
                Title: "Moved occurrence",
                Reminders: [new CalendarReminder(15)]),
        };
        var participants = new[]
        {
            new CalendarParticipant(
                "user_owner",
                CalendarParticipantRole.Organizer,
                CalendarParticipantResponse.Accepted),
            new CalendarParticipant(
                "user_other",
                CalendarParticipantRole.Attendee,
                CalendarParticipantResponse.Pending),
        };
        var reminders = new[] { new CalendarReminder(10), new CalendarReminder(0) };
        var created = store.CreateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                eventId: "cevt_series",
                title: "Daily series",
                time: new CalendarEventTime.Timed(start, start.AddHours(1)),
                recurrence: rule,
                exceptions: exceptions,
                participants: participants,
                reminders: reminders),
            BaseTime);

        var stored = store.GetEvent(organizationId, created.EventId)!;
        Assert.Equal(created.EventId, stored.EventId);
        Assert.Equal(created.Title, stored.Title);
        Assert.Equal(created.Time, stored.Time);
        Assert.Equal(created.Recurrence, stored.Recurrence);
        Assert.Equal(created.Sequence, stored.Sequence);
        Assert.Equal(created.Version, stored.Version);
        Assert.Equal(created.CreatedAt, stored.CreatedAt);
        Assert.Equal(created.UpdatedAt, stored.UpdatedAt);
        Assert.Equal(created.Participants, stored.Participants);
        Assert.Equal(created.Reminders, stored.Reminders);
        Assert.Equal(2, stored.Exceptions.Count);
        var storedCancelled = Assert.Single(
            stored.Exceptions,
            item => item.OccurrenceKey == "20260302T090000");
        Assert.Equal(CalendarOccurrenceExceptionAction.Cancelled, storedCancelled.Action);
        Assert.Null(storedCancelled.ReplacementTime);
        Assert.Null(storedCancelled.Reminders);
        var storedModified = Assert.Single(
            stored.Exceptions,
            item => item.OccurrenceKey == "20260303T090000");
        Assert.Equal(CalendarOccurrenceExceptionAction.Modified, storedModified.Action);
        Assert.Equal("Moved occurrence", storedModified.Title);
        Assert.Equal(
            new CalendarEventTime.Timed(
                new DateTimeOffset(2026, 3, 3, 14, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 3, 3, 15, 0, 0, TimeSpan.Zero)),
            storedModified.ReplacementTime);
        Assert.Equal([15], storedModified.Reminders!.Select(item => item.MinutesBeforeStart));
        Assert.Equal(2, stored.Participants.Count);
        Assert.Equal([0, 10], stored.Reminders.Select(item => item.MinutesBeforeStart));

        var expansion = CalendarRecurrenceExpander.Expand(
            calendar,
            stored,
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 5, 0, 0, 0, TimeSpan.Zero));
        Assert.False(expansion.Truncated);
        Assert.Equal(3, expansion.Occurrences.Count);
        Assert.DoesNotContain(
            expansion.Occurrences,
            item => item.OccurrenceKey == "20260302T090000");
        var moved = Assert.Single(
            expansion.Occurrences,
            item => item.OccurrenceKey == "20260303T090000");
        Assert.True(moved.IsOverride);
        Assert.Equal(
            new CalendarEventTime.Timed(
                new DateTimeOffset(2026, 3, 3, 14, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2026, 3, 3, 15, 0, 0, TimeSpan.Zero)),
            moved.Time);

        var updateTime = BaseTime.AddDays(1);
        var updated = store.UpdateEvent(
            stored with
            {
                Title = "Updated series",
                Exceptions = [],
                Participants =
                [
                    new CalendarParticipant(
                        "user_owner",
                        CalendarParticipantRole.Organizer,
                        CalendarParticipantResponse.Accepted),
                ],
                Reminders = [new CalendarReminder(5)],
                Sequence = 1,
                Version = 2,
                UpdatedAt = updateTime,
            },
            updateTime);
        Assert.Equal(2, updated.Version);
        Assert.Equal(1, updated.Sequence);
        var replaced = store.GetEvent(organizationId, "cevt_series")!;
        Assert.Empty(replaced.Exceptions);
        Assert.Equal("user_owner", Assert.Single(replaced.Participants).UserId);
        Assert.Equal([5], replaced.Reminders.Select(item => item.MinutesBeforeStart));
        Assert.Equal(
            "Updated series",
            replaced.Title);

        Assert.Throws<CalendarConflictException>(() => store.UpdateEvent(
            replaced with
            {
                Sequence = 2,
                Version = 2,
                UpdatedAt = updateTime.AddMinutes(1),
            },
            updateTime.AddMinutes(1)));
        Assert.Throws<CalendarValidationException>(() => store.UpdateEvent(
            replaced with
            {
                Sequence = 3,
                Version = 3,
                UpdatedAt = updateTime.AddMinutes(1),
            },
            updateTime.AddMinutes(1)));
        Assert.Throws<CalendarValidationException>(() => store.UpdateEvent(
            replaced with
            {
                Status = CalendarEventStatus.Cancelled,
                CancelledAt = updateTime.AddMinutes(1),
                Sequence = 2,
                Version = 3,
                UpdatedAt = updateTime.AddMinutes(1),
            },
            updateTime.AddMinutes(1)));
        Assert.Throws<CalendarValidationException>(() => store.UpdateEvent(
            replaced with
            {
                CreatedAt = BaseTime.AddMinutes(1),
                Sequence = 2,
                Version = 3,
                UpdatedAt = updateTime.AddMinutes(1),
            },
            updateTime.AddMinutes(1)));

        var cancelTime = BaseTime.AddDays(3);
        var cancelled = store.CancelEvent(organizationId, "cevt_series", 2, cancelTime);
        Assert.Equal(CalendarEventStatus.Cancelled, cancelled.Status);
        Assert.Equal(3, cancelled.Version);
        Assert.Equal(2, cancelled.Sequence);
        Assert.Equal(cancelTime, cancelled.CancelledAt);
        Assert.Throws<CalendarConflictException>(() => store.UpdateEvent(
            cancelled with
            {
                Status = CalendarEventStatus.Confirmed,
                CancelledAt = null,
                Sequence = 3,
                Version = 4,
                UpdatedAt = cancelTime.AddMinutes(1),
            },
            cancelTime.AddMinutes(1)));
        Assert.Throws<CalendarValidationException>(() => store.CreateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                eventId: "cevt_cancelled_new",
                status: CalendarEventStatus.Cancelled,
                cancelledAt: cancelTime),
            cancelTime));
        Assert.Null(store.GetEvent(organizationId, "cevt_series"));
        var hidden = Assert.Single(
            store.ListEvents(organizationId, includeCancelled: true),
            item => item.EventId == "cevt_series");
        Assert.Equal(CalendarEventStatus.Cancelled, hidden.Status);
        Assert.Empty(store.ListEvents(organizationId));
        var repeated = store.CancelEvent(organizationId, "cevt_series", 3, cancelTime.AddMinutes(1));
        Assert.Equal(cancelled.Status, repeated.Status);
        Assert.Equal(cancelled.Version, repeated.Version);
        Assert.Equal(cancelled.Sequence, repeated.Sequence);
        Assert.Equal(cancelled.CancelledAt, repeated.CancelledAt);
        Assert.Equal(cancelled.UpdatedAt, repeated.UpdatedAt);
        Assert.Equal(cancelled.Title, repeated.Title);
        Assert.Throws<CalendarConflictException>(() =>
            store.CancelEvent(organizationId, "cevt_series", 2, cancelTime));
    }

    [Fact]
    public void Calendar_archive_and_delete_lifecycle_revokes_feeds_and_removes_children_and_bindings()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "calendar.db");
        var store = new CalendarStore(path);
        const string organizationId = "org_lifecycle";
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: "cal_lifecycle"));
        var feed = store.CreateFeed(CreateFeed(
            organizationId,
            calendar.CalendarId,
            "feed_lifecycle",
            "selector_lifecycle"));
        _ = store.CreateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                eventId: "cevt_lifecycle",
                participants:
                [
                    new CalendarParticipant(
                        "user_owner",
                        CalendarParticipantRole.Organizer,
                        CalendarParticipantResponse.Accepted),
                ],
                reminders: [new CalendarReminder(10)]),
            BaseTime);
        var connection = store.CreateConnection(CreateConnection(
            organizationId,
            "cconn_lifecycle"));
        _ = store.CreateBinding(CreateBinding(
            organizationId,
            connection.ConnectionId,
            calendar.CalendarId,
            "bind_lifecycle",
            "ext_cal_lifecycle@group.calendar.google.com"));

        var archiveTime = BaseTime.AddDays(1);
        Assert.Throws<CalendarValidationException>(() => store.UpdateCalendar(
            calendar with
            {
                Status = CalendarStatus.Archived,
                Version = 2,
                UpdatedAt = archiveTime,
            }));
        Assert.Throws<CalendarValidationException>(() => store.UpdateCalendar(
            calendar with
            {
                Scope = CalendarScope.Personal,
                OwnerUserId = "user_owner",
                Version = 2,
                UpdatedAt = archiveTime,
            }));
        var archived = store.ArchiveCalendar(organizationId, calendar.CalendarId, 1, archiveTime);
        Assert.Equal(CalendarStatus.Archived, archived.Status);
        Assert.Equal(2, archived.Version);
        var archivedFeed = store.GetFeed(organizationId, feed.FeedId)!;
        Assert.Equal(CalendarFeedStatus.Revoked, archivedFeed.Status);
        Assert.Equal(archiveTime, archivedFeed.RevokedAt);
        Assert.Equal(2, archivedFeed.Version);
        Assert.NotNull(store.GetEvent(organizationId, "cevt_lifecycle"));
        Assert.Throws<CalendarValidationException>(() => store.CreateEvent(
            CalendarTestSupport.EventRecord(calendar, eventId: "cevt_archived_new"),
            archiveTime.AddMinutes(1)));
        Assert.Throws<CalendarValidationException>(() => store.UpdateEvent(
            store.GetEvent(organizationId, "cevt_lifecycle")! with
            {
                Sequence = 1,
                Version = 2,
                UpdatedAt = archiveTime.AddMinutes(1),
            },
            archiveTime.AddMinutes(1)));
        Assert.Throws<CalendarValidationException>(() => store.CancelEvent(
            organizationId,
            "cevt_lifecycle",
            1,
            archiveTime.AddMinutes(1)));
        Assert.Throws<CalendarValidationException>(() => store.CreateFeed(CreateFeed(
            organizationId,
            calendar.CalendarId,
            "feed_archived",
            "selector_archived")));
        Assert.Throws<CalendarValidationException>(() => store.UpdateCalendar(
            archived with
            {
                Status = CalendarStatus.Active,
                Version = 3,
                UpdatedAt = archiveTime.AddMinutes(1),
            }));
        Assert.Throws<CalendarValidationException>(() => store.UpdateCalendar(
            archived with
            {
                Name = "Renamed archived",
                Version = 3,
                UpdatedAt = archiveTime.AddMinutes(1),
            }));
        var archivedAgain = store.ArchiveCalendar(organizationId, calendar.CalendarId, 2, archiveTime.AddMinutes(1));
        Assert.Equal(2, archivedAgain.Version);

        var unarchived = store.UnarchiveCalendar(organizationId, calendar.CalendarId, 2, archiveTime.AddHours(1));
        Assert.Equal(CalendarStatus.Active, unarchived.Status);
        Assert.Equal(3, unarchived.Version);
        var activeAgain = store.CreateFeed(CreateFeed(
            organizationId,
            calendar.CalendarId,
            "feed_lifecycle_2",
            "selector_lifecycle_2"));
        Assert.Equal(CalendarFeedStatus.Active, activeAgain.Status);

        var externalCalendarId = "ext_cal_lifecycle@group.calendar.google.com";
        _ = store.CreateMapping(CreateMapping(
            organizationId,
            "bind_lifecycle",
            "cevt_lifecycle",
            "map_lifecycle",
            externalCalendarId));
        _ = store.CreateConflict(CreateConflict(
            organizationId,
            connection.ConnectionId,
            "bind_lifecycle",
            "cevt_lifecycle",
            "conf_lifecycle"));
        _ = store.EnqueueOutbox(CreateOutbox(
            organizationId,
            connection.ConnectionId,
            "bind_lifecycle",
            "cevt_lifecycle",
            "cout_lifecycle",
            "idem_lifecycle"));

        var deleteTime = BaseTime.AddDays(2);
        Assert.True(store.DeleteCalendar(organizationId, calendar.CalendarId, deleteTime));
        Assert.Null(store.GetCalendar(organizationId, calendar.CalendarId));
        Assert.Null(store.GetEvent(organizationId, "cevt_lifecycle", includeCancelled: true));
        Assert.Empty(store.ListBindings(organizationId));
        Assert.Empty(store.ListOutbox(organizationId));
        Assert.Empty(store.ListConflicts(organizationId));
        Assert.Null(store.GetMapping(organizationId, "map_lifecycle"));
        var revokedOnDelete = store.GetFeed(organizationId, activeAgain.FeedId)!;
        Assert.Equal(CalendarFeedStatus.Revoked, revokedOnDelete.Status);
        Assert.Equal(deleteTime, revokedOnDelete.RevokedAt);
        Assert.Equal(2, revokedOnDelete.Version);
        Assert.Equal(
            0,
            QueryLong(path, "SELECT COUNT(*) FROM platform_event_reminders WHERE event_id = 'cevt_lifecycle';"));
        Assert.Equal(
            0,
            QueryLong(path, "SELECT COUNT(*) FROM platform_event_participants WHERE event_id = 'cevt_lifecycle';"));
        Assert.NotNull(store.GetConnection(organizationId, connection.ConnectionId));
        Assert.False(store.DeleteCalendar(organizationId, calendar.CalendarId, deleteTime.AddMinutes(1)));
    }

    [Fact]
    public void Cancelled_events_are_retained_for_30_days_then_purged_with_children()
    {
        Assert.Equal(30, CalendarRetention.CancelledEventTombstoneDays);
        Assert.Equal(30, CalendarRetention.RevokedFeedRetentionDays);
        Assert.Equal(30, CalendarRetention.ResolvedConflictRetentionDays);
        Assert.Equal(30, CalendarRetention.SyncMappingTombstoneMinimumDays);
        Assert.Equal(30, CalendarRetention.OutboxHistoryRetentionDays);

        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "calendar.db");
        var store = new CalendarStore(path);
        const string organizationId = "org_retention";
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: "cal_retention"));
        store.CreateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                eventId: "cevt_cancel",
                participants:
                [
                    new CalendarParticipant(
                        "user_owner",
                        CalendarParticipantRole.Organizer,
                        CalendarParticipantResponse.Accepted),
                ],
                reminders: [new CalendarReminder(10)]),
            BaseTime);
        store.CreateEvent(
            CalendarTestSupport.EventRecord(calendar, eventId: "cevt_active"),
            BaseTime);
        var cancelTime = BaseTime.AddDays(1);
        _ = store.CancelEvent(organizationId, "cevt_cancel", 1, cancelTime);

        var before = store.PurgeRetention(cancelTime.AddDays(29));
        Assert.Equal(0, before.CancelledEvents);
        Assert.NotNull(store.GetEvent(organizationId, "cevt_cancel", includeCancelled: true));
        Assert.Equal(
            1,
            QueryLong(
                path,
                "SELECT COUNT(*) FROM platform_event_reminders WHERE event_id = 'cevt_cancel';"));

        var after = store.PurgeRetention(cancelTime.AddDays(30).AddSeconds(1));
        Assert.Equal(1, after.CancelledEvents);
        Assert.Null(store.GetEvent(organizationId, "cevt_cancel", includeCancelled: true));
        Assert.Equal(
            0,
            QueryLong(path, "SELECT COUNT(*) FROM platform_event_reminders WHERE event_id = 'cevt_cancel';"));
        Assert.Equal(
            0,
            QueryLong(path, "SELECT COUNT(*) FROM platform_event_participants WHERE event_id = 'cevt_cancel';"));
        Assert.Equal(
            0,
            QueryLong(path, "SELECT COUNT(*) FROM platform_event_occurrences WHERE event_id = 'cevt_cancel';"));
        Assert.NotNull(store.GetEvent(organizationId, "cevt_active"));
    }

    [Fact]
    public void Revoked_feeds_are_hidden_after_revoke_then_purged_after_30_days()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "calendar.db");
        var store = new CalendarStore(path);
        const string organizationId = "org_feeds";
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: "cal_feeds"));
        var active = store.CreateFeed(CreateFeed(organizationId, calendar.CalendarId, "feed_active", "selector_active"));
        var revoked = store.CreateFeed(CreateFeed(organizationId, calendar.CalendarId, "feed_revoked", "selector_revoked"));
        Assert.Equal(CalendarFeedStatus.Active, active.Status);

        var revokedAt = BaseTime.AddDays(1);
        var afterRevoke = store.RevokeFeed(organizationId, revoked.FeedId, 1, revokedAt);
        Assert.Equal(CalendarFeedStatus.Revoked, afterRevoke.Status);
        Assert.Equal(revokedAt, afterRevoke.RevokedAt);
        Assert.Equal(2, afterRevoke.Version);
        Assert.Equal(
            "feed_active",
            Assert.Single(store.ListFeeds(organizationId, status: CalendarFeedStatus.Active)).FeedId);
        Assert.Equal(
            "feed_revoked",
            Assert.Single(store.ListFeeds(organizationId, status: CalendarFeedStatus.Revoked)).FeedId);
        Assert.NotNull(store.GetFeed(organizationId, "feed_revoked"));

        Assert.Equal(0, store.PurgeRetention(revokedAt.AddDays(29)).RevokedFeeds);
        Assert.NotNull(store.GetFeed(organizationId, "feed_revoked"));

        var later = store.PurgeRetention(revokedAt.AddDays(30).AddSeconds(1));
        Assert.Equal(1, later.RevokedFeeds);
        Assert.Null(store.GetFeed(organizationId, "feed_revoked"));
        Assert.NotNull(store.GetFeed(organizationId, "feed_active"));
        Assert.Throws<CalendarNotFoundException>(() =>
            store.RevokeFeed(organizationId, revoked.FeedId, 2, revokedAt));
    }

    [Fact]
    public void Organization_purge_removes_all_rows_and_secret_references_and_keeps_other_organizations()
    {
        using var temp = new TempDirectory();
        var path = Path.Combine(temp.Path, "calendar.db");
        var store = new CalendarStore(path);
        var fixtureA = CreateSyncFixture(store, "org_a", "a");
        StoreAllSyncRows(store, fixtureA, "a");
        var fixtureB = CreateSyncFixture(store, "org_b", "b");
        StoreAllSyncRows(store, fixtureB, "b");
        Assert.Equal(
            2,
            QueryLong(
                path,
                "SELECT COUNT(*) FROM platform_connections WHERE secret_reference LIKE 'vault://%';"));

        var removed = store.PurgeOrganization("org_a");
        Assert.True(removed > 0);
        Assert.Empty(store.ListCalendars("org_a"));
        Assert.Empty(store.ListEvents("org_a", includeCancelled: true));
        Assert.Empty(store.ListFeeds("org_a"));
        Assert.Empty(store.ListConnections("org_a"));
        Assert.Empty(store.ListBindings("org_a"));
        Assert.Empty(store.ListMappings("org_a"));
        Assert.Empty(store.ListConflicts("org_a"));
        Assert.Empty(store.ListOutbox("org_a"));
        foreach (var table in ExpectedTables)
        {
            Assert.Equal(
                0,
                QueryLong(
                    path,
                    $"SELECT COUNT(*) FROM {table} WHERE organization_id = 'org_a';"));
        }

        Assert.Equal(
            1,
            QueryLong(
                path,
                "SELECT COUNT(*) FROM platform_connections WHERE secret_reference LIKE 'vault://%';"));
        Assert.NotEmpty(store.ListCalendars("org_b"));
        Assert.NotEmpty(store.ListEvents("org_b", includeCancelled: true));
        Assert.NotEmpty(store.ListFeeds("org_b"));
        Assert.NotEmpty(store.ListConnections("org_b"));
        Assert.NotEmpty(store.ListBindings("org_b"));
        Assert.NotEmpty(store.ListMappings("org_b"));
        Assert.NotEmpty(store.ListConflicts("org_b"));
        Assert.NotEmpty(store.ListOutbox("org_b"));

        var purgedAll = store.PurgeAllData();
        Assert.True(purgedAll > 0);
        foreach (var table in ExpectedTables)
        {
            Assert.Equal(0, QueryLong(path, $"SELECT COUNT(*) FROM {table};"));
        }

        Assert.Empty(store.ListCalendars("org_b"));
    }

    private static CalendarFeedRecord CreateFeed(
        string organizationId,
        string calendarId,
        string feedId = "feed_1",
        string selector = "selector_1") =>
        new(
            feedId,
            organizationId,
            calendarId,
            CalendarScope.Organization,
            "user_owner",
            """["title","start","location"]""",
            selector,
            new string('a', 64),
            1,
            CalendarFeedStatus.Active,
            BaseTime,
            null,
            null,
            BaseTime,
            1);

    private static CalendarFeedRecord CreatePersonalFeed(
        string organizationId,
        string calendarId,
        string feedId,
        string selector) =>
        CreateFeed(organizationId, calendarId, feedId, selector) with
        {
            Scope = CalendarScope.Personal,
        };

    private static CalendarConnectionRecord CreateConnection(
        string organizationId,
        string connectionId,
        string ownerUserId = "user_owner") =>
        new(
            connectionId,
            organizationId,
            ownerUserId,
            CalendarConnectionOwnerType.User,
            "google",
            CalendarConnectionStatus.Connected,
            "vault://calendar/" + connectionId,
            """["calendar.events"]""",
            "owner@example.com",
            1,
            BaseTime,
            BaseTime,
            null);

    private static CalendarSyncBindingRecord CreateBinding(
        string organizationId,
        string connectionId,
        string calendarId,
        string bindingId,
        string externalCalendarId) =>
        new(
            bindingId,
            organizationId,
            connectionId,
            calendarId,
            CalendarSyncBindingDirection.TwoWay,
            CalendarSyncBindingStatus.Active,
            externalCalendarId,
            "sync-token-1",
            """{"channelId":"ch1"}""",
            null,
            null,
            1,
            BaseTime,
            BaseTime);

    private static CalendarSyncMappingRecord CreateMapping(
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

    private static CalendarSyncConflictRecord CreateConflict(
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

    private static CalendarSyncOutboxRecord CreateOutbox(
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

    private static SyncFixture CreateSyncFixture(
        CalendarStore store,
        string organizationId,
        string suffix)
    {
        var calendar = store.CreateCalendar(
            CalendarTestSupport.SharedCalendar(
                organizationId: organizationId,
                calendarId: $"cal_{suffix}"));
        var eventRecord = store.CreateEvent(
            CalendarTestSupport.EventRecord(calendar, eventId: $"cevt_{suffix}"),
            BaseTime);
        var connection = store.CreateConnection(CreateConnection(
            organizationId,
            $"cconn_{suffix}",
            $"user_owner_{suffix}"));
        var externalCalendarId = $"ext_cal_{suffix}@group.calendar.google.com";
        var binding = store.CreateBinding(CreateBinding(
            organizationId,
            connection.ConnectionId,
            calendar.CalendarId,
            $"bind_{suffix}",
            externalCalendarId));
        return new SyncFixture(calendar, eventRecord, connection, binding, externalCalendarId);
    }

    private static void StoreAllSyncRows(CalendarStore store, SyncFixture fixture, string suffix)
    {
        var organizationId = fixture.Calendar.OrganizationId;
        _ = store.CreateFeed(CreateFeed(
            organizationId,
            fixture.Calendar.CalendarId,
            $"feed_{suffix}",
            $"selector_{suffix}"));
        store.CreateMapping(CreateMapping(
            organizationId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            $"map_{suffix}",
            fixture.ExternalCalendarId));
        store.CreateConflict(CreateConflict(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            $"conf_{suffix}"));
        store.EnqueueOutbox(CreateOutbox(
            organizationId,
            fixture.Connection.ConnectionId,
            fixture.Binding.BindingId,
            fixture.Event.EventId,
            $"cout_{suffix}",
            $"idem_{suffix}"));
    }

    private sealed record SyncFixture(
        CalendarRecord Calendar,
        CalendarEventRecord Event,
        CalendarConnectionRecord Connection,
        CalendarSyncBindingRecord Binding,
        string ExternalCalendarId);

    private sealed class FakeDirectory : ICalendarDirectoryPort
    {
        public HashSet<string> Organizations { get; } = new(StringComparer.Ordinal);

        public HashSet<(string OrganizationId, string UserId)> Users { get; } = [];

        public HashSet<(string OrganizationId, string ProjectId)> Projects { get; } = [];

        public bool IsActiveOrganization(string organizationId) =>
            Organizations.Contains(organizationId);

        public bool IsActiveOrganizationUser(string organizationId, string userId) =>
            Organizations.Contains(organizationId) && Users.Contains((organizationId, userId));

        public bool ProjectBelongsToOrganization(string organizationId, string projectId) =>
            Organizations.Contains(organizationId) && Projects.Contains((organizationId, projectId));
    }

    private static List<string> QueryStrings(string path, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var rows = new List<string>();
        while (reader.Read())
        {
            rows.Add(reader.GetString(0));
        }

        return rows;
    }

    private static string QueryScalar(string path, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToString(command.ExecuteScalar()) ?? string.Empty;
    }

    private static long QueryLong(string path, string sql)
    {
        using var connection = new SqliteConnection(
            new SqliteConnectionStringBuilder
            {
                DataSource = path,
                Mode = SqliteOpenMode.ReadOnly,
                Pooling = false,
            }.ToString());
        connection.Open();
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        return Convert.ToInt64(command.ExecuteScalar());
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-calendar-store-" + Guid.NewGuid().ToString("N"));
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
