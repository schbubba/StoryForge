using System.Text;
using StoryForge.Calendar;

namespace StoryForge.Tests;

public sealed class ICalendarRendererTests
{
    [Fact]
    public void Escape_escapes_text_metacharacters_and_normalizes_line_endings()
    {
        Assert.Equal(
            @"a\\b\;c\,d\ne\nf\ng",
            ICalendarText.Escape("a\\b;c,d\r\ne\rf\ng"));
        Assert.Equal(
            "café 😀 日本\\,\\;",
            ICalendarText.Escape("café 😀 日本,;"));
        Assert.Equal("abc", ICalendarText.Escape("a\0\u0007\tb\u2028c"));
        Assert.Equal(string.Empty, ICalendarText.Escape(null));
    }

    [Fact]
    public void FoldLine_uses_75_octets_and_never_splits_utf8_sequences()
    {
        var line = "SUMMARY:" + new string('a', 100);
        var folded = ICalendarText.FoldLine(line);
        var lines = folded.Split("\r\n", StringSplitOptions.None);
        Assert.Equal(2, lines.Length);
        Assert.Equal(75, Encoding.UTF8.GetByteCount(lines[0]));
        Assert.StartsWith(" ", lines[1], StringComparison.Ordinal);
        Assert.True(Encoding.UTF8.GetByteCount(lines[1]) <= 75);
        Assert.Equal(line, folded.Replace("\r\n ", string.Empty, StringComparison.Ordinal));
        Assert.DoesNotContain('\r', folded.Replace("\r\n", string.Empty, StringComparison.Ordinal));
        Assert.DoesNotContain('\n', folded.Replace("\r\n", string.Empty, StringComparison.Ordinal));

        var unicodeLine = "DESCRIPTION:" + string.Concat(Enumerable.Repeat("é😀日", 25));
        var unicodeFolded = ICalendarText.FoldLine(unicodeLine);
        var unicodeLines = unicodeFolded.Split("\r\n", StringSplitOptions.None);
        Assert.True(unicodeLines.Length > 2);
        Assert.All(unicodeLines, item =>
            Assert.True(Encoding.UTF8.GetByteCount(item) <= 75));
        Assert.Equal(
            unicodeLine,
            unicodeFolded.Replace("\r\n ", string.Empty, StringComparison.Ordinal));
        Assert.DoesNotContain('\uFFFD', unicodeFolded);
        Assert.Equal(
            unicodeFolded,
            Encoding.UTF8.GetString(Encoding.UTF8.GetBytes(unicodeFolded)));

        var joined = ICalendarText.FoldLines([line, "END:VEVENT"]);
        Assert.EndsWith("\r\n", joined, StringComparison.Ordinal);
        Assert.Contains("\r\nEND:VEVENT\r\n", joined, StringComparison.Ordinal);
        Assert.Throws<CalendarValidationException>(() =>
            ICalendarText.FoldLine("BAD\r\nLINE"));
        Assert.Throws<CalendarValidationException>(() =>
            ICalendarText.FoldLine("BAD\nLINE"));
    }

    [Fact]
    public void RenderVAlarm_renders_bounded_triggers()
    {
        var zero = ICalendarRenderer.RenderVAlarm(new CalendarReminder(0));
        Assert.Contains("TRIGGER:PT0M\r\n", zero, StringComparison.Ordinal);
        Assert.Contains("ACTION:DISPLAY\r\n", zero, StringComparison.Ordinal);
        Assert.Contains("BEGIN:VALARM\r\n", zero, StringComparison.Ordinal);
        Assert.EndsWith("END:VALARM\r\n", zero, StringComparison.Ordinal);
        AssertCrlfOnly(zero);

        var fifteen = ICalendarRenderer.RenderVAlarm(new CalendarReminder(15));
        Assert.Contains("TRIGGER:-PT15M\r\n", fifteen, StringComparison.Ordinal);
        var week = ICalendarRenderer.RenderVAlarm(new CalendarReminder(10080));
        Assert.Contains("TRIGGER:-PT10080M\r\n", week, StringComparison.Ordinal);

        Assert.Throws<CalendarValidationException>(() =>
            ICalendarRenderer.RenderVAlarm(new CalendarReminder(-1)));
        Assert.Throws<CalendarValidationException>(() =>
            ICalendarRenderer.RenderVAlarm(new CalendarReminder(10081)));
    }

