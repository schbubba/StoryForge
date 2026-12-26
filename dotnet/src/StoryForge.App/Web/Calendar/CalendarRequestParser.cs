using System.Globalization;
using System.Text.Json;
using StoryForge.Calendar;

namespace StoryForge.App.Web.Calendar;

internal sealed record CalendarCreateInput(
    string Name,
    string? Description,
    string TimeZone,
    CalendarScope Scope,
    string? ProjectId);

internal sealed record CalendarUpdateInput(
    bool StatusSpecified,
    CalendarStatus? Status,
    bool NameSpecified,
    string? Name,
    bool DescriptionSpecified,
    string? Description,
    bool TimeZoneSpecified,
    string? TimeZone);

internal sealed record EventTimeFields(
    bool AllDaySpecified,
    bool? AllDay,
    bool StartAtSpecified,
    DateTimeOffset? StartAt,
    bool EndAtSpecified,
    DateTimeOffset? EndAt,
    bool StartDateSpecified,
    DateOnly? StartDate,
    bool EndDateExclusiveSpecified,
    DateOnly? EndDateExclusive)
{
    public bool Any => AllDaySpecified
        || StartAtSpecified
        || EndAtSpecified
        || StartDateSpecified
        || EndDateExclusiveSpecified;
}

internal sealed record EventCreateInput(
    string CalendarId,
    string Title,
    string? Description,
    string? Location,
    string? MeetingUrl,
    CalendarEventVisibility Visibility,
    CalendarEventStatus Status,
    CalendarEventTime Time,
    string TimeZone,
    JsonElement? RecurrenceElement,
    IReadOnlyList<CalendarParticipant> Participants,
    IReadOnlyList<CalendarReminder> Reminders);

internal sealed record EventPatchInput(
    bool TitleSpecified,
    string? Title,
    bool DescriptionSpecified,
    string? Description,
    bool LocationSpecified,
    string? Location,
    bool MeetingUrlSpecified,
    string? MeetingUrl,
    bool VisibilitySpecified,
    CalendarEventVisibility Visibility,
    bool StatusSpecified,
    CalendarEventStatus Status,
    bool TimeZoneSpecified,
    string? TimeZone,
    EventTimeFields Time,
    bool RecurrenceSpecified,
    JsonElement? RecurrenceElement,
    bool ParticipantsSpecified,
    IReadOnlyList<CalendarParticipant> Participants,
    bool RemindersSpecified,
    IReadOnlyList<CalendarReminder> Reminders);

internal sealed record OccurrencePatchInput(
    CalendarEventTime ReplacementTime,
    bool TitleSpecified,
    string? Title,
    bool DescriptionSpecified,
    string? Description,
    bool LocationSpecified,
    string? Location,
    bool MeetingUrlSpecified,
    string? MeetingUrl,
    bool RemindersSpecified,
    IReadOnlyList<CalendarReminder>? Reminders);

