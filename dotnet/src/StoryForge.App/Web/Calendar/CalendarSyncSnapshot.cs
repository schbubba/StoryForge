using System.Globalization;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using StoryForge.Calendar;
using StoryForge.Core.Time;

namespace StoryForge.App.Web.Calendar;

/// <summary>
/// Canonical, provider-neutral snapshot and hash helpers. Both outbound and
/// inbound paths compare these snapshots so loop suppression is deterministic
/// and is not sensitive to rendering or JSON property order.
/// </summary>
internal static class CalendarSyncSnapshot
{
    public static readonly IReadOnlyList<string> SyncFields =
    [
        "title",
        "description",
        "location",
        "allDay",
        "startAt",
        "endAt",
        "startDate",
        "endDateExclusive",
        "timeZone",
        "status",
        "reminders",
    ];

    public static bool IsSyncable(CalendarEventRecord calendarEvent) =>
        calendarEvent.Recurrence is null
        && calendarEvent.Participants.Count == 0;

    public static string SkipReason(CalendarEventRecord calendarEvent) =>
        calendarEvent.Recurrence is not null
            ? "recurring_not_supported"
            : calendarEvent.Participants.Count > 0
                ? "attendees_not_supported"
                : string.Empty;

    public static string ICalUid(CalendarEventRecord calendarEvent) =>
        $"{calendarEvent.EventId}@storyforge";

    public static string EventIdFromUid(string? iCalUid)
    {
        if (string.IsNullOrWhiteSpace(iCalUid)
            || !iCalUid.EndsWith("@storyforge", StringComparison.Ordinal))
        {
            return string.Empty;
        }

        var id = iCalUid[..^"@storyforge".Length];
        return id.StartsWith("cevt_", StringComparison.Ordinal) ? id : string.Empty;
    }

    public static ProviderEventDraft ToProviderDraft(CalendarEventRecord calendarEvent) =>
        new(
            ICalUid(calendarEvent),
            calendarEvent.Title,
            calendarEvent.Description,
            calendarEvent.Location,
            calendarEvent.Time.IsAllDay,
            calendarEvent.Time is CalendarEventTime.Timed timed ? timed.StartAt : null,
            calendarEvent.Time is CalendarEventTime.Timed timedEnd ? timedEnd.EndAt : null,
            calendarEvent.Time is CalendarEventTime.AllDay allDay ? allDay.StartDate : null,
            calendarEvent.Time is CalendarEventTime.AllDay allDayEnd ? allDayEnd.EndDateExclusive : null,
            calendarEvent.TimeZone,
            calendarEvent.Status == CalendarEventStatus.Cancelled ? "cancelled" : "confirmed",
            calendarEvent.Sequence,
            calendarEvent.Reminders);

    public static string Hash(CalendarEventRecord calendarEvent) =>
        HashValues(LocalValues(calendarEvent));

    public static string Hash(ProviderEventDraft draft) =>
        HashValues(ProviderValues(draft));

    public static IReadOnlyList<string> LocalFields(CalendarEventRecord calendarEvent)
    {
        var fields = new List<string> { "title" };
        if (calendarEvent.Description is not null)
        {
            fields.Add("description");
        }

        if (calendarEvent.Location is not null)
        {
            fields.Add("location");
        }

        fields.Add("allDay");
        if (calendarEvent.Time is CalendarEventTime.AllDay)
        {
            fields.Add("startDate");
            fields.Add("endDateExclusive");
        }
        else
        {
            fields.Add("startAt");
            fields.Add("endAt");
        }

        fields.Add("timeZone");
        fields.Add("status");
        if (calendarEvent.Reminders.Count > 0)
        {
            fields.Add("reminders");
        }

        return fields;
    }

    public static IReadOnlyList<string> ProviderFields(ProviderEventDraft draft)
    {
        var fields = new List<string> { "title" };
        if (draft.Description is not null)
        {
            fields.Add("description");
        }

        if (draft.Location is not null)
        {
            fields.Add("location");
        }

        fields.Add("allDay");
        if (draft.AllDay)
        {
            fields.Add("startDate");
            fields.Add("endDateExclusive");
        }
        else
        {
            fields.Add("startAt");
            fields.Add("endAt");
        }

        fields.Add("timeZone");
        fields.Add("status");
        if (draft.Reminders.Count > 0)
        {
            fields.Add("reminders");
        }

        return fields;
    }

    public static IReadOnlyList<string> DifferingFields(
        CalendarEventRecord calendarEvent,
        ProviderEventDraft draft)
    {
        var local = LocalValues(calendarEvent);
        var external = ProviderValues(draft);
        var differing = new List<string>();
        foreach (var field in SyncFields)
        {
            var left = local.GetValueOrDefault(field) ?? string.Empty;
            var right = external.GetValueOrDefault(field) ?? string.Empty;
            if (!string.Equals(left, right, StringComparison.Ordinal))
            {
                differing.Add(field);
            }
        }

        return differing;
    }