    [Fact]
    public void RenderVEvent_timed_escapes_fields_folds_and_uses_stored_times()
    {
        var calendar = CalendarTestSupport.PersonalCalendar(timeZone: "America/New_York");
        var eventRecord = CalendarTestSupport.EventRecord(
            calendar,
            visibility: CalendarEventVisibility.Private,
            title: "Plan, review; Q1\\2",
            description: "Line 1\r\nLine 2",
            location: "Room, 1; floor 2",
            meetingUrl: "https://example.com/meet?a=1&b=2",
            reminders: [new CalendarReminder(15), new CalendarReminder(0)],
            sequence: 7,
            updatedAt: new DateTimeOffset(2026, 2, 1, 12, 34, 56, TimeSpan.Zero));
        var rendered = ICalendarRenderer.RenderVEvent(calendar, eventRecord);

        AssertCrlfOnly(rendered);
        Assert.Contains("BEGIN:VEVENT\r\n", rendered, StringComparison.Ordinal);
        Assert.Contains("UID:cevt_test@storyforge\r\n", rendered, StringComparison.Ordinal);
        Assert.Contains("SEQUENCE:7\r\n", rendered, StringComparison.Ordinal);
        Assert.Contains("DTSTAMP:20260201T123456Z\r\n", rendered, StringComparison.Ordinal);
        Assert.Contains(
            "DTSTART;TZID=America/New_York:20260210T100000\r\n",
            rendered,
            StringComparison.Ordinal);
        Assert.Contains(
            "DTEND;TZID=America/New_York:20260210T110000\r\n",
            rendered,
            StringComparison.Ordinal);
        Assert.Contains(
            "SUMMARY:Plan\\, review\\; Q1\\\\2\r\n",
            rendered,
            StringComparison.Ordinal);
        Assert.Contains(
            "DESCRIPTION:Line 1\\nLine 2\r\n",
            rendered,
            StringComparison.Ordinal);
        Assert.Contains(
            "LOCATION:Room\\, 1\\; floor 2\r\n",
            rendered,
            StringComparison.Ordinal);
        Assert.Contains("STATUS:CONFIRMED\r\n", rendered, StringComparison.Ordinal);
        Assert.Contains("CLASS:PRIVATE\r\n", rendered, StringComparison.Ordinal);
        Assert.Contains("TRIGGER:PT0M\r\n", rendered, StringComparison.Ordinal);
        Assert.Contains("TRIGGER:-PT15M\r\n", rendered, StringComparison.Ordinal);
        Assert.EndsWith("END:VEVENT\r\n", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("ORGANIZER", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("ATTENDEE", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("URL:", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("example.com", rendered, StringComparison.Ordinal);

        var minimal = ICalendarRenderer.RenderVEvent(
            calendar,
            eventRecord,
            options: new ICalendarRenderOptions(
                IncludeDescription: false,
                IncludeLocation: false,
                IncludeReminders: false,
                IncludeMeetingUrl: true));
        Assert.DoesNotContain("DESCRIPTION:", minimal, StringComparison.Ordinal);
        Assert.DoesNotContain("LOCATION:", minimal, StringComparison.Ordinal);
        Assert.DoesNotContain("VALARM", minimal, StringComparison.Ordinal);
        Assert.Contains(
            "URL:https://example.com/meet?a=1&b=2\r\n",
            minimal,
            StringComparison.Ordinal);

        var longTitle = CalendarTestSupport.EventRecord(
            calendar,
            title: new string('W', 200));
        var longRendered = ICalendarRenderer.RenderVEvent(calendar, longTitle);
        AssertCrlfOnly(longRendered);
        Assert.Contains("\r\n ", longRendered, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderVEvent_uses_cancelled_time_for_dtstamp_and_all_day_value_dates()
    {
        var calendar = CalendarTestSupport.PersonalCalendar(timeZone: "America/New_York");
        var cancelled = CalendarTestSupport.EventRecord(
            calendar,
            status: CalendarEventStatus.Cancelled,
            updatedAt: CalendarTestSupport.BaseTime,
            cancelledAt: CalendarTestSupport.BaseTime.AddHours(2));
        var rendered = ICalendarRenderer.RenderVEvent(calendar, cancelled);
        Assert.Contains("DTSTAMP:20260115T140000Z\r\n", rendered, StringComparison.Ordinal);
        Assert.Contains("STATUS:CANCELLED\r\n", rendered, StringComparison.Ordinal);
        Assert.DoesNotContain("CLASS:PRIVATE", rendered, StringComparison.Ordinal);

        var allDay = CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.AllDay(
                new DateOnly(2026, 3, 8),
                new DateOnly(2026, 3, 9)),
            description: null,
            location: null);
        var allDayRendered = ICalendarRenderer.RenderVEvent(calendar, allDay);
        AssertCrlfOnly(allDayRendered);
        Assert.Contains("DTSTART;VALUE=DATE:20260308\r\n", allDayRendered, StringComparison.Ordinal);
        Assert.Contains("DTEND;VALUE=DATE:20260309\r\n", allDayRendered, StringComparison.Ordinal);
        Assert.DoesNotContain("TZID=", allDayRendered, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderVEvent_series_renders_rrule_exdate_and_override_components()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var start = new DateTimeOffset(2026, 3, 2, 9, 0, 0, TimeSpan.Zero);
        var series = CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.Timed(start, start.AddHours(1)),
            title: "Series",
            description: null,
            location: null,
            recurrence: new CalendarRecurrenceRule(
                CalendarRecurrenceFrequency.Weekly,
                2,
                [DayOfWeek.Wednesday, DayOfWeek.Monday],
                Count: 4,
                Until: null),
            exceptions:
            [
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260304T090000",
                    CalendarOccurrenceExceptionAction.Cancelled),
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260316T090000",
                    CalendarOccurrenceExceptionAction.Modified,
                    new CalendarEventTime.Timed(
                        new DateTimeOffset(2026, 3, 17, 10, 0, 0, TimeSpan.Zero),
                        new DateTimeOffset(2026, 3, 17, 11, 0, 0, TimeSpan.Zero)),
                    Title: "Moved"),
            ]);

        var master = ICalendarRenderer.RenderVEvent(calendar, series);
        AssertCrlfOnly(master);
        Assert.Contains(
            "RRULE:FREQ=WEEKLY;INTERVAL=2;BYDAY=MO,WE;COUNT=4\r\n",
            master,
            StringComparison.Ordinal);
        Assert.Contains(
            "EXDATE;TZID=UTC:20260304T090000\r\n",
            master,
            StringComparison.Ordinal);
        Assert.Contains("UID:cevt_test@storyforge\r\n", master, StringComparison.Ordinal);
        Assert.DoesNotContain("RECURRENCE-ID", master, StringComparison.Ordinal);

        var expanded = CalendarRecurrenceExpander.Expand(
            calendar,
            series,
            new DateTimeOffset(2026, 3, 1, 0, 0, 0, TimeSpan.Zero),
            new DateTimeOffset(2026, 4, 1, 0, 0, 0, TimeSpan.Zero));
        Assert.Equal(
            ["20260302T090000", "20260316T090000", "20260318T090000"],
            expanded.Occurrences.Select(item => item.OccurrenceKey));

        var firstOccurrence = ICalendarRenderer.RenderVEvent(
            calendar,
            series,
            expanded.Occurrences[0]);
        AssertCrlfOnly(firstOccurrence);
        Assert.Contains(
            "UID:cevt_test.20260302T090000@storyforge\r\n",
            firstOccurrence,
            StringComparison.Ordinal);
        Assert.DoesNotContain("RECURRENCE-ID", firstOccurrence, StringComparison.Ordinal);

        var linkedOccurrence = ICalendarRenderer.RenderVEvent(
            calendar,
            series,
            expanded.Occurrences[0],
            new ICalendarRenderOptions(UseOccurrenceUid: false));
        Assert.Contains("UID:cevt_test@storyforge\r\n", linkedOccurrence, StringComparison.Ordinal);
        Assert.Contains(
            "RECURRENCE-ID;TZID=UTC:20260302T090000\r\n",
            linkedOccurrence,
            StringComparison.Ordinal);

        var overrideComponent = ICalendarRenderer.RenderVEventOverride(
            calendar,
            series,
            series.Exceptions[1]);
        AssertCrlfOnly(overrideComponent);
        Assert.Contains("UID:cevt_test@storyforge\r\n", overrideComponent, StringComparison.Ordinal);
        Assert.Contains(
            "RECURRENCE-ID;TZID=UTC:20260316T090000\r\n",
            overrideComponent,
            StringComparison.Ordinal);
        Assert.Contains(
            "DTSTART;TZID=UTC:20260317T100000\r\n",
            overrideComponent,
            StringComparison.Ordinal);
        Assert.Contains(
            "DTEND;TZID=UTC:20260317T110000\r\n",
            overrideComponent,
            StringComparison.Ordinal);
        Assert.Contains("SUMMARY:Moved\r\n", overrideComponent, StringComparison.Ordinal);
        Assert.DoesNotContain("RRULE:", overrideComponent, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderVEvent_all_day_series_renders_date_until_and_exdate()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var series = CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.AllDay(
                new DateOnly(2026, 3, 1),
                new DateOnly(2026, 3, 2)),
            title: "Daily",
            description: null,
            location: null,
            recurrence: new CalendarRecurrenceRule(
                CalendarRecurrenceFrequency.Daily,
                1,
                [],
                Count: null,
                Until: new CalendarRecurrenceUntil.LocalDate(new DateOnly(2026, 3, 5))),
            exceptions:
            [
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260303",
                    CalendarOccurrenceExceptionAction.Cancelled),
            ]);
        var rendered = ICalendarRenderer.RenderVEvent(calendar, series);
        AssertCrlfOnly(rendered);
        Assert.Contains(
            "RRULE:FREQ=DAILY;UNTIL=20260305\r\n",
            rendered,
            StringComparison.Ordinal);
        Assert.Contains(
            "EXDATE;VALUE=DATE:20260303\r\n",
            rendered,
            StringComparison.Ordinal);
    }

    [Fact]
    public void RenderVEventOverride_all_day_uses_value_dates_and_recurrence_id()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var series = CalendarTestSupport.EventRecord(
            calendar,
            time: new CalendarEventTime.AllDay(
                new DateOnly(2026, 3, 1),
                new DateOnly(2026, 3, 2)),
            title: "Daily",
            description: null,
            location: null,
            recurrence: new CalendarRecurrenceRule(
                CalendarRecurrenceFrequency.Daily,
                1,
                [],
                Count: 3,
                Until: null),
            exceptions:
            [
                new CalendarOccurrenceException(
                    "cevt_test",
                    "20260302",
                    CalendarOccurrenceExceptionAction.Modified,
                    new CalendarEventTime.AllDay(
                        new DateOnly(2026, 3, 5),
                        new DateOnly(2026, 3, 7)),
                    Title: "Moved day"),
            ]);
        var overrideComponent = ICalendarRenderer.RenderVEventOverride(
            calendar,
            series,
            series.Exceptions[0]);
        AssertCrlfOnly(overrideComponent);
        Assert.Contains("UID:cevt_test@storyforge\r\n", overrideComponent, StringComparison.Ordinal);
        Assert.Contains(
            "RECURRENCE-ID;VALUE=DATE:20260302\r\n",
            overrideComponent,
            StringComparison.Ordinal);
        Assert.Contains(
            "DTSTART;VALUE=DATE:20260305\r\n",
            overrideComponent,
            StringComparison.Ordinal);
        Assert.Contains(
            "DTEND;VALUE=DATE:20260307\r\n",
            overrideComponent,
            StringComparison.Ordinal);
        Assert.Contains("SUMMARY:Moved day\r\n", overrideComponent, StringComparison.Ordinal);
        Assert.DoesNotContain("TZID=", overrideComponent, StringComparison.Ordinal);
    }

    [Fact]
    public void RenderVCalendar_wraps_components_with_required_header_and_crlf()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var eventRecord = CalendarTestSupport.EventRecord(calendar, description: null, location: null);
        var component = ICalendarRenderer.RenderVEvent(calendar, eventRecord);
        var rendered = ICalendarRenderer.RenderVCalendar([component]);
        AssertCrlfOnly(rendered);
        Assert.StartsWith(
            "BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//StoryForge//Platform Calendar 1.0//EN\r\nCALSCALE:GREGORIAN\r\nMETHOD:PUBLISH\r\nBEGIN:VEVENT\r\n",
            rendered,
            StringComparison.Ordinal);
        Assert.EndsWith("END:VEVENT\r\nEND:VCALENDAR\r\n", rendered, StringComparison.Ordinal);
        Assert.Throws<CalendarValidationException>(() =>
            ICalendarRenderer.RenderVCalendar([string.Empty]));
    }

