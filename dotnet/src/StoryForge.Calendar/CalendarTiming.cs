using StoryForge.Core.Time;

namespace StoryForge.Calendar;

internal static class CalendarTiming
{
    public static CalendarEventTime ValidateShape(
        CalendarEventTime time,
        string parameter)
    {
        if (time is CalendarEventTime.Timed timed)
        {
            var startAt = timed.StartAt.ToUniversalTime();
            var endAt = timed.EndAt.ToUniversalTime();
            if (endAt <= startAt)
            {
                throw Invalid($"{parameter} timed endAt must be after startAt.");
            }

            var duration = endAt - startAt;
            if (duration < TimeSpan.FromMinutes(CalendarLimits.MinTimedDurationMinutes)
                || duration > TimeSpan.FromDays(CalendarLimits.MaxTimedDurationDays))
            {
                throw Invalid(
                    $"{parameter} timed duration must be between 1 minute and {CalendarLimits.MaxTimedDurationDays} days.");
            }

            return new CalendarEventTime.Timed(startAt, endAt);
        }

        if (time is CalendarEventTime.AllDay allDay)
        {
            if (allDay.EndDateExclusive <= allDay.StartDate)
            {
                throw Invalid($"{parameter} all-day endDateExclusive must be after startDate.");
            }

            if (allDay.EndDateExclusive.DayNumber - allDay.StartDate.DayNumber
                > CalendarLimits.MaxAllDayRangeDays)
            {
                throw Invalid(
                    $"{parameter} all-day range must be at most {CalendarLimits.MaxAllDayRangeDays} days.");
            }

            return new CalendarEventTime.AllDay(allDay.StartDate, allDay.EndDateExclusive);
        }

        throw Invalid($"{parameter} must be a timed or all-day value.");
    }

    public static CalendarEventTime ValidateForWrite(
        CalendarEventTime time,
        string parameter,
        string timeZone,
        TimeZoneInfo zone,
        DateTimeOffset? writeTimeUtc)
    {
        var normalized = ValidateShape(time, parameter);
        if (writeTimeUtc is not { } writeTime)
        {
            return normalized;
        }

        if (normalized is CalendarEventTime.Timed timed)
        {
            var earliest = writeTime.AddYears(-CalendarLimits.MaxStorageHorizonPastYears);
            var latest = writeTime.AddYears(CalendarLimits.MaxStorageHorizonFutureYears);
            if (timed.StartAt < earliest || timed.EndAt > latest)
            {
                throw Invalid(
                    $"{parameter} timed values must be within {CalendarLimits.MaxStorageHorizonPastYears} years past to {CalendarLimits.MaxStorageHorizonFutureYears} years future of the write time.");
            }

            return normalized;
        }

        var allDay = (CalendarEventTime.AllDay)normalized;
        var localWriteDate = DateOnly.FromDateTime(
            TimeZoneInfo.ConvertTime(writeTime, zone).DateTime);
        var earliestDate = localWriteDate.AddYears(-CalendarLimits.MaxStorageHorizonPastYears);
        var latestDate = localWriteDate.AddYears(CalendarLimits.MaxStorageHorizonFutureYears);
        if (allDay.StartDate < earliestDate || allDay.EndDateExclusive > latestDate)
        {
            throw Invalid(
                $"{parameter} all-day dates must be within {CalendarLimits.MaxStorageHorizonPastYears} years past to {CalendarLimits.MaxStorageHorizonFutureYears} years future of the write time in {timeZone}.");
        }

        return normalized;
    }

    private static CalendarValidationException Invalid(string message) => new(message);
}
