using System.Text.Json;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal static partial class CalendarRequestParser
{
    private static readonly IReadOnlySet<string> EventCreateFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "calendarId", "title", "description", "location", "meetingUrl",
            "visibility", "status", "allDay", "startAt", "endAt", "startDate",
            "endDateExclusive", "timeZone", "recurrence", "participants", "reminders",
        };

    private static readonly IReadOnlySet<string> EventPatchFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "title", "description", "location", "meetingUrl", "visibility", "status",
            "allDay", "startAt", "endAt", "startDate", "endDateExclusive", "timeZone",
            "recurrence", "participants", "reminders",
        };

    private static readonly IReadOnlySet<string> OccurrencePatchFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "title", "description", "location", "meetingUrl", "allDay", "startAt",
            "endAt", "startDate", "endDateExclusive", "reminders",
        };

    private static readonly IReadOnlySet<string> RecurrenceFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "frequency", "interval", "byDay", "count", "until",
        };

    private static readonly IReadOnlySet<string> ParticipantFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "userId", "role", "response",
        };

    private static readonly IReadOnlySet<string> ReminderFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "minutesBefore", "method",
        };

    public static EventCreateInput ParseEventCreate(JsonElement body)
    {
        string? calendarId = null;
        string? title = null;
        string? description = null;
        string? location = null;
        string? meetingUrl = null;
        var visibility = CalendarEventVisibility.Default;
        var status = CalendarEventStatus.Confirmed;
        var timeZone = default(string);
        JsonElement? recurrence = null;
        IReadOnlyList<CalendarParticipant> participants = [];
        IReadOnlyList<CalendarReminder> reminders = [];
        var timeFields = EmptyTimeFields();
        ForEachField(body, EventCreateFields, (field, value) =>
        {
            switch (field)
            {
                case "calendarId":
                    calendarId = ReadString(value, field);
                    break;
                case "title":
                    title = ReadString(value, field);
                    break;
                case "description":
                    description = ReadNullableString(value, field);
                    break;
                case "location":
                    location = ReadNullableString(value, field);
                    break;
                case "meetingUrl":
                    meetingUrl = ReadNullableString(value, field);
                    break;
                case "visibility":
                    visibility = ParseVisibility(ReadString(value, field));
                    break;
                case "status":
                    status = ParseEventStatus(ReadString(value, field));
                    break;
                case "timeZone":
                    timeZone = ReadString(value, field);
                    break;
                case "recurrence":
                    recurrence = value.Clone();
                    break;
                case "participants":
                    participants = ReadParticipants(value);
                    break;
                case "reminders":
                    reminders = ReadReminders(value);
                    break;
                default:
                    timeFields = ReadTimeField(field, value, timeFields);
                    break;
            }
        });
        if (calendarId is null)
        {
            throw Required("calendarId");
        }

        if (title is null)
        {
            throw Required("title");
        }

        if (timeZone is null)
        {
            throw Required("timeZone");
        }

        var time = ResolveTime(timeFields, null, requireTime: true)
            ?? throw Required("startAt");
        return new EventCreateInput(
            calendarId,
            title,
            description,
            location,
            meetingUrl,
            visibility,
            status,
            time,
            timeZone,
            recurrence,
            participants,
            reminders);
    }

    public static EventPatchInput ParseEventPatch(JsonElement body)
    {
        var titleSpecified = false;
        string? title = null;
        var descriptionSpecified = false;
        string? description = null;
        var locationSpecified = false;
        string? location = null;
        var meetingUrlSpecified = false;
        string? meetingUrl = null;
        var visibilitySpecified = false;
        var visibility = CalendarEventVisibility.Default;
        var statusSpecified = false;
        var status = CalendarEventStatus.Confirmed;
        var timeZoneSpecified = false;
        string? timeZone = null;
        var recurrenceSpecified = false;
        JsonElement? recurrence = null;
        var participantsSpecified = false;
        IReadOnlyList<CalendarParticipant> participants = [];
        var remindersSpecified = false;
        IReadOnlyList<CalendarReminder> reminders = [];
        var timeFields = EmptyTimeFields();
        var seenAny = false;
        ForEachField(body, EventPatchFields, (field, value) =>
        {
            seenAny = true;
            switch (field)
            {
                case "title":
                    titleSpecified = true;
                    title = ReadString(value, field);
                    break;
                case "description":
                    descriptionSpecified = true;
                    description = ReadNullableString(value, field);
                    break;
                case "location":
                    locationSpecified = true;
                    location = ReadNullableString(value, field);
                    break;
                case "meetingUrl":
                    meetingUrlSpecified = true;
                    meetingUrl = ReadNullableString(value, field);
                    break;
                case "visibility":
                    visibilitySpecified = true;
                    visibility = ParseVisibility(ReadString(value, field));
                    break;
                case "status":
                    statusSpecified = true;
                    status = ParseEventStatus(ReadString(value, field));
                    break;
                case "timeZone":
                    timeZoneSpecified = true;
                    timeZone = ReadString(value, field);
                    break;
                case "recurrence":
                    recurrenceSpecified = true;
                    recurrence = value.Clone();
                    break;
                case "participants":
                    participantsSpecified = true;
                    participants = ReadParticipants(value);
                    break;
                case "reminders":
                    remindersSpecified = true;
                    reminders = ReadReminders(value);
                    break;
                default:
                    timeFields = ReadTimeField(field, value, timeFields);
                    break;
            }
        });
        if (!seenAny)
        {
            throw CalendarRequestException.Validation(
                "body",
                "At least one event field is required.");
        }

        return new EventPatchInput(
            titleSpecified,
            title,
            descriptionSpecified,
            description,
            locationSpecified,
            location,
            meetingUrlSpecified,
            meetingUrl,
            visibilitySpecified,
            visibility,
            statusSpecified,
            status,
            timeZoneSpecified,
            timeZone,
            timeFields,
            recurrenceSpecified,
            recurrence,
            participantsSpecified,
            participants,
            remindersSpecified,
            reminders);
    }

    public static OccurrencePatchInput ParseOccurrencePatch(
        JsonElement body,
        CalendarEventTime masterTime)
    {
        var titleSpecified = false;
        string? title = null;
        var descriptionSpecified = false;
        string? description = null;
        var locationSpecified = false;
        string? location = null;
        var meetingUrlSpecified = false;
        string? meetingUrl = null;
        var remindersSpecified = false;
        IReadOnlyList<CalendarReminder>? reminders = null;
        var timeFields = EmptyTimeFields();
        ForEachField(body, OccurrencePatchFields, (field, value) =>
        {
            switch (field)
            {
                case "title":
                    titleSpecified = true;
                    title = ReadNullableString(value, field);
                    break;
                case "description":
                    descriptionSpecified = true;
                    description = ReadNullableString(value, field);
                    break;
                case "location":
                    locationSpecified = true;
                    location = ReadNullableString(value, field);
                    break;
                case "meetingUrl":
                    meetingUrlSpecified = true;
                    meetingUrl = ReadNullableString(value, field);
                    break;
                case "reminders":
                    remindersSpecified = true;
                    reminders = value.ValueKind == JsonValueKind.Null
                        ? null
                        : ReadReminders(value);
                    break;
                default:
                    timeFields = ReadTimeField(field, value, timeFields);
                    break;
            }
        });
        if (!timeFields.Any)
        {
            throw Required("startAt");
        }

        var replacement = ResolveTime(timeFields, masterTime, requireTime: true)!;
        if (replacement.IsAllDay != masterTime.IsAllDay)
        {
            throw CalendarRequestException.Validation(
                "allDay",
                "The replacement time must use the same timed or all-day kind as the series.");
        }

        return new OccurrencePatchInput(
            replacement,
            titleSpecified,
            title,
            descriptionSpecified,
            description,
            locationSpecified,
            location,
            meetingUrlSpecified,
            meetingUrl,
            remindersSpecified,
            reminders);
    }

    public static CalendarRecurrenceRule? ParseRecurrence(JsonElement? recurrence, bool allDay)
    {
        if (recurrence is null || recurrence.Value.ValueKind == JsonValueKind.Null)
        {
            return null;
        }

        var value = recurrence.Value;
        if (value.ValueKind != JsonValueKind.Object)
        {
            throw CalendarRequestException.Validation(
                "recurrence",
                "recurrence must be an object or null.");
        }

        string? frequencyText = null;
        var interval = 1;
        var byDay = new List<DayOfWeek>();
        int? count = null;
        var untilSpecified = false;
        string? untilText = null;
        ForEachField(value, RecurrenceFields, (field, item) =>
        {
            switch (field)
            {
                case "frequency":
                    frequencyText = ReadString(item, field);
                    break;
                case "interval":
                    interval = ReadInt(item, field);
                    if (interval < CalendarLimits.MinRecurrenceInterval
                        || interval > CalendarLimits.MaxRecurrenceInterval)
                    {
                        throw CalendarRequestException.Validation(
                            field,
                            $"interval must be between {CalendarLimits.MinRecurrenceInterval} and {CalendarLimits.MaxRecurrenceInterval}.");
                    }

                    break;
                case "byDay":
                    byDay = ReadWeekdays(item);
                    break;
                case "count":
                    count = ReadInt(item, field);
                    if (count < CalendarLimits.MinRecurrenceCount
                        || count > CalendarLimits.MaxRecurrenceCount)
                    {
                        throw CalendarRequestException.Validation(
                            field,
                            $"count must be between {CalendarLimits.MinRecurrenceCount} and {CalendarLimits.MaxRecurrenceCount}.");
                    }

                    break;
                case "until":
                    if (item.ValueKind != JsonValueKind.Null)
                    {
                        untilSpecified = true;
                        untilText = ReadString(item, field);
                    }

                    break;
            }
        }, errorField: "recurrence");
        if (frequencyText is null)
        {
            throw Required("frequency");
        }

        var frequency = frequencyText.ToUpperInvariant() switch
        {
            "DAILY" => CalendarRecurrenceFrequency.Daily,
            "WEEKLY" => CalendarRecurrenceFrequency.Weekly,
            _ => throw CalendarRequestException.Validation(
                "frequency",
                "frequency must be DAILY or WEEKLY."),
        };
        if (count is not null && untilSpecified)
        {
            throw CalendarRequestException.Validation(
                "recurrence",
                "recurrence must not specify both count and until.");
        }

        CalendarRecurrenceUntil? until = null;
        if (untilSpecified)
        {
            if (allDay)
            {
                until = new CalendarRecurrenceUntil.LocalDate(
                    ParseDateText(untilText!, "until"));
            }
            else
            {
                until = new CalendarRecurrenceUntil.UtcInstant(
                    ParseUtcTimestampText(untilText!, "until"));
            }
        }

        return new CalendarRecurrenceRule(frequency, interval, byDay, count, until);
    }

    public static CalendarEventTime ApplyTimePatch(
        EventTimeFields fields,
        CalendarEventTime current)
    {
        var updated = ResolveTime(fields, current, requireTime: false);
        return updated ?? current;
    }

    private static CalendarEventTime? ResolveTime(
        EventTimeFields fields,
        CalendarEventTime? current,
        bool requireTime)
    {
        var allDay = fields.AllDaySpecified
            ? fields.AllDay!.Value
            : current?.IsAllDay ?? false;
        if (!fields.Any && current is not null)
        {
            return current;
        }

        if (!fields.Any && requireTime)
        {
            throw Required("startAt");
        }

        if (allDay)
        {
            if (fields.StartAtSpecified || fields.EndAtSpecified)
            {
                throw CalendarRequestException.Validation(
                    "startAt",
                    "startAt and endAt cannot be used for an all-day event.");
            }

            var currentAllDay = current as CalendarEventTime.AllDay;
            var startDate = fields.StartDateSpecified
                ? fields.StartDate
                : currentAllDay?.StartDate;
            var endDate = fields.EndDateExclusiveSpecified
                ? fields.EndDateExclusive
                : currentAllDay?.EndDateExclusive;
            if (startDate is null)
            {
                throw Required("startDate");
            }

            if (endDate is null)
            {
                throw Required("endDateExclusive");
            }

            return new CalendarEventTime.AllDay(startDate.Value, endDate.Value);
        }

        if (fields.StartDateSpecified || fields.EndDateExclusiveSpecified)
        {
            throw CalendarRequestException.Validation(
                "startDate",
                "startDate and endDateExclusive cannot be used for a timed event.");
        }

        var currentTimed = current as CalendarEventTime.Timed;
        var startAt = fields.StartAtSpecified ? fields.StartAt : currentTimed?.StartAt;
        var endAt = fields.EndAtSpecified ? fields.EndAt : currentTimed?.EndAt;
        if (startAt is null)
        {
            throw Required("startAt");
        }

        if (endAt is null)
        {
            throw Required("endAt");
        }

        return new CalendarEventTime.Timed(startAt.Value, endAt.Value);
    }

    private static EventTimeFields ReadTimeField(
        string field,
        JsonElement value,
        EventTimeFields current) =>
        field switch
        {
            "allDay" => current with { AllDaySpecified = true, AllDay = ReadBool(value, field) },
            "startAt" => current with
            {
                StartAtSpecified = true,
                StartAt = ReadUtcTimestamp(value, field),
            },
            "endAt" => current with
            {
                EndAtSpecified = true,
                EndAt = ReadUtcTimestamp(value, field),
            },
            "startDate" => current with
            {
                StartDateSpecified = true,
                StartDate = ReadDate(value, field),
            },
            "endDateExclusive" => current with
            {
                EndDateExclusiveSpecified = true,
                EndDateExclusive = ReadDate(value, field),
            },
            _ => current,
        };

    private static EventTimeFields EmptyTimeFields() =>
        new(false, null, false, null, false, null, false, null, false, null);

    private static IReadOnlyList<CalendarParticipant> ReadParticipants(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            throw CalendarRequestException.Validation(
                "participants",
                "participants must be an array.");
        }

        if (value.GetArrayLength() > CalendarLimits.MaxParticipants)
        {
            throw CalendarRequestException.Validation(
                "participants",
                $"participants must contain at most {CalendarLimits.MaxParticipants} entries.");
        }

        var participants = new List<CalendarParticipant>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw CalendarRequestException.Validation(
                    "participants",
                    "participants must contain objects.");
            }

            string? userId = null;
            var role = CalendarParticipantRole.Attendee;
            var response = CalendarParticipantResponse.Pending;
            ForEachField(item, ParticipantFields, (field, fieldValue) =>
            {
                switch (field)
                {
                    case "userId":
                        userId = ReadString(fieldValue, "participants.userId");
                        break;
                    case "role":
                        role = ReadString(fieldValue, "participants.role") switch
                        {
                            "organizer" => CalendarParticipantRole.Organizer,
                            "attendee" => CalendarParticipantRole.Attendee,
                            _ => throw CalendarRequestException.Validation(
                                "participants.role",
                                "participant role must be organizer or attendee."),
                        };
                        break;
                    case "response":
                        response = ReadString(fieldValue, "participants.response") switch
                        {
                            "pending" => CalendarParticipantResponse.Pending,
                            "accepted" => CalendarParticipantResponse.Accepted,
                            "tentative" => CalendarParticipantResponse.Tentative,
                            "declined" => CalendarParticipantResponse.Declined,
                            _ => throw CalendarRequestException.Validation(
                                "participants.response",
                                "participant response is not supported."),
                        };
                        break;
                }
            }, errorField: "participants");
            if (userId is null)
            {
                throw Required("participants.userId");
            }

            participants.Add(new CalendarParticipant(userId, role, response));
        }

        return participants;
    }

    private static IReadOnlyList<CalendarReminder> ReadReminders(JsonElement value)
    {
        if (value.ValueKind == JsonValueKind.Null)
        {
            return [];
        }

        if (value.ValueKind != JsonValueKind.Array)
        {
            throw CalendarRequestException.Validation(
                "reminders",
                "reminders must be an array.");
        }

        if (value.GetArrayLength() > CalendarLimits.MaxReminders)
        {
            throw CalendarRequestException.Validation(
                "reminders",
                $"reminders must contain at most {CalendarLimits.MaxReminders} entries.");
        }

        var reminders = new List<CalendarReminder>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.Object)
            {
                throw CalendarRequestException.Validation(
                    "reminders",
                    "reminders must contain objects.");
            }

            var minutesSpecified = false;
            var minutes = 0;
            ForEachField(item, ReminderFields, (field, fieldValue) =>
            {
                switch (field)
                {
                    case "minutesBefore":
                        minutesSpecified = true;
                        minutes = ReadInt(fieldValue, "reminders.minutesBefore");
                        break;
                    case "method":
                        var method = ReadString(fieldValue, "reminders.method");
                        if (!string.Equals(method, "display", StringComparison.Ordinal))
                        {
                            throw CalendarRequestException.Validation(
                                "reminders.method",
                                "reminder method must be display.");
                        }

                        break;
                }
            }, errorField: "reminders");
            if (!minutesSpecified)
            {
                throw Required("reminders.minutesBefore");
            }

            reminders.Add(new CalendarReminder(minutes));
        }

        return reminders;
    }

    private static List<DayOfWeek> ReadWeekdays(JsonElement value)
    {
        if (value.ValueKind != JsonValueKind.Array)
        {
            throw CalendarRequestException.Validation(
                "byDay",
                "byDay must be an array of weekday tokens.");
        }

        if (value.GetArrayLength() > 7)
        {
            throw CalendarRequestException.Validation(
                "byDay",
                "byDay must contain at most 7 weekdays.");
        }

        var days = new List<DayOfWeek>();
        foreach (var item in value.EnumerateArray())
        {
            if (item.ValueKind != JsonValueKind.String)
            {
                throw CalendarRequestException.Validation(
                    "byDay",
                    "byDay must contain only weekday tokens.");
            }

            var token = item.GetString()?.Trim().ToUpperInvariant();
            var day = token switch
            {
                "MO" or "MON" or "MONDAY" => DayOfWeek.Monday,
                "TU" or "TUE" or "TUESDAY" => DayOfWeek.Tuesday,
                "WE" or "WED" or "WEDNESDAY" => DayOfWeek.Wednesday,
                "TH" or "THU" or "THURSDAY" => DayOfWeek.Thursday,
                "FR" or "FRI" or "FRIDAY" => DayOfWeek.Friday,
                "SA" or "SAT" or "SATURDAY" => DayOfWeek.Saturday,
                "SU" or "SUN" or "SUNDAY" => DayOfWeek.Sunday,
                _ => throw CalendarRequestException.Validation(
                    "byDay",
                    "byDay must use weekday tokens MO through SU."),
            };
            if (!days.Contains(day))
            {
                days.Add(day);
            }
        }

        return days;
    }

}