    [Fact]
    public void Stable_uid_is_deterministic_and_validates_parts()
    {
        Assert.Equal("cevt_abc@storyforge", ICalendarRenderer.StableUid("cevt_abc"));
        Assert.Equal(
            "cevt_abc.20260301T090000@storyforge",
            ICalendarRenderer.StableUid("cevt_abc", "20260301T090000"));
        Assert.Equal(
            ICalendarRenderer.StableUid("cevt_abc", "20260301T090000"),
            ICalendarRenderer.StableUid("cevt_abc", "20260301T090000"));
        Assert.Throws<CalendarValidationException>(() =>
            ICalendarRenderer.StableUid("bad id"));
        Assert.Throws<CalendarValidationException>(() =>
            ICalendarRenderer.StableUid("cevt_abc", "bad@key"));
    }

    [Fact]
    public void Renderer_rejects_unvalidated_unsafe_text()
    {
        var calendar = CalendarTestSupport.PersonalCalendar();
        var invalid = CalendarTestSupport.EventRecord(calendar, title: "<script>x</script>");
        Assert.Throws<CalendarValidationException>(() =>
            ICalendarRenderer.RenderVEvent(calendar, invalid));
        var invalidMeeting = CalendarTestSupport.EventRecord(calendar, meetingUrl: "http://example.com");
        Assert.Throws<CalendarValidationException>(() =>
            ICalendarRenderer.RenderVEvent(calendar, invalidMeeting));
    }

