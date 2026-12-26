using StoryForge.Calendar;

namespace StoryForge.Tests;

public sealed class CalendarValidationTests
{
    [Fact]
    public void Valid_personal_organization_and_project_calendars_are_normalized()
    {
        var personal = CalendarTestSupport.PersonalCalendar(
            name: "  Work  ",
            description: " Line one\r\nLine two\r ",
            timeZone: " UTC ");
        var normalizedPersonal = CalendarValidation.ValidateCalendar(personal);
        Assert.Equal("Work", normalizedPersonal.Name);
        Assert.Equal("Line one\nLine two", normalizedPersonal.Description);
        Assert.Equal("UTC", normalizedPersonal.TimeZone);
        Assert.Equal(CalendarScope.Personal, normalizedPersonal.Scope);

        var organization = CalendarValidation.ValidateCalendar(
            CalendarTestSupport.SharedCalendar());
        Assert.Equal(CalendarScope.Organization, organization.Scope);
        Assert.Null(organization.OwnerUserId);
        Assert.Null(organization.ProjectId);

        var project = CalendarValidation.ValidateCalendar(
            CalendarTestSupport.SharedCalendar(
                scope: CalendarScope.Project,
                projectId: "proj_alpha"));
        Assert.Equal("proj_alpha", project.ProjectId);

        var shared = CalendarTestSupport.SharedCalendar(timeZone: "America/New_York");
        Assert.Equal("America/New_York", CalendarValidation.ValidateCalendar(shared).TimeZone);
    }