internal static partial class CalendarRequestParser
{
    private static readonly IReadOnlySet<string> CalendarCreateFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "name", "description", "timeZone", "scope", "projectId",
        };

    private static readonly IReadOnlySet<string> CalendarUpdateFields =
        new HashSet<string>(StringComparer.Ordinal)
        {
            "name", "description", "timeZone", "status",
        };

    public static CalendarCreateInput ParseCalendarCreate(JsonElement body)
    {
        string? name = null;
        string? description = null;
        string? timeZone = null;
        string? scopeText = null;
        string? projectId = null;
        ForEachField(body, CalendarCreateFields, (field, value) =>
        {
            switch (field)
            {
                case "name":
                    name = ReadString(value, field);
                    break;
                case "description":
                    description = ReadNullableString(value, field);
                    break;
                case "timeZone":
                    timeZone = ReadString(value, field);
                    break;
                case "scope":
                    scopeText = ReadString(value, field);
                    break;
                case "projectId":
                    projectId = ReadNullableString(value, field);
                    break;
            }
        });
        if (name is null)
        {
            throw Required("name");
        }

        if (timeZone is null)
        {
            throw Required("timeZone");
        }

        if (scopeText is null)
        {
            throw Required("scope");
        }

        var scope = ParseScope(scopeText);
        if (!string.IsNullOrWhiteSpace(projectId) && scope != CalendarScope.Project)
        {
            throw CalendarRequestException.Validation(
                "projectId",
                "projectId is only allowed for a project calendar.");
        }

        if (scope == CalendarScope.Project && string.IsNullOrWhiteSpace(projectId))
        {
            throw Required("projectId");
        }

        return new CalendarCreateInput(name, description, timeZone, scope, projectId);
    }

    public static CalendarUpdateInput ParseCalendarUpdate(JsonElement body)
    {
        var statusSpecified = false;
        CalendarStatus? status = null;
        var nameSpecified = false;
        string? name = null;
        var descriptionSpecified = false;
        string? description = null;
        var timeZoneSpecified = false;
        string? timeZone = null;
        ForEachField(body, CalendarUpdateFields, (field, value) =>
        {
            switch (field)
            {
                case "status":
                    statusSpecified = true;
                    var statusText = ReadString(value, field);
                    status = statusText switch
                    {
                        "active" => CalendarStatus.Active,
                        "archived" => CalendarStatus.Archived,
                        _ => throw CalendarRequestException.Validation(
                            field,
                            "status must be active or archived."),
                    };
                    break;
                case "name":
                    nameSpecified = true;
                    name = ReadString(value, field);
                    break;
                case "description":
                    descriptionSpecified = true;
                    description = ReadNullableString(value, field);
                    break;
                case "timeZone":
                    timeZoneSpecified = true;
                    timeZone = ReadString(value, field);
                    break;
            }
        });
        var hasMetadata = nameSpecified || descriptionSpecified || timeZoneSpecified;
        if (statusSpecified && hasMetadata)
        {
            throw CalendarRequestException.Validation(
                "status",
                "status cannot be combined with name, description or timeZone.");
        }

        if (!statusSpecified && !hasMetadata)
        {
            throw CalendarRequestException.Validation(
                "body",
                "At least one calendar field is required.");
        }

        return new CalendarUpdateInput(
            statusSpecified,
            status,
            nameSpecified,
            name,
            descriptionSpecified,
            description,
            timeZoneSpecified,
            timeZone);
    }

    private static CalendarScope ParseScope(string value) => value switch
    {
        "personal" => CalendarScope.Personal,
        "organization" => CalendarScope.Organization,
        "project" => CalendarScope.Project,
        _ => throw CalendarRequestException.Validation(
            "scope",
            "scope must be personal, organization or project."),
    };

    private static CalendarEventVisibility ParseVisibility(string value) => value switch
    {
        "default" => CalendarEventVisibility.Default,
        "private" => CalendarEventVisibility.Private,
        _ => throw CalendarRequestException.Validation(
            "visibility",
            "visibility must be default or private."),
    };

    private static CalendarEventStatus ParseEventStatus(string value) => value switch
    {
        "tentative" => CalendarEventStatus.Tentative,
        "confirmed" => CalendarEventStatus.Confirmed,
        _ => throw CalendarRequestException.Validation(
            "status",
            "status must be tentative or confirmed."),
    };

    private static string ReadString(JsonElement value, string field)
    {
        if (value.ValueKind != JsonValueKind.String)
        {
            throw CalendarRequestException.Validation(field, $"{field} must be a string.");
        }

        return value.GetString() ?? string.Empty;
    }

    private static string? ReadNullableString(JsonElement value, string field) =>
        value.ValueKind == JsonValueKind.Null ? null : ReadString(value, field);

    private static bool ReadBool(JsonElement value, string field)
    {
        if (value.ValueKind is JsonValueKind.True or JsonValueKind.False)
        {
            return value.GetBoolean();
        }

        throw CalendarRequestException.Validation(field, $"{field} must be a boolean.");
    }

    private static int ReadInt(JsonElement value, string field)
    {
        if (value.ValueKind == JsonValueKind.Number && value.TryGetInt32(out var result))
        {
            return result;
        }

        throw CalendarRequestException.Validation(field, $"{field} must be an integer.");
    }

    private static DateTimeOffset ReadUtcTimestamp(JsonElement value, string field) =>
        ParseUtcTimestampText(ReadString(value, field), field);

    private static DateTimeOffset ParseUtcTimestampText(string value, string field)
    {
        var text = value.Trim();
        if (text.Length is 0 or > 64
            || !(text.EndsWith('Z') || text.EndsWith("+00:00", StringComparison.Ordinal))
            || !DateTimeOffset.TryParse(
                text,
                CultureInfo.InvariantCulture,
                DateTimeStyles.AssumeUniversal | DateTimeStyles.AdjustToUniversal,
                out var parsed)
            || parsed.Offset != TimeSpan.Zero)
        {
            throw CalendarRequestException.Validation(
                field,
                $"{field} must be a UTC ISO 8601 timestamp.");
        }

        return parsed.ToUniversalTime();
    }

    private static DateOnly ReadDate(JsonElement value, string field) =>
        ParseDateText(ReadString(value, field), field);

    private static DateOnly ParseDateText(string value, string field)
    {
        if (!DateOnly.TryParseExact(
                value.Trim(),
                "yyyy-MM-dd",
                CultureInfo.InvariantCulture,
                DateTimeStyles.None,
                out var date))
        {
            throw CalendarRequestException.Validation(
                field,
                $"{field} must be an ISO 8601 date (YYYY-MM-DD).");
        }

        return date;
    }

    private static void ForEachField(
        JsonElement body,
        IReadOnlySet<string> allowed,
        Action<string, JsonElement> onField,
        string errorField = "body")
    {
        var seen = new HashSet<string>(StringComparer.Ordinal);
        foreach (var property in body.EnumerateObject())
        {
            if (!seen.Add(property.Name) || !allowed.Contains(property.Name))
            {
                throw CalendarRequestException.Validation(
                    errorField,
                    "The request body contains an unsupported or duplicate field.");
            }

            onField(property.Name, property.Value);
        }
    }

    private static CalendarRequestException Required(string field) =>
        CalendarRequestException.Validation(field, $"{field} is required.");
}
