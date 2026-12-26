using System.Globalization;
using StoryForge.Calendar;
using StoryForge.Core.Time;
using StoryForge.Operations;

namespace StoryForge.Tests;

public sealed class CalendarRecurrenceTests
{
    private static CalendarRecurrenceRule DailyRule(
        int interval = 1,
        int? count = null,
        CalendarRecurrenceUntil? until = null) =>
        new(CalendarRecurrenceFrequency.Daily, interval, [], count, until);

    private static CalendarRecurrenceRule WeeklyRule(
        int interval = 1,
        IReadOnlyList<DayOfWeek>? byDay = null,
        int? count = null,
        CalendarRecurrenceUntil? until = null) =>
        new(CalendarRecurrenceFrequency.Weekly, interval, byDay ?? [], count, until);

    private static CalendarEventRecord Series(
        CalendarRecord calendar,
        DateTimeOffset start,
        DateTimeOffset end,
        CalendarRecurrenceRule recurrence,
        IReadOnlyList<CalendarOccurrenceException>? exceptions = null,
        CalendarEventStatus status = CalendarEventStatus.Confirmed,
        DateTimeOffset? cancelledAt = null) =>
        CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.Timed(start, end),
            recurrence: recurrence,
            exceptions: exceptions,
            status: status,
            cancelledAt: cancelledAt,
            title: "Series",
            description: null,
            location: null);

    private static CalendarEventRecord AllDaySeries(
        CalendarRecord calendar,
        DateOnly startDate,
        DateOnly endDateExclusive,
        CalendarRecurrenceRule recurrence,
        IReadOnlyList<CalendarOccurrenceException>? exceptions = null) =>
        CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.AllDay(startDate, endDateExclusive),
            recurrence: recurrence,
            exceptions: exceptions,
            title: "All day",
            description: null,
            location: null);

    [Fact]
    public void Parser_accepts_the_closed_daily_and_weekly_grammar()
    {
        var daily = CalendarRecurrenceParser.Parse("FREQ=DAILY;INTERVAL=2;COUNT=3");
        Assert.Equal(CalendarRecurrenceFrequency.Daily, daily.Frequency);
        Assert.Equal(2, daily.Interval);
        Assert.Empty(daily.ByDay);
        Assert.Equal(3, daily.Count);
        Assert.Null(daily.Until);

        var weekly = CalendarRecurrenceParser.Parse(
            "freq=weekly;interval=2;byday=WE,MO;UNTIL=20261231");
        Assert.Equal(CalendarRecurrenceFrequency.Weekly, weekly.Frequency);
        Assert.Equal(2, weekly.Interval);
        Assert.Equal([DayOfWeek.Monday, DayOfWeek.Wednesday], weekly.ByDay);
        Assert.Null(weekly.Count);
        var localUntil = Assert.IsType<CalendarRecurrenceUntil.LocalDate>(weekly.Until);
        Assert.Equal(new DateOnly(2026, 12, 31), localUntil.Date);

        var timed = CalendarRecurrenceParser.Parse("FREQ=DAILY;UNTIL=20261231T235959Z");
        var utcUntil = Assert.IsType<CalendarRecurrenceUntil.UtcInstant>(timed.Until);
        Assert.Equal(
            new DateTimeOffset(2026, 12, 31, 23, 59, 59, TimeSpan.Zero),
            utcUntil.Utc);

        var open = CalendarRecurrenceParser.Parse("FREQ=DAILY");
        Assert.Equal(1, open.Interval);
        Assert.Null(open.Count);
        Assert.Null(open.Until);
    }

    [Theory]
    [InlineData("FREQ=MONTHLY")]
    [InlineData("FREQ=YEARLY")]
    [InlineData("FREQ=HOURLY")]
    [InlineData("FREQ=MINUTELY")]
    [InlineData("FREQ=SECONDLY")]
    [InlineData("FREQ=DAILY;BYSETPOS=1")]
    [InlineData("FREQ=WEEKLY;BYMONTHDAY=1")]
    [InlineData("FREQ=WEEKLY;BYWEEKNO=1")]
    [InlineData("FREQ=DAILY;WKST=MO")]
    [InlineData("FREQ=DAILY;RDATE=20260101")]
    [InlineData("RRULE:FREQ=DAILY")]
    [InlineData("FREQ=DAILY;")]
    [InlineData("FREQ=DAILY;COUNT=1;UNTIL=20260101T000000Z")]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("FREQ=DAILY;INTERVAL=0")]
    [InlineData("FREQ=DAILY;INTERVAL=53")]
    [InlineData("FREQ=DAILY;COUNT=0")]
    [InlineData("FREQ=DAILY;COUNT=501")]
    [InlineData("FREQ=DAILY;BYDAY=MO")]
    [InlineData("FREQ=WEEKLY;BYDAY=MO,MO")]
    [InlineData("FREQ=WEEKLY;BYDAY=1MO")]
    [InlineData("FREQ=DAILY;UNTIL=2026-01-01")]
    [InlineData("FREQ=DAILY;COUNT=abc")]
    [InlineData("FREQ=DAILY;FREQ=WEEKLY")]
    [InlineData("FREQ=DAILY;BAD")]
    [InlineData("FREQ=DAILY; COUNT=1")]
    public void Parser_rejects_unsupported_frequencies_arbitrary_text_and_malformed_parts(
        string ruleText)
    {
        Assert.Throws<CalendarValidationException>(() =>
            CalendarRecurrenceParser.Parse(ruleText));
    }

    [Fact]
    public void Parser_rejects_oversized_rule_text()
    {
        Assert.Throws<CalendarValidationException>(() =>
            CalendarRecurrenceParser.Parse(
                "FREQ=DAILY;COUNT=1;" + new string('X', CalendarLimits.MaxRecurrenceTextLength)));
    }

    [Fact]
    public void Rule_until_must_match_kind_and_be_bounded()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var allDayStart = new DateOnly(2026, 2, 10);
        CalendarEventRecord AllDayWith(CalendarRecurrenceUntil until) =>
            AllDaySeries(
                calendar,
                allDayStart,
                allDayStart.AddDays(1),
                DailyRule(until: until));

        Assert.NotNull(CalendarValidation.ValidateEvent(
            AllDayWith(new CalendarRecurrenceUntil.LocalDate(allDayStart)), calendar));
        Assert.NotNull(CalendarValidation.ValidateEvent(
            AllDayWith(new CalendarRecurrenceUntil.LocalDate(new DateOnly(2028, 2, 10))), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            AllDayWith(new CalendarRecurrenceUntil.LocalDate(new DateOnly(2026, 2, 9))), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            AllDayWith(new CalendarRecurrenceUntil.LocalDate(new DateOnly(2028, 2, 11))), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            AllDayWith(new CalendarRecurrenceUntil.UtcInstant(
                new DateTimeOffset(2026, 2, 10, 0, 0, 0, TimeSpan.Zero))), calendar));

        var timedStart = CalendarTestSupport.DefaultStart;
        CalendarEventRecord TimedWith(CalendarRecurrenceUntil until) =>
            Series(
                calendar,
                timedStart,
                timedStart.AddHours(1),
                DailyRule(until: until));

        Assert.NotNull(CalendarValidation.ValidateEvent(
            TimedWith(new CalendarRecurrenceUntil.UtcInstant(timedStart)), calendar));
        Assert.NotNull(CalendarValidation.ValidateEvent(
            TimedWith(new CalendarRecurrenceUntil.UtcInstant(timedStart.AddYears(2))), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            TimedWith(new CalendarRecurrenceUntil.UtcInstant(timedStart.AddSeconds(-1))), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            TimedWith(new CalendarRecurrenceUntil.UtcInstant(timedStart.AddYears(2).AddSeconds(1))), calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            TimedWith(new CalendarRecurrenceUntil.LocalDate(new DateOnly(2026, 2, 10))), calendar));

        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            Series(
                calendar,
                timedStart,
                timedStart.AddHours(1),
                new CalendarRecurrenceRule(
                    (CalendarRecurrenceFrequency)99,
                    1,
                    [],
                    Count: 1,
                    Until: null)),
            calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            Series(
                calendar,
                timedStart,
                timedStart.AddHours(1),
                new CalendarRecurrenceRule(
                    CalendarRecurrenceFrequency.Daily,
                    1,
                    [],
                    Count: 1,
                    Until: new CalendarRecurrenceUntil.UtcInstant(timedStart))),
            calendar));
    }

    [Fact]
    public void Daily_expansion_is_deterministic_and_respects_count_and_window()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var start = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        var series = Series(calendar, start, start.AddHours(1), DailyRule(interval: 2, count: 4));
        var result = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero));
        Assert.False(result.Truncated);
        Assert.Equal(
            [
                "20260301T090000",
                "20260303T090000",
                "20260305T090000",
                "20260307T090000",
            ],
            result.Occurrences.Select(item => item.OccurrenceKey));
        Assert.All(result.Occurrences, item =>
        {
            var timed = Assert.IsType<CalendarEventTime.Timed>(item.Time);
            Assert.Equal(TimeSpan.FromHours(1), timed.EndAt - timed.StartAt);
            Assert.Equal(9, timed.StartAt.Hour);
            Assert.Equal(CalendarEventStatus.Confirmed, item.Status);
            Assert.False(item.IsOverride);
        });

        var repeated = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(
            result.Occurrences.Select(item => item.OccurrenceKey),
            repeated.Occurrences.Select(item => item.OccurrenceKey));

        var middle = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 3, 9, 30, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 5, 9, 45, 0, TimeSpan.Zero));
        Assert.Equal(
            ["20260303T090000", "20260305T090000"],
            middle.Occurrences.Select(item => item.OccurrenceKey));

        var afterCount = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 20, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 25, 0, 0, 0, TimeSpan.Zero));
        Assert.Empty(afterCount.Occurrences);
        Assert.False(afterCount.Truncated);
    }

    [Fact]
    public void Weekly_byday_and_interval_expand_in_order()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var start = new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);
        var series = Series(
            calendar,
            start,
            start.AddHours(1),
            WeeklyRule(
                interval: 2,
                byDay: [DayOfWeek.Wednesday, DayOfWeek.Monday],
                count: 6));
        var result = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 4, 3, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(
            [
                "20260302T090000",
                "20260304T090000",
                "20260316T090000",
                "20260318T090000",
                "20260330T090000",
                "20260401T090000",
            ],
            result.Occurrences.Select(item => item.OccurrenceKey));
        Assert.False(result.Truncated);
    }

    [Fact]
    public void Weekly_series_start_is_the_first_occurrence_even_when_byday_differs()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var start = new DateTimeOffset(2026, 3, 3, 9, 0, 0, TimeSpan.Zero);
        var series = Series(
            calendar,
            start,
            start.AddHours(1),
            WeeklyRule(
                interval: 1,
                byDay: [DayOfWeek.Monday, DayOfWeek.Wednesday],
                count: 4));
        var result = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 20, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(
            [
                "20260303T090000",
                "20260304T090000",
                "20260309T090000",
                "20260311T090000",
            ],
            result.Occurrences.Select(item => item.OccurrenceKey));
    }

    [Fact]
    public void All_day_series_keep_local_dates_and_exclusive_end_dates()
    {
        var calendar = CalendarTestSupport.PersonalCalendar(timeZone: "America/New_York");
        var series = AllDaySeries(
            calendar,
            new DateOnly(2026, 3, 6),
            new DateOnly(2026, 3, 7),
            WeeklyRule(
                interval: 1,
                byDay: [DayOfWeek.Monday, DayOfWeek.Friday],
                count: 3));
        var result = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 20, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(
            ["20260306", "20260309", "20260313"],
            result.Occurrences.Select(item => item.OccurrenceKey));
        foreach (var occurrence in result.Occurrences)
        {
            var allDay = Assert.IsType<CalendarEventTime.AllDay>(occurrence.Time);
            Assert.Equal(
                occurrence.OccurrenceKey,
                allDay.StartDate.ToString("yyyyMMdd"));
            Assert.Equal(allDay.StartDate.AddDays(1), allDay.EndDateExclusive);
        }
    }

    [Fact]
    public void Open_ended_series_jump_to_far_windows_without_unbounded_loops()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var oldStart = new DateTimeOffset(2000, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var daily = Series(
            calendar,
            oldStart,
            oldStart.AddHours(1),
            DailyRule());
        var dailyResult = CalendarRecurrenceExpander.Expand(
            calendar,
            daily,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 6, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(
            [
                "20260101T090000",
                "20260102T090000",
                "20260103T090000",
                "20260104T090000",
                "20260105T090000",
            ],
            dailyResult.Occurrences.Select(item => item.OccurrenceKey));

        var weeklyStart = new DateTimeOffset(2026, 1, 5, 9, 0, 0, TimeSpan.Zero);
        var weekly = Series(
            calendar,
            weeklyStart,
            weeklyStart.AddHours(1),
            WeeklyRule(
                interval: 4,
                byDay: [DayOfWeek.Monday, DayOfWeek.Wednesday]));
        var weeklyResult = CalendarRecurrenceExpander.Expand(
            calendar,
            weekly,
            new DateTimeOffset(2026, 3, 2, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 20, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(
            ["20260302T090000", "20260304T090000"],
            weeklyResult.Occurrences.Select(item => item.OccurrenceKey));
    }

    [Fact]
    public void Expansion_caps_and_window_limits_are_enforced()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var start = new DateTimeOffset(2026, 1, 1, 9, 0, 0, TimeSpan.Zero);
        var series = Series(calendar, start, start.AddHours(1), DailyRule());
        var capped = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 12, 31, 0, 0, 0, TimeSpan.Zero),
            maxOccurrences: 10);
        Assert.True(capped.Truncated);
        Assert.Equal(10, capped.Occurrences.Count);
        Assert.Equal("20260101T090000", capped.Occurrences[0].OccurrenceKey);
        Assert.Equal("20260110T090000", capped.Occurrences[^1].OccurrenceKey);

        var counted = Series(
            calendar,
            start,
            start.AddHours(1),
            DailyRule(count: CalendarLimits.MaxRecurrenceCount));
        var full = CalendarRecurrenceExpander.Expand(
            calendar,
            counted,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2027, 12, 31, 0, 0, 0, TimeSpan.Zero));
        Assert.False(full.Truncated);
        Assert.Equal(CalendarLimits.MaxRecurrenceCount, full.Occurrences.Count);

        Assert.Throws<CalendarValidationException>(() => CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            maxOccurrences: 0));
        Assert.Throws<CalendarValidationException>(() => CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            maxOccurrences: CalendarLimits.MaxOccurrencesPerExpansion + 1));
        Assert.Throws<CalendarValidationException>(() => CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero)));
        Assert.Throws<CalendarValidationException>(() => CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2040, 1, 1, 0, 0, 0, TimeSpan.Zero)));
    }

    [Fact]
    public void Dst_vectors_match_the_shared_operations_policy()
    {
        var zone = TimeZoneInfo.FindSystemTimeZoneById("America/New_York");
        var springDate = new DateOnly(2026, 3, 8);
        var fallDate = new DateOnly(2026, 11, 1);
        Assert.Equal(
            new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero),
            PlatformTimeZones.ResolveLocal(zone, springDate, 150));
        Assert.Equal(
            new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero),
            PlatformTimeZones.ResolveLocal(zone, fallDate, 90));
        Assert.Equal(
            PlatformTimeZones.ResolveLocal(zone, new DateTime(2026, 3, 8, 2, 30, 0)),
            OperationsCalendarResolver.ResolveLocal(zone, springDate, 150));
        Assert.Equal(
            PlatformTimeZones.ResolveLocal(zone, new DateTime(2026, 11, 1, 1, 30, 0)),
            RuleTimeSchedules.ConvertLocalToUtc(zone, new DateTime(2026, 11, 1, 1, 30, 0)));
        Assert.Equal(
            new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero),
            RuleTimeSchedules.ConvertLocalToUtc(zone, new DateTime(2026, 3, 8, 2, 30, 0)));
    }

    [Fact]
    public void Recurring_events_apply_dst_to_local_wall_times_and_keep_original_keys()
    {
        var calendar = CalendarTestSupport.PersonalCalendar(timeZone: "America/New_York");
        var springStart = new DateTimeOffset(2026, 3, 7, 7, 30, 0, TimeSpan.Zero);
        var spring = Series(
            calendar,
            springStart,
            springStart.AddHours(1),
            DailyRule(count: 3));
        var springResult = CalendarRecurrenceExpander.Expand(
            calendar,
            spring,
            new DateTimeOffset(2026, 3, 7, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(
            ["20260307T023000", "20260308T023000", "20260309T023000"],
            springResult.Occurrences.Select(item => item.OccurrenceKey));
        var springOccurrences = springResult.Occurrences
            .Select(item => Assert.IsType<CalendarEventTime.Timed>(item.Time))
            .ToArray();
        Assert.Equal(
            new DateTimeOffset(2026, 3, 7, 7, 30, 0, TimeSpan.Zero),
            springOccurrences[0].StartAt);
        Assert.Equal(
            new DateTimeOffset(2026, 3, 7, 8, 30, 0, TimeSpan.Zero),
            springOccurrences[0].EndAt);
        Assert.Equal(
            new DateTimeOffset(2026, 3, 8, 7, 0, 0, TimeSpan.Zero),
            springOccurrences[1].StartAt);
        Assert.Equal(
            new DateTimeOffset(2026, 3, 8, 7, 30, 0, TimeSpan.Zero),
            springOccurrences[1].EndAt);
        Assert.Equal(
            new DateTimeOffset(2026, 3, 9, 6, 30, 0, TimeSpan.Zero),
            springOccurrences[2].StartAt);
        Assert.Equal(
            new DateTimeOffset(2026, 3, 9, 7, 30, 0, TimeSpan.Zero),
            springOccurrences[2].EndAt);

        var fallStart = new DateTimeOffset(2026, 10, 31, 5, 30, 0, TimeSpan.Zero);
        var fall = Series(
            calendar,
            fallStart,
            fallStart.AddHours(1),
            DailyRule(count: 2));
        var fallResult = CalendarRecurrenceExpander.Expand(
            calendar,
            fall,
            new DateTimeOffset(2026, 10, 31, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 11, 3, 0, 0, 0, TimeSpan.Zero));
        var fallOccurrences = fallResult.Occurrences
            .Select(item => Assert.IsType<CalendarEventTime.Timed>(item.Time))
            .ToArray();
        Assert.Equal(
            new DateTimeOffset(2026, 11, 1, 5, 30, 0, TimeSpan.Zero),
            fallOccurrences[1].StartAt);
        Assert.Equal(
            new DateTimeOffset(2026, 11, 1, 7, 30, 0, TimeSpan.Zero),
            fallOccurrences[1].EndAt);
    }

    [Fact]
    public void All_day_dst_boundaries_use_local_midnight_policy()
    {
        var calendar = CalendarTestSupport.PersonalCalendar(timeZone: "America/New_York");
        var single = AllDaySeries(
            calendar,
            new DateOnly(2026, 3, 8),
            new DateOnly(2026, 3, 9),
            DailyRule(count: 1));
        var overlapping = CalendarRecurrenceExpander.Expand(
            calendar,
            single,
            new DateTimeOffset(2026, 3, 8, 5, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 8, 5, 30, 0, TimeSpan.Zero));
        var occurrence = Assert.Single(overlapping.Occurrences);
        Assert.Equal("20260308", occurrence.OccurrenceKey);
        Assert.Equal(
            new CalendarEventTime.AllDay(new DateOnly(2026, 3, 8), new DateOnly(2026, 3, 9)),
            occurrence.Time);
        Assert.Empty(CalendarRecurrenceExpander.Expand(
            calendar,
            single,
            new DateTimeOffset(2026, 3, 8, 4, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 8, 5, 0, 0, TimeSpan.Zero)).Occurrences);
        Assert.Empty(CalendarRecurrenceExpander.Expand(
            calendar,
            single,
            new DateTimeOffset(2026, 3, 9, 4, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 9, 5, 0, 0, TimeSpan.Zero)).Occurrences);

        var recurring = AllDaySeries(
            calendar,
            new DateOnly(2026, 3, 8),
            new DateOnly(2026, 3, 9),
            DailyRule(count: 2));
        var twoDays = CalendarRecurrenceExpander.Expand(
            calendar,
            recurring,
            new DateTimeOffset(2026, 3, 8, 5, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 10, 4, 0, 0, TimeSpan.Zero));
        Assert.Equal(
            ["20260308", "20260309"],
            twoDays.Occurrences.Select(item => item.OccurrenceKey));
    }

    [Fact]
    public void Single_occurrences_can_move_or_cancel_and_keep_the_original_key()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var start = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        var exceptions = new[]
        {
            new CalendarOccurrenceException(
                "cevt_test",
                "20260302T090000",
                CalendarOccurrenceExceptionAction.Cancelled),
            new CalendarOccurrenceException(
                "cevt_test",
                "20260303T090000",
                CalendarOccurrenceExceptionAction.Modified,
                new CalendarEventTime.Timed(
                    new DateTimeOffset(2026, 3, 3, 14, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2026, 3, 3, 15, 0, 0, TimeSpan.Zero)),
                Title: "Moved"),
            new CalendarOccurrenceException(
                "cevt_test",
                "20260304T090000",
                CalendarOccurrenceExceptionAction.Modified,
                new CalendarEventTime.Timed(
                    new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero),
                    new DateTimeOffset(2026, 3, 10, 10, 0, 0, TimeSpan.Zero))),
        };
        var series = Series(
            calendar,
            start,
            start.AddHours(1),
            DailyRule(count: 4),
            exceptions);

        var result = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 5, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(
            ["20260301T090000", "20260303T090000"],
            result.Occurrences.Select(item => item.OccurrenceKey));
        var moved = result.Occurrences[1];
        Assert.True(moved.IsOverride);
        var movedTime = Assert.IsType<CalendarEventTime.Timed>(moved.Time);
        Assert.Equal(
            new DateTimeOffset(2026, 3, 3, 14, 0, 0, TimeSpan.Zero),
            movedTime.StartAt);
        Assert.False(result.Occurrences[0].IsOverride);

        var movedIn = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 11, 0, 0, 0, TimeSpan.Zero));
        var movedInOccurrence = Assert.Single(movedIn.Occurrences);
        Assert.Equal("20260304T090000", movedInOccurrence.OccurrenceKey);
        Assert.True(movedInOccurrence.IsOverride);
        var movedInTime = Assert.IsType<CalendarEventTime.Timed>(movedInOccurrence.Time);
        Assert.Equal(
            new DateTimeOffset(2026, 3, 10, 9, 0, 0, TimeSpan.Zero),
            movedInTime.StartAt);
    }

    [Fact]
    public void Occurrence_exceptions_are_bounded_and_must_name_real_occurrences()
    {
        var calendar = CalendarTestSupport.SharedCalendar();
        var start = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        CalendarEventRecord WithExceptions(
            CalendarRecurrenceRule rule,
            params CalendarOccurrenceException[] exceptions) =>
            Series(calendar, start, start.AddHours(1), rule, exceptions);

        var daily = DailyRule(count: 4);
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            WithExceptions(
                daily,
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260301T100000",
                    CalendarOccurrenceExceptionAction.Cancelled)),
            calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            WithExceptions(
                daily,
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260302T090000",
                    CalendarOccurrenceExceptionAction.Cancelled),
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260302T090000",
                    CalendarOccurrenceExceptionAction.Cancelled)),
            calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            WithExceptions(
                daily,
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260302T090000",
                    CalendarOccurrenceExceptionAction.Modified)),
            calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            WithExceptions(
                daily,
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260302T090000",
                    CalendarOccurrenceExceptionAction.Cancelled,
                    new CalendarEventTime.Timed(
                        new DateTimeOffset(2026, 3, 2, 10, 0, 0, TimeSpan.Zero),
                        new DateTimeOffset(2026, 3, 2, 11, 0, 0, TimeSpan.Zero)))),
            calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            WithExceptions(
                daily,
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260302T090000",
                    CalendarOccurrenceExceptionAction.Modified,
                    new CalendarEventTime.AllDay(
                        new DateOnly(2026, 3, 2),
                        new DateOnly(2026, 3, 3)))),
            calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            WithExceptions(
                daily,
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260302T090000",
                    CalendarOccurrenceExceptionAction.Modified,
                    new CalendarEventTime.Timed(
                        new DateTimeOffset(2026, 3, 2, 10, 0, 0, TimeSpan.Zero),
                        new DateTimeOffset(2026, 3, 2, 11, 0, 0, TimeSpan.Zero)),
                    Title: "<b>bad</b>")),
            calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            WithExceptions(
                daily,
                new CalendarOccurrenceException(
                    "cevt_other",
                    "20260302T090000",
                    CalendarOccurrenceExceptionAction.Cancelled)),
            calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            WithExceptions(
                daily,
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260302",
                    CalendarOccurrenceExceptionAction.Cancelled)),
            calendar));
        Assert.Throws<CalendarValidationException>(() => CalendarValidation.ValidateEvent(
            CalendarTestSupport.EventRecord(
                calendar,
                exceptions:
                [
                    new CalendarOccurrenceException(
                        "cevt_test",
                        "20260210T150000",
                        CalendarOccurrenceExceptionAction.Cancelled),
                ]),
            calendar));
        var tooMany = Enumerable.Range(0, CalendarLimits.MaxOccurrenceExceptions + 1)
            .Select(index => new CalendarOccurrenceException(
                "cevt_test",
                new DateOnly(2026, 3, 1).AddDays(index).ToString("yyyyMMdd") + "T090000",
                CalendarOccurrenceExceptionAction.Cancelled))
            .ToArray();
        var longSeries = Series(
            calendar,
            start,
            start.AddHours(1),
            DailyRule(count: CalendarLimits.MaxRecurrenceCount),
            tooMany);
        Assert.Throws<CalendarValidationException>(() =>
            CalendarValidation.ValidateEvent(longSeries, calendar));
    }

    [Fact]
    public void Cancelled_series_returns_no_occurrences()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var start = new DateTimeOffset(2026, 3, 1, 9, 0, 0, TimeSpan.Zero);
        var series = Series(
            calendar,
            start,
            start.AddHours(1),
            DailyRule(count: 3),
            status: CalendarEventStatus.Cancelled,
            cancelledAt: CalendarTestSupport.BaseTime.AddHours(1));
        var result = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 3, 10, 0, 0, 0, TimeSpan.Zero));
        Assert.Empty(result.Occurrences);
        Assert.False(result.Truncated);
    }

    [Fact]
    public void Expansion_is_sorted_unique_bounded_and_deterministic_for_generated_rules()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var random = new Random(20261226);
        for (var iteration = 0; iteration < 25; iteration++)
        {
            var startDate = new DateOnly(2026, 1, 1).AddDays(random.Next(0, 30));
            var startOffset = new DateTimeOffset(
                startDate.ToDateTime(new TimeOnly(9, 0)),
                TimeSpan.Zero);
            var interval = random.Next(1, 5);
            var count = random.Next(1, 15);
            CalendarRecurrenceRule rule;
            if (random.Next(0, 2) == 0)
            {
                rule = DailyRule(interval, count);
            }
            else
            {
                var days = new List<DayOfWeek>();
                foreach (var day in Enum.GetValues<DayOfWeek>())
                {
                    if (random.Next(0, 3) == 0)
                    {
                        days.Add(day);
                    }
                }

                rule = WeeklyRule(interval, days, count);
            }

            var series = Series(calendar, startOffset, startOffset.AddHours(1), rule);
            var windowStart = new DateTimeOffset(startDate.ToDateTime(TimeOnly.MinValue), TimeSpan.Zero)
                .AddDays(-1);
            var windowEnd = windowStart.AddDays(120);
            var first = CalendarRecurrenceExpander.Expand(
                calendar,
                series,
                windowStart,
                windowEnd,
                maxOccurrences: 50);
            var second = CalendarRecurrenceExpander.Expand(
                calendar,
                series,
                windowStart,
                windowEnd,
                maxOccurrences: 50);
            Assert.Equal(
                first.Occurrences.Select(item => item.OccurrenceKey),
                second.Occurrences.Select(item => item.OccurrenceKey));
            Assert.True(first.Occurrences.Count <= count);
            Assert.True(first.Occurrences.Count <= 50);
            Assert.False(first.Truncated);
            var keys = first.Occurrences.Select(item => item.OccurrenceKey).ToArray();
            Assert.Equal(keys.Length, keys.Distinct(StringComparer.Ordinal).Count());
            var previous = DateTimeOffset.MinValue;
            foreach (var occurrence in first.Occurrences)
            {
                var timed = Assert.IsType<CalendarEventTime.Timed>(occurrence.Time);
                Assert.True(timed.StartAt >= previous);
                previous = timed.StartAt;
                Assert.True(timed.StartAt < windowEnd);
                Assert.True(timed.EndAt > windowStart);
                Assert.Equal(TimeSpan.FromHours(1), timed.EndAt - timed.StartAt);
                Assert.True(DateTime.TryParseExact(
                    occurrence.OccurrenceKey,
                    "yyyyMMdd'T'HHmmss",
                    CultureInfo.InvariantCulture,
                    DateTimeStyles.None,
                    out var wall));
                Assert.True(DateOnly.FromDateTime(wall) >= startDate);
                Assert.Equal(9, wall.Hour);
                Assert.Equal(0, wall.Minute);
            }
        }
    }
}