    [Fact]
    public void Calendar_scope_fields_and_bounded_strings_are_enforced()
    {
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(ownerUserId: null)));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(projectId: "proj_x")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.SharedCalendar(ownerUserId: "user_x")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.SharedCalendar(projectId: "proj_x")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.SharedCalendar(scope: CalendarScope.Project, projectId: " ")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar() with { Scope = (CalendarScope)99 }));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar() with { Status = (CalendarStatus)99 }));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(name: " ")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(name: new string('a', 161))));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(name: "bad\ttab")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(name: "bad\nline")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(name: "bad\0name")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(name: "bad\uD800name")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(name: "<b>Work</b>")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(description: new string('a', 1001))));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(description: "ok <script>alert(1)</script>")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(timeZone: "Eastern Standard Time")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(timeZone: " ")));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(version: 0)));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(
                createdAt: CalendarTestSupport.BaseTime,
                updatedAt: CalendarTestSupport.BaseTime.AddSeconds(-1))));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(calendarId: "bad id")));

        var maxName = CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(name: new string('a', 160)));
        Assert.Equal(160, maxName.Name.Length);
        var maxDescription = CalendarValidation.ValidateCalendar(
            CalendarTestSupport.PersonalCalendar(description: new string('a', 1000)));
        Assert.Equal(1000, maxDescription.Description!.Length);
    }

    [Fact]
    public void Meeting_url_must_be_absolute_https_without_user_information()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var valid = CalendarTestSupport.EventRecord(
            calendar,
            meetingUrl: "https://example.com/meet?a=1&b=2");
        Assert.Equal(
            "https://example.com/meet?a=1&b=2",
            CalendarValidation.ValidateEvent(valid, calendar).MeetingUrl);
        Assert.Null(CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, meetingUrl: "  "), calendar).MeetingUrl);

        foreach (var bad in new[]
                 {
                     "http://example.com/meet",
                     "javascript:alert(1)",
                     "ftp://example.com/file",
                     "/relative/path",
                     "https://user:pass@example.com/meet",
                     "https://example.com/a<b>c",
                     "https://example.com/<script>/x",
                     "https://example.com/meet with spaces",
                     "https:///missing-host",
                     "https://example.com/" + new string('a', 2100),
                     "https://example.com/meet\nX-TEST:1",
                 })
        {
            Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
                CalendarTestSupport.EventRecord(calendar, meetingUrl: bad),
                calendar));
        }
    }

    [Fact]
    public void Timed_and_all_day_event_limits_are_enforced()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var plainText = CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                title: "a < b > c",
                description: "1 < 2 > 0",
                location: "Room < 3 >"),
            calendar);
        Assert.Equal("a < b > c", plainText.Title);
        Assert.Equal("1 < 2 > 0", plainText.Description);
        Assert.Equal("Room < 3 >", plainText.Location);

        var offsetTime = new CalendarEventTime.Timed(
            new DateTimeOffset(2026, 2, 10, 17, 0, 0, TimeSpan.FromHours(2)),
            new DateTimeOffset(2026, 2, 10, 18, 0, 0, TimeSpan.FromHours(2)));
        var normalized = CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, time: offsetTime),
            calendar);
        var normalizedTimed = Assert.IsType<CalendarEventTime.Timed>(normalized.Time);
        Assert.Equal(CalendarTestSupport.DefaultStart, normalizedTimed.StartAt);
        Assert.Equal(CalendarTestSupport.DefaultEnd, normalizedTimed.EndAt);

        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                time: new CalendarEventTime.Timed(
                    CalendarTestSupport.DefaultEnd,
                    CalendarTestSupport.DefaultStart)),
            calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                time: new CalendarEventTime.Timed(
                    CalendarTestSupport.DefaultStart,
                    CalendarTestSupport.DefaultStart.AddSeconds(59))),
            calendar));
        var oneMinute = CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                time: new CalendarEventTime.Timed(
                    CalendarTestSupport.DefaultStart,
                    CalendarTestSupport.DefaultStart.AddMinutes(1))),
            calendar);
        Assert.NotNull(oneMinute);
        var maxTimed = CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                time: new CalendarEventTime.Timed(
                    CalendarTestSupport.DefaultStart,
                    CalendarTestSupport.DefaultStart.AddDays(366))),
            calendar);
        Assert.NotNull(maxTimed);
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                time: new CalendarEventTime.Timed(
                    CalendarTestSupport.DefaultStart,
                    CalendarTestSupport.DefaultStart.AddDays(366).AddMinutes(1))),
            calendar));

        var allDay = new CalendarEventTime.AllDay(
            new DateOnly(2026, 3, 8),
            new DateOnly(2026, 3, 9));
        var normalizedAllDay = CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, time: allDay),
            calendar);
        Assert.Equal(allDay, normalizedAllDay.Time);
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                time: new CalendarEventTime.AllDay(
                    new DateOnly(2026, 3, 8),
                    new DateOnly(2026, 3, 8))),
            calendar));
        var maxAllDay = CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                time: new CalendarEventTime.AllDay(
                    new DateOnly(2026, 3, 8),
                    new DateOnly(2026, 3, 8).AddDays(366))),
            calendar);
        Assert.NotNull(maxAllDay);
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                time: new CalendarEventTime.AllDay(
                    new DateOnly(2026, 3, 8),
                    new DateOnly(2026, 3, 8).AddDays(367))),
            calendar));
    }

    [Fact]
    public void Storage_horizon_applies_to_writes_but_existing_events_remain_readable()
    {
        var calendar = CalendarTestSupport.PersonalCalendar(timeZone: "America/New_York");
        var writeTime = new DateTimeOffset(2026, 6, 1, 12, 0, 0, TimeSpan.Zero);

        var oldTimed = CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.Timed(
                new DateTimeOffset(2023, 5, 31, 12, 0, 0, TimeSpan.Zero),
                new DateTimeOffset(2023, 5, 31, 13, 0, 0, TimeSpan.Zero)));
        Assert.NotNull(CalendarValidation.ValidateEvent(oldTimed, calendar));
        Assert.Throws<CalendarValidationException>(() =>
            CalendarValidation.ValidateEventForWrite(oldTimed, calendar, writeTime));

        var farTimed = CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.Timed(
                new DateTimeOffset(2036, 6, 1, 12, 0, 1, TimeSpan.Zero),
                new DateTimeOffset(2036, 6, 1, 13, 0, 1, TimeSpan.Zero)));
        Assert.Throws<CalendarValidationException>(() =>
            CalendarValidation.ValidateEventForWrite(farTimed, calendar, writeTime));

        var oldAllDay = CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.AllDay(
                new DateOnly(2023, 5, 31),
                new DateOnly(2023, 6, 1)));
        Assert.Throws<CalendarValidationException>(() =>
            CalendarValidation.ValidateEventForWrite(oldAllDay, calendar, writeTime));
        var farAllDay = CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.AllDay(
                new DateOnly(2036, 6, 2),
                new DateOnly(2036, 6, 3)));
        Assert.Throws<CalendarValidationException>(() =>
            CalendarValidation.ValidateEventForWrite(farAllDay, calendar, writeTime));
        var accepted = CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.AllDay(
                new DateOnly(2026, 6, 1),
                new DateOnly(2026, 6, 2)));
        Assert.NotNull(CalendarValidation.ValidateEventForWrite(accepted, calendar, writeTime));
    }

    [Fact]
    public void Event_fields_status_visibility_and_timestamps_are_validated()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var valid = CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                visibility: CalendarEventVisibility.Private,
                status: CalendarEventStatus.Cancelled,
                title: "  Review  ",
                description: "  Note  ",
                location: "  Room  ",
                sequence: 3,
                updatedAt: CalendarTestSupport.BaseTime.AddMinutes(5),
                cancelledAt: CalendarTestSupport.BaseTime.AddMinutes(6)),
            calendar);
        Assert.Equal("Review", valid.Title);
        Assert.Equal("Note", valid.Description);
        Assert.Equal("Room", valid.Location);
        Assert.Equal(CalendarEventStatus.Cancelled, valid.Status);
        Assert.Equal(CalendarTestSupport.BaseTime.AddMinutes(6), valid.CancelledAt);

        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, title: new string('a', 201)), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, title: "a <b>bold</b>"), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, title: "bad\tcontrol"), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, description: new string('a', 4001)), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, description: "line\twith tab"), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, description: "<script>alert(1)</script>"), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, location: new string('a', 501)), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, title: "bad\uDC00name"), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar) with
            {
                Visibility = (CalendarEventVisibility)99,
            }, calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar) with
            {
                Status = (CalendarEventStatus)99,
            }, calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, sequence: -1), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, version: 0), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, time: null!) with { Time = null! }, calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                status: CalendarEventStatus.Cancelled,
                cancelledAt: null), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                status: CalendarEventStatus.Confirmed,
                cancelledAt: CalendarTestSupport.BaseTime), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar) with { CalendarId = "cal_other" }, calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar) with { OrganizationId = "org_other" }, calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, organizerUserId: " "), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(calendar, timeZone: "Not/A_Zone"), calendar));
    }

    [Fact]
    public void Reminders_and_internal_participants_follow_recorded_bounds()
    {
        var personal = CalendarTestSupport.PersonalCalendar();
        var reminders = CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                personal,
                reminders:
                [
                    new CalendarReminder(10),
                    new CalendarReminder(0),
                    new CalendarReminder(10080),
                ]),
            personal);
        Assert.Equal([0, 10, 10080], reminders.Reminders.Select(item => item.MinutesBeforeStart));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(personal, reminders: [new CalendarReminder(-1)]), personal));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(personal, reminders: [new CalendarReminder(10081)]), personal));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                personal,
                reminders: [new CalendarReminder(5), new CalendarReminder(5)]),
            personal));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                personal,
                reminders: Enumerable.Range(0, 6).Select(index => new CalendarReminder(index)).ToArray()),
            personal));

        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                personal,
                participants: [new CalendarParticipant("user_other", CalendarParticipantRole.Attendee, CalendarParticipantResponse.Accepted)]),
            personal));

        var shared = CalendarTestSupport.SharedCalendar();
        var validParticipants = CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                shared,
                participants:
                [
                    new CalendarParticipant("user_other", CalendarParticipantRole.Attendee, CalendarParticipantResponse.Pending),
                    new CalendarParticipant("user_owner", CalendarParticipantRole.Organizer, CalendarParticipantResponse.Accepted),
                ]),
            shared);
        Assert.Equal(
            ["user_other", "user_owner"],
            validParticipants.Participants.Select(item => item.UserId));

        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                shared,
                participants:
                [
                    new CalendarParticipant("user_other", CalendarParticipantRole.Attendee, CalendarParticipantResponse.Pending),
                    new CalendarParticipant("user_other", CalendarParticipantRole.Attendee, CalendarParticipantResponse.Pending),
                ]),
            shared));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                shared,
                participants: [new CalendarParticipant("user_other", CalendarParticipantRole.Organizer, CalendarParticipantResponse.Accepted)]),
            shared));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                shared,
                participants:
                [
                    new CalendarParticipant("user_owner", CalendarParticipantRole.Organizer, CalendarParticipantResponse.Accepted),
                    new CalendarParticipant("user_owner", CalendarParticipantRole.Attendee, CalendarParticipantResponse.Accepted),
                ]),
            shared));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                shared,
                participants: Enumerable.Range(0, 101)
                    .Select(index => new CalendarParticipant(
                        $"user_{index}",
                        CalendarParticipantRole.Attendee,
                        CalendarParticipantResponse.Pending))
                    .ToArray()),
            shared));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                shared,
                participants: [new CalendarParticipant("user_other", (CalendarParticipantRole)99, CalendarParticipantResponse.Pending)]),
            shared));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                shared,
                participants: [new CalendarParticipant("user_other", CalendarParticipantRole.Attendee, (CalendarParticipantResponse)99)]),
            shared));
    }

    [Fact]
    public void Models_do_not_expose_external_guest_or_reminder_delivery_fields()
    {
        var names = new[]
            {
                typeof(CalendarEventRecord),
                typeof(CalendarParticipant),
                typeof(CalendarReminder),
                typeof(CalendarOccurrenceException),
            }
            .SelectMany(type => type.GetProperties())
            .Select(property => property.Name)
            .ToArray();
        foreach (var forbidden in new[]
                 {
                     "Guest",
                     "Email",
                     "Invite",
                     "Delivery",
                     "Channel",
                     "Attachment",
                     "Html",
                     "Provider",
                 })
        {
            Assert.DoesNotContain(names, name =>
                name.Contains(forbidden, StringComparison.OrdinalIgnoreCase));
        }

        Assert.Equal(
            ["UserId", "Role", "Response"],
            typeof(CalendarParticipant).GetProperties().Select(property => property.Name));
        Assert.Equal(
            ["MinutesBeforeStart"],
            typeof(CalendarReminder).GetProperties().Select(property => property.Name));
    }
}