    private static Dictionary<string, string?> LocalValues(CalendarEventRecord calendarEvent)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["title"] = calendarEvent.Title,
            ["description"] = calendarEvent.Description,
            ["location"] = calendarEvent.Location,
            ["allDay"] = calendarEvent.Time.IsAllDay ? "true" : "false",
            ["timeZone"] = calendarEvent.TimeZone,
            ["status"] = calendarEvent.Status == CalendarEventStatus.Cancelled
                ? "cancelled"
                : "confirmed",
        };
        if (calendarEvent.Time is CalendarEventTime.Timed timed)
        {
            values["startAt"] = timed.StartAt.ToUniversalTime().ToString(
                "O",
                CultureInfo.InvariantCulture);
            values["endAt"] = timed.EndAt.ToUniversalTime().ToString(
                "O",
                CultureInfo.InvariantCulture);
        }
        else if (calendarEvent.Time is CalendarEventTime.AllDay allDay)
        {
            values["startDate"] = allDay.StartDate.ToString(
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture);
            values["endDateExclusive"] = allDay.EndDateExclusive.ToString(
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture);
        }

        if (calendarEvent.Reminders.Count > 0)
        {
            values["reminders"] = string.Join(
                ",",
                calendarEvent.Reminders
                    .Select(item => item.MinutesBeforeStart)
                    .OrderBy(minutes => minutes)
                    .Select(minutes => minutes.ToString(CultureInfo.InvariantCulture)));
        }

        return values;
    }

    private static Dictionary<string, string?> ProviderValues(ProviderEventDraft draft)
    {
        var values = new Dictionary<string, string?>(StringComparer.Ordinal)
        {
            ["title"] = draft.Title,
            ["description"] = draft.Description,
            ["location"] = draft.Location,
            ["allDay"] = draft.AllDay ? "true" : "false",
            ["timeZone"] = draft.TimeZone,
            ["status"] = string.Equals(draft.Status, "cancelled", StringComparison.Ordinal)
                ? "cancelled"
                : "confirmed",
        };
        if (draft.AllDay)
        {
            values["startDate"] = draft.StartDate?.ToString(
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture);
            values["endDateExclusive"] = draft.EndDateExclusive?.ToString(
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture);
        }
        else
        {
            values["startAt"] = draft.StartAt?.ToUniversalTime().ToString(
                "O",
                CultureInfo.InvariantCulture);
            values["endAt"] = draft.EndAt?.ToUniversalTime().ToString(
                "O",
                CultureInfo.InvariantCulture);
        }

        if (draft.Reminders.Count > 0)
        {
            values["reminders"] = string.Join(
                ",",
                draft.Reminders
                    .Select(item => item.MinutesBeforeStart)
                    .OrderBy(minutes => minutes)
                    .Select(minutes => minutes.ToString(CultureInfo.InvariantCulture)));
        }

        return values;
    }

    private static string HashValues(Dictionary<string, string?> values)
    {
        var canonical = JsonSerializer.Serialize(
            SyncFields.Select(field => new[] { field, values.GetValueOrDefault(field) ?? string.Empty }));
        return Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(canonical)))
            .ToLowerInvariant();
    }

    public static bool IsValidTimeZone(string? timeZone)
    {
        try
        {
            PlatformTimeZones.RequireIana(timeZone);
            return true;
        }
        catch (ArgumentException)
        {
            return false;
        }
    }

    public static string? ValidateProviderDraft(ProviderEventDraft draft)
    {
        if (string.IsNullOrWhiteSpace(draft.Title)
            || draft.Title.Length > CalendarLimits.MaxTitleLength
            || ContainsMarkup(draft.Title)
            || HasControlCharacters(draft.Title, allowNewlines: false))
        {
            return "provider_invalid_title";
        }

        if (draft.Description is { Length: > CalendarLimits.MaxDescriptionLength }
            || (draft.Description is not null
                && (ContainsMarkup(draft.Description)
                    || HasControlCharacters(draft.Description, allowNewlines: true))))
        {
            return "provider_invalid_description";
        }

        if (draft.Location is { Length: > CalendarLimits.MaxLocationLength }
            || (draft.Location is not null
                && (ContainsMarkup(draft.Location)
                    || HasControlCharacters(draft.Location, allowNewlines: false))))
        {
            return "provider_invalid_location";
        }

        if (!IsValidTimeZone(draft.TimeZone))
        {
            return "provider_invalid_timezone";
        }

        if (draft.AllDay)
        {
            if (draft.StartDate is null
                || draft.EndDateExclusive is null
                || draft.EndDateExclusive <= draft.StartDate)
            {
                return "provider_invalid_all_day";
            }

            if (draft.EndDateExclusive.Value.DayNumber - draft.StartDate.Value.DayNumber
                > CalendarLimits.MaxAllDayRangeDays)
            {
                return "provider_invalid_all_day";
            }
        }
        else if (draft.StartAt is null
                 || draft.EndAt is null
                 || draft.EndAt <= draft.StartAt
                 || (draft.EndAt.Value - draft.StartAt.Value).TotalDays
                    > CalendarLimits.MaxTimedDurationDays)
        {
            return "provider_invalid_time_range";
        }

        if (draft.Reminders.Count > CalendarLimits.MaxReminders
            || draft.Reminders.Any(item =>
                item.MinutesBeforeStart < CalendarLimits.MinReminderMinutesBeforeStart
                || item.MinutesBeforeStart > CalendarLimits.MaxReminderMinutesBeforeStart))
        {
            return "provider_invalid_reminders";
        }

        return null;
    }

    private static bool ContainsMarkup(string value) =>
        value.Contains("<script", StringComparison.OrdinalIgnoreCase)
        || value.Contains('<', StringComparison.Ordinal)
            && value.Contains('>', StringComparison.Ordinal)
            && value.IndexOf('<') < value.IndexOf('>');

    private static bool HasControlCharacters(string value, bool allowNewlines) =>
        value.Any(character =>
            char.IsControl(character)
            && !(allowNewlines && character is '\n' or '\r' or '\t'));
}