    [Fact]
    public void Escaping_and_folding_properties_hold_for_generated_utf8_text()
    {
        var random = new Random(554433);
        const string alphabet = "abcXYZ 123,;\\\r\n\té日😀";
        for (var iteration = 0; iteration < 80; iteration++)
        {
            var length = random.Next(0, 180);
            var chars = new char[length];
            for (var index = 0; index < length; index++)
            {
                chars[index] = alphabet[random.Next(alphabet.Length)];
            }

            var input = new string(chars);
            var escaped = ICalendarText.Escape(input);
            Assert.DoesNotContain('\r', escaped);
            Assert.DoesNotContain('\n', escaped);
            Assert.DoesNotContain('\t', escaped);
            Assert.DoesNotContain('\0', escaped);

            var logicalLine = "DESCRIPTION:" + escaped;
            var folded = ICalendarText.FoldLine(logicalLine);
            Assert.Equal(
                logicalLine,
                folded.Replace("\r\n ", string.Empty, StringComparison.Ordinal));
            var foldedWithoutLineEnds = folded.Replace("\r\n", string.Empty, StringComparison.Ordinal);
            Assert.DoesNotContain('\r', foldedWithoutLineEnds);
            Assert.DoesNotContain('\n', foldedWithoutLineEnds);
            foreach (var line in folded.Split("\r\n", StringSplitOptions.None))
            {
                Assert.InRange(Encoding.UTF8.GetByteCount(line), 1, 75);
            }
        }
    }

    private static void AssertCrlfOnly(string text)
    {
        Assert.EndsWith("\r\n", text, StringComparison.Ordinal);
        var withoutPairs = text.Replace("\r\n", string.Empty, StringComparison.Ordinal);
        Assert.DoesNotContain('\r', withoutPairs);
        Assert.DoesNotContain('\n', withoutPairs);
        foreach (var line in text.Split("\r\n", StringSplitOptions.RemoveEmptyEntries))
        {
            Assert.InRange(Encoding.UTF8.GetByteCount(line), 1, 75);
        }
    }
}
