using System.Text.Json;
using Microsoft.Data.Sqlite;
using StoryForge.App.Security;
using StoryForge.App.Web.Calendar;
using StoryForge.Conductor.Projects;
using StoryForge.Operations;

namespace StoryForge.Tests;

/// <summary>
/// Provider orchestration, timeout/failure isolation, cursor integrity and
/// missing-permission no-leak behavior for the unified calendar query.
/// </summary>
public sealed class CalendarEntriesServiceTests
{
    private static readonly DateTimeOffset From =
        new(2027, 3, 8, 0, 0, 0, TimeSpan.Zero);
    private static readonly DateTimeOffset To =
        new(2027, 3, 15, 0, 0, 0, TimeSpan.Zero);

    [Fact]
    public async Task Provider_failure_and_timeout_become_partial_source_status_without_losing_other_sources()
    {
        var good = new DelegateProvider(
            CalendarEntryTypes.WorkItem,
            (_, _) => CalendarProviderOutcome.Ok(
                CalendarEntryTypes.WorkItem,
                [Candidate(CalendarEntryTypes.WorkItem, "Good work item")]));
        var failing = new DelegateProvider(
            CalendarEntryTypes.Commitment,
            (_, _) => throw new InvalidOperationException("provider broke"));
        var slow = new DelegateProvider(
            CalendarEntryTypes.Decision,
            (_, _) =>
            {
                Thread.Sleep(500);
                return CalendarProviderOutcome.Ok(CalendarEntryTypes.Decision, []);
            });
        var denied = new DelegateProvider(
            CalendarEntryTypes.Reservation,
            (_, _) => CalendarProviderOutcome.Denied(CalendarEntryTypes.Reservation));
        var service = new CalendarEntriesService(
            [good, failing, slow, denied],
            TimeSpan.FromMilliseconds(50));
        var context = Context(
            [
                CalendarEntryTypes.WorkItem,
                CalendarEntryTypes.Commitment,
                CalendarEntryTypes.Decision,
                CalendarEntryTypes.Reservation,
                CalendarEntryTypes.AutomationTrigger,
            ]);
        var started = DateTimeOffset.UtcNow;
        var response = await service.QueryAsync(
            context,
            0,
            200,
            "fingerprint",
            started,
            CancellationToken.None);

        var entry = Assert.Single(response.Entries);
        Assert.Equal("Good work item", entry.Title);
        Assert.Equal(
            ["ok", "unavailable", "unavailable", "forbidden", "unavailable"],
            response.SourceStatus.Select(status => status.Status).ToArray());
        Assert.Equal(1, response.SourceStatus[0].Count);
        var failed = response.SourceStatus[1];
        Assert.Equal("provider_error", failed.ReasonCode);
        Assert.Equal(0, failed.Count);
        var timedOut = response.SourceStatus[2];
        Assert.Equal("provider_timeout", timedOut.ReasonCode);
        Assert.Equal(0, timedOut.Count);
        var reservation = response.SourceStatus[3];
        Assert.Equal("missing_permission", reservation.ReasonCode);
        Assert.Equal(0, reservation.Count);
        var trigger = response.SourceStatus[4];
        Assert.Equal("provider_unavailable", trigger.ReasonCode);
        Assert.Equal(0, trigger.Count);
        Assert.False(response.Truncated);
        Assert.Null(response.NextCursor);
        Assert.True(DateTimeOffset.UtcNow - started < TimeSpan.FromSeconds(2));
    }

    [Fact]
    public async Task Provider_cap_sets_truncated_and_cursor_pages_deterministically()
    {
        var entries = Enumerable.Range(0, 3)
            .Select(index => Candidate(
                CalendarEntryTypes.WorkItem,
                $"Item {index}",
                new DateTimeOffset(2027, 3, 10, 9 + index, 0, 0, TimeSpan.Zero)))
            .Reverse()
            .ToArray();
        var provider = new DelegateProvider(
            CalendarEntryTypes.WorkItem,
            (_, _) => CalendarProviderOutcome.Ok(CalendarEntryTypes.WorkItem, entries));
        var service = new CalendarEntriesService([provider]);
        var context = Context([CalendarEntryTypes.WorkItem]);
        var fingerprint = "fingerprint";

        var first = await service.QueryAsync(
            context, 0, 2, fingerprint, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal(2, first.Entries.Count);
        Assert.Equal("Item 0", first.Entries[0].Title);
        Assert.Equal("Item 1", first.Entries[1].Title);
        Assert.NotNull(first.NextCursor);
        var offset = CalendarEntryCursor.Decode(first.NextCursor, fingerprint);
        Assert.Equal(2, offset);
        var second = await service.QueryAsync(
            context, offset, 2, fingerprint, DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Equal("Item 2", Assert.Single(second.Entries).Title);
        Assert.Null(second.NextCursor);
        Assert.False(first.Truncated);
    }

    [Fact]
    public void Cursor_is_opaque_bound_to_the_query_and_rejects_tampering()
    {
        var cursor = CalendarEntryCursor.Encode(25, "query-a");
        Assert.NotEqual("25", cursor);
        Assert.Equal(25, CalendarEntryCursor.Decode(cursor, "query-a"));
        var mismatch = Assert.Throws<CalendarRequestException>(() =>
            CalendarEntryCursor.Decode(cursor, "query-b"));
        Assert.Equal(400, mismatch.Status);
        Assert.Equal("cursor", mismatch.Field);
        var malformed = Assert.Throws<CalendarRequestException>(() =>
            CalendarEntryCursor.Decode("not-a-cursor", "query-a"));
        Assert.Equal(400, malformed.Status);
        var empty = Assert.Throws<CalendarRequestException>(() =>
            CalendarEntryCursor.Decode("", "query-a"));
        Assert.Equal(400, empty.Status);
    }

    [Fact]
    public async Task User_without_operations_read_gets_forbidden_source_with_zero_count_and_no_title_leak()
    {
        using var temp = new TempDirectory();
        var security = new SecurityStore(Path.Combine(temp.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(temp.Path, "runs.db"));
        var operations = new OperationsStore(Path.Combine(temp.Path, "operations.db"));
        var user = security.CreateUserAccount("No ops reader", "noops", "salt", "hash");
        var organization = security.CreateOrganization(
            "No ops org", null, "user_owner");
        var rbac = new RbacService(security, projects);
        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            user.UserId,
            null,
            organization.OrganizationId);
        var secretTitle = "SECRET_NON_LEAKING_WORK_ITEM_TITLE";
        operations.CreateWorkItem(
            organization.OrganizationId,
            new WorkItemCreateInput(
                "task",
                secretTitle,
                "SECRET_NON_LEAKING_DESCRIPTION",
                "normal",
                null,
                null,
                new DateTimeOffset(2027, 3, 10, 10, 0, 0, TimeSpan.Zero),
                null,
                null),
            new OperationsActor("human", "user_owner"),
            From.AddDays(-2));
        var provider = new CalendarWorkItemEntryProvider(operations, rbac);
        var context = Context(
            [CalendarEntryTypes.WorkItem],
            organization.OrganizationId,
            principal);
        var direct = provider.Query(context, CancellationToken.None);
        Assert.True(direct.Forbidden);
        Assert.Empty(direct.Entries);

        var service = new CalendarEntriesService([provider]);
        var response = await service.QueryAsync(
            context, 0, 200, "fp", DateTimeOffset.UtcNow, CancellationToken.None);
        Assert.Empty(response.Entries);
        var status = Assert.Single(response.SourceStatus);
        Assert.Equal("forbidden", status.Status);
        Assert.Equal(0, status.Count);
        Assert.Equal("missing_permission", status.ReasonCode);
        var json = System.Text.Json.JsonSerializer.Serialize(
            response,
            CalendarEndpointSupport.JsonOptions);
        Assert.DoesNotContain(secretTitle, json, StringComparison.Ordinal);
        Assert.DoesNotContain("SECRET_NON_LEAKING_DESCRIPTION", json, StringComparison.Ordinal);
    }

    [Fact]
    public async Task Operational_store_queries_use_bounded_indexed_ranges_and_no_schema_migration()
    {
        using var temp = new TempDirectory();
        var operations = new OperationsStore(Path.Combine(temp.Path, "operations.db"));
        Assert.Equal(14, operations.SchemaVersion);
        var calendars = new StoryForge.Calendar.CalendarStore(
            Path.Combine(temp.Path, "calendar.db"));
        Assert.Equal(3, calendars.SchemaVersion);
        using var connection = new SqliteConnection(
            $"Data Source={Path.Combine(temp.Path, "operations.db")}");
        connection.Open();
        var indexes = ReadStrings(
            connection,
            "SELECT name FROM sqlite_master WHERE type = 'index' AND name IS NOT NULL;");
        Assert.Contains("work_items_org_due", indexes);
        Assert.Contains("work_item_decisions_org_status_due", indexes);
        Assert.Contains("commitments_org_due", indexes);
        Assert.Contains("triggers_due", indexes);
        Assert.Contains("reservations_org_resource_status_interval", indexes);

        var workPlan = QueryPlan(
            connection,
            """
            SELECT work_item_id FROM work_items
            WHERE organization_id = 'org_a'
              AND due_at >= '2027-03-08T00:00:00Z'
              AND due_at < '2027-03-15T00:00:00Z'
              AND status NOT IN ('done', 'cancelled');
            """);
        Assert.Contains(workPlan, line => line.Contains("work_items_org_due", StringComparison.Ordinal));
        var decisionPlan = QueryPlan(
            connection,
            """
            SELECT decision_id FROM work_item_decisions
            WHERE organization_id = 'org_a'
              AND status = 'open'
              AND due_at >= '2027-03-08T00:00:00Z'
              AND due_at < '2027-03-15T00:00:00Z';
            """);
        Assert.Contains(
            decisionPlan,
            line => line.Contains("work_item_decisions_org_status_due", StringComparison.Ordinal));
        var reservationPlan = QueryPlan(
            connection,
            """
            SELECT reservation_id FROM reservations
            WHERE organization_id = 'org_a'
              AND resource_id = 'res_1'
              AND status IN ('held', 'confirmed')
              AND start_at < '2027-03-15T00:00:00Z'
              AND end_at > '2027-03-08T00:00:00Z';
            """);
        Assert.Contains(
            reservationPlan,
            line => line.Contains("reservations_org_resource_status_interval", StringComparison.Ordinal));

        using var calendarConnection = new SqliteConnection(
            $"Data Source={Path.Combine(temp.Path, "calendar.db")}");
        calendarConnection.Open();
        var calendarIndexes = ReadStrings(
            calendarConnection,
            "SELECT name FROM sqlite_master WHERE type = 'index' AND name IS NOT NULL;");
        Assert.Contains("platform_events_org_calendar_start_end", calendarIndexes);
        Assert.Contains("platform_events_org_calendar_all_day", calendarIndexes);
        var eventPlan = QueryPlan(
            calendarConnection,
            """
            SELECT event_id FROM platform_events
            WHERE organization_id = 'org_a'
              AND calendar_id = 'cal_1'
              AND all_day = 0
              AND recurrence_frequency IS NULL
              AND start_at < '2027-03-15T00:00:00Z'
              AND end_at > '2027-03-08T00:00:00Z';
            """);
        Assert.Contains(
            eventPlan,
            line => line.Contains("platform_events_org_calendar_start_end", StringComparison.Ordinal));
        await Task.CompletedTask;
    }

    [Fact]
    public async Task Source_over_cap_truncates_to_2000_and_marks_status()
    {
        var entries = Enumerable.Range(0, 2005)
            .Select(index => Candidate(
                CalendarEntryTypes.WorkItem,
                $"Cap item {index:D4}",
                new DateTimeOffset(2027, 3, 8, 0, 0, 0, TimeSpan.Zero).AddMinutes(index)))
            .Reverse()
            .ToArray();
        var provider = new DelegateProvider(
            CalendarEntryTypes.WorkItem,
            (_, _) => CalendarProviderOutcome.Ok(
                CalendarEntryTypes.WorkItem,
                entries,
                truncated: true));
        var service = new CalendarEntriesService([provider]);
        var response = await service.QueryAsync(
            Context([CalendarEntryTypes.WorkItem]),
            0,
            500,
            "fp",
            DateTimeOffset.UtcNow,
            CancellationToken.None);

        Assert.Equal(500, response.Entries.Count);
        Assert.True(response.Truncated);
        Assert.NotNull(response.NextCursor);
        var status = Assert.Single(response.SourceStatus);
        Assert.Equal("truncated", status.Status);
        Assert.Equal(2000, status.Count);
        Assert.Equal("source_cap", status.ReasonCode);
    }

    [Fact]
    public void Business_deadline_commitments_in_range_are_not_starved_by_older_anchor_rows()
    {
        using var temp = new TempDirectory();
        var security = new SecurityStore(Path.Combine(temp.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(temp.Path, "runs.db"));
        var user = security.CreateUserAccount("Deadline owner", "deadlineowner", "salt", "hash");
        var organization = security.CreateOrganization(
            "Deadline org", null, user.UserId);
        var operations = new OperationsStore(Path.Combine(temp.Path, "operations.db"));
        var seedNow = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var owner = new OperationsActor("human", user.UserId);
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
        var type = operations.CreateOperationTypeDraft(
            organization.OrganizationId, definition, seedNow);
        operations.PublishOperationType(
            organization.OrganizationId, definition.TypeKey, type.Version, seedNow);
        var operation = operations.CreateOperation(
            organization.OrganizationId,
            "engagement",
            1,
            "Deadline operation",
            null,
            "normal",
            null,
            null,
            null,
            owner,
            seedNow);
        var weekly = new[]
        {
            "mon", "tue", "wed", "thu", "fri", "sat", "sun",
        }.Select(day => new OperationsCalendarWeeklyWindow(
            day,
            "00:00",
            "23:59")).ToArray();
        var calendar = operations.CreateCalendar(
            organization.OrganizationId,
            new OperationsCalendarWriteInput(
                "Deadline hours",
                null,
                false,
                "UTC",
                weekly,
                [],
                [],
                []),
            owner,
            seedNow).Current!;
        var oldAnchor = new DateTimeOffset(2026, 12, 1, 12, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < 2005; index++)
        {
            operations.CreateCommitment(
                organization.OrganizationId,
                operation.OperationId,
                "delivery",
                $"Old commitment {index}",
                null,
                null,
                null,
                "UTC",
                null,
                owner,
                oldAnchor,
                calendar.CalendarId,
                CommitmentDeadlineKinds.BusinessDays,
                1);
        }

        var currentAnchor = new DateTimeOffset(2027, 3, 9, 12, 0, 0, TimeSpan.Zero);
        var current = operations.CreateCommitment(
            organization.OrganizationId,
            operation.OperationId,
            "delivery",
            "Current commitment",
            null,
            null,
            null,
            "UTC",
            null,
            owner,
            currentAnchor,
            calendar.CalendarId,
            CommitmentDeadlineKinds.BusinessDays,
            1)!.Current;

        var rows = operations.ListCalendarCommitments(
            organization.OrganizationId,
            From,
            To,
            limit: 2001);
        var inRange = Assert.Single(rows);
        Assert.Equal(current.CommitmentId, inRange.CommitmentId);
        Assert.Equal("Current commitment", inRange.Title);
    }

    [Fact]
    public void Native_provider_projects_all_day_and_recurring_override_entries()
    {
        using var temp = new TempDirectory();
        var security = new SecurityStore(Path.Combine(temp.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(temp.Path, "runs.db"));
        var user = security.CreateUserAccount("Native owner", "nativeowner", "salt", "hash");
        var organization = security.CreateOrganization(
            "Native org", null, user.UserId);
        var rbac = new RbacService(security, projects);
        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            user.UserId,
            null,
            organization.OrganizationId);
        var calendarStore = new StoryForge.Calendar.CalendarStore(
            Path.Combine(temp.Path, "calendar.db"));
        var seedNow = new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var calendar = calendarStore.CreateCalendar(
            new StoryForge.Calendar.CalendarRecord(
                "cal_native",
                organization.OrganizationId,
                StoryForge.Calendar.CalendarScope.Organization,
                null,
                null,
                "Native shared",
                null,
                "UTC",
                StoryForge.Calendar.CalendarStatus.Active,
                1,
                seedNow,
                seedNow));
        calendarStore.CreateEvent(
            new StoryForge.Calendar.CalendarEventRecord(
                "cevt_native_allday",
                calendar.CalendarId,
                organization.OrganizationId,
                user.UserId,
                "All day summit",
                null,
                null,
                null,
                StoryForge.Calendar.CalendarEventVisibility.Default,
                StoryForge.Calendar.CalendarEventStatus.Confirmed,
                new StoryForge.Calendar.CalendarEventTime.AllDay(
                    new DateOnly(2027, 3, 9),
                    new DateOnly(2027, 3, 11)),
                "UTC",
                null,
                [],
                [],
                [],
                0,
                1,
                seedNow,
                seedNow,
                null),
            seedNow);
        calendarStore.CreateEvent(
            new StoryForge.Calendar.CalendarEventRecord(
                "cevt_native_series",
                calendar.CalendarId,
                organization.OrganizationId,
                user.UserId,
                "Weekly standup",
                null,
                null,
                null,
                StoryForge.Calendar.CalendarEventVisibility.Default,
                StoryForge.Calendar.CalendarEventStatus.Confirmed,
                new StoryForge.Calendar.CalendarEventTime.Timed(
                    new DateTimeOffset(2027, 3, 9, 9, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2027, 3, 9, 10, 0, 0, TimeSpan.Zero)),
                "UTC",
                new StoryForge.Calendar.CalendarRecurrenceRule(
                    StoryForge.Calendar.CalendarRecurrenceFrequency.Daily,
                    1,
                    [],
                    3,
                    null),
                [
                    new StoryForge.Calendar.CalendarOccurrenceException(
                        "cevt_native_series",
                        "20270310T090000",
                        StoryForge.Calendar.CalendarOccurrenceExceptionAction.Modified,
                        new StoryForge.Calendar.CalendarEventTime.Timed(
                            new DateTimeOffset(2027, 3, 10, 14, 0, 0, TimeSpan.Zero),
                            new DateTimeOffset(2027, 3, 10, 15, 0, 0, TimeSpan.Zero)),
                        Title: "Moved session"),
                ],
                [],
                [],
                0,
                1,
                seedNow,
                seedNow,
                null),
            seedNow);

        var policy = new CalendarAccessPolicy(rbac, calendarStore);
        var provider = new CalendarNativeEntryProvider(calendarStore, rbac, policy);
        var context = new CalendarEntriesContext(
            organization.OrganizationId,
            principal,
            From,
            To,
            From,
            "UTC",
            [CalendarEntryTypes.NativeEvent],
            [],
            null,
            null,
            null,
            false);
        var outcome = provider.Query(context, CancellationToken.None);

        Assert.False(outcome.Forbidden);
        Assert.Null(outcome.UnavailableReason);
        Assert.False(outcome.Truncated);
        var entries = outcome.Entries.Select(item => item.Entry).ToArray();
        Assert.Equal(4, entries.Length);
        Assert.All(entries, entry => Assert.Equal(CalendarEntryTypes.NativeEvent, entry.EntryType));
        Assert.Equal(4, entries.Select(entry => entry.EntryId).Distinct(StringComparer.Ordinal).Count());
        var allDay = Assert.Single(entries, entry => entry.Title == "All day summit");
        Assert.True(allDay.AllDay);
        Assert.False(allDay.PointInTime);
        Assert.Equal(new DateOnly(2027, 3, 9), allDay.StartDate);
        Assert.Equal(new DateOnly(2027, 3, 11), allDay.EndDateExclusive);
        Assert.Null(allDay.StartAt);
        Assert.Equal("/calendar?event=cevt_native_allday", allDay.DeepLink);
        var moved = Assert.Single(entries, entry => entry.Title == "Moved session");
        Assert.False(moved.AllDay);
        Assert.Equal(
            new DateTimeOffset(2027, 3, 10, 14, 0, 0, TimeSpan.Zero),
            moved.StartAt);
        Assert.Equal(
            new DateTimeOffset(2027, 3, 10, 15, 0, 0, TimeSpan.Zero),
            moved.EndAt);
        Assert.Equal(2, entries.Count(entry => entry.Title == "Weekly standup"));
    }

    [Fact]
    public void Project_filter_returns_only_matching_project_calendar_entries()
    {
        using var temp = new TempDirectory();
        var security = new SecurityStore(Path.Combine(temp.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(temp.Path, "runs.db"));
        var user = security.CreateUserAccount("Project owner", "projectowner", "salt", "hash");
        var organization = security.CreateOrganization(
            "Project filter org", null, user.UserId);
        var project = projects.CreateInOrganization(
            "Calendar project",
            null,
            null,
            user.UserId,
            organization.OrganizationId);
        var rbac = new RbacService(security, projects);
        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            user.UserId,
            null,
            organization.OrganizationId);
        var calendarStore = new StoryForge.Calendar.CalendarStore(
            Path.Combine(temp.Path, "calendar.db"));
        var seedNow = new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var orgCalendar = calendarStore.CreateCalendar(
            new StoryForge.Calendar.CalendarRecord(
                "cal_org_filter",
                organization.OrganizationId,
                StoryForge.Calendar.CalendarScope.Organization,
                null,
                null,
                "Org shared",
                null,
                "UTC",
                StoryForge.Calendar.CalendarStatus.Active,
                1,
                seedNow,
                seedNow));
        var projectCalendar = calendarStore.CreateCalendar(
            new StoryForge.Calendar.CalendarRecord(
                "cal_project_filter",
                organization.OrganizationId,
                StoryForge.Calendar.CalendarScope.Project,
                null,
                project.ProjectId,
                "Project shared",
                null,
                "UTC",
                StoryForge.Calendar.CalendarStatus.Active,
                1,
                seedNow,
                seedNow));
        StoryForge.Calendar.CalendarEventRecord Event(
            string eventId,
            string calendarId,
            string title,
            int hour) =>
            new(
                eventId,
                calendarId,
                organization.OrganizationId,
                user.UserId,
                title,
                null,
                null,
                null,
                StoryForge.Calendar.CalendarEventVisibility.Default,
                StoryForge.Calendar.CalendarEventStatus.Confirmed,
                new StoryForge.Calendar.CalendarEventTime.Timed(
                    new DateTimeOffset(2027, 3, 10, hour, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2027, 3, 10, hour + 1, 0, 0, TimeSpan.Zero)),
                "UTC",
                null,
                [],
                [],
                [],
                0,
                1,
                seedNow,
                seedNow,
                null);
        calendarStore.CreateEvent(
            Event("cevt_org_filter", orgCalendar.CalendarId, "Org event", 10),
            seedNow);
        calendarStore.CreateEvent(
            Event("cevt_project_filter", projectCalendar.CalendarId, "Project event", 12),
            seedNow);

        var policy = new CalendarAccessPolicy(rbac, calendarStore);
        var provider = new CalendarNativeEntryProvider(calendarStore, rbac, policy);
        CalendarEntriesContext ContextFor(string? projectId) =>
            new(
                organization.OrganizationId,
                principal,
                From,
                To,
                From,
                "UTC",
                [CalendarEntryTypes.NativeEvent],
                [],
                projectId,
                null,
                null,
                false);

        var filtered = provider.Query(
            ContextFor(project.ProjectId),
            CancellationToken.None);
        var projectEntry = Assert.Single(filtered.Entries).Entry;
        Assert.Equal("Project event", projectEntry.Title);
        Assert.Equal("cal_project_filter", projectEntry.Source.CalendarId);
        Assert.Equal(project.ProjectId, projectEntry.Source.ProjectId);

        var all = provider.Query(ContextFor(null), CancellationToken.None);
        Assert.Equal(
            ["Org event", "Project event"],
            all.Entries.Select(item => item.Entry.Title).ToArray());
    }

    [Fact]
    public async Task Proposed_dataset_returns_first_500_entries_within_target_latency()
    {
        using var temp = new TempDirectory();
        var security = new SecurityStore(Path.Combine(temp.Path, "app.db"));
        var projects = new ProjectStore(Path.Combine(temp.Path, "runs.db"));
        var user = security.CreateUserAccount("Perf owner", "perfowner", "salt", "hash");
        var organization = security.CreateOrganization(
            "Perf org", null, user.UserId);
        var rbac = new RbacService(security, projects);
        var principal = new RbacPrincipal(
            RbacPrincipal.UserType,
            user.UserId,
            null,
            organization.OrganizationId);
        var calendarStore = new StoryForge.Calendar.CalendarStore(
            Path.Combine(temp.Path, "calendar.db"));
        var seedNow = new DateTimeOffset(2027, 2, 1, 0, 0, 0, TimeSpan.Zero);
        var calendar = calendarStore.CreateCalendar(
            new StoryForge.Calendar.CalendarRecord(
                "cal_perf",
                organization.OrganizationId,
                StoryForge.Calendar.CalendarScope.Organization,
                null,
                null,
                "Perf shared",
                null,
                "UTC",
                StoryForge.Calendar.CalendarStatus.Active,
                1,
                seedNow,
                seedNow));
        var seriesStart = new DateTimeOffset(2027, 3, 1, 9, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < 50; index++)
        {
            var start = seriesStart.AddMinutes(index);
            var end = start.AddMinutes(30);
            calendarStore.CreateEvent(
                new StoryForge.Calendar.CalendarEventRecord(
                    $"cevt_perf_{index}",
                    calendar.CalendarId,
                    organization.OrganizationId,
                    user.UserId,
                    $"Daily series {index}",
                    null,
                    null,
                    null,
                    StoryForge.Calendar.CalendarEventVisibility.Default,
                    StoryForge.Calendar.CalendarEventStatus.Confirmed,
                    new StoryForge.Calendar.CalendarEventTime.Timed(start, end),
                    "UTC",
                    new StoryForge.Calendar.CalendarRecurrenceRule(
                        StoryForge.Calendar.CalendarRecurrenceFrequency.Daily,
                        1,
                        [],
                        42,
                        null),
                    [],
                    [],
                    [],
                    0,
                    1,
                    seedNow,
                    seedNow,
                    null),
                seedNow);
        }

        var operations = new OperationsStore(Path.Combine(temp.Path, "operations.db"));
        var owner = new OperationsActor("human", user.UserId);
        var baseDue = new DateTimeOffset(2027, 3, 1, 10, 0, 0, TimeSpan.Zero);
        for (var index = 0; index < 1000; index++)
        {
            operations.CreateWorkItem(
                organization.OrganizationId,
                new WorkItemCreateInput(
                    "task",
                    $"Operational item {index}",
                    null,
                    "normal",
                    null,
                    null,
                    baseDue.AddMinutes(index * 60),
                    null,
                    null),
                owner,
                seedNow);
        }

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
        var type = operations.CreateOperationTypeDraft(
            organization.OrganizationId, definition, seedNow);
        operations.PublishOperationType(
            organization.OrganizationId, definition.TypeKey, type.Version, seedNow);
        var operation = operations.CreateOperation(
            organization.OrganizationId,
            "engagement",
            1,
            "Perf operation",
            null,
            "normal",
            null,
            null,
            null,
            owner,
            seedNow);
        operations.CreateCommitment(
            organization.OrganizationId,
            operation.OperationId,
            "delivery",
            "Perf commitment",
            new DateTimeOffset(2027, 3, 10, 11, 0, 0, TimeSpan.Zero),
            null,
            null,
            "UTC",
            null,
            owner,
            seedNow);
        var decisionWork = operations.CreateWorkItem(
            organization.OrganizationId,
            new WorkItemCreateInput(
                "task",
                "Perf decision item",
                null,
                "normal",
                operation.OperationId,
                null,
                new DateTimeOffset(2027, 3, 2, 10, 0, 0, TimeSpan.Zero),
                null,
                null),
            owner,
            seedNow).Current;
        operations.CreateWorkItemDecision(
            organization.OrganizationId,
            decisionWork.WorkItemId,
            "Perf decision prompt",
            new DateTimeOffset(2027, 3, 10, 14, 0, 0, TimeSpan.Zero),
            null,
            null,
            null,
            null,
            owner,
            seedNow);
        var weekly = new[]
        {
            "mon", "tue", "wed", "thu", "fri", "sat", "sun",
        }.Select(day => new OperationsCalendarWeeklyWindow(
            day,
            "00:00",
            "23:59")).ToArray();
        var resourceCalendar = operations.CreateCalendar(
            organization.OrganizationId,
            new OperationsCalendarWriteInput(
                "Perf resource hours",
                null,
                false,
                "UTC",
                weekly,
                [],
                [],
                []),
            owner,
            seedNow).Current!;
        var resourceType = operations.CreateResourceType(
            organization.OrganizationId,
            new ResourceTypeWriteInput(
                "perf_room",
                "Perf room",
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
        var resource = operations.CreateResource(
            organization.OrganizationId,
            new ResourceWriteInput(
                resourceType.ResourceTypeId,
                "Perf Room",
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
        var reservationBase = new DateTimeOffset(2027, 3, 10, 8, 0, 0, TimeSpan.Zero);
        operations.HoldReservationSet(
            organization.OrganizationId,
            new ReservationSetCreateInput(
                [new ReservationItemInput(
                    resource.ResourceId,
                    reservationBase.AddHours(1),
                    reservationBase.AddHours(2),
                    1)],
                HoldMinutes: 1440),
            owner,
            reservationBase);
        var identity = security.CreateServiceIdentity(
            organization.OrganizationId,
            "automation",
            null,
            [RbacRoles.Manager],
            user.UserId,
            "tok_" + Guid.NewGuid().ToString("N"),
            "sf_test",
            "hash_" + Guid.NewGuid().ToString("N"),
            ["read"],
            null);
        operations.SetAutomationIdentityDesignation(
            organization.OrganizationId,
            identity.ServiceIdentityId,
            user.UserId,
            seedNow);
        var ruleDraft = new RuleDraft(
            "Perf timed rule",
            null,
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
                            decisionWork.WorkItemId),
                    },
                    new Dictionary<string, JsonElement>
                    {
                        ["priority"] = JsonSerializer.SerializeToElement("urgent"),
                    }),
            ],
            identity.ServiceIdentityId);
        var rule = operations.CreateRule(
            organization.OrganizationId, ruleDraft, user.UserId, seedNow);
        operations.SetRuleStatus(
            organization.OrganizationId, rule.RuleId, true, rule.UpdatedAt, seedNow);

        var perfFrom = new DateTimeOffset(2027, 3, 1, 0, 0, 0, TimeSpan.Zero);
        var perfTo = new DateTimeOffset(2027, 4, 12, 0, 0, 0, TimeSpan.Zero);
        var policy = new CalendarAccessPolicy(rbac, calendarStore);
        var service = new CalendarEntriesService(
        [
            new CalendarNativeEntryProvider(calendarStore, rbac, policy),
            new CalendarCommitmentEntryProvider(operations, rbac),
            new CalendarWorkItemEntryProvider(operations, rbac),
            new CalendarDecisionEntryProvider(operations, rbac),
            new CalendarReservationEntryProvider(operations, rbac),
            new CalendarAutomationTriggerEntryProvider(operations, rbac),
        ]);
        var context = new CalendarEntriesContext(
            organization.OrganizationId,
            principal,
            perfFrom,
            perfTo,
            reservationBase,
            "UTC",
            CalendarEntryTypes.All,
            [],
            null,
            null,
            null,
            false);
        _ = await service.QueryAsync(
            context, 0, 500, "fp", DateTimeOffset.UtcNow, CancellationToken.None);
        var samples = new List<TimeSpan>();
        for (var run = 0; run < 5; run++)
        {
            var started = System.Diagnostics.Stopwatch.StartNew();
            var response = await service.QueryAsync(
                context, 0, 500, "fp", DateTimeOffset.UtcNow, CancellationToken.None);
            started.Stop();
            samples.Add(started.Elapsed);
            Assert.Equal(500, response.Entries.Count);
            Assert.NotNull(response.NextCursor);
            Assert.True(response.Truncated);
            var nativeStatus = response.SourceStatus.Single(
                status => status.Source == CalendarEntryTypes.NativeEvent);
            Assert.Equal("truncated", nativeStatus.Status);
            Assert.Equal(2000, nativeStatus.Count);
            Assert.Equal("source_cap", nativeStatus.ReasonCode);
            foreach (var source in CalendarEntryTypes.All.Where(
                         source => source != CalendarEntryTypes.NativeEvent))
            {
                var status = response.SourceStatus.Single(item => item.Source == source);
                Assert.Equal("ok", status.Status);
                Assert.True(status.Count > 0, $"{source} returned no entries.");
            }
        }

        var sorted = samples.OrderBy(item => item).ToArray();
        var p95 = sorted[(int)Math.Floor((sorted.Length - 1) * 0.95)];
        Assert.True(
            p95 < TimeSpan.FromMilliseconds(500),
            $"Unified query p95 was {p95.TotalMilliseconds:F1} ms.");
    }

    private static CalendarEntryCandidate Candidate(
        string entryType,
        string title,
        DateTimeOffset? start = null)
    {
        var sortAt = start ?? new DateTimeOffset(2027, 3, 10, 10, 0, 0, TimeSpan.Zero);
        return new CalendarEntryCandidate(
            new PlatformCalendarEntryDto(
                CalendarEntryIds.Create(entryType, title),
                entryType,
                new PlatformCalendarEntriesSourceDto(entryType, title),
                title,
                sortAt,
                sortAt,
                PointInTime: true,
                AllDay: false,
                StartDate: null,
                EndDateExclusive: null,
                "UTC",
                "open",
                entryType,
                "details",
                "/operations/work-items/" + title,
                EditableInCalendar: false,
                [CalendarEntryActions.Open],
                SourceVersion: 1),
            sortAt);
    }

    private static CalendarEntriesContext Context(
        IReadOnlyList<string> sources,
        string organizationId = "org_a",
        RbacPrincipal? principal = null) =>
        new(
            organizationId,
            principal ?? new RbacPrincipal("user", "user_owner"),
            From,
            To,
            From,
            "UTC",
            sources,
            [],
            null,
            null,
            null,
            false);

    private static IReadOnlyList<string> ReadStrings(
        SqliteConnection connection,
        string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = sql;
        using var reader = command.ExecuteReader();
        var values = new List<string>();
        while (reader.Read())
        {
            values.Add(reader.GetString(0));
        }

        return values;
    }

    private static IReadOnlyList<string> QueryPlan(
        SqliteConnection connection,
        string sql)
    {
        using var command = connection.CreateCommand();
        command.CommandText = "EXPLAIN QUERY PLAN " + sql;
        using var reader = command.ExecuteReader();
        var lines = new List<string>();
        while (reader.Read())
        {
            for (var index = 0; index < reader.FieldCount; index++)
            {
                lines.Add(reader.GetValue(index)?.ToString() ?? string.Empty);
            }
        }

        return lines;
    }

    private sealed class DelegateProvider : ICalendarEntryProvider
    {
        private readonly Func<CalendarEntriesContext, CancellationToken, CalendarProviderOutcome> _query;

        public DelegateProvider(
            string source,
            Func<CalendarEntriesContext, CancellationToken, CalendarProviderOutcome> query)
        {
            Source = source;
            _query = query;
        }

        public string Source { get; }

        public CalendarProviderOutcome Query(
            CalendarEntriesContext context,
            CancellationToken cancellationToken) =>
            _query(context, cancellationToken);
    }

    private sealed class TempDirectory : IDisposable
    {
        public TempDirectory()
        {
            Path = System.IO.Path.Combine(
                System.IO.Path.GetTempPath(),
                "storyforge-calendar-entries-" + Guid.NewGuid().ToString("N"));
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
